using TestForge.Application;
using TestForge.Domain;

namespace TestForge.Pipelines;

/// <summary>Judges the test results of the jobs before it.</summary>
public sealed class QualityJob(IStoreFactory stores, ExecutionService executions) : IJobHandler
{
    public string Type => "quality";

    public Task<JobOutcome> RunAsync(JobContext c, CancellationToken ct) => Task.FromResult(Judge(c));

    private JobOutcome Judge(JobContext c)
    {
        var gate_ = c.Job.Gate!;
        using var store = stores.Open();
        var ids = store.Query<JobExecution>().Where(j => j.ExecutionId == c.Execution.Id && j.TestExecutionId != null).Select(j => j.TestExecutionId!.Value).ToList();
        var runs = store.Query<TestExecution>().Where(e => ids.Contains(e.Id)).ToList();
        var failures = new List<string>();
        void Check(bool ok, string rule, string detail)
        {
            c.Log($"[{(ok ? "Passed" : "Failed")}] {rule}: {detail}");
            if (!ok) failures.Add(rule);
        }
        if (runs.Count == 0) return new(PipelineState.Failed, Error: "There are no test results to judge: put the quality job after a test job.");
        var failed = runs.Sum(r => r.Failed + r.Errors + r.TimedOut);
        if (gate_.MaxFailedTests is { } max) Check(failed <= max, "maxFailedTests", $"{failed} failing, {max} allowed");
        // An unmeasured value never passes a threshold.
        void Coverage(double? minimum, Func<TestExecution, double?> pick, string rule)
        {
            if (minimum is not { } m) return;
            var measured = runs.Select(pick).Where(v => v is not null).Select(v => v!.Value).ToList();
            Check(measured.Count > 0 && measured.Min() >= m, rule, measured.Count == 0 ? "not measured" : $"{measured.Min():F1}% (minimum {m}%)");
        }
        Coverage(gate_.MinLineCoverage, r => r.LineCoverage, "minLineCoverage");
        Coverage(gate_.MinBranchCoverage, r => r.BranchCoverage, "minBranchCoverage");
        if (gate_.NoNewFailures)
        {
            var regressed = runs.SelectMany(r => executions.Report(r.Id).Regression.NewFailures).Count();
            Check(regressed == 0, "noNewFailures", $"{regressed} newly failing");
        }
        return failures.Count == 0 ? new(PipelineState.Passed) : new(PipelineState.Failed, Error: "Quality gate failed: " + string.Join(", ", failures));
    }
}
