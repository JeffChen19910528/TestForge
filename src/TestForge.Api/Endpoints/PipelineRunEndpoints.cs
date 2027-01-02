using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using TestForge.Application;
using TestForge.Pipelines;
using Results = Microsoft.AspNetCore.Http.Results;

namespace TestForge.Api;

/// <summary>Pipeline runs, job logs, build artifacts and analytics.</summary>
internal static class PipelineRunEndpoints
{
    public static void MapPipelineRuns(this RouteGroupBuilder api)
    {
        api.MapGet("/pipeline-executions", (Guid? pipelineId, Guid? projectId, string? state, string? search, PipelineQueries queries) =>
            queries.Runs(pipelineId, projectId, state, search));
        api.MapGet("/pipeline-executions/{id:guid}", (Guid id, PipelineQueries queries) => queries.Run(id));
        api.MapPost("/pipeline-executions/{id:guid}/cancel", (Guid id, PipelineService pipelines) =>
            pipelines.Cancel(id) ? Results.Accepted() : Results.Conflict(new { error = "This run has already finished." }));
        api.MapPatch("/pipeline-executions/{id:guid}", (Guid id, UpdateExecution body, PipelineService pipelines) => pipelines.Pin(id, body.Pinned));
        api.MapGet("/jobs/{id:guid}/log", (Guid id, long? offset, AppPaths paths) => LogTail.Read(paths.JobLog(id), offset));

        api.MapGet("/pipeline-artifacts", (Guid? projectId, PipelineQueries queries) => queries.Artifacts(projectId));
        api.MapGet("/pipeline-artifacts/{id:guid}", (Guid id, PipelineQueries queries, ArtifactStore artifacts) =>
        {
            var file = artifacts.Resolve(queries.Artifact(id));
            return Results.File(file, "application/octet-stream", Path.GetFileName(file));
        });
        api.MapGet("/pipeline-analytics", (Guid? pipelineId, int? days, AnalyticsService analytics) => analytics.Compute(pipelineId, days ?? 30));
    }
}
