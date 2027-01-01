using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Hosting;
using TestForge.Application;
using TestForge.Domain;
using TestForge.Pipelines;
using Results = Microsoft.AspNetCore.Http.Results;

namespace TestForge.Api;

public record SessionRequest(string Code);
public record SavePipeline(Guid ProjectId, string Yaml, bool? Enabled);
public record PipelineText(string Yaml);
public record SetEnabled(bool Enabled);
public record DeployRequest(Guid ArtifactId, string? Confirm);

public static class PipelineEndpoints
{
    public static void MapPipelines(this IEndpointRouteBuilder app)
    {
        var api = app.MapGroup("/api");
        api.MapGet("/health", () => new { status = "ok" });
        api.MapPost("/auth/session", (SessionRequest body, LocalAuth auth) =>
            auth.ExchangeForSession(body.Code?.Trim() ?? "") is { } token ? Results.Ok(new { token }) : Results.Json(new { error = "The code or token is not valid." }, statusCode: 401));

        api.MapGet("/pipelines", (IStoreFactory stores) =>
        {
            using var s = stores.Open();
            var projects = s.Query<Project>().ToList().ToDictionary(p => p.Id, p => p.Name);
            var last = s.Query<PipelineExecution>().ToList().GroupBy(e => e.PipelineId).ToDictionary(g => g.Key, g => g.MaxBy(e => e.Number));
            return s.Query<Pipeline>().ToList().OrderBy(p => p.Name).Select(p => new { pipeline = p, project = projects.GetValueOrDefault(p.ProjectId), last = last.GetValueOrDefault(p.Id) }).ToList();
        });
        api.MapGet("/pipelines/{id:guid}", (Guid id, PipelineService pipelines) =>
        {
            var pipeline = pipelines.Get(id);
            return new { pipeline, definition = PipelineParser.Parse(pipeline.Yaml) };
        });
        api.MapPost("/pipelines", (SavePipeline body, PipelineService pipelines) => pipelines.Save(null, body.ProjectId, body.Yaml, body.Enabled));
        api.MapPut("/pipelines/{id:guid}", (Guid id, SavePipeline body, PipelineService pipelines) => pipelines.Save(id, body.ProjectId, body.Yaml, body.Enabled));
        api.MapPatch("/pipelines/{id:guid}", (Guid id, SetEnabled body, PipelineService pipelines) => { pipelines.SetEnabled(id, body.Enabled); return pipelines.Get(id); });
        api.MapDelete("/pipelines/{id:guid}", (Guid id, PipelineService pipelines) => { pipelines.Delete(id); return Results.NoContent(); });
        api.MapPost("/pipelines/{id:guid}/duplicate", (Guid id, PipelineService pipelines) => pipelines.Duplicate(id));

        // The designer edits a model; these two turn it into YAML and back with the same code the engine uses.
        api.MapPost("/pipeline-tools/parse", (PipelineText body) =>
        {
            try
            {
                var definition = PipelineParser.Parse(body.Yaml);
                var nodes = PipelineParser.Graph(definition);
                return Results.Ok(new { valid = true, problems = Array.Empty<PipelineProblem>(), definition = (PipelineDefinition?)definition, order = PipelineParser.Order(nodes) });
            }
            catch (PipelineInvalidException e)
            {
                return Results.Ok(new { valid = false, problems = e.Problems.ToArray(), definition = (PipelineDefinition?)null, order = new List<List<string>>() });
            }
        });
        api.MapPost("/pipeline-tools/yaml", (PipelineDefinition definition) => new { yaml = PipelineParser.Serialize(definition) });

        api.MapPost("/pipelines/{id:guid}/run", (Guid id, RunPipeline? body, PipelineService pipelines) =>
            pipelines.Queue(id, new RunPipeline(body?.Parameters)));

        api.MapGet("/pipelines/{id:guid}/triggers", async (Guid id, HttpRequest request, PipelineService pipelines, ProjectService projects,
            TriggerService triggers, GitHooks hooks, IStoreFactory stores, CancellationToken ct) =>
        {
            var pipeline = pipelines.Get(id);
            var definition = PipelineParser.Parse(pipeline.Yaml);
            using var s = stores.Open();
            var state = s.Query<PipelineTriggerState>().FirstOrDefault(x => x.Id == id);
            return new
            {
                triggers = definition.Triggers,
                nextRuns = state?.NextRuns.ToDictionary(n => n.Key, n => new DateTimeOffset(n.Value, TimeSpan.Zero)),
                webhook = definition.Triggers.Webhook
                    ? new { url = $"{request.Scheme}://{request.Host}/api/hooks/{id}", secret = triggers.WebhookSecret(id) } : null,
                hooks = await hooks.Status(projects.Get(pipeline.ProjectId).RootPath, ct)
            };
        });
        api.MapPost("/pipelines/{id:guid}/webhook-secret", (Guid id, TriggerService triggers) => { triggers.WebhookSecret(id, rotate: true); return Results.NoContent(); });
        api.MapPost("/pipelines/{id:guid}/hooks", async (Guid id, PipelineService pipelines, ProjectService projects, GitHooks hooks, CancellationToken ct) =>
        {
            var project = projects.Get(pipelines.Get(id).ProjectId);
            if (!project.Trusted) throw new InvalidOperationException("Trust the project before installing hooks into it.");
            return await hooks.Install(project.RootPath, id, ct);
        });
        api.MapDelete("/pipelines/{id:guid}/hooks", async (Guid id, PipelineService pipelines, ProjectService projects, GitHooks hooks, CancellationToken ct) =>
            await hooks.Remove(projects.Get(pipelines.Get(id).ProjectId).RootPath, id, ct));
        api.MapPost("/hooks/{id:guid}", (Guid id, HttpRequest request, TriggerService triggers) =>
        {
            var execution = triggers.Webhook(id, request.Headers["X-TestForge-Webhook"].FirstOrDefault());
            return Results.Accepted(value: new { execution.Id, execution.Number });
        });

        api.MapGet("/pipeline-executions", (Guid? pipelineId, Guid? projectId, string? state, string? search, IStoreFactory stores) =>
        {
            using var s = stores.Open();
            var names = s.Query<Pipeline>().ToList().ToDictionary(p => p.Id, p => p.Name);
            return s.Query<PipelineExecution>().ToList()
                .Where(e => (pipelineId is null || e.PipelineId == pipelineId) && (projectId is null || e.ProjectId == projectId)
                    && (string.IsNullOrEmpty(state) || e.State.ToString() == state))
                .Select(e => new { execution = e, pipeline = names.GetValueOrDefault(e.PipelineId) ?? "" })
                .Where(e => string.IsNullOrWhiteSpace(search) || new[] { e.pipeline, e.execution.Version, e.execution.Branch, e.execution.Commit, e.execution.Trigger }
                    .Any(v => v?.Contains(search, StringComparison.OrdinalIgnoreCase) == true))
                .OrderByDescending(e => e.execution.QueuedAt).Take(500).ToList();
        });
        api.MapGet("/pipeline-executions/{id:guid}", (Guid id, IStoreFactory stores) =>
        {
            using var s = stores.Open();
            var execution = s.Query<PipelineExecution>().FirstOrDefault(e => e.Id == id) ?? throw new KeyNotFoundException("Execution not found.");
            return new
            {
                execution,
                pipeline = s.Query<Pipeline>().FirstOrDefault(p => p.Id == execution.PipelineId)?.Name,
                project = s.Query<Project>().FirstOrDefault(p => p.Id == execution.ProjectId)?.Name,
                jobs = s.Query<JobExecution>().Where(j => j.ExecutionId == id).OrderBy(j => j.Order).ToList(),
                artifacts = s.Query<PipelineArtifact>().Where(a => a.ExecutionId == id).ToList().OrderBy(a => a.CreatedAt).ToList()
            };
        });
        api.MapPost("/pipeline-executions/{id:guid}/cancel", (Guid id, PipelineService pipelines) =>
            pipelines.Cancel(id) ? Results.Accepted() : Results.Conflict(new { error = "This run has already finished." }));
        api.MapPatch("/pipeline-executions/{id:guid}", (Guid id, UpdateExecution body, IStoreFactory stores) =>
        {
            using var s = stores.Open();
            var execution = s.Query<PipelineExecution>().FirstOrDefault(e => e.Id == id) ?? throw new KeyNotFoundException("Execution not found.");
            execution.Pinned = body.Pinned;
            s.Save();
            return execution;
        });
        api.MapGet("/jobs/{id:guid}/log", (Guid id, long? offset, AppPaths paths) => LogTail.Read(paths.JobLog(id), offset));

        api.MapGet("/pipeline-artifacts", (Guid? projectId, IStoreFactory stores) =>
        {
            using var s = stores.Open();
            return s.Query<PipelineArtifact>().Where(a => projectId == null || a.ProjectId == projectId).ToList().OrderByDescending(a => a.CreatedAt).Take(500).ToList();
        });
        api.MapGet("/pipeline-artifacts/{id:guid}", (Guid id, IStoreFactory stores, ArtifactStore artifacts) =>
        {
            using var s = stores.Open();
            var artifact = s.Query<PipelineArtifact>().FirstOrDefault(a => a.Id == id) ?? throw new KeyNotFoundException("Artifact not found.");
            var file = artifacts.Resolve(artifact);
            return Results.File(file, "application/octet-stream", Path.GetFileName(file));
        });
        api.MapGet("/pipeline-analytics", (Guid? pipelineId, int? days, AnalyticsService analytics) => analytics.Compute(pipelineId, days ?? 30));

        api.MapGet("/deployments", (Guid? projectId, IStoreFactory stores) =>
        {
            using var s = stores.Open();
            return s.Query<DeploymentConfiguration>().Where(d => projectId == null || d.ProjectId == projectId).ToList().OrderBy(d => d.Name).ToList();
        });
        api.MapPost("/deployments", (DeploymentConfiguration body, DeploymentService deployments) => { body.Id = Guid.NewGuid(); return deployments.Save(body); });
        api.MapPut("/deployments/{id:guid}", (Guid id, DeploymentConfiguration body, DeploymentService deployments) => { body.Id = id; return deployments.Save(body); });
        api.MapDelete("/deployments/{id:guid}", (Guid id, IStoreFactory stores) =>
        {
            using var s = stores.Open();
            s.Remove(s.Query<DeploymentConfiguration>().FirstOrDefault(d => d.Id == id) ?? throw new KeyNotFoundException("Deployment not found."));
            foreach (var run in s.Query<DeploymentExecution>().Where(d => d.ConfigurationId == id).ToList()) s.Remove(run);
            s.Save();
            return Results.NoContent();
        });
        api.MapPost("/deployments/{id:guid}/precheck", async (Guid id, DeploymentService deployments, IStoreFactory stores, CancellationToken ct) =>
        {
            DeploymentConfiguration configuration;
            using (var s = stores.Open()) configuration = s.Query<DeploymentConfiguration>().FirstOrDefault(d => d.Id == id) ?? throw new KeyNotFoundException("Deployment not found.");
            return new { problems = await deployments.PreCheckAsync(configuration, ct) };
        });
        api.MapPost("/deployments/{id:guid}/deploy", async (Guid id, DeployRequest body, DeploymentService deployments, IStoreFactory stores, IHostApplicationLifetime lifetime) =>
        {
            string name;
            using (var s = stores.Open()) name = (s.Query<DeploymentConfiguration>().FirstOrDefault(d => d.Id == id) ?? throw new KeyNotFoundException("Deployment not found.")).Name;
            // A closed browser tab must not stop a deployment half way.
            return await deployments.DeployAsync(id, body.ArtifactId, body.Confirm == name, null, null, lifetime.ApplicationStopping);
        });
        api.MapGet("/deployments/{id:guid}/history", (Guid id, IStoreFactory stores) =>
        {
            using var s = stores.Open();
            return s.Query<DeploymentExecution>().Where(d => d.ConfigurationId == id).ToList().OrderByDescending(d => d.StartedAt).Take(100).ToList();
        });
    }
}
