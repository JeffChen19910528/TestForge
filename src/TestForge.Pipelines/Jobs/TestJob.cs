using TestForge.Adapters;
using TestForge.Application;
using TestForge.Domain;

namespace TestForge.Pipelines;

/// <summary>Runs the project's tests against the job's workspace.</summary>
public sealed class TestJob(ExecutionService executions) : IJobHandler
{
    public string Type => "test";

    public async Task<JobOutcome> RunAsync(JobContext c, CancellationToken ct)
    {
        var categories = c.Job.Categories.Append(c.Job.Category).Where(x => x is not null).Select(x => Classifier.FromWord(x!)!.Value).ToList();
        var request = new RunRequest
        {
            Mode = categories.Count > 0 ? RunMode.Category : c.Job.Mode switch { "failed" => RunMode.Failed, "regression" => RunMode.Regression, _ => RunMode.All },
            Categories = categories
        };
        var created = executions.Create(c.Project.Id, request);
        c.Log($"Test execution {created.Id}");
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(c.Timeout);
        var result = await executions.RunAsync(created.Id, limit.Token, c.Log, c.Workspace);
        var summary = $"{result.Passed} passed, {result.Failed} failed, {result.Skipped} skipped, {result.Errors} errors, {result.TimedOut} timed out.";
        c.Log(summary);
        var state = result.State == RunState.Cancelled ? (ct.IsCancellationRequested ? PipelineState.Cancelled : PipelineState.TimedOut)
            : result.State == RunState.Faulted || result.Errors > 0 ? PipelineState.InfrastructureError
            : result.TimedOut > 0 ? PipelineState.TimedOut
            : result.Failed > 0 ? PipelineState.Failed
            : result.Total == 0 ? PipelineState.InfrastructureError
            : PipelineState.Passed;
        var error = state == PipelineState.Passed ? null : result.Total == 0 ? "No tests ran. " + string.Join(" ", result.Warnings) : summary;
        return new(state, null, error, result.Id);
    }
}
