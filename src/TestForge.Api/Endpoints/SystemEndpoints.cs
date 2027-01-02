using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using TestForge.Adapters;
using TestForge.Application;
using Results = Microsoft.AspNetCore.Http.Results;

namespace TestForge.Api;

public record SessionRequest(string Code);

internal static class SystemEndpoints
{
    public static void MapSystem(this RouteGroupBuilder api)
    {
        api.MapGet("/health", () => new { status = "ok" });
        api.MapPost("/auth/session", (SessionRequest body, LocalAuth auth) =>
            auth.ExchangeForSession(body.Code?.Trim() ?? "") is { } token ? Results.Ok(new { token }) : Results.Json(new { error = "The code or token is not valid." }, statusCode: 401));
        api.MapGet("/doctor", (string? part, AppPaths paths, IProcessRunner processes, CancellationToken ct) => Doctor.RunAsync(paths, processes, ct, part));
    }
}
