using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Hosting;
using TestForge.Domain;
using TestForge.Pipelines;
using Results = Microsoft.AspNetCore.Http.Results;

namespace TestForge.Api;

public record DeployRequest(Guid ArtifactId, string? Confirm);

internal static class DeploymentEndpoints
{
    public static void MapDeployments(this RouteGroupBuilder api)
    {
        api.MapGet("/deployments", (Guid? projectId, DeploymentService deployments) => deployments.List(projectId));
        api.MapPost("/deployments", (DeploymentConfiguration body, DeploymentService deployments) => { body.Id = Guid.NewGuid(); return deployments.Save(body); });
        api.MapPut("/deployments/{id:guid}", (Guid id, DeploymentConfiguration body, DeploymentService deployments) => { body.Id = id; return deployments.Save(body); });
        api.MapDelete("/deployments/{id:guid}", (Guid id, DeploymentService deployments) => { deployments.Delete(id); return Results.NoContent(); });
        api.MapPost("/deployments/{id:guid}/precheck", async (Guid id, DeploymentService deployments, CancellationToken ct) =>
            new { problems = await deployments.PreCheckAsync(deployments.Get(id), ct) });
        api.MapPost("/deployments/{id:guid}/deploy", async (Guid id, DeployRequest body, DeploymentService deployments, IHostApplicationLifetime lifetime) =>
        {
            var name = deployments.Get(id).Name;
            // A closed browser tab must not stop a deployment half way.
            return await deployments.DeployAsync(id, body.ArtifactId, body.Confirm == name, null, null, lifetime.ApplicationStopping);
        });
        api.MapGet("/deployments/{id:guid}/history", (Guid id, DeploymentService deployments) => deployments.History(id));
    }
}
