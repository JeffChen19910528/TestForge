using Microsoft.Extensions.Logging;
using TestForge.Adapters;
using TestForge.Analysis;
using TestForge.Domain;
using TestForge.Reporting;

namespace TestForge.Application;

/// <summary>
/// The only orchestrator of test runs. Planning, running a target and recording the results live in
/// <c>RunPlanner</c>, <c>TargetRunner</c> and <c>ResultRecorder</c>.
/// </summary>
public class ExecutionService(IStoreFactory stores, ProjectService projects, IEnumerable<ITestAdapter> adapters,
    IProcessRunner processes, ISecretProtector protector, AppPaths paths, ResourceGate gate, ILogger<ExecutionService> logger)
{
    private readonly Dictionary<string, ITestAdapter> _adapters = adapters.ToDictionary(a => a.Framework);

    public TestExecution Create(Guid projectId, RunRequest request)
    {
        var project = projects.Get(projectId);
        if (!project.Trusted)
            throw new InvalidOperationException("Running tests executes code from this project. Mark it as trusted first if you trust its source.");
        if (request.Mode == RunMode.Selected && request.TestIds.Count == 0) throw new ArgumentException("No tests were selected.");
        if (request.Mode == RunMode.Category && request.Categories.Count == 0) throw new ArgumentException("No categories were selected.");
        using var store = stores.Open();
        var execution = new TestExecution { ProjectId = projectId, Mode = request.Mode, Request = request };
        store.Add(execution);
        store.Save();
        return execution;
    }

    /// <summary>Everything a run needs that is read once before its targets start.</summary>
    private record Prepared(Project Project, ProjectSettings Settings, EnvironmentProfile? Profile,
        Dictionary<string, string> Environment, Dictionary<string, string> Variables, List<Plan> Plans);

    /// <param name="sourceRoot">Runs the project's tests against a copy of its tree, such as a pipeline workspace.</param>
    public async Task<TestExecution> RunAsync(Guid executionId, CancellationToken ct, Action<string>? console = null, string? sourceRoot = null)
    {
        Guid projectId;
        using (var store = stores.Open())
            projectId = store.Query<TestExecution>().First(e => e.Id == executionId).ProjectId;

        using var log = new ExecutionLog(paths, executionId, console);
        FileStream? projectLock = null;
        IDisposable? slot = null;
        var work = Path.Combine(paths.Work, executionId.ToString("N"));
        try
        {
            // Two runs of one project would share databases, ports and build outputs.
            while ((projectLock = paths.TryLock(projectId)) is null)
            {
                ct.ThrowIfCancellationRequested();
                await Task.Delay(250, ct);
            }
            slot = await gate.AcquireAsync(ct);
            var run = Prepare(executionId, projectId, log);
            log.Write($"Execution {executionId} of '{run.Project.Name}': {run.Plans.Count} target(s).");
            var meter = new MeteredRunner(processes);
            var outcomes = await RunTargets(executionId, run, sourceRoot ?? run.Project.RootPath, work, meter, log.Write, ct);
            return ResultRecorder.Complete(stores, paths, executionId, run.Project, outcomes, ct.IsCancellationRequested, log.Masker, meter.PeakMemoryBytes, log.Write);
        }
        catch (Exception e)
        {
            return ResultRecorder.Abort(stores, executionId, e, log.Masker, logger, log.Write);
        }
        finally
        {
            slot?.Dispose();
            projectLock?.Dispose();
            DeleteQuietly(work);
        }
    }

    /// <summary>Rescans the project, plans the targets and marks the execution as running.</summary>
    private Prepared Prepare(Guid executionId, Guid projectId, ExecutionLog log)
    {
        AppSettings app;
        using (var store = stores.Open()) app = store.Settings();
        DiskErrors.RequireFreeSpace(paths.Root, app.MinFreeSpaceMb);
        var project = projects.Rescan(projectId);
        var settings = project.Settings;
        settings.MaxMemoryMb ??= app.DefaultMaxMemoryMb;

        EnvironmentProfile? profile;
        List<TestCase> inventory;
        using (var store = stores.Open())
        {
            profile = store.Query<EnvironmentProfile>().FirstOrDefault(p => p.Id == settings.EnvironmentProfileId);
            inventory = store.Query<TestCase>().Where(t => t.ProjectId == projectId).ToList();
        }
        if (settings.EnvironmentProfileId is not null && profile is null) throw new InvalidOperationException("The project's environment profile no longer exists.");
        var values = ProfileValues.From(profile, protector);
        log.Masker = values.Masker();
        var variables = values.Combined();
        var environment = new Dictionary<string, string>(variables);
        foreach (var kv in settings.Environment) environment[kv.Key] = Adapters.Variables.Expand(kv.Value, variables);

        using var write = stores.Open();
        var execution = write.Query<TestExecution>().First(e => e.Id == executionId);
        var plans = RunPlanner.Make(project, inventory, execution.Request, _adapters);
        execution.State = RunState.Running;
        execution.StartedAt = DateTimeOffset.UtcNow;
        execution.Fingerprint = RunPlanner.Fingerprint(execution.Request, plans, settings);
        execution.Environment = new()
        {
            ["OS"] = System.Runtime.InteropServices.RuntimeInformation.OSDescription,
            ["Architecture"] = System.Runtime.InteropServices.RuntimeInformation.OSArchitecture.ToString(),
            ["Processors"] = Environment.ProcessorCount.ToString(),
            ["TestForge"] = typeof(ExecutionService).Assembly.GetName().Version?.ToString(3) ?? "",
            ["Profile"] = profile?.Name ?? "(none)"
        };
        write.Save();
        return new Prepared(project, settings, profile, environment, variables, plans);
    }

    private async Task<TargetOutcome[]> RunTargets(Guid executionId, Prepared run, string sourceRoot, string work,
        IProcessRunner meter, Action<string> log, CancellationToken ct)
    {
        RunContext ContextFor(Plan plan, int index)
        {
            var output = Path.Combine(paths.Execution(executionId), $"{index + 1:D2}-{plan.Target.Framework}");
            var scratch = Path.Combine(work, (index + 1).ToString());
            Directory.CreateDirectory(output);
            Directory.CreateDirectory(scratch);
            using var store = stores.Open();
            return new RunContext
            {
                ProjectRoot = sourceRoot, Target = plan.Target, Settings = run.Settings, OutputDirectory = output, WorkDirectory = scratch,
                Processes = meter, Log = log, Selection = plan.Selection, Environment = run.Environment, Variables = run.Variables,
                AllowedHosts = run.Profile?.AllowedHosts ?? [], IsProduction = run.Profile?.IsProduction ?? false,
                Definitions = ProjectService.Definitions(store, run.Project.Id, plan.Target.Framework)
            };
        }

        var outcomes = new TargetOutcome[run.Plans.Count];
        using var slots = new SemaphoreSlim(Math.Max(1, run.Settings.MaxParallelTargets));
        var running = new List<Task>();
        for (var i = 0; i < run.Plans.Count; i++)
        {
            var index = i;
            await slots.WaitAsync(CancellationToken.None);
            running.Add(Task.Run(async () =>
            {
                try { outcomes[index] = await TargetRunner.RunAsync(run.Plans[index], ContextFor(run.Plans[index], index), ct, log); }
                finally { slots.Release(); }
            }, CancellationToken.None));
        }
        await Task.WhenAll(running);
        return outcomes;
    }

    private static void DeleteQuietly(string directory)
    {
        try { if (Directory.Exists(directory)) Directory.Delete(directory, true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* removed by the next cleanup */ }
    }

    public ReportData Report(Guid executionId)
    {
        using var store = stores.Open();
        var execution = store.Require<TestExecution>(e => e.Id == executionId, "Execution not found.");
        var items = store.Query<TestExecutionItem>().Where(i => i.ExecutionId == executionId).ToList();
        var baseline = Baselines.Find(store, execution);
        return new ReportData(projects.Get(execution.ProjectId), execution, items,
            store.Query<CoverageResult>().Where(c => c.ExecutionId == executionId).ToList(),
            Regression.Compare(execution, items, baseline,
                baseline is null ? [] : store.Query<TestExecutionItem>().Where(i => i.ExecutionId == baseline.Id).ToList()));
    }

    public RegressionReport Compare(Guid currentId, Guid baselineId)
    {
        using var store = stores.Open();
        var current = store.Require<TestExecution>(e => e.Id == currentId, "Execution not found.");
        var baseline = store.Require<TestExecution>(e => e.Id == baselineId, "Execution not found.");
        if (current.ProjectId != baseline.ProjectId) throw new ArgumentException("Only executions of the same project can be compared.");
        return Regression.Compare(current, store.Query<TestExecutionItem>().Where(i => i.ExecutionId == currentId).ToList(),
            baseline, store.Query<TestExecutionItem>().Where(i => i.ExecutionId == baselineId).ToList());
    }

    /// <summary>A pinned execution is never removed by cleanup.</summary>
    public TestExecution Pin(Guid executionId, bool pinned)
    {
        using var store = stores.Open();
        var execution = store.Require<TestExecution>(e => e.Id == executionId, "Execution not found.");
        execution.Pinned = pinned;
        store.Save();
        return execution;
    }

    /// <summary>Marks executions abandoned by a crash. Expired data is removed by <see cref="CleanupService"/>.</summary>
    public void Maintain()
    {
        using var store = stores.Open();
        foreach (var execution in store.Query<TestExecution>().Where(e => e.State == RunState.Running || e.State == RunState.Queued).ToList())
        {
            using var free = paths.TryLock(execution.ProjectId);
            if (free is null) continue;
            execution.State = RunState.Faulted;
            execution.EndedAt = DateTimeOffset.UtcNow;
            execution.Warnings = ["TestForge stopped while this execution was pending; it did not finish."];
        }
        store.Save();
    }
}
