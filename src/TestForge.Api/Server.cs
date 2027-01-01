using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using TestForge.Application;
using TestForge.Pipelines;

namespace TestForge.Api;

public static class Server
{
    public static WebApplication Build(AppPaths paths, int port)
    {
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { ContentRootPath = AppContext.BaseDirectory });
        // Loopback only. This service can execute code, so it is never exposed to the network.
        builder.WebHost.ConfigureKestrel(o => { o.ListenLocalhost(port); o.Limits.MaxRequestBodySize = 10_000_000; });
        builder.Logging.ClearProviders();
        builder.Logging.AddJsonConsole();
        builder.Logging.SetMinimumLevel(LogLevel.Warning);
        builder.Services.AddTestForge(paths);
        builder.Services.AddHostedService<QueueWorker>();
        builder.Services.AddHostedService<PipelineWorker>();
        builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));
        var app = builder.Build();

        app.Use(async (context, next) =>
        {
            var request = context.Request;
            var host = request.Host.Host;
            // Rejects DNS rebinding: a foreign name resolving to 127.0.0.1 carries its own Host header.
            if (host is not ("localhost" or "127.0.0.1" or "[::1]"))
            {
                context.Response.StatusCode = 403;
                return;
            }
            // A custom header forces a CORS preflight, which is never granted, so other sites cannot post here.
            if (!HttpMethods.IsGet(request.Method) && !HttpMethods.IsHead(request.Method) && request.Headers["X-TestForge"] != "1" && !request.Path.StartsWithSegments("/api/hooks"))
            {
                context.Response.StatusCode = 403;
                await context.Response.WriteAsJsonAsync(new { error = "Missing X-TestForge header." });
                return;
            }
            // Loopback is shared by every local account; on Linux the account that opened the connection is known.
            if (OperatingSystem.IsLinux() && !LocalPeer.IsAllowed(context.Connection.LocalPort, context.Connection.RemotePort))
            {
                context.Response.StatusCode = 403;
                await context.Response.WriteAsJsonAsync(new { error = "Only the user who started TestForge may use it." });
                return;
            }
            context.Response.Headers.XContentTypeOptions = "nosniff";
            // Every API call needs a token, except the readiness probe, signing in, and webhooks (which carry their own secret).
            if (request.Path.StartsWithSegments("/api") && !request.Path.StartsWithSegments("/api/health")
                && !request.Path.StartsWithSegments("/api/auth/session") && !request.Path.StartsWithSegments("/api/hooks")
                && !context.RequestServices.GetRequiredService<LocalAuth>().IsAuthorized(request.Headers.Authorization))
            {
                context.Response.StatusCode = 401;
                await context.Response.WriteAsJsonAsync(new { error = "Sign in first: run 'testforge open' or paste the output of 'testforge token'." });
                return;
            }
            context.Response.Headers.XFrameOptions = "DENY";
            context.Response.Headers["Referrer-Policy"] = "no-referrer";
            context.Response.Headers.CacheControl = request.Path.StartsWithSegments("/api") ? "no-store" : "no-cache";
            try { await next(); }
            catch (Exception e) when (!context.Response.HasStarted)
            {
                context.Response.StatusCode = e switch
                {
                    KeyNotFoundException => 404,
                    ArgumentException or InvalidOperationException or DirectoryNotFoundException or InvalidDataException or System.Text.Json.JsonException or BadHttpRequestException => 400,
                    UnauthorizedAccessException => 403,
                    _ => DiskErrors.IsDiskFull(e) ? 507 : 500
                };
                if (context.Response.StatusCode == 500) app.Logger.LogError(e, "Unhandled request error");
                await context.Response.WriteAsJsonAsync(new { error = context.Response.StatusCode == 500 ? $"Internal error: {e.Message}" : DiskErrors.Describe(e) });
            }
        });

        var web = Path.Combine(AppContext.BaseDirectory, "wwwroot");
        var files = Directory.Exists(web) ? new PhysicalFileProvider(web) : null;
        if (files is not null) app.UseStaticFiles(new StaticFileOptions { FileProvider = files });
        app.MapTestForge();
        if (files is not null) app.MapFallback(context =>
        {
            if (context.Request.Path.StartsWithSegments("/api")) { context.Response.StatusCode = 404; return Task.CompletedTask; }
            context.Response.ContentType = "text/html; charset=utf-8";
            return context.Response.SendFileAsync(files.GetFileInfo("index.html"));
        });
        app.Services.GetRequiredService<ExecutionService>().Maintain();
        // Housekeeping must never stop the server from starting (for example on a full disk).
        try { app.Services.GetRequiredService<CleanupService>().Run("startup"); }
        catch (Exception e) { app.Logger.LogWarning(e, "Startup cleanup failed"); }
        return app;
    }

    private class PipelineWorker(PipelineQueue queue) : BackgroundService
    {
        protected override Task ExecuteAsync(CancellationToken stoppingToken) => Task.Run(() => queue.ProcessAsync(stoppingToken), CancellationToken.None);
    }

    private class QueueWorker(ExecutionQueue queue) : BackgroundService
    {
        protected override Task ExecuteAsync(CancellationToken stoppingToken) => queue.ProcessAsync(stoppingToken);
    }
}
