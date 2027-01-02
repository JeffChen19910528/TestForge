using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using TestForge.Adapters.Api;
using TestForge.Adapters.Playwright;
using TestForge.Application;
using TestForge.Domain;
using Results = Microsoft.AspNetCore.Http.Results;

namespace TestForge.Api;

internal static class DefinitionEndpoints
{
    public static void MapDefinitions(this RouteGroupBuilder api)
    {
        Map<ApiSuite>(api, "suites", "Suite", d => ApiSuiteDefinition.Parse(d));
        Map<Workflow>(api, "workflows", "Workflow", d => WorkflowDefinition.Parse(d));

        api.MapPost("/projects/{id:guid}/import/postman", async (Guid id, HttpRequest request, ApiImportService imports) =>
        {
            using var reader = new StreamReader(request.Body);
            return Results.Ok(imports.Postman(id, await reader.ReadToEndAsync()));
        });
        api.MapGet("/projects/{id:guid}/openapi", (Guid id, ApiImportService imports) => imports.OpenApi(id));
    }

    private static void Map<T>(RouteGroupBuilder api, string route, string kind, Action<string> validate) where T : class, IDefinition, new()
    {
        var path = $"/projects/{{project:guid}}/{route}";
        api.MapGet(path, (Guid project, DefinitionService definitions) => definitions.List<T>(project));
        api.MapPost(path, (Guid project, DefinitionBody body, DefinitionService definitions) =>
            Results.Ok(new { id = definitions.Save<T>(project, null, body, validate, kind) }));
        api.MapPut(path + "/{id:guid}", (Guid project, Guid id, DefinitionBody body, DefinitionService definitions) =>
            Results.Ok(new { id = definitions.Save<T>(project, id, body, validate, kind) }));
        api.MapDelete(path + "/{id:guid}", (Guid project, Guid id, DefinitionService definitions) =>
        {
            definitions.Delete<T>(project, id, kind);
            return Results.NoContent();
        });
    }
}
