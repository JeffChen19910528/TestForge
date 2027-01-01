using TestForge.Analysis;
using TestForge.Domain;
using TestForge.Reporting;

namespace TestForge.UnitTests;

public class AnalysisTests
{
    private static TestExecutionItem Item(string key, TestStatus status, double ms = 10, bool flaky = false, bool critical = false) =>
        new() { Key = key, Name = key, Framework = "f", Status = status, DurationMs = ms, Flaky = flaky, Critical = critical };

    private static TestExecution Run(IReadOnlyCollection<TestExecutionItem> items, string fingerprint = "a", double? line = null)
    {
        var e = new TestExecution { State = RunState.Completed, Fingerprint = fingerprint, LineCoverage = line };
        e.Count(items);
        return e;
    }

    [Fact]
    public void Regression_detects_each_kind_of_change()
    {
        List<TestExecutionItem> before = [Item("breaks", TestStatus.Passed), Item("fixed", TestStatus.Failed), Item("skips", TestStatus.Passed), Item("slow", TestStatus.Passed, 100), Item("jitter", TestStatus.Passed, 10), Item("still", TestStatus.Failed)];
        List<TestExecutionItem> after = [Item("breaks", TestStatus.Failed), Item("fixed", TestStatus.Passed), Item("skips", TestStatus.Skipped), Item("slow", TestStatus.Passed, 900), Item("jitter", TestStatus.Passed, 40), Item("still", TestStatus.Failed), Item("new", TestStatus.InfrastructureError)];
        var r = Regression.Compare(Run(after, "b", 70), after, Run(before, "a", 80), before);
        Assert.Equal(["breaks", "new"], r.NewFailures.Select(x => x.Key));
        Assert.Equal(["fixed"], r.Fixed.Select(x => x.Key));
        Assert.Equal(["skips"], r.NewSkipped.Select(x => x.Key));
        Assert.Equal(["slow"], r.Slower.Select(x => x.Key));
        Assert.Equal(["new"], r.NewInfrastructureErrors.Select(x => x.Key));
        Assert.Equal(-10, r.LineCoverageDelta);
        Assert.True(r.CoverageDecreased);
        Assert.False(r.Comparable);
        Assert.NotEmpty(r.Limitations);
    }

    private static GateStatus Gate(QualityGatePolicy policy, List<TestExecutionItem> items, double? line = null, RunState state = RunState.Completed)
    {
        var e = Run(items, line: line);
        e.State = state;
        return QualityGate.Evaluate(policy, e, items, Regression.Compare(e, items, null, [])).Status;
    }

    [Fact]
    public void Gate_passes_a_clean_run() => Assert.Equal(GateStatus.Passed, Gate(new(), [Item("a", TestStatus.Passed)]));

    [Fact]
    public void Gate_never_passes_a_missing_measurement() =>
        Assert.Equal(GateStatus.NotEvaluated, Gate(new() { MinLineCoverage = 0 }, [Item("a", TestStatus.Passed)]));

    [Theory]
    [InlineData(79.9, GateStatus.Failed)]
    [InlineData(80.0, GateStatus.Passed)]
    public void Gate_applies_coverage_thresholds(double actual, GateStatus expected) =>
        Assert.Equal(expected, Gate(new() { MinLineCoverage = 80 }, [Item("a", TestStatus.Passed)], actual));

    [Fact]
    public void Gate_handles_empty_cancelled_flaky_and_failing_runs()
    {
        Assert.Equal(GateStatus.NotEvaluated, Gate(new(), []));
        Assert.Equal(GateStatus.NotEvaluated, Gate(new(), [Item("a", TestStatus.Passed)], state: RunState.Cancelled));
        Assert.Equal(GateStatus.Warning, Gate(new(), [Item("a", TestStatus.Passed, flaky: true)]));
        Assert.Equal(GateStatus.Failed, Gate(new(), [Item("a", TestStatus.Failed)]));
        Assert.Equal(GateStatus.Failed, Gate(new() { MaxFailedTests = 5 }, [Item("a", TestStatus.Failed, critical: true)]));
        Assert.Equal(GateStatus.Failed, Gate(new() { MaxFailedTests = null, NoNewFailures = false }, [Item("a", TestStatus.InfrastructureError)]));
    }

    [Theory]
    [InlineData("PPPP", false)]
    [InlineData("PPFF", false)]
    [InlineData("PFPF", true)]
    [InlineData("FFFF", false)]
    public void Flaky_means_alternating_not_merely_broken(string pattern, bool flaky)
    {
        var history = pattern.Select(c => Item("a", c == 'P' ? TestStatus.Passed : TestStatus.Failed)).ToList();
        Assert.Equal(flaky, Flakiness.Analyze(history, 10).IsFlaky);
    }

    [Fact]
    public void Flaky_window_forgets_old_results()
    {
        var history = "PFPFPPPP".Select(c => Item("a", c == 'P' ? TestStatus.Passed : TestStatus.Failed)).ToList();
        Assert.False(Flakiness.Analyze(history, 4).IsFlaky);
        Assert.True(Flakiness.Analyze(history, 10).IsFlaky);
    }

    [Fact]
    public void Reports_escape_hostile_test_names()
    {
        var item = Item("=HYPERLINK(\"x\")<script>alert(1)</script>\u0001", TestStatus.Failed);
        item.ErrorMessage = "<img src=x>";
        var data = new ReportData(new Project { Name = "<b>p</b>" }, Run([item]), [item], [], new RegressionReport());
        var html = ReportWriter.Write(data, "html").Content;
        Assert.DoesNotContain("<script>", html);
        Assert.DoesNotContain("<img", html);
        Assert.Contains("unavailable", html);
        Assert.Contains("\"'=HYPERLINK", ReportWriter.Write(data, "csv").Content);
        var xml = System.Xml.Linq.XDocument.Parse(ReportWriter.Write(data, "xml").Content);
        Assert.Single(xml.Descendants("failure"));
        System.Text.Json.JsonDocument.Parse(ReportWriter.Write(data, "json").Content).Dispose();
        Assert.Throws<ArgumentException>(() => ReportWriter.Write(data, "pdf"));
    }
}
