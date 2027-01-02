using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using TestForge.Application;
using TestForge.Domain;

namespace TestForge.Api;

public record UpdateTest(TestCategory? Category, bool? Critical);

internal static class TestEndpoints
{
    public static void MapTests(this RouteGroupBuilder api)
    {
        api.MapGet("/projects/{id:guid}/tests", (Guid id, ProjectQueries queries) => queries.Tests(id));
        api.MapPatch("/tests/{id:guid}", (Guid id, UpdateTest body, ProjectQueries queries) => queries.UpdateTest(id, body.Category, body.Critical));
        api.MapGet("/tests/{id:guid}/history", (Guid id, ProjectQueries queries) => queries.History(id));
        api.MapGet("/tests/{id:guid}/source", (Guid id, ProjectQueries queries) => queries.Source(id));
    }
}
