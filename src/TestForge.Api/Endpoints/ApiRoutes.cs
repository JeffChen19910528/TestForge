using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;

namespace TestForge.Api;

/// <summary>Every route of the HTTP API. One file per area; endpoints only translate between HTTP and services.</summary>
public static class Endpoints
{
    public static void MapTestForge(this IEndpointRouteBuilder app)
    {
        var api = app.MapGroup("/api");
        api.MapSystem();
        api.MapProjects();
        api.MapTests();
        api.MapDefinitions();
        api.MapExecutions();
        api.MapSettings();
        api.MapProfiles();
        api.MapPipelines();
        api.MapPipelineRuns();
        api.MapDeployments();
    }
}
