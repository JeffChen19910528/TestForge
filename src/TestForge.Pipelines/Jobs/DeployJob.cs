using TestForge.Adapters;
using TestForge.Application;
using TestForge.Domain;

namespace TestForge.Pipelines;

public sealed class DeployJob(IStoreFactory stores, DeploymentService deployments) : IJobHandler
{
    public string Type => "deploy";

    public async Task<JobOutcome> RunAsync(JobContext c, CancellationToken ct)
    {
        DeploymentConfiguration configuration;
        PipelineArtifact artifact;
        using (var store = stores.Open())
        {
            var target = Variables.Expand(c.Job.Target!, c.Variables);
            configuration = store.Query<DeploymentConfiguration>().Where(d => d.ProjectId == c.Project.Id).ToList().FirstOrDefault(d => d.Name.Equals(target, StringComparison.OrdinalIgnoreCase))
                ?? throw new InvalidOperationException($"This project has no deployment configuration called '{target}'.");
            artifact = store.Query<PipelineArtifact>().Where(a => a.ExecutionId == c.Execution.Id).ToList().FirstOrDefault(a => a.Name == c.Job.Artifact)
                ?? throw new InvalidOperationException($"This run has not published an artifact called '{c.Job.Artifact}'.");
        }
        var confirmed = c.Execution.Trigger == "manual" && c.Execution.Parameters.GetValueOrDefault("confirmDeploy") == configuration.Name;
        var deployment = await deployments.DeployAsync(configuration.Id, artifact.Id, confirmed, c.Execution.Id, c.Log, ct);
        return new(deployment.State, Error: deployment.State == PipelineState.Passed ? null : "Deployment failed; see the log.");
    }
}
