using TestForge.Domain;

namespace TestForge.Pipelines;

/// <summary>Only publishes artifacts, which the runner does for every job.</summary>
public sealed class ArtifactJob : IJobHandler
{
    public string Type => "artifact";
    public Task<JobOutcome> RunAsync(JobContext c, CancellationToken ct) => Task.FromResult(new JobOutcome(PipelineState.Passed));
}
