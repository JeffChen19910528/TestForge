using Microsoft.Extensions.Logging;
using TestForge.Adapters;
using TestForge.Application;
using TestForge.Domain;

namespace TestForge.Pipelines;

/// <summary>Runs one queued pipeline execution: workspace, job graph, retries, artifacts, final state.</summary>
public class PipelineRunner(IStoreFactory stores, ProjectService projects, JobRunner jobs, ArtifactStore artifacts,
    ExecutionService executions, IProcessRunner processes, ISecretProtector protector, AppPaths paths, ILogger<PipelineRunner> logger)
{
    private static readonly PipelineState[] Failures = [PipelineState.Failed, PipelineState.TimedOut, PipelineState.InfrastructureError, PipelineState.Interrupted];

    /// <param name="lease">The execution's lock; taken here when the caller does not already hold it.</param>
    public async Task<PipelineExecution> RunAsync(Guid executionId, CancellationToken shutdown, FileStream? lease = null,
        Action<string>? console = null, CancellationToken userCancel = default)
    {
        lease ??= paths.TryLock(executionId);
        if (lease is null) return Load(executionId);
        var workspace = paths.Workspace(executionId);
        var scripts = workspace + "-scripts";
        try
        {
            var execution = Load(executionId);
            if (execution.State != PipelineState.Queued) return execution;
            Update(executionId, e => (e.State, e.StartedAt) = (PipelineState.Starting, DateTimeOffset.UtcNow));

            using var cancel = CancellationTokenSource.CreateLinkedTokenSource(shutdown, userCancel);
            using var watching = new CancellationTokenSource();
            var watcher = WatchForCancel(executionId, cancel, watching.Token);
            try
            {
                var state = await Execute(execution, workspace, scripts, cancel.Token, console);
                if (cancel.IsCancellationRequested) state = shutdown.IsCancellationRequested ? PipelineState.Interrupted : PipelineState.Cancelled;
                Finish(executionId, state, state == PipelineState.Interrupted ? "TestForge was stopped while this run was executing." : null);
            }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested)
            {
                Finish(executionId, shutdown.IsCancellationRequested ? PipelineState.Interrupted : PipelineState.Cancelled, null);
            }
            catch (Exception e)
            {
                logger.LogError(e, "Pipeline execution {Id} failed", executionId);
                console?.Invoke("Pipeline failed: " + DiskErrors.Describe(e));
                Finish(executionId, PipelineState.InfrastructureError, DiskErrors.Describe(e));
            }
            finally
            {
                watching.Cancel();
                await watcher;
            }
            return Load(executionId);
        }
        finally
        {
            PipelineService.DeleteQuietly(workspace);
            PipelineService.DeleteQuietly(scripts);
            lease.Dispose();
        }
    }

    private PipelineExecution Load(Guid id)
    {
        using var store = stores.Open();
        return store.Query<PipelineExecution>().FirstOrDefault(e => e.Id == id) ?? throw new KeyNotFoundException("Execution not found.");
    }

    private void Update(Guid id, Action<PipelineExecution> change)
    {
        using var store = stores.Open();
        change(store.Query<PipelineExecution>().First(e => e.Id == id));
        store.Save();
    }

    private void UpdateJob(Guid id, Action<JobExecution> change)
    {
        using var store = stores.Open();
        change(store.Query<JobExecution>().First(j => j.Id == id));
        store.Save();
    }

    private void Finish(Guid id, PipelineState state, string? error)
    {
        try
        {
            using var store = stores.Open();
            PipelineService.Finish(store, store.Query<PipelineExecution>().First(e => e.Id == id), state, error);
            store.Save();
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            // If the database cannot be written, the next start finds the run unfinished and marks it interrupted.
            logger.LogError(e, "Could not record pipeline execution {Id}", id);
        }
    }

    private async Task WatchForCancel(Guid id, CancellationTokenSource cancel, CancellationToken done)
    {
        while (!done.IsCancellationRequested)
        {
            try
            {
                if (Load(id).CancelRequested) { cancel.Cancel(); return; }
                await Task.Delay(500, done);
            }
            catch (OperationCanceledException) { return; }
            catch (Exception e) when (e is System.Data.Common.DbException or IOException) { await Task.Delay(500, CancellationToken.None); }
        }
    }

    private async Task<PipelineState> Execute(PipelineExecution execution, string workspace, string scripts, CancellationToken ct, Action<string>? console)
    {
        var project = projects.Get(execution.ProjectId);
        if (!project.Trusted) throw new InvalidOperationException("The project is no longer trusted.");
        var definition = PipelineParser.Parse(execution.Definition);
        AppSettings app;
        EnvironmentProfile? profile = null;
        List<JobExecution> records;
        using (var store = stores.Open())
        {
            app = store.Query<AppSettings>().FirstOrDefault() ?? new AppSettings();
            if (definition.Profile is not null)
                profile = store.Query<EnvironmentProfile>().FirstOrDefault(p => p.Name == definition.Profile)
                    ?? throw new InvalidOperationException($"The environment profile '{definition.Profile}' does not exist.");
            records = store.Query<JobExecution>().Where(j => j.ExecutionId == execution.Id).OrderBy(j => j.Order).ToList();
        }
        DiskErrors.RequireFreeSpace(paths.Root, app.MinFreeSpaceMb);
        var secrets = profile?.Secrets.ToDictionary(s => s.Key, s => protector.Unprotect(s.Value)) ?? [];
        var masker = new SecretMasker(secrets.Values);

        await PrepareWorkspace(project, execution, definition, workspace, ct);
        Update(execution.Id, e => { e.State = PipelineState.Running; e.Commit = execution.Commit; e.Branch = execution.Branch; });

        var variables = new Dictionary<string, string>(profile?.Variables ?? []);
        foreach (var s in secrets) variables[s.Key] = s.Value;
        variables["TESTFORGE_PIPELINE"] = definition.Name;
        variables["TESTFORGE_BUILD_NUMBER"] = execution.Number.ToString();
        variables["TESTFORGE_VERSION"] = execution.Version;
        variables["TESTFORGE_COMMIT"] = execution.Commit ?? "";
        variables["TESTFORGE_BRANCH"] = execution.Branch ?? "";
        variables["TESTFORGE_WORKSPACE"] = workspace;
        foreach (var (key, value) in execution.Parameters) variables["PARAM_" + key] = value;
        foreach (var (key, value) in definition.Env) variables[key] = Variables.Expand(value, variables);

        var graph = PipelineParser.Graph(definition).ToDictionary(n => n.Id);
        var pending = records.ToDictionary(r => $"{r.Stage}/{r.Name}");
        var finished = new Dictionary<string, PipelineState>();
        var poisoned = new HashSet<string>();
        var running = new Dictionary<Task<JobOutcome>, string>();
        var limit = Math.Clamp(definition.Concurrency.MaxParallelJobs ?? app.MaxParallelJobs, 1, 32);

        while (pending.Count > 0 || running.Count > 0)
        {
            var progressed = false;
            foreach (var (id, record) in pending.ToList())
            {
                var node = graph[id];
                if (ct.IsCancellationRequested || !node.Needs.All(finished.ContainsKey)) continue;
                var upstreamFailed = node.Needs.Any(poisoned.Contains);
                var env = new Dictionary<string, string>(variables);
                foreach (var (key, value) in node.Job.Env) env[key] = Variables.Expand(value, variables);
                var context = new ConditionContext(upstreamFailed, false, execution.Branch, execution.Parameters, env);
                var run = Condition.ShouldRun(context, node.Stage.If, node.Job.If);
                if (!run)
                {
                    pending.Remove(id);
                    finished[id] = PipelineState.Skipped;
                    if (upstreamFailed) poisoned.Add(id);
                    var reason = upstreamFailed ? "An earlier job failed." : "The condition was not met.";
                    UpdateJob(record.Id, j => (j.State, j.Error) = (PipelineState.Skipped, reason));
                    progressed = true;
                }
                else if (running.Count < limit)
                {
                    pending.Remove(id);
                    running[Task.Run(() => RunJob(project, execution, record, node.Job, workspace, scripts, env, masker, ct, console), CancellationToken.None)] = id;
                    progressed = true;
                }
            }
            if (running.Count == 0)
            {
                if (ct.IsCancellationRequested || !progressed) break;
                continue;
            }
            var done = await Task.WhenAny(running.Keys);
            var key2 = running[done];
            running.Remove(done);
            var outcome = await done;
            finished[key2] = outcome.State;
            if ((Failures.Contains(outcome.State) && !graph[key2].Job.ContinueOnError) || graph[key2].Needs.Any(poisoned.Contains)) poisoned.Add(key2);
        }
        ct.ThrowIfCancellationRequested();

        bool produced;
        using (var store = stores.Open()) produced = store.Query<PipelineArtifact>().Any(a => a.ExecutionId == execution.Id);
        if (produced) artifacts.WriteManifest(execution, definition.Name);

        var failed = finished.Where(f => Failures.Contains(f.Value) && !graph[f.Key].Job.ContinueOnError).Select(f => f.Value).ToList();
        return failed.Count == 0 ? PipelineState.Passed
            : failed.Contains(PipelineState.InfrastructureError) ? PipelineState.InfrastructureError
            : failed.Contains(PipelineState.TimedOut) ? PipelineState.TimedOut : PipelineState.Failed;
    }

    private async Task<JobOutcome> RunJob(Project project, PipelineExecution execution, JobExecution record, JobDefinition job, string workspace,
        string scripts, Dictionary<string, string> env, SecretMasker masker, CancellationToken ct, Action<string>? console)
    {
        var outcome = new JobOutcome(PipelineState.InfrastructureError);
        try
        {
            Directory.CreateDirectory(paths.PipelineLogs);
            using var file = new StreamWriter(new FileStream(paths.JobLog(record.Id), FileMode.Append, FileAccess.Write, FileShare.ReadWrite)) { AutoFlush = true };
            var sync = new object();
            long written = 0;
            void Log(string line)
            {
                var safe = masker.Apply(line);
                lock (sync)
                {
                    if (written > 20_000_000) return;
                    written += safe.Length + 1;
                    try { file.WriteLine(written > 20_000_000 ? "... the log limit of 20 MB was reached; further output is not stored." : safe); }
                    catch (IOException) { }
                }
                console?.Invoke($"[{record.Stage}/{record.Name}] {safe}");
            }

            for (var attempt = 1; attempt <= job.Retry + 1; attempt++)
            {
                UpdateJob(record.Id, j =>
                {
                    (j.State, j.Attempts) = (PipelineState.Running, attempt);
                    j.StartedAt ??= DateTimeOffset.UtcNow;
                });
                if (attempt > 1) Log($"--- Attempt {attempt} of {job.Retry + 1} ---");
                try
                {
                    outcome = await jobs.RunAsync(new JobContext(project, execution, record, job, workspace, scripts, env, env,
                        TimeSpan.FromSeconds(job.TimeoutSeconds ?? 3600), Log), ct);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { outcome = new(PipelineState.Cancelled); }
                catch (Exception e)
                {
                    outcome = new(PipelineState.InfrastructureError, Error: DiskErrors.Describe(e));
                }
                if (outcome.Error is not null) Log(outcome.Error);
                if (outcome.State is PipelineState.Passed or PipelineState.Cancelled || ct.IsCancellationRequested) break;
            }

            if (outcome.State != PipelineState.Cancelled)
            {
                if (outcome.TestExecutionId is { } testRun) PublishTestReport(execution, record, testRun, workspace, Log);
                foreach (var artifact in job.Artifacts)
                {
                    try
                    {
                        var collected = artifacts.Collect(execution, workspace, artifact, job.Runtime);
                        Log($"Artifact '{collected.Name}' ({collected.Size} bytes, sha256 {collected.Sha256})");
                    }
                    catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException)
                    {
                        Log($"Artifact not published: {e.Message}");
                        if (outcome.State == PipelineState.Passed) outcome = outcome with { State = PipelineState.Failed, Error = e.Message };
                    }
                }
            }
            Log($"Job {outcome.State}.");
        }
        catch (Exception e)
        {
            logger.LogError(e, "Job {Id} failed", record.Id);
            outcome = new(PipelineState.InfrastructureError, Error: DiskErrors.Describe(e));
        }
        UpdateJob(record.Id, j =>
        {
            (j.State, j.ExitCode, j.Error, j.TestExecutionId) = (outcome.State, outcome.ExitCode, outcome.Error is null ? null : masker.Apply(outcome.Error), outcome.TestExecutionId);
            j.EndedAt = DateTimeOffset.UtcNow;
        });
        return outcome;
    }

    private void PublishTestReport(PipelineExecution execution, JobExecution record, Guid testRun, string workspace, Action<string> log)
    {
        var directory = Path.Combine(workspace, ".testforge-reports");
        Directory.CreateDirectory(directory);
        var name = $"{record.Order + 1:D2}-test-report.html";
        try
        {
            File.WriteAllText(Path.Combine(directory, name), TestForge.Reporting.ReportWriter.Write(executions.Report(testRun), "html").Content);
            artifacts.Collect(execution, workspace, new ArtifactDefinition { Path = $".testforge-reports/{name}", Name = $"{record.Name} report", Type = "report" }, null);
        }
        catch (Exception e) when (e is InvalidOperationException or IOException or ArgumentException) { log($"No test report: {e.Message}"); }
    }

    private async Task PrepareWorkspace(Project project, PipelineExecution execution, PipelineDefinition definition, string workspace, CancellationToken ct)
    {
        PipelineService.DeleteQuietly(workspace);
        var head = await Git.Head(processes, project.RootPath, ct);
        execution.Branch ??= head?.Branch;
        if (definition.Workspace == "copy")
        {
            Workspace.Copy(project.RootPath, workspace, ct);
            execution.Commit ??= head?.Commit;
            return;
        }
        var commit = execution.Commit ?? head?.Commit ?? throw new InvalidOperationException("workspace: commit needs a git repository with at least one commit.");
        if (!Git.IsCommitId(commit)) throw new ArgumentException("The commit must be a hexadecimal commit id.");
        execution.Commit = commit;
        Directory.CreateDirectory(paths.Workspaces);
        await Git.Run(processes, paths.Workspaces, ["clone", "--quiet", "--no-checkout", "--no-hardlinks", "--", project.RootPath, workspace], ct);
        await Git.Run(processes, workspace, ["checkout", "--quiet", "--detach", commit], ct);
    }
}
