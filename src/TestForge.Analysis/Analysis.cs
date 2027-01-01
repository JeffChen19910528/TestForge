using TestForge.Domain;

namespace TestForge.Analysis;

public static class Statuses
{
    public static bool IsFailure(this TestStatus s) => s is TestStatus.Failed or TestStatus.TimedOut or TestStatus.InfrastructureError;

    public static void Count(this TestExecution e, IReadOnlyCollection<TestExecutionItem> items)
    {
        int N(TestStatus s) => items.Count(i => i.Status == s);
        e.Total = items.Count;
        e.Passed = N(TestStatus.Passed);
        e.Failed = N(TestStatus.Failed);
        e.Skipped = N(TestStatus.Skipped);
        e.TimedOut = N(TestStatus.TimedOut);
        e.Cancelled = N(TestStatus.Cancelled);
        e.Errors = N(TestStatus.InfrastructureError);
        e.NotRun = N(TestStatus.NotRun);
        e.Flaky = items.Count(i => i.Flaky);
    }
}

public record ItemRef(string Framework, string Target, string Key, string Detail = "");

public class RegressionReport
{
    public Guid? BaselineId { get; set; }
    public bool Comparable { get; set; }
    public List<string> Limitations { get; set; } = [];
    public List<ItemRef> NewFailures { get; set; } = [];
    public List<ItemRef> Fixed { get; set; } = [];
    public List<ItemRef> NewSkipped { get; set; } = [];
    public List<ItemRef> NewInfrastructureErrors { get; set; } = [];
    public List<ItemRef> Slower { get; set; } = [];
    public double? LineCoverageDelta { get; set; }
    public double? BranchCoverageDelta { get; set; }
    public bool CoverageDecreased => LineCoverageDelta < -0.05 || BranchCoverageDelta < -0.05;
}

public static class Regression
{
    public static RegressionReport Compare(TestExecution current, IReadOnlyList<TestExecutionItem> items,
        TestExecution? baseline, IReadOnlyList<TestExecutionItem> baselineItems)
    {
        var report = new RegressionReport();
        if (baseline is null)
        {
            report.Limitations.Add("No earlier completed execution to compare against.");
            return report;
        }
        report.BaselineId = baseline.Id;
        report.Comparable = baseline.Fingerprint == current.Fingerprint;
        if (!report.Comparable) report.Limitations.Add("The baseline used a different test configuration; differences may come from the configuration.");

        var before = baselineItems.GroupBy(i => (i.Framework, i.Target, i.Key)).ToDictionary(g => g.Key, g => g.First());
        foreach (var item in items)
        {
            var id = (item.Framework, item.Target, item.Key);
            before.TryGetValue(id, out var old);
            var reference = new ItemRef(item.Framework, item.Target, item.Key, item.ErrorMessage?.Split('\n')[0] ?? "");
            if (item.Status.IsFailure() && (old is null || !old.Status.IsFailure())) report.NewFailures.Add(reference);
            if (item.Status == TestStatus.Passed && old is not null && old.Status.IsFailure()) report.Fixed.Add(reference);
            if (item.Status == TestStatus.Skipped && old?.Status != TestStatus.Skipped) report.NewSkipped.Add(reference);
            if (item.Status == TestStatus.InfrastructureError && old?.Status != TestStatus.InfrastructureError) report.NewInfrastructureErrors.Add(reference);
            // Ignore jitter: a slowdown must be both large in proportion and noticeable in absolute terms.
            if (item.Status == TestStatus.Passed && old?.Status == TestStatus.Passed && item.DurationMs > old.DurationMs * 1.5 && item.DurationMs - old.DurationMs > 500)
                report.Slower.Add(reference with { Detail = $"{old.DurationMs:F0} ms -> {item.DurationMs:F0} ms" });
        }
        report.LineCoverageDelta = current.LineCoverage - baseline.LineCoverage;
        report.BranchCoverageDelta = current.BranchCoverage - baseline.BranchCoverage;
        if (current.LineCoverage is null != baseline.LineCoverage is null) report.Limitations.Add("Coverage was measured in only one of the two executions.");
        return report;
    }
}

public static class QualityGate
{
    public static (GateStatus Status, List<GateRuleResult> Rules) Evaluate(QualityGatePolicy policy, TestExecution e,
        IReadOnlyList<TestExecutionItem> items, RegressionReport regression)
    {
        var rules = new List<GateRuleResult>();
        void Add(string rule, GateStatus status, string detail) => rules.Add(new(rule, status, detail));
        void Check(string rule, bool ok, string detail) => Add(rule, ok ? GateStatus.Passed : GateStatus.Failed, detail);

        if (e.State != RunState.Completed || items.Count == 0)
        {
            Add("Execution", GateStatus.NotEvaluated, items.Count == 0 ? "No tests were executed." : $"Execution ended as {e.State}.");
            return (GateStatus.NotEvaluated, rules);
        }
        var failed = items.Count(i => i.Status.IsFailure());
        Check("No infrastructure errors or timeouts", e.Errors + e.TimedOut == 0, $"{e.Errors} infrastructure error(s), {e.TimedOut} timeout(s).");
        if (policy.MaxFailedTests is { } max) Check($"At most {max} failing test(s)", failed <= max, $"{failed} failing.");
        if (policy.NoCriticalFailures)
        {
            var critical = items.Count(i => i.Critical && i.Status.IsFailure());
            Check("No critical test failures", critical == 0, $"{critical} critical failure(s).");
        }
        void NoNew(string rule, int current, List<ItemRef> added)
        {
            if (current == 0) Add(rule, GateStatus.Passed, "None.");
            else if (regression.BaselineId is null) Add(rule, GateStatus.NotEvaluated, "There is no baseline to tell which are new.");
            else if (added.Count == 0) Add(rule, GateStatus.Passed, "None are new.");
            else Add(rule, GateStatus.Failed, $"{added.Count} new: {string.Join(", ", added.Take(5).Select(a => a.Key))}");
        }
        if (policy.NoNewFailures) NoNew("No new failing tests", failed, regression.NewFailures);
        if (policy.NoNewSkipped) NoNew("No newly skipped tests", e.Skipped, regression.NewSkipped);
        void Minimum(string rule, double? minimum, double? actual)
        {
            if (minimum is not { } m) return;
            if (actual is not { } a) Add($"{rule} >= {m}%", GateStatus.NotEvaluated, "Coverage is unavailable.");
            else Check($"{rule} >= {m}%", a >= m, $"{a:F1}%");
        }
        Minimum("Line coverage", policy.MinLineCoverage, e.LineCoverage);
        Minimum("Branch coverage", policy.MinBranchCoverage, e.BranchCoverage);
        if (policy.MaxDurationSeconds is { } limit) Check($"Duration <= {limit}s", e.DurationMs <= limit * 1000, $"{e.DurationMs / 1000:F1}s");
        if (e.Flaky > 0) Add("No flaky tests", GateStatus.Warning, $"{e.Flaky} test(s) passed only after a retry.");
        if (e.NotRun > 0) Add("All selected tests ran", GateStatus.Warning, $"{e.NotRun} test(s) did not run.");

        var overall = rules.Any(r => r.Status == GateStatus.Failed) ? GateStatus.Failed
            : rules.Any(r => r.Status == GateStatus.NotEvaluated) ? GateStatus.NotEvaluated
            : rules.Any(r => r.Status == GateStatus.Warning) ? GateStatus.Warning
            : GateStatus.Passed;
        return (overall, rules);
    }
}

public record FlakyInfo(Guid TestId, string Key, string Framework, int Executions, int Passes, int Failures, double FailureRate, int Retried, int Transitions, bool IsFlaky);

public static class Flakiness
{
    /// <param name="history">Items of one test, oldest first.</param>
    public static FlakyInfo Analyze(IReadOnlyList<TestExecutionItem> history, int window)
    {
        var recent = history.Where(i => i.Status is TestStatus.Passed or TestStatus.Failed or TestStatus.TimedOut).TakeLast(window).ToList();
        var passes = recent.Count(i => i.Status == TestStatus.Passed);
        var failures = recent.Count - passes;
        var retried = recent.Count(i => i.Flaky);
        var transitions = recent.Zip(recent.Skip(1)).Count(p => p.First.Status == TestStatus.Passed != (p.Second.Status == TestStatus.Passed));
        var last = history[^1];
        // One change of state is a fix or a break; two or more is alternation.
        return new FlakyInfo(last.TestId ?? Guid.Empty, last.Key, last.Framework, recent.Count, passes, failures,
            recent.Count == 0 ? 0 : (double)failures / recent.Count, retried, transitions, retried > 0 || transitions >= 2);
    }
}

public static class FailureAnalysis
{
    public record Group(string Dimension, string Value, int Count);

    public static List<Group> Summarize(IEnumerable<(string Project, TestExecutionItem Item)> failures)
    {
        var list = failures.ToList();
        IEnumerable<Group> By(string dimension, Func<(string Project, TestExecutionItem Item), string> key) =>
            list.GroupBy(key).Select(g => new Group(dimension, g.Key, g.Count())).OrderByDescending(g => g.Count);
        return
        [
            .. By("Project", f => f.Project),
            .. By("Framework", f => f.Item.Framework),
            .. By("Category", f => f.Item.Category.ToString()),
            .. By("Error type", f => f.Item.Status.ToString()),
            .. By("Exception type", f => f.Item.ExceptionType ?? "Unknown"),
            .. By("Source", f => f.Item.SourceFile ?? "Unknown")
        ];
    }
}
