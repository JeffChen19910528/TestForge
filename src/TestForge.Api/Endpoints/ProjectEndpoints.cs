using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using TestForge.Application;
using TestForge.Domain;
using Results = Microsoft.AspNetCore.Http.Results;

namespace TestForge.Api;

public record RegisterProject(string Path, string? Name);
public record UpdateProject(string? Name, bool? Trusted, ProjectSettings? Settings);

internal static class ProjectEndpoints
{
    public static void MapProjects(this RouteGroupBuilder api)
    {
        api.MapGet("/overview", (ProjectQueries queries) => Results.Ok(queries.Overview()));
        api.MapGet("/projects", (ProjectQueries queries) => queries.All());
        api.MapPost("/projects", (RegisterProject body, ProjectService projects) => projects.Register(body.Path, body.Name));
        api.MapGet("/projects/{id:guid}", (Guid id, ProjectService projects) => projects.Get(id));
        api.MapPut("/projects/{id:guid}", (Guid id, UpdateProject body, ProjectService projects) =>
        {
            projects.Update(id, body.Name, body.Trusted, body.Settings);
            return projects.Get(id);
        });
        api.MapDelete("/projects/{id:guid}", (Guid id, ProjectService projects, AppPaths paths) => { projects.Remove(id, paths); return Results.NoContent(); });
        api.MapPost("/projects/{id:guid}/scan", (Guid id, ProjectService projects) => projects.Rescan(id));
        api.MapGet("/projects/{id:guid}/coverage", (Guid id, ProjectQueries queries) => queries.Coverage(id));
        api.MapGet("/failures", (Guid? projectId, FailureQueries queries) => queries.Center(projectId));
    }
}
