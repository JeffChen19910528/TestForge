using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using TestForge.Application;
using TestForge.Domain;

namespace TestForge.Api;

internal static class SettingsEndpoints
{
    public static void MapSettings(this RouteGroupBuilder api)
    {
        api.MapGet("/settings", (SettingsService settings) => settings.Get());
        api.MapPut("/settings", (AppSettings body, SettingsService settings) => settings.Update(body));
        api.MapGet("/cleanup/preview", (CleanupService cleanup) => cleanup.Preview());
        api.MapPost("/cleanup", (CleanupService cleanup) => cleanup.Run("manual"));
        api.MapGet("/cleanup/history", (ExecutionQueries queries) => queries.CleanupHistory());
    }
}
