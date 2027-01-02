using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using TestForge.Adapters;
using TestForge.Application;
using TestForge.Domain;
using TestForge.Reporting;
using Results = Microsoft.AspNetCore.Http.Results;

namespace TestForge.Api;

public record UpdateExecution(bool Pinned);

internal static class ExecutionEndpoints
{
    public static void MapExecutions(this RouteGroupBuilder api)
    {
        api.MapPost("/projects/{id:guid}/executions", (Guid id, RunRequest request, ExecutionQueue queue) => queue.Enqueue(id, request));
        api.MapGet("/executions", (Guid? projectId, DateTimeOffset? from, DateTimeOffset? to, ExecutionQueries queries) => queries.List(projectId, from, to));
        api.MapGet("/executions/{id:guid}", (Guid id, ExecutionService executions, ExecutionQueries queries) =>
        {
            var data = executions.Report(id);
            return new
            {
                execution = data.Execution, project = new { data.Project.Id, data.Project.Name }, items = data.Items,
                coverage = data.Coverage, regression = data.Regression,
                artifacts = queries.Artifacts(id)
            };
        });
        api.MapPatch("/executions/{id:guid}", (Guid id, UpdateExecution body, ExecutionService executions) => executions.Pin(id, body.Pinned));
        api.MapPost("/executions/{id:guid}/cancel", (Guid id, ExecutionQueue queue) =>
            queue.Cancel(id) ? Results.Accepted() : Results.Conflict(new { error = "This execution is not running in this server." }));
        api.MapGet("/executions/{id:guid}/log", (Guid id, long? offset, AppPaths paths) => LogTail.Read(paths.Log(id), offset));
        api.MapGet("/executions/{id:guid}/report/{format}", (Guid id, string format, ExecutionService executions) =>
        {
            var (content, type) = ReportWriter.Write(executions.Report(id), format);
            return Results.File(Encoding.UTF8.GetBytes(content), type, $"testforge-{id.ToString("N")[..8]}.{format.ToLowerInvariant()}");
        });
        api.MapGet("/executions/{id:guid}/compare/{baseline:guid}", (Guid id, Guid baseline, ExecutionService executions) => executions.Compare(id, baseline));
        api.MapGet("/artifacts/{id:guid}", (Guid id, ExecutionQueries queries, AppPaths paths) =>
        {
            var artifact = queries.Artifact(id);
            var root = Path.GetFullPath(paths.Execution(artifact.ExecutionId)) + Path.DirectorySeparatorChar;
            var file = Path.GetFullPath(Path.Combine(root, artifact.RelativePath));
            if (!Paths.IsInside(root, file) || !File.Exists(file)) throw new KeyNotFoundException("Artifact file is gone.");
            // Always a download: artifacts come from the tested project and must not render in this origin.
            return Results.File(file, "application/octet-stream", artifact.Name);
        });
    }
}
