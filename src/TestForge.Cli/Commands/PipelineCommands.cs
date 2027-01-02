using TestForge.Application;
using TestForge.Domain;
using TestForge.Pipelines;

internal static class PipelineCommands
{
    public static async Task<int> Run(CliContext cli)
    {
        var arguments = cli.Arguments;
        var ct = cli.Cancellation;
        var pipelines = cli.Get<PipelineService>();
        var projects = cli.Get<ProjectService>();
        var queries = cli.Get<PipelineQueries>();

        switch (arguments.Arg(1))
        {
            case "list":
            {
                foreach (var p in queries.All()) Console.WriteLine($"{p.Id}  {(p.Enabled ? "enabled " : "disabled")}  {p.Name}");
                return 0;
            }
            case "validate":
            {
                var definition = PipelineParser.Parse(File.ReadAllText(arguments.Arg(2)));
                var waves = PipelineParser.Order(PipelineParser.Graph(definition));
                Console.WriteLine($"'{definition.Name}' is valid. Execution order:");
                for (var i = 0; i < waves.Count; i++) Console.WriteLine($"  {i + 1}. {string.Join(" | ", waves[i])}");
                return 0;
            }
            case "import":
            {
                var project = projects.Find(arguments.Arg(2));
                var yaml = File.ReadAllText(arguments.Arg(3));
                var name = PipelineParser.Parse(yaml).Name;
                var existing = queries.All().FirstOrDefault(p => p.ProjectId == project.Id && p.Name.Equals(name, StringComparison.OrdinalIgnoreCase))?.Id;
                var saved = pipelines.Save(existing, project.Id, yaml);
                Console.WriteLine($"{(existing is null ? "Created" : "Updated")} pipeline '{saved.Name}' ({saved.Id}).");
                return 0;
            }
            case "export":
            {
                var output = arguments.Option("--output");
                var yaml = pipelines.Find(arguments.Arg(2)).Yaml;
                if (output is null) Console.Write(yaml);
                else DiskErrors.WriteAtomically(output, yaml);
                return 0;
            }
            case "run":
            {
                var parameters = new Dictionary<string, string>();
                while (arguments.Option("--param") is { } pair)
                {
                    var cut = pair.IndexOf('=');
                    if (cut < 1) throw new ArgumentException("--param takes name=value.");
                    parameters[pair[..cut]] = pair[(cut + 1)..];
                }
                var pipeline = pipelines.Find(arguments.Arg(2));
                var paths = cli.Get<AppPaths>();
                FileStream? lease = null;
                // Holding the lock before the run is visible stops a running server from picking it up as well.
                var queued = pipelines.Queue(pipeline.Id, new RunPipeline(parameters), id => lease = paths.TryLock(id));
                Console.WriteLine($"Run #{queued.Number} ({queued.Id})");
                var result = await cli.Get<PipelineRunner>().RunAsync(queued.Id, CancellationToken.None, lease, Console.WriteLine, ct);
                var detail = queries.Run(result.Id);
                foreach (var job in detail.Jobs)
                    Console.WriteLine($"  {job.State,-19} {job.Stage}/{job.Name}{(job.Error is null ? "" : "  - " + job.Error)}");
                foreach (var a in detail.Artifacts)
                    Console.WriteLine($"  artifact {a.Id}  {a.Name}  {a.Size} bytes  sha256 {a.Sha256}");
                Console.WriteLine($"{result.State}{(result.Error is null ? "" : ": " + result.Error)}");
                return result.State switch { PipelineState.Passed => 0, PipelineState.Failed => 1, PipelineState.Cancelled => 5, _ => 3 };
            }
            case "history":
            {
                var pipeline = pipelines.Find(arguments.Arg(2));
                foreach (var e in queries.History(pipeline.Id))
                    Console.WriteLine($"#{e.Number,-5} {e.Id}  {e.QueuedAt.ToLocalTime():yyyy-MM-dd HH:mm}  {e.Trigger,-8} {e.State,-19} {e.DurationMs / 1000,8:F1}s");
                return 0;
            }
            case "cancel":
                Console.WriteLine(pipelines.Cancel(Guid.Parse(arguments.Arg(2))) ? "Cancellation requested." : "That run has already finished.");
                return 0;
            case "check":
            {
                var queued = await cli.Get<TriggerService>().CheckAsync(pipelines.Find(arguments.Arg(2)).Id, ct);
                foreach (var e in queued) Console.WriteLine($"Queued run #{e.Number} ({e.Trigger}). A running 'testforge serve' executes it.");
                return 0;
            }
            case "hooks":
            {
                var pipeline = pipelines.Find(arguments.Arg(2));
                var project = projects.Get(pipeline.ProjectId);
                var hooks = cli.Get<GitHooks>();
                if (arguments.Arg(3) == "install" && !project.Trusted) throw new InvalidOperationException("Trust the project before installing hooks into it.");
                var state = arguments.Arg(3) switch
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
                throw arguments.Unknown();
        }
    }

    public static async Task<int> Deploy(CliContext cli)
    {
        var confirm = cli.Arguments.Single("--confirm");
        var id = Guid.Parse(cli.Arguments.Arg(1));
        var deployments = cli.Get<DeploymentService>();
        var name = deployments.Get(id).Name;
        var result = await deployments.DeployAsync(id, Guid.Parse(cli.Arguments.Arg(2)), confirm == name, null, Console.WriteLine, cli.Cancellation);
        return result.State == PipelineState.Passed ? 0 : result.State == PipelineState.Cancelled ? 5 : 3;
    }
}
