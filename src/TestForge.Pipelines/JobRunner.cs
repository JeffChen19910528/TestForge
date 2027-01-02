namespace TestForge.Pipelines;

/// <summary>Hands a job to the handler of its type.</summary>
public class JobRunner(IEnumerable<IJobHandler> handlers)
{
    private readonly Dictionary<string, IJobHandler> _handlers = handlers.ToDictionary(h => h.Type);

    public Task<JobOutcome> RunAsync(JobContext c, CancellationToken ct) => _handlers.TryGetValue(c.Job.Type, out var handler)
        ? handler.RunAsync(c, ct)
        : Task.FromResult(new JobOutcome(Domain.PipelineState.InfrastructureError, Error: $"Unknown job type '{c.Job.Type}'."));
}
