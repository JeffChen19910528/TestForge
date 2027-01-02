using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using TestForge.Application;
using TestForge.Pipelines;
using Results = Microsoft.AspNetCore.Http.Results;

namespace TestForge.Api;

public record SavePipeline(Guid ProjectId, string Yaml, bool? Enabled);
public record PipelineText(string Yaml);
public record SetEnabled(bool Enabled);

/// <summary>Pipeline definitions and their triggers.</summary>
internal static class PipelineEndpoints
{
    public static void MapPipelines(this RouteGroupBuilder api)
    {
        api.MapGet("/pipelines", (PipelineQueries queries) => queries.Pipelines());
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
            TriggerService triggers, GitHooks hooks, CancellationToken ct) =>
        {
            var pipeline = pipelines.Get(id);
            var definition = PipelineParser.Parse(pipeline.Yaml);
            var state = triggers.State(id);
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
    }
}
