using Microsoft.Extensions.Logging;
using TestForge.Adapters;
using TestForge.Analysis;
using TestForge.Domain;

namespace TestForge.Application;

/// <summary>Writes the outcome of a run to the database: items, coverage, regression, quality gate and artifacts.</summary>
internal static class ResultRecorder
{
    public static TestExecution Complete(IStoreFactory stores, AppPaths paths, Guid executionId, Project project, TargetOutcome[] outcomes,
        bool cancelled, SecretMasker masker, long peakMemory, Action<string> log)
    {
        using var store = stores.Open();
        var execution = store.Query<TestExecution>().First(e => e.Id == executionId);
        var items = RecordItems(store, executionId, project, outcomes, masker);
        var warnings = outcomes.SelectMany(o => o.Warnings).ToList();
        RecordCoverage(store, execution, outcomes, warnings);

        execution.Count(items);
        if (peakMemory > 0) execution.Environment = new(execution.Environment) { ["Peak test process memory"] = $"{peakMemory / 1_048_576} MB" };
        execution.State = cancelled ? RunState.Cancelled : RunState.Completed;
        execution.EndedAt = DateTimeOffset.UtcNow;
        var baseline = Baselines.Find(store, execution);
        var regression = Regression.Compare(execution, items, baseline,
            baseline is null ? [] : store.Query<TestExecutionItem>().Where(i => i.ExecutionId == baseline.Id).ToList());
        (execution.GateStatus, execution.GateRules) = QualityGate.Evaluate(project.Settings.QualityGate, execution, items, regression);
        execution.Warnings = warnings.Select(masker.Apply).Distinct().ToList();

        RecordArtifacts(store, paths.Execution(executionId), executionId, masker);
        store.Save();
        log($"{execution.State}: {execution.Passed} passed, {execution.Failed} failed, {execution.Skipped} skipped, {execution.TimedOut} timed out, {execution.Errors} errors. Quality gate: {execution.GateStatus}.");
        return execution;
    }

    /// <summary>Records a run that was cancelled or broke before it could complete.</summary>
    public static TestExecution Abort(IStoreFactory stores, Guid executionId, Exception e, SecretMasker masker, ILogger logger, Action<string> log)
    {
        var cancelled = e is OperationCanceledException;
        var reason = DiskErrors.Describe(e);
        if (!cancelled) logger.LogError(e, "Execution {Id} failed", executionId);
        log(cancelled ? "Execution cancelled." : $"Execution failed: {reason}");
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
            log($"The result could not be saved: {DiskErrors.Describe(save)}");
            execution.Warnings = [.. execution.Warnings, DiskErrors.Describe(save)];
        }
        return execution;
    }

    private static List<TestExecutionItem> RecordItems(IStore store, Guid executionId, Project project, TargetOutcome[] outcomes, SecretMasker masker)
    {
        var inventory = store.Query<TestCase>().Where(t => t.ProjectId == project.Id).ToList()
            .GroupBy(t => (t.Framework, t.Target, t.Key)).ToDictionary(g => g.Key, g => g.First());
        var items = new List<TestExecutionItem>();

        foreach (var outcome in outcomes)
        {
            var target = outcome.Plan.Target;
            var targetKey = RunPlanner.TargetKey(target);
            foreach (var (r, attempts, flaky, at) in outcome.Tests)
            {
                if (!inventory.TryGetValue((target.Framework, target.Path, r.Key), out var test))
                {
                    // Generated tests and target-level failures are only known once something has run.
                    test = Discovered(project.Id, target, r);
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
            if (outcome.Plan.Selection is null && !outcome.Tests.Any(t => t.Result.Key == targetKey)
                && inventory.TryGetValue((target.Framework, target.Path, targetKey), out var marker))
                store.Remove(marker);
        }
        return items;
    }

    private static TestCase Discovered(Guid projectId, TestTarget target, NormalizedResult r)
    {
        var fallback = target.Framework switch
        {
            "playwright" or "workflow" => TestCategory.E2E,
            "api" => TestCategory.Api,
            "mq" => TestCategory.Integration,
            _ => TestCategory.Unit
        };
        var (category, _) = Classifier.Classify([], r.SourceFile ?? target.Path, r.Suite, fallback);
        return new TestCase
        {
            ProjectId = projectId, Framework = target.Framework, Target = target.Path, Key = r.Key, Name = r.Name, Suite = r.Suite,
            Category = category, CategoryReason = "runtime", SourceFile = r.SourceFile, SourceLine = r.SourceLine
        };
    }

    private static void RecordCoverage(IStore store, TestExecution execution, TargetOutcome[] outcomes, List<string> warnings)
    {
        var coverage = CoverageMerger.Merge(execution.Id, outcomes);
        if (coverage.Count == 0) return;
        coverage.ForEach(store.Add);
        int lines = coverage.Sum(c => c.LinesTotal), branches = coverage.Sum(c => c.BranchesTotal);
        execution.LineCoverage = lines == 0 ? null : 100.0 * coverage.Sum(c => c.LinesCovered) / lines;
        execution.BranchCoverage = branches == 0 ? null : 100.0 * coverage.Sum(c => c.BranchesCovered) / branches;
        if (outcomes.Any(o => o.Coverage is null && o.Plan.Target.Framework is not ("api" or "workflow" or "playwright" or "mq")))
            warnings.Add("Coverage totals include only the targets that produced coverage.");
        if (!execution.IsFullRun)
            warnings.Add("Coverage reflects only the tests selected for this run.");
    }

    private static string? Limit(string? s) => s is null || s.Length <= 100_000 ? s : s[..100_000] + "\n[truncated]";

    /// <summary>Masks secrets in the textual artifacts, then records every file.</summary>
    private static void RecordArtifacts(IStore store, string directory, Guid executionId, SecretMasker masker)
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
        foreach (var file in new DirectoryInfo(directory).EnumerateFiles("*", SearchOption.AllDirectories))
            store.Add(new ExecutionArtifact
            {
                ExecutionId = executionId, Name = file.Name, Size = file.Length, Kind = file.Extension.TrimStart('.'),
                RelativePath = Path.GetRelativePath(directory, file.FullName).Replace('\\', '/')
            });
    }
}
