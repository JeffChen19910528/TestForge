using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using TestForge.Adapters;
using TestForge.Adapters.Api;
using TestForge.Adapters.Playwright;
using TestForge.Analysis;
using TestForge.Application;
using TestForge.Domain;
using TestForge.Reporting;
using Results = Microsoft.AspNetCore.Http.Results;

namespace TestForge.Api;

public record RegisterProject(string Path, string? Name);
public record UpdateProject(string? Name, bool? Trusted, ProjectSettings? Settings);
public record UpdateTest(TestCategory? Category, bool? Critical);
public record DefinitionBody(string Name, string Definition);
public record UpdateExecution(bool Pinned);
public record ProfileBody(string Name, bool IsProduction, List<string>? AllowedHosts, Dictionary<string, string>? Variables, Dictionary<string, string>? Secrets);

public static class Endpoints
{
    public static void MapTestForge(this IEndpointRouteBuilder app)
    {
        var api = app.MapGroup("/api");
        Projects(api);
        Executions(api);
        Definitions(api, "suites", d => { ApiSuiteDefinition.Parse(d); },
            (s, p) => s.Query<ApiSuite>().Where(x => x.ProjectId == p).ToList().Select(x => (x.Id, x.Name, x.Definition)),
            (s, p, b, id) =>
            {
                var suite = id is null ? new ApiSuite { ProjectId = p } : s.Query<ApiSuite>().FirstOrDefault(x => x.Id == id && x.ProjectId == p) ?? throw new KeyNotFoundException("Suite not found.");
                if (id is null) s.Add(suite);
                (suite.Name, suite.Definition) = (b.Name, b.Definition);
                return suite.Id;
            },
            (s, p, id) => s.Remove(s.Query<ApiSuite>().FirstOrDefault(x => x.Id == id && x.ProjectId == p) ?? throw new KeyNotFoundException("Suite not found.")));
        Definitions(api, "workflows", d => { WorkflowDefinition.Parse(d); },
            (s, p) => s.Query<Workflow>().Where(x => x.ProjectId == p).ToList().Select(x => (x.Id, x.Name, x.Definition)),
            (s, p, b, id) =>
            {
                var flow = id is null ? new Workflow { ProjectId = p } : s.Query<Workflow>().FirstOrDefault(x => x.Id == id && x.ProjectId == p) ?? throw new KeyNotFoundException("Workflow not found.");
                if (id is null) s.Add(flow);
                (flow.Name, flow.Definition) = (b.Name, b.Definition);
                return flow.Id;
            },
            (s, p, id) => s.Remove(s.Query<Workflow>().FirstOrDefault(x => x.Id == id && x.ProjectId == p) ?? throw new KeyNotFoundException("Workflow not found.")));
        Settings(api);
        Cleanup(api);
        app.MapPipelines();
    }

    private static void Projects(RouteGroupBuilder api)
    {
        api.MapGet("/overview", (IStoreFactory stores) =>
        {
            using var s = stores.Open();
            var projects = s.Query<Project>().ToList();
            var latest = s.Query<TestExecution>().Where(e => e.State != RunState.Queued && e.State != RunState.Running).ToList()
                .GroupBy(e => e.ProjectId).ToDictionary(g => g.Key, g => g.MaxBy(e => e.QueuedAt)!);
            var tests = s.Query<TestCase>().Where(t => t.CategoryReason != "runtime").GroupBy(t => t.ProjectId).Select(g => new { g.Key, Count = g.Count() }).ToDictionary(g => g.Key, g => g.Count);
            var runs = latest.Values.ToList();
            // Partial runs cover less by construction, so only full runs describe a project's coverage.
            var covered = s.Query<TestExecution>().Where(e => e.State == RunState.Completed).ToList()
                .Where(e => e.LineCoverage is not null && e.IsFullRun).GroupBy(e => e.ProjectId).Select(g => g.MaxBy(e => e.QueuedAt)!).ToList();
            return Results.Ok(new
            {
                projects = projects.Count,
                tests = tests.Values.Sum(),
                passed = runs.Sum(r => r.Passed),
                failed = runs.Sum(r => r.Failed + r.TimedOut + r.Errors),
                skipped = runs.Sum(r => r.Skipped),
                // Mean over the projects that measured coverage; null when none did.
                lineCoverage = covered.Count == 0 ? (double?)null : covered.Average(r => r.LineCoverage!.Value),
                latest = runs.MaxBy(r => r.QueuedAt),
                rows = projects.Select(p => new { project = new { p.Id, p.Name }, tests = tests.GetValueOrDefault(p.Id), latest = latest.GetValueOrDefault(p.Id) })
            });
        });

        api.MapGet("/projects", (IStoreFactory stores) => { using var s = stores.Open(); return s.Query<Project>().ToList().OrderBy(p => p.Name).ToList(); });
        api.MapPost("/projects", (RegisterProject body, ProjectService projects) => projects.Register(body.Path, body.Name));
        api.MapGet("/projects/{id:guid}", (Guid id, ProjectService projects) => projects.Get(id));
        api.MapPut("/projects/{id:guid}", (Guid id, UpdateProject body, ProjectService projects) =>
        {
            projects.Update(id, body.Name, body.Trusted, body.Settings);
            return projects.Get(id);
        });
        api.MapDelete("/projects/{id:guid}", (Guid id, ProjectService projects, AppPaths paths) => { projects.Remove(id, paths); return Results.NoContent(); });
        api.MapPost("/projects/{id:guid}/scan", (Guid id, ProjectService projects) => projects.Rescan(id));

        api.MapGet("/projects/{id:guid}/tests", (Guid id, IStoreFactory stores) =>
        {
            using var s = stores.Open();
            return s.Query<TestCase>().Where(t => t.ProjectId == id).ToList().OrderBy(t => t.Framework).ThenBy(t => t.Suite).ThenBy(t => t.Name).ToList();
        });
        api.MapPatch("/tests/{id:guid}", (Guid id, UpdateTest body, IStoreFactory stores) =>
        {
            using var s = stores.Open();
            var test = s.Query<TestCase>().FirstOrDefault(t => t.Id == id) ?? throw new KeyNotFoundException("Test not found.");
            if (body.Category is { } c) (test.Category, test.CategoryReason) = (c, "manual");
            if (body.Critical is { } critical) test.Critical = critical;
            s.Save();
            return test;
        });
        api.MapGet("/tests/{id:guid}/history", (Guid id, IStoreFactory stores) =>
        {
            using var s = stores.Open();
            return s.Query<TestExecutionItem>().Where(i => i.TestId == id).ToList().OrderByDescending(i => i.StartedAt).Take(50).ToList();
        });
        api.MapGet("/tests/{id:guid}/source", (Guid id, IStoreFactory stores) =>
        {
            using var s = stores.Open();
            var test = s.Query<TestCase>().FirstOrDefault(t => t.Id == id) ?? throw new KeyNotFoundException("Test not found.");
            var project = s.Query<Project>().First(p => p.Id == test.ProjectId);
            if (test.SourceFile is null) throw new KeyNotFoundException("No source location is known for this test.");
            var file = Path.GetFullPath(Path.Combine(project.RootPath, test.SourceFile));
            if (!Paths.IsInside(project.RootPath, file) || !File.Exists(file) || new FileInfo(file).Length > 2_000_000)
                throw new KeyNotFoundException("Source file is not available.");
            var start = Math.Max(1, (test.SourceLine ?? 1) - 5);
            return new { path = file, line = test.SourceLine, start, lines = File.ReadLines(file).Skip(start - 1).Take(40).ToArray() };
        });

        api.MapPost("/projects/{id:guid}/import/postman", async (Guid id, HttpRequest request, ProjectService projects, IStoreFactory stores) =>
        {
            projects.Get(id);
            using var reader = new StreamReader(request.Body);
            var (definition, warnings) = Importers.Postman(await reader.ReadToEndAsync());
            using var s = stores.Open();
            var suite = new ApiSuite { ProjectId = id, Name = "Postman import " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"), Definition = JsonSerializer.Serialize(definition, ApiSuiteDefinition.Json) };
            s.Add(suite);
            s.Save();
            projects.Rescan(id);
            return Results.Ok(new { suite.Id, suite.Name, tests = definition.Tests.Count, warnings });
        });
        api.MapGet("/projects/{id:guid}/openapi", (Guid id, ProjectService projects) =>
        {
            var project = projects.Get(id);
            return project.Scan.ApiSpecifications.Select(relative =>
            {
                try
                {
                    var text = File.ReadAllText(Path.Combine(project.RootPath, relative));
                    if (!relative.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                    {
                        var yaml = new YamlDotNet.Serialization.DeserializerBuilder().Build().Deserialize<object>(text);
                        text = new YamlDotNet.Serialization.SerializerBuilder().JsonCompatible().Build().Serialize(yaml);
                    }
                    var suite = Importers.OpenApi(System.Text.Json.Nodes.JsonNode.Parse(text)!, null);
                    return new { file = relative, definition = (string?)JsonSerializer.Serialize(suite, ApiSuiteDefinition.Json), error = (string?)null };
                }
                catch (Exception e) when (e is IOException or JsonException or InvalidDataException or YamlDotNet.Core.YamlException)
                {
                    return new { file = relative, definition = (string?)null, error = (string?)e.Message };
                }
            }).ToList();
        });

        api.MapGet("/projects/{id:guid}/coverage", (Guid id, IStoreFactory stores) =>
        {
            using var s = stores.Open();
            var runs = s.Query<TestExecution>().Where(e => e.ProjectId == id && e.State == RunState.Completed).ToList().Where(e => e.IsFullRun).OrderBy(e => e.QueuedAt).ToList();
            var latest = runs.LastOrDefault(e => e.LineCoverage is not null);
            var files = latest is null ? [] : s.Query<CoverageResult>().Where(c => c.ExecutionId == latest.Id).ToList();
            return new
            {
                latest,
                files,
                trend = runs.TakeLast(30).Select(e => new { e.Id, e.StartedAt, line = e.LineCoverage, branch = e.BranchCoverage })
            };
        });

        api.MapGet("/failures", (Guid? projectId, IStoreFactory stores) =>
        {
            using var s = stores.Open();
            var names = s.Query<Project>().ToList().ToDictionary(p => p.Id, p => p.Name);
            var window = s.Query<AppSettings>().FirstOrDefault()?.FlakyWindow ?? 10;
            var executions = s.Query<TestExecution>().ToList().Where(e => e.State == RunState.Completed && (projectId is null || e.ProjectId == projectId)).ToList();
            var ids = executions.Select(e => e.Id).ToList();
            var items = s.Query<TestExecutionItem>().Where(i => ids.Contains(i.ExecutionId)).ToList();
            var histories = items.Where(i => i.TestId is not null).GroupBy(i => i.TestId!.Value).ToDictionary(g => g.Key, g => g.OrderBy(i => i.StartedAt).ToList());
            // A test's current state is its most recent result, whichever run produced it.
            var current = histories.Values.Select(h => h[^1]).Where(i => i.Status.IsFailure()).ToList();
            return new
            {
                failures = current.OrderByDescending(i => i.StartedAt).Select(i => new
                {
                    item = i,
                    project = names.GetValueOrDefault(i.ProjectId),
                    failureCount = histories[i.TestId!.Value].Count(x => x.Status.IsFailure()),
                    executions = histories[i.TestId!.Value].Count
                }),
                groups = FailureAnalysis.Summarize(current.Select(i => (names.GetValueOrDefault(i.ProjectId) ?? "?", i))),
                flaky = histories.Values.Select(h => Flakiness.Analyze(h, window)).Where(f => f.IsFlaky).OrderByDescending(f => f.FailureRate),
                window
            };
        });
    }

    private static void Executions(RouteGroupBuilder api)
    {
        api.MapPost("/projects/{id:guid}/executions", (Guid id, RunRequest request, ExecutionQueue queue) => queue.Enqueue(id, request));
        api.MapGet("/executions", (Guid? projectId, DateTimeOffset? from, DateTimeOffset? to, IStoreFactory stores) =>
        {
            using var s = stores.Open();
            var names = s.Query<Project>().ToList().ToDictionary(p => p.Id, p => p.Name);
            return s.Query<TestExecution>().ToList()
                .Where(e => (projectId is null || e.ProjectId == projectId) && (from is null || e.QueuedAt >= from) && (to is null || e.QueuedAt <= to))
                .OrderByDescending(e => e.QueuedAt).Take(500)
                .Select(e => new { execution = e, project = names.GetValueOrDefault(e.ProjectId) }).ToList();
        });
        api.MapGet("/executions/{id:guid}", (Guid id, ExecutionService executions, IStoreFactory stores) =>
        {
            var data = executions.Report(id);
            using var s = stores.Open();
            return new
            {
                execution = data.Execution, project = new { data.Project.Id, data.Project.Name }, items = data.Items,
                coverage = data.Coverage, regression = data.Regression,
                artifacts = s.Query<ExecutionArtifact>().Where(a => a.ExecutionId == id).ToList()
            };
        });
        api.MapPost("/executions/{id:guid}/cancel", (Guid id, ExecutionQueue queue) =>
            queue.Cancel(id) ? Results.Accepted() : Results.Conflict(new { error = "This execution is not running in this server." }));
        api.MapGet("/executions/{id:guid}/log", (Guid id, long? offset, AppPaths paths) => LogTail.Read(paths.Log(id), offset));
        api.MapGet("/executions/{id:guid}/report/{format}", (Guid id, string format, ExecutionService executions) =>
        {
            var (content, type) = ReportWriter.Write(executions.Report(id), format);
            return Results.File(Encoding.UTF8.GetBytes(content), type, $"testforge-{id.ToString("N")[..8]}.{format.ToLowerInvariant()}");
        });
        api.MapGet("/executions/{id:guid}/compare/{baseline:guid}", (Guid id, Guid baseline, ExecutionService executions) => executions.Compare(id, baseline));
        api.MapGet("/artifacts/{id:guid}", (Guid id, IStoreFactory stores, AppPaths paths) =>
        {
            using var s = stores.Open();
            var artifact = s.Query<ExecutionArtifact>().FirstOrDefault(a => a.Id == id) ?? throw new KeyNotFoundException("Artifact not found.");
            var root = Path.GetFullPath(paths.Execution(artifact.ExecutionId)) + Path.DirectorySeparatorChar;
            var file = Path.GetFullPath(Path.Combine(root, artifact.RelativePath));
            if (!Paths.IsInside(root, file) || !File.Exists(file)) throw new KeyNotFoundException("Artifact file is gone.");
            // Always a download: artifacts come from the tested project and must not render in this origin.
            return Results.File(file, "application/octet-stream", artifact.Name);
        });
    }

    private static void Cleanup(RouteGroupBuilder api)
    {
        api.MapGet("/cleanup/preview", (CleanupService cleanup) => cleanup.Preview());
        api.MapPost("/cleanup", (CleanupService cleanup) => cleanup.Run("manual"));
        api.MapGet("/cleanup/history", (IStoreFactory stores) => { using var s = stores.Open(); return s.Query<CleanupRun>().ToList().OrderByDescending(r => r.At).Take(50).ToList(); });
        api.MapPatch("/executions/{id:guid}", (Guid id, UpdateExecution body, IStoreFactory stores) =>
        {
            using var s = stores.Open();
            var execution = s.Query<TestExecution>().FirstOrDefault(x => x.Id == id) ?? throw new KeyNotFoundException("Execution not found.");
            execution.Pinned = body.Pinned;
            s.Save();
            return execution;
        });
    }

    private static void Definitions(RouteGroupBuilder api, string route, Action<string> validate,
        Func<IStore, Guid, IEnumerable<(Guid Id, string Name, string Definition)>> list,
        Func<IStore, Guid, DefinitionBody, Guid?, Guid> upsert, Action<IStore, Guid, Guid> delete)
    {
        var path = $"/projects/{{project:guid}}/{route}";
        api.MapGet(path, (Guid project, IStoreFactory stores) =>
        {
            using var s = stores.Open();
            return list(s, project).Select(x => new { id = x.Id, name = x.Name, definition = x.Definition }).ToList();
        });
        IResult Save(Guid project, Guid? id, DefinitionBody body, IStoreFactory stores, ProjectService projects)
        {
            projects.Get(project);
            if (string.IsNullOrWhiteSpace(body.Name)) throw new ArgumentException("A name is required.");
            validate(body.Definition);
            Guid saved;
            using (var s = stores.Open())
            {
                if (list(s, project).Any(x => x.Id != id && x.Name.Equals(body.Name, StringComparison.OrdinalIgnoreCase))) throw new ArgumentException("That name is already used.");
                saved = upsert(s, project, body, id);
                s.Save();
            }
            projects.Rescan(project);
            return Results.Ok(new { id = saved });
        }
        api.MapPost(path, (Guid project, DefinitionBody body, IStoreFactory stores, ProjectService projects) => Save(project, null, body, stores, projects));
        api.MapPut(path + "/{id:guid}", (Guid project, Guid id, DefinitionBody body, IStoreFactory stores, ProjectService projects) => Save(project, id, body, stores, projects));
        api.MapDelete(path + "/{id:guid}", (Guid project, Guid id, IStoreFactory stores, ProjectService projects) =>
        {
            using (var s = stores.Open()) { delete(s, project, id); s.Save(); }
            projects.Rescan(project);
            return Results.NoContent();
        });
    }

    private static void Settings(RouteGroupBuilder api)
    {
        api.MapGet("/settings", (IStoreFactory stores) => { using var s = stores.Open(); return s.Query<AppSettings>().FirstOrDefault() ?? new AppSettings(); });
        api.MapPut("/settings", (AppSettings body, IStoreFactory stores) =>
        {
            if (body.MaxParallelExecutions is < 1 or > 16 || body.FlakyWindow is < 2 or > 100 || body.ArtifactRetentionDays < 0 || body.LogRetentionDays < 0
                || body.MaxParallelPipelines is < 1 or > 16 || body.MaxParallelJobs is < 1 or > 32
                || body.RecordRetentionDays < 0 || body.KeepLatestPerProject < 1 || body.MinFreeSpaceMb < 0 || body.DefaultMaxMemoryMb is < 64)
                throw new ArgumentException("A setting is out of range.");
            using var s = stores.Open();
            var settings = s.Query<AppSettings>().FirstOrDefault();
            if (settings is null) { settings = new AppSettings(); s.Add(settings); }
            (settings.MaxParallelExecutions, settings.ArtifactRetentionDays, settings.LogRetentionDays, settings.FlakyWindow) =
                (body.MaxParallelExecutions, body.ArtifactRetentionDays, body.LogRetentionDays, body.FlakyWindow);
            (settings.RecordRetentionDays, settings.KeepLatestPerProject, settings.DefaultMaxMemoryMb, settings.MinFreeSpaceMb) =
                (body.RecordRetentionDays, body.KeepLatestPerProject, body.DefaultMaxMemoryMb, body.MinFreeSpaceMb);
            (settings.MaxParallelPipelines, settings.MaxParallelJobs) = (body.MaxParallelPipelines, body.MaxParallelJobs);
            s.Save();
            return settings;
        });
        api.MapGet("/doctor", (string? part, AppPaths paths, IProcessRunner processes, CancellationToken ct) => Doctor.RunAsync(paths, processes, ct, part));

        // Secret values are write-only: they are returned masked and an unchanged mask keeps the stored value.
        static object View(EnvironmentProfile p) => new { p.Id, p.Name, p.IsProduction, p.AllowedHosts, p.Variables, secrets = p.Secrets.Keys.ToDictionary(k => k, _ => SecretMasker.Mask) };
        api.MapGet("/profiles", (IStoreFactory stores) => { using var s = stores.Open(); return s.Query<EnvironmentProfile>().ToList().Select(View).ToList(); });
        static IResult SaveProfile(Guid? id, ProfileBody body, IStoreFactory stores, ISecretProtector protector)
        {
            if (string.IsNullOrWhiteSpace(body.Name)) throw new ArgumentException("A name is required.");
            using var s = stores.Open();
            var profile = id is null ? new EnvironmentProfile() : s.Query<EnvironmentProfile>().FirstOrDefault(p => p.Id == id) ?? throw new KeyNotFoundException("Profile not found.");
            if (id is null) s.Add(profile);
            profile.Name = body.Name.Trim();
            profile.IsProduction = body.IsProduction;
            profile.AllowedHosts = body.AllowedHosts?.Select(h => h.Trim()).Where(h => h.Length > 0).ToList() ?? [];
            profile.Variables = body.Variables ?? [];
            profile.Secrets = (body.Secrets ?? []).ToDictionary(kv => kv.Key, kv => kv.Value != SecretMasker.Mask ? protector.Protect(kv.Value)
                : profile.Secrets.TryGetValue(kv.Key, out var old) ? old : throw new ArgumentException($"Enter a value for secret '{kv.Key}'."));
            s.Save();
            return Results.Ok(View(profile));
        }
        api.MapPost("/profiles", (ProfileBody body, IStoreFactory stores, ISecretProtector protector) => SaveProfile(null, body, stores, protector));
        api.MapPut("/profiles/{id:guid}", (Guid id, ProfileBody body, IStoreFactory stores, ISecretProtector protector) => SaveProfile(id, body, stores, protector));
        api.MapDelete("/profiles/{id:guid}", (Guid id, IStoreFactory stores) =>
        {
            using var s = stores.Open();
            if (s.Query<Project>().ToList().Any(p => p.Settings.EnvironmentProfileId == id)) throw new InvalidOperationException("The profile is used by a project.");
            s.Remove(s.Query<EnvironmentProfile>().FirstOrDefault(p => p.Id == id) ?? throw new KeyNotFoundException("Profile not found."));
            s.Save();
            return Results.NoContent();
        });
    }
}
