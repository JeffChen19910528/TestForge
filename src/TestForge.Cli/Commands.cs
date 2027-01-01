using Microsoft.Extensions.DependencyInjection;
using TestForge.Application;
using TestForge.Domain;
using TestForge.Pipelines;

internal static class Commands
{
    public static async Task<int> Pipeline(IServiceProvider provider, List<string> arguments, string[] raw, CancellationToken ct)
    {
        var pipelines = provider.GetRequiredService<PipelineService>();
        var projects = provider.GetRequiredService<ProjectService>();
        var stores = provider.GetRequiredService<IStoreFactory>();
        string Arg(int i) => i < arguments.Count ? arguments[i] : throw new ArgumentException("Missing argument. Run 'testforge help'.");
        string? Option(string name)
        {
            var i = arguments.IndexOf(name);
            if (i < 0) return null;
            if (i + 1 >= arguments.Count) throw new ArgumentException($"{name} needs a value.");
            var value = arguments[i + 1];
            arguments.RemoveRange(i, 2);
            return value;
        }

        switch (Arg(1))
        {
            case "list":
            {
                using var s = stores.Open();
                foreach (var p in s.Query<Pipeline>().ToList()) Console.WriteLine($"{p.Id}  {(p.Enabled ? "enabled " : "disabled")}  {p.Name}");
                return 0;
            }
            case "validate":
            {
                var definition = PipelineParser.Parse(File.ReadAllText(Arg(2)));
                var waves = PipelineParser.Order(PipelineParser.Graph(definition));
                Console.WriteLine($"'{definition.Name}' is valid. Execution order:");
                for (var i = 0; i < waves.Count; i++) Console.WriteLine($"  {i + 1}. {string.Join(" | ", waves[i])}");
                return 0;
            }
            case "import":
            {
                var project = projects.Find(Arg(2));
                var yaml = File.ReadAllText(Arg(3));
                var name = PipelineParser.Parse(yaml).Name;
                Guid? existing;
                using (var s = stores.Open()) existing = s.Query<Pipeline>().Where(p => p.ProjectId == project.Id).ToList().FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase))?.Id;
                var saved = pipelines.Save(existing, project.Id, yaml);
                Console.WriteLine($"{(existing is null ? "Created" : "Updated")} pipeline '{saved.Name}' ({saved.Id}).");
                return 0;
            }
            case "export":
            {
                var output = Option("--output");
                var yaml = pipelines.Find(Arg(2)).Yaml;
                if (output is null) Console.Write(yaml);
                else DiskErrors.WriteAtomically(output, yaml);
                return 0;
            }
            case "run":
            {
                var parameters = new Dictionary<string, string>();
                while (Option("--param") is { } pair)
                {
                    var cut = pair.IndexOf('=');
                    if (cut < 1) throw new ArgumentException("--param takes name=value.");
                    parameters[pair[..cut]] = pair[(cut + 1)..];
                }
                var pipeline = pipelines.Find(Arg(2));
                var paths = provider.GetRequiredService<AppPaths>();
                FileStream? lease = null;
                // Holding the lock before the run is visible stops a running server from picking it up as well.
                var queued = pipelines.Queue(pipeline.Id, new RunPipeline(parameters), id => lease = paths.TryLock(id));
                Console.WriteLine($"Run #{queued.Number} ({queued.Id})");
                var result = await provider.GetRequiredService<PipelineRunner>().RunAsync(queued.Id, CancellationToken.None, lease, Console.WriteLine, ct);
                using var s = stores.Open();
                foreach (var job in s.Query<JobExecution>().Where(j => j.ExecutionId == result.Id).OrderBy(j => j.Order).ToList())
                    Console.WriteLine($"  {job.State,-19} {job.Stage}/{job.Name}{(job.Error is null ? "" : "  - " + job.Error)}");
                foreach (var a in s.Query<PipelineArtifact>().Where(a => a.ExecutionId == result.Id).ToList())
                    Console.WriteLine($"  artifact {a.Id}  {a.Name}  {a.Size} bytes  sha256 {a.Sha256}");
                Console.WriteLine($"{result.State}{(result.Error is null ? "" : ": " + result.Error)}");
                return result.State switch { PipelineState.Passed => 0, PipelineState.Failed => 1, PipelineState.Cancelled => 5, _ => 3 };
            }
            case "history":
            {
                var pipeline = pipelines.Find(Arg(2));
                using var s = stores.Open();
                foreach (var e in s.Query<PipelineExecution>().Where(e => e.PipelineId == pipeline.Id).OrderByDescending(e => e.Number).Take(100).ToList())
                    Console.WriteLine($"#{e.Number,-5} {e.Id}  {e.QueuedAt.ToLocalTime():yyyy-MM-dd HH:mm}  {e.Trigger,-8} {e.State,-19} {e.DurationMs / 1000,8:F1}s");
                return 0;
            }
            case "cancel":
                Console.WriteLine(pipelines.Cancel(Guid.Parse(Arg(2))) ? "Cancellation requested." : "That run has already finished.");
                return 0;
            case "check":
            {
                var queued = await provider.GetRequiredService<TriggerService>().CheckAsync(pipelines.Find(Arg(2)).Id, ct);
                foreach (var e in queued) Console.WriteLine($"Queued run #{e.Number} ({e.Trigger}). A running 'testforge serve' executes it.");
                return 0;
            }
            case "hooks":
            {
                var pipeline = pipelines.Find(Arg(2));
                var project = projects.Get(pipeline.ProjectId);
                var hooks = provider.GetRequiredService<GitHooks>();
                if (Arg(3) == "install" && !project.Trusted) throw new InvalidOperationException("Trust the project before installing hooks into it.");
                var state = Arg(3) switch
                {
                    "status" => await hooks.Status(project.RootPath, ct),
                    "install" => await hooks.Install(project.RootPath, pipeline.Id, ct),
                    "remove" => await hooks.Remove(project.RootPath, pipeline.Id, ct),
                    _ => throw new ArgumentException("Use status, install or remove.")
                };
                Console.WriteLine(!state.Repository ? "Not a git repository." : $"Installed: {(state.Installed.Count == 0 ? "none" : string.Join(", ", state.Installed))}. Preserved originals: {(state.Preserved.Count == 0 ? "none" : string.Join(", ", state.Preserved))}.");
                return 0;
            }
            default:
                throw new ArgumentException($"Unknown command '{string.Join(' ', raw)}'. Run 'testforge help'.");
        }
    }
}
