using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using TestForge.Adapters;
using TestForge.Analysis;
using TestForge.Domain;
using TestForge.Reporting;

namespace TestForge.Application;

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

    private record Plan(TestTarget Target, ITestAdapter? Adapter, List<TestCase> Tests, List<string>? Selection);
    private record Outcome(Plan Plan, List<(NormalizedResult Result, List<TestAttempt> Attempts, bool Flaky, DateTimeOffset At)> Tests,
        List<FileCoverage>? Coverage, List<string> Warnings);

    /// <param name="sourceRoot">Runs the project's tests against a copy of its tree, such as a pipeline workspace.</param>
    public async Task<TestExecution> RunAsync(Guid executionId, CancellationToken ct, Action<string>? console = null, string? sourceRoot = null)
    {
        Guid projectId;
        using (var store = stores.Open())
            projectId = store.Query<TestExecution>().First(e => e.Id == executionId).ProjectId;

        Directory.CreateDirectory(paths.Logs);
        using var logFile = OpenLog(executionId);
        var masker = new SecretMasker([]);
        var logLock = new object();
        void Log(string line)
        {
            var safe = masker.Apply(line);
            // A full disk must not turn a log line into a crash; the failure surfaces when results are saved.
            lock (logLock) { try { logFile.WriteLine(safe); } catch (IOException) { } }
            console?.Invoke(safe);
        }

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
            AppSettings app;
            using (var store = stores.Open()) app = store.Query<AppSettings>().FirstOrDefault() ?? new AppSettings();
            DiskErrors.RequireFreeSpace(paths.Root, app.MinFreeSpaceMb);
            var project = projects.Rescan(projectId);
            var settings = project.Settings;
            settings.MaxMemoryMb ??= app.DefaultMaxMemoryMb;
            var meter = new MeteredRunner(processes);

            EnvironmentProfile? profile;
            List<TestCase> inventory;
            using (var store = stores.Open())
            {
                profile = store.Query<EnvironmentProfile>().FirstOrDefault(p => p.Id == settings.EnvironmentProfileId);
                inventory = store.Query<TestCase>().Where(t => t.ProjectId == projectId).ToList();
            }
            if (settings.EnvironmentProfileId is not null && profile is null) throw new InvalidOperationException("The project's environment profile no longer exists.");
            var secrets = profile?.Secrets.ToDictionary(s => s.Key, s => protector.Unprotect(s.Value)) ?? [];
            masker = new SecretMasker(secrets.Values);
            var variables = new Dictionary<string, string>(profile?.Variables ?? []);
            foreach (var s in secrets) variables[s.Key] = s.Value;
            var environment = new Dictionary<string, string>(variables);
            foreach (var kv in settings.Environment) environment[kv.Key] = Adapters.Variables.Expand(kv.Value, variables);

            TestExecution execution;
            List<Plan> plans;
            using (var store = stores.Open())
            {
                execution = store.Query<TestExecution>().First(e => e.Id == executionId);
                plans = MakePlan(project, inventory, execution.Request);
                execution.State = RunState.Running;
                execution.StartedAt = DateTimeOffset.UtcNow;
                execution.Fingerprint = Fingerprint(execution.Request, plans, settings);
                execution.Environment = new()
                {
                    ["OS"] = System.Runtime.InteropServices.RuntimeInformation.OSDescription,
                    ["Architecture"] = System.Runtime.InteropServices.RuntimeInformation.OSArchitecture.ToString(),
                    ["Processors"] = Environment.ProcessorCount.ToString(),
                    ["TestForge"] = typeof(ExecutionService).Assembly.GetName().Version?.ToString(3) ?? "",
                    ["Profile"] = profile?.Name ?? "(none)"
                };
                store.Save();
            }
            Log($"Execution {executionId} of '{project.Name}': {plans.Count} target(s).");

            var outcomes = new Outcome[plans.Count];
            using var slots = new SemaphoreSlim(Math.Max(1, settings.MaxParallelTargets));
            var running = new List<Task>();
            for (var i = 0; i < plans.Count; i++)
            {
                var index = i;
                await slots.WaitAsync(CancellationToken.None);
                running.Add(Task.Run(async () =>
                {
                    try
                    {
                        outcomes[index] = await RunTarget(plans[index], index, RunContextFor(plans[index], index), ct, Log);
                    }
                    finally { slots.Release(); }
                }, CancellationToken.None));
            }
            await Task.WhenAll(running);

            RunContext RunContextFor(Plan plan, int index)
            {
                var output = Path.Combine(paths.Execution(executionId), $"{index + 1:D2}-{plan.Target.Framework}");
                var scratch = Path.Combine(work, (index + 1).ToString());
                Directory.CreateDirectory(output);
                Directory.CreateDirectory(scratch);
                using var store = stores.Open();
                return new RunContext
                {
                    ProjectRoot = sourceRoot ?? project.RootPath, Target = plan.Target, Settings = settings, OutputDirectory = output, WorkDirectory = scratch,
                    Processes = meter, Log = Log, Selection = plan.Selection, Environment = environment, Variables = variables,
                    AllowedHosts = profile?.AllowedHosts ?? [], IsProduction = profile?.IsProduction ?? false,
                    Definitions = ProjectService.Definitions(store, projectId, plan.Target.Framework)
                };
            }

            return Finish(executionId, project, outcomes, ct.IsCancellationRequested, masker, meter.PeakMemoryBytes, Log);
        }
        catch (Exception e)
        {
            var cancelled = e is OperationCanceledException;
            var reason = DiskErrors.Describe(e);
            if (!cancelled) logger.LogError(e, "Execution {Id} failed", executionId);
            Log(cancelled ? "Execution cancelled." : $"Execution failed: {reason}");
            using var store = stores.Open();
            var execution = store.Query<TestExecution>().First(x => x.Id == executionId);
            execution.State = cancelled ? RunState.Cancelled : RunState.Faulted;
            execution.StartedAt ??= DateTimeOffset.UtcNow;
            execution.EndedAt = DateTimeOffset.UtcNow;
            if (!cancelled) execution.Warnings = [masker.Apply(reason)];
            execution.GateStatus = GateStatus.NotEvaluated;
            try { store.Save(); }
            catch (Exception save)
            {
                // The database itself cannot be written; the next start marks the run as interrupted.
                logger.LogError(save, "Could not record execution {Id}", executionId);
                Log($"The result could not be saved: {DiskErrors.Describe(save)}");
                execution.Warnings = [.. execution.Warnings, DiskErrors.Describe(save)];
            }
            return execution;
        }
        finally
        {
            slot?.Dispose();
            projectLock?.Dispose();
            DeleteQuietly(work);
        }
    }

    private StreamWriter OpenLog(Guid executionId)
    {
        try { return new StreamWriter(new FileStream(paths.Log(executionId), FileMode.Append, FileAccess.Write, FileShare.ReadWrite)) { AutoFlush = true }; }
        catch (IOException) { return new StreamWriter(Stream.Null); }
    }

    private List<Plan> MakePlan(Project project, List<TestCase> inventory, RunRequest request)
    {
        var settings = project.Settings;
        bool Wanted(TestCase t) => request.Mode switch
        {
            RunMode.Category => request.Categories.Contains(t.Category),
            RunMode.Failed => t.LastStatus.IsFailure(),
            RunMode.Selected => request.TestIds.Contains(t.Id),
            _ => true
        };
        var plans = new List<Plan>();
        foreach (var target in project.Scan.Targets.Where(t => !settings.DisabledFrameworks.Contains(t.Framework)))
        {
            var all = inventory.Where(t => t.Framework == target.Framework && t.Target == target.Path).ToList();
            var wanted = all.Where(Wanted).ToList();
            var everything = request.Mode is RunMode.All or RunMode.Regression;
            // A target-level failure has no test of its own, so "failed" reruns the whole target.
            var targetFailed = request.Mode == RunMode.Failed && wanted.Any(t => t.Key == TargetKey(target));
            if (!everything && wanted.Count == 0) continue;
            var selection = everything || targetFailed || (wanted.Count == all.Count && request.Mode == RunMode.Category)
                ? null : wanted.Select(t => t.Key).ToList();
            plans.Add(new Plan(target, _adapters.GetValueOrDefault(target.Framework), everything ? all : wanted, selection));
        }
        int Order(Plan p) => p.Tests.Count == 0 ? 0 : p.Tests.Min(t => settings.CategoryOrder.IndexOf(t.Category) is var i && i >= 0 ? i : int.MaxValue);
        return plans.OrderBy(Order).ThenBy(p => p.Target.Path).ToList();
    }

    private static string TargetKey(TestTarget target) => $"[target] {target.Framework} {target.Path}";

    private static async Task<Outcome> RunTarget(Plan plan, int index, RunContext context, CancellationToken ct, Action<string> log)
    {
        var warnings = new List<string>();
        var tests = new List<(NormalizedResult, List<TestAttempt>, bool, DateTimeOffset)>();
        var started = DateTimeOffset.UtcNow;
        log($"--- {plan.Target.Framework} {plan.Target.Path} ---");

        if (ct.IsCancellationRequested)
        {
            foreach (var t in plan.Tests) tests.Add((Placeholder(t, TestStatus.Cancelled, "Cancelled before it started."), [], false, started));
            return new Outcome(plan, tests, null, warnings);
        }

        var run = await Invoke(plan.Adapter, context, ct);
        warnings.AddRange(run.Warnings);
        var results = run.Results.Where(r => context.Selection is null || context.Selection.Contains(r.Key)).ToList();
        var attempts = results.ToDictionary(r => r.Key, r => new List<TestAttempt> { Attempt(1, r) });
        var final = results.ToDictionary(r => r.Key);
        var flaky = new HashSet<string>();

        for (var retry = 1; retry <= context.Settings.RetryCount && !ct.IsCancellationRequested; retry++)
        {
            var failing = final.Values.Where(r => r.Status is TestStatus.Failed or TestStatus.TimedOut).Select(r => r.Key).ToList();
            if (failing.Count == 0) break;
            log($"Retry {retry}: {failing.Count} failing test(s).");
            var output = Path.Combine(context.OutputDirectory, $"retry-{retry}");
            var scratch = context.WorkDirectory + $"-retry-{retry}";
            Directory.CreateDirectory(output);
            Directory.CreateDirectory(scratch);
            var again = await Invoke(plan.Adapter, Retry(context, failing, output, scratch), ct);
            foreach (var r in again.Results.Where(r => failing.Contains(r.Key)))
            {
                attempts[r.Key].Add(Attempt(retry + 1, r));
                if (r.Status != TestStatus.Passed) { final[r.Key] = r; continue; }
                flaky.Add(r.Key);
                var first = final[r.Key];
                // Keep the original error next to the eventual pass.
                final[r.Key] = r with { ErrorMessage = $"Flaky: failed before passing on attempt {retry + 1}. {first.ErrorMessage}", StackTrace = first.StackTrace };
            }
        }

        foreach (var r in final.Values) tests.Add((r, attempts[r.Key], flaky.Contains(r.Key), started));

        var reported = final.Keys.ToHashSet();
        var missing = (context.Selection ?? plan.Tests.Where(_ => run.InfrastructureError is not null).Select(t => t.Key)).Where(k => !reported.Contains(k)).ToList();
        foreach (var key in missing)
        {
            var test = plan.Tests.FirstOrDefault(t => t.Key == key);
            if (test is null || key == TargetKey(plan.Target)) continue;
            var status = ct.IsCancellationRequested ? TestStatus.Cancelled : TestStatus.NotRun;
            tests.Add((Placeholder(test, status, run.InfrastructureError is null ? "The framework did not report this test." : "The target could not be run."), [], false, started));
        }
        if (run.InfrastructureError is { } error)
        {
            var status = ct.IsCancellationRequested ? TestStatus.Cancelled : run.TimedOut ? TestStatus.TimedOut : TestStatus.InfrastructureError;
            log(error);
            tests.Add((new NormalizedResult
            {
                Key = TargetKey(plan.Target), Name = $"{plan.Target.Framework} {plan.Target.Path}", Suite = "Target",
                Status = status, ErrorMessage = error, DurationMs = (DateTimeOffset.UtcNow - started).TotalMilliseconds
            }, [], false, started));
        }
        else if (results.Count == 0) warnings.Add($"{plan.Target.Framework} {plan.Target.Path}: no tests were reported.");
        return new Outcome(plan, tests, run.Coverage, warnings);
    }

    private static TestAttempt Attempt(int number, NormalizedResult r) => new() { Number = number, Status = r.Status, DurationMs = r.DurationMs, ErrorMessage = r.ErrorMessage };

    private static NormalizedResult Placeholder(TestCase t, TestStatus status, string message) =>
        new() { Key = t.Key, Name = t.Name, Suite = t.Suite, Status = status, ErrorMessage = message };

    private static RunContext Retry(RunContext c, List<string> keys, string output, string scratch) => new()
    {
        ProjectRoot = c.ProjectRoot, Target = c.Target, Settings = c.Settings, OutputDirectory = output, WorkDirectory = scratch,
        Processes = c.Processes, Log = c.Log, Selection = keys, Environment = c.Environment, Variables = c.Variables,
        AllowedHosts = c.AllowedHosts, IsProduction = c.IsProduction, Definitions = c.Definitions
    };

    private static async Task<AdapterRunResult> Invoke(ITestAdapter? adapter, RunContext context, CancellationToken ct)
    {
        if (adapter is null) return new AdapterRunResult { InfrastructureError = $"No adapter for framework '{context.Target.Framework}'." };
        try { return await adapter.RunAsync(context, ct); }
        catch (Exception e)
        {
            // A broken report or a full disk in one target must not lose the results of the others.
            return new AdapterRunResult { InfrastructureError = e is OperationCanceledException ? "Cancelled." : $"{e.GetType().Name}: {e.Message}" };
        }
    }

    private TestExecution Finish(Guid executionId, Project project, Outcome[] outcomes, bool cancelled, SecretMasker masker, long peakMemory, Action<string> log)
    {
        using var store = stores.Open();
        var execution = store.Query<TestExecution>().First(e => e.Id == executionId);
        var inventory = store.Query<TestCase>().Where(t => t.ProjectId == project.Id).ToList()
            .GroupBy(t => (t.Framework, t.Target, t.Key)).ToDictionary(g => g.Key, g => g.First());
        var items = new List<TestExecutionItem>();
        var warnings = new List<string>();

        foreach (var outcome in outcomes)
        {
            warnings.AddRange(outcome.Warnings);
            var target = outcome.Plan.Target;
            foreach (var (r, attempts, flaky, at) in outcome.Tests)
            {
                if (!inventory.TryGetValue((target.Framework, target.Path, r.Key), out var test))
                {
                    // Generated tests and target-level failures are only known once something has run.
                    var (category, _) = Classifier.Classify([], r.SourceFile ?? target.Path, r.Suite,
                        target.Framework is "playwright" or "workflow" ? TestCategory.E2E : target.Framework == "api" ? TestCategory.Api : target.Framework == "mq" ? TestCategory.Integration : TestCategory.Unit);
                    test = new TestCase
                    {
                        ProjectId = project.Id, Framework = target.Framework, Target = target.Path, Key = r.Key, Name = r.Name, Suite = r.Suite,
                        Category = category, CategoryReason = "runtime", SourceFile = r.SourceFile, SourceLine = r.SourceLine
                    };
                    inventory[(target.Framework, target.Path, r.Key)] = test;
                    store.Add(test);
                }
                var item = new TestExecutionItem
                {
                    ExecutionId = executionId, ProjectId = project.Id, TestId = test.Id, Key = r.Key, Name = r.Name, Suite = r.Suite,
                    Framework = target.Framework, Target = target.Path, Category = test.Category, Critical = test.Critical, Status = r.Status,
                    StartedAt = at, EndedAt = at.AddMilliseconds(r.DurationMs), DurationMs = r.DurationMs,
                    ErrorMessage = masker.ApplyNullable(r.ErrorMessage), ExceptionType = r.ExceptionType, StackTrace = masker.ApplyNullable(r.StackTrace),
                    StdOut = masker.ApplyNullable(Limit(r.StdOut)), StdErr = masker.ApplyNullable(Limit(r.StdErr)),
                    SourceFile = r.SourceFile ?? test.SourceFile, SourceLine = r.SourceLine ?? test.SourceLine,
                    RetryCount = Math.Max(0, attempts.Count - 1), Flaky = flaky, Attempts = attempts
                };
                foreach (var a in attempts) { a.ItemId = item.Id; a.ErrorMessage = masker.ApplyNullable(a.ErrorMessage); }
                items.Add(item);
                store.Add(item);
                if (r.Status is not (TestStatus.NotRun or TestStatus.Cancelled))
                    (test.LastStatus, test.LastDurationMs, test.LastRunAt) = (r.Status, r.DurationMs, at);
            }
            // A target that ran cleanly clears its earlier target-level failure.
            if (outcome.Plan.Selection is null && !outcome.Tests.Any(t => t.Result.Key == TargetKey(target))
                && inventory.TryGetValue((target.Framework, target.Path, TargetKey(target)), out var marker))
                store.Remove(marker);
        }

        var coverage = MergeCoverage(executionId, outcomes);
        coverage.ForEach(store.Add);
        if (coverage.Count > 0)
        {
            int lines = coverage.Sum(c => c.LinesTotal), branches = coverage.Sum(c => c.BranchesTotal);
            execution.LineCoverage = lines == 0 ? null : 100.0 * coverage.Sum(c => c.LinesCovered) / lines;
            execution.BranchCoverage = branches == 0 ? null : 100.0 * coverage.Sum(c => c.BranchesCovered) / branches;
            if (outcomes.Any(o => o.Coverage is null && o.Plan.Target.Framework is not ("api" or "workflow" or "playwright" or "mq")))
                warnings.Add("Coverage totals include only the targets that produced coverage.");
        }

        if (coverage.Count > 0 && !execution.IsFullRun)
            warnings.Add("Coverage reflects only the tests selected for this run.");
        execution.Count(items);
        if (peakMemory > 0) execution.Environment = new(execution.Environment) { ["Peak test process memory"] = $"{peakMemory / 1_048_576} MB" };
        execution.State = cancelled ? RunState.Cancelled : RunState.Completed;
        execution.EndedAt = DateTimeOffset.UtcNow;
        var (baseline, baselineItems) = Baseline(store, execution);
        var regression = Regression.Compare(execution, items, baseline, baselineItems);
        (execution.GateStatus, execution.GateRules) = QualityGate.Evaluate(project.Settings.QualityGate, execution, items, regression);
        execution.Warnings = warnings.Select(masker.Apply).Distinct().ToList();

        MaskArtifacts(paths.Execution(executionId), masker);
        if (Directory.Exists(paths.Execution(executionId)))
            foreach (var file in new DirectoryInfo(paths.Execution(executionId)).EnumerateFiles("*", SearchOption.AllDirectories))
                store.Add(new ExecutionArtifact
                {
                    ExecutionId = executionId, Name = file.Name, Size = file.Length, Kind = file.Extension.TrimStart('.'),
                    RelativePath = Path.GetRelativePath(paths.Execution(executionId), file.FullName).Replace('\\', '/')
                });
        store.Save();
        log($"{execution.State}: {execution.Passed} passed, {execution.Failed} failed, {execution.Skipped} skipped, {execution.TimedOut} timed out, {execution.Errors} errors. Quality gate: {execution.GateStatus}.");
        return execution;
    }

    private static string? Limit(string? s) => s is null || s.Length <= 100_000 ? s : s[..100_000] + "\n[truncated]";

    private static List<CoverageResult> MergeCoverage(Guid executionId, Outcome[] outcomes) =>
        outcomes.Where(o => o.Coverage is not null)
            .SelectMany(o => o.Coverage!.Select(f => (o.Plan.Target.Framework, File: f)))
            .GroupBy(x => x.File.File, Paths.Comparer)
            .Select(g =>
            {
                // A line is uncovered only if no target covered it.
                var uncovered = g.Select(x => x.File.UncoveredLines.AsEnumerable()).Aggregate((a, b) => a.Intersect(b)).ToList();
                var total = g.Max(x => x.File.LinesTotal);
                return new CoverageResult
                {
                    ExecutionId = executionId,
                    Framework = string.Join(",", g.Select(x => x.Framework).Distinct()),
                    File = g.Key,
                    Module = g.Key.Contains('/') ? g.Key[..g.Key.LastIndexOf('/')] : ".",
                    LinesTotal = total,
                    LinesCovered = g.Count() == 1 ? g.First().File.LinesCovered : total - uncovered.Count,
                    BranchesTotal = g.Max(x => x.File.BranchesTotal),
                    BranchesCovered = g.Max(x => x.File.BranchesCovered),
                    MethodsTotal = g.Max(x => x.File.MethodsTotal),
                    MethodsCovered = g.Max(x => x.File.MethodsCovered),
                    UncoveredLines = uncovered,
                    // Targets measuring the same class keep the better measurement, like branches and methods.
                    Classes = g.All(x => x.File.Classes is null) ? null : g.SelectMany(x => x.File.Classes ?? [])
                        .GroupBy(c => c.Name).Select(c => c.MaxBy(x => x.LinesCovered)!).OrderBy(c => c.Name).ToList()
                };
            }).ToList();

    private static (TestExecution?, List<TestExecutionItem>) Baseline(IStore store, TestExecution current)
    {
        var earlier = store.Query<TestExecution>()
            .Where(e => e.ProjectId == current.ProjectId && e.Id != current.Id && e.State == RunState.Completed)
            .ToList().Where(e => e.QueuedAt < current.QueuedAt).OrderByDescending(e => e.QueuedAt).ToList();
        var baseline = earlier.FirstOrDefault(e => e.Fingerprint == current.Fingerprint) ?? earlier.FirstOrDefault();
        return (baseline, baseline is null ? [] : store.Query<TestExecutionItem>().Where(i => i.ExecutionId == baseline.Id).ToList());
    }

    private static string Fingerprint(RunRequest request, List<Plan> plans, ProjectSettings settings)
    {
        var text = JsonSerializer.Serialize(new
        {
            mode = request.Mode == RunMode.Regression ? RunMode.All : request.Mode,
            request.Categories,
            tests = request.TestIds.Order(),
            targets = plans.Select(p => $"{p.Target.Framework}:{p.Target.Path}").Order(),
            settings.CollectCoverage,
            settings.EnvironmentProfileId,
            settings.Environment
        });
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..16];
    }

    private static void MaskArtifacts(string directory, SecretMasker masker)
    {
        if (!Directory.Exists(directory)) return;
        string[] textual = [".json", ".xml", ".trx", ".log", ".txt", ".info", ".md"];
        foreach (var file in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories))
        {
            if (!textual.Contains(Path.GetExtension(file).ToLowerInvariant()) || new FileInfo(file).Length > 20_000_000) continue;
            var text = File.ReadAllText(file);
            var masked = masker.Apply(text);
            if (masked != text) File.WriteAllText(file, masked);
        }
    }

    private static void DeleteQuietly(string directory)
    {
        try { if (Directory.Exists(directory)) Directory.Delete(directory, true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* removed by the next cleanup */ }
    }

    public ReportData Report(Guid executionId)
    {
        using var store = stores.Open();
        var execution = store.Query<TestExecution>().FirstOrDefault(e => e.Id == executionId) ?? throw new KeyNotFoundException("Execution not found.");
        var items = store.Query<TestExecutionItem>().Where(i => i.ExecutionId == executionId).ToList();
        var (baseline, baselineItems) = Baseline(store, execution);
        return new ReportData(projects.Get(execution.ProjectId), execution, items,
            store.Query<CoverageResult>().Where(c => c.ExecutionId == executionId).ToList(),
            Regression.Compare(execution, items, baseline, baselineItems));
    }

    public RegressionReport Compare(Guid currentId, Guid baselineId)
    {
        using var store = stores.Open();
        var current = store.Query<TestExecution>().FirstOrDefault(e => e.Id == currentId) ?? throw new KeyNotFoundException("Execution not found.");
        var baseline = store.Query<TestExecution>().FirstOrDefault(e => e.Id == baselineId) ?? throw new KeyNotFoundException("Execution not found.");
        if (current.ProjectId != baseline.ProjectId) throw new ArgumentException("Only executions of the same project can be compared.");
        return Regression.Compare(current, store.Query<TestExecutionItem>().Where(i => i.ExecutionId == currentId).ToList(),
            baseline, store.Query<TestExecutionItem>().Where(i => i.ExecutionId == baselineId).ToList());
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

/// <summary>Remembers the largest memory use of any test process tree. TestForge's own memory is not included.</summary>
internal sealed class MeteredRunner(IProcessRunner inner) : IProcessRunner
{
    private long _peak;
    public long PeakMemoryBytes => Interlocked.Read(ref _peak);

    public async Task<ProcessResult> RunAsync(ProcessSpec spec, CancellationToken ct)
    {
        var result = await inner.RunAsync(spec, ct);
        long seen;
        while ((seen = PeakMemoryBytes) < result.PeakMemoryBytes && Interlocked.CompareExchange(ref _peak, result.PeakMemoryBytes, seen) != seen) { }
        return result;
    }

    public IAsyncDisposable Start(ProcessSpec spec) => inner.Start(spec);
}
