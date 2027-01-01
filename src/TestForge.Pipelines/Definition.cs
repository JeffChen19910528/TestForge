using System.Text.RegularExpressions;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace TestForge.Pipelines;

public class PipelineDefinition
{
    public string Name { get; set; } = "";
    public int Version { get; set; } = 1;
    public string? ReleaseVersion { get; set; }
    public List<ParameterDefinition> Parameters { get; set; } = [];
    public Dictionary<string, string> Env { get; set; } = [];
    /// <summary>Name of an environment profile whose variables and secrets every job receives.</summary>
    public string? Profile { get; set; }
    /// <summary>copy (default) or commit (a clean checkout of the triggering commit). The project tree is never built in.</summary>
    public string Workspace { get; set; } = "copy";
    public TriggerDefinition Triggers { get; set; } = new();
    public ConcurrencyDefinition Concurrency { get; set; } = new();
    public List<StageDefinition> Stages { get; set; } = [];
}

public class ParameterDefinition
{
    public string Name { get; set; } = "";
    public string Default { get; set; } = "";
    public bool Required { get; set; }
    public string? Description { get; set; }
}

public class TriggerDefinition
{
    public bool Manual { get; set; } = true;
    public RefTrigger? Commit { get; set; }
    public RefTrigger? Branch { get; set; }
    public RefTrigger? Push { get; set; }
    public FileTrigger? Files { get; set; }
    public List<ScheduleTrigger> Schedule { get; set; } = [];
    public bool Webhook { get; set; }
}

public class RefTrigger { public List<string> Branches { get; set; } = []; }
public class FileTrigger { public List<string> Paths { get; set; } = []; public int DebounceSeconds { get; set; } = 5; }
public class ScheduleTrigger { public string? Cron { get; set; } public int? EveryMinutes { get; set; } }
public class ConcurrencyDefinition { public int? MaxParallelJobs { get; set; } }

public class StageDefinition
{
    public string Name { get; set; } = "";
    /// <summary>Absent: after the previous stage. Empty list: starts immediately.</summary>
    [YamlMember(DefaultValuesHandling = DefaultValuesHandling.OmitNull)]
    public List<string>? DependsOn { get; set; }
    /// <summary>Jobs of a parallel stage run side by side; otherwise in the order written.</summary>
    public bool Parallel { get; set; }
    public string? If { get; set; }
    public List<JobDefinition> Jobs { get; set; } = [];
}

public class JobDefinition
{
    public string Name { get; set; } = "";
    public string Type { get; set; } = "command";
    public List<string> Needs { get; set; } = [];
    public string? If { get; set; }
    public Dictionary<string, string> Env { get; set; } = [];
    public string? WorkingDirectory { get; set; }
    public int? TimeoutSeconds { get; set; }
    public int? MaxMemoryMb { get; set; }
    public int Retry { get; set; }
    public bool ContinueOnError { get; set; }
    // command
    public string? Command { get; set; }
    public string? Shell { get; set; }
    // test
    public string? Category { get; set; }
    public List<string> Categories { get; set; } = [];
    public string? Mode { get; set; }
    // dotnet / python / node
    public string? Action { get; set; }
    public string? Project { get; set; }
    public string? Configuration { get; set; }
    public string? Runtime { get; set; }
    public bool? SelfContained { get; set; }
    public List<string> Args { get; set; } = [];
    public List<ArtifactDefinition> Artifacts { get; set; } = [];
    // deploy
    public string? Target { get; set; }
    public string? Artifact { get; set; }
    // quality
    public GateDefinition? Gate { get; set; }
}

public class ArtifactDefinition
{
    public string Path { get; set; } = "";
    public string? Name { get; set; }
    public string Type { get; set; } = "build";
}

public class GateDefinition
{
    public int? MaxFailedTests { get; set; }
    public double? MinLineCoverage { get; set; }
    public double? MinBranchCoverage { get; set; }
    public bool NoNewFailures { get; set; }
}

public record PipelineProblem(string Message, int? Line = null);

public class PipelineInvalidException(IReadOnlyList<PipelineProblem> problems)
    : ArgumentException("The pipeline is not valid: " + string.Join(" ", problems.Select(p => (p.Line is { } l ? $"line {l}: " : "") + p.Message)))
{
    public IReadOnlyList<PipelineProblem> Problems { get; } = problems;
}

/// <summary>One job in the dependency graph, identified as "Stage/Job".</summary>
public record JobNode(string Id, StageDefinition Stage, JobDefinition Job, List<string> Needs, int Order);

public static partial class PipelineParser
{
    public static readonly string[] JobTypes = ["command", "test", "dotnet", "python", "node", "quality", "deploy", "artifact"];
    private static readonly Dictionary<string, string[]> Actions = new()
    {
        ["dotnet"] = ["restore", "build", "publish", "pack"],
        ["python"] = ["install", "wheel"],
        ["node"] = ["install", "build", "test", "pack", "run"]
    };

    private static readonly IDeserializer Reader = new DeserializerBuilder().WithNamingConvention(CamelCaseNamingConvention.Instance).Build();
    private static readonly ISerializer Writer = new SerializerBuilder().WithNamingConvention(CamelCaseNamingConvention.Instance)
        .ConfigureDefaultValuesHandling(DefaultValuesHandling.OmitNull | DefaultValuesHandling.OmitEmptyCollections).Build();

    [GeneratedRegex(@"^[\p{L}\p{N}][\p{L}\p{N} ._-]{0,63}$")] private static partial Regex NameRule();
    [GeneratedRegex("^[A-Za-z_][A-Za-z0-9_]{0,63}$")] private static partial Regex VariableRule();

    public static string Serialize(PipelineDefinition definition) => Writer.Serialize(definition);

    /// <summary>Parses and validates; throws <see cref="PipelineInvalidException"/> listing every problem found.</summary>
    public static PipelineDefinition Parse(string yaml)
    {
        if (yaml.Length > 500_000) throw new PipelineInvalidException([new("The definition is larger than 500 KB.")]);
        PipelineDefinition definition;
        try { definition = Reader.Deserialize<PipelineDefinition>(yaml) ?? throw new PipelineInvalidException([new("The definition is empty.")]); }
        catch (YamlDotNet.Core.YamlException e)
        {
            throw new PipelineInvalidException([new(e.InnerException?.Message ?? e.Message, (int)e.Start.Line)]);
        }
        var problems = Validate(definition);
        if (problems.Count > 0) throw new PipelineInvalidException(problems);
        return definition;
    }

    public static List<PipelineProblem> Validate(PipelineDefinition d)
    {
        var problems = new List<PipelineProblem>();
        void Bad(string message) => problems.Add(new(message));
        void Name(string? value, string what) { if (value is null || !NameRule().IsMatch(value)) Bad($"{what} '{value}' must be 1-64 letters, digits, spaces, '.', '_' or '-'."); }
        void Variables(IEnumerable<string> keys, string where) { foreach (var k in keys) if (!VariableRule().IsMatch(k)) Bad($"{where}: '{k}' is not a valid variable name."); }
        void Condition(string? text, string where)
        {
            if (text is null) return;
            try { Pipelines.Condition.Evaluate(text, new ConditionContext(false, false, null, new Dictionary<string, string>(), new Dictionary<string, string>())); }
            catch (FormatException e) { Bad($"{where}: condition '{text}': {e.Message}"); }
        }

        Name(d.Name, "Pipeline name");
        if (d.Version != 1) Bad("Only schema version 1 is supported.");
        if (d.Workspace is not ("copy" or "commit")) Bad("workspace must be copy or commit.");
        Variables(d.Env.Keys, "env");
        Variables(d.Parameters.Select(p => p.Name), "parameters");
        if (d.Concurrency.MaxParallelJobs is < 1 or > 32) Bad("concurrency.maxParallelJobs must be between 1 and 32.");
        foreach (var s in d.Triggers.Schedule)
        {
            if ((s.Cron is null) == (s.EveryMinutes is null)) Bad("A schedule needs exactly one of cron or everyMinutes.");
            else if (s.EveryMinutes is < 1) Bad("everyMinutes must be at least 1.");
            else if (s.Cron is not null && !CronSchedule.TryParse(s.Cron, out _)) Bad($"'{s.Cron}' is not a five-field cron expression.");
        }
        if (d.Triggers.Files is { } files)
        {
            if (files.Paths.Count == 0) Bad("triggers.files needs at least one path pattern.");
            if (files.Paths.Any(p => Path.IsPathRooted(p) || p.Split('/', '\\').Contains(".."))) Bad("File trigger paths must be relative to the project.");
        }
        if (d.Stages.Count == 0) Bad("At least one stage is required.");
        if (d.Stages.Count > 50 || d.Stages.Sum(s => s.Jobs.Count) > 200) Bad("A pipeline is limited to 50 stages and 200 jobs.");

        var stages = new HashSet<string>();
        var ids = new HashSet<string>();
        foreach (var stage in d.Stages)
        {
            Name(stage.Name, "Stage name");
            if (!stages.Add(stage.Name)) Bad($"Stage '{stage.Name}' is declared twice.");
            if (stage.Jobs.Count == 0) Bad($"Stage '{stage.Name}' has no jobs.");
            Condition(stage.If, $"Stage '{stage.Name}'");
            foreach (var job in stage.Jobs)
            {
                var where = $"Job '{stage.Name}/{job.Name}'";
                Name(job.Name, "Job name");
                if (!ids.Add($"{stage.Name}/{job.Name}")) Bad($"{where} is declared twice.");
                Variables(job.Env.Keys, where);
                Condition(job.If, where);
                if (job.TimeoutSeconds is < 1) Bad($"{where}: timeoutSeconds must be positive.");
                if (job.Retry is < 0 or > 10) Bad($"{where}: retry must be between 0 and 10.");
                if (job.WorkingDirectory is { } wd && (Path.IsPathRooted(wd) || wd.Split('/', '\\').Contains(".."))) Bad($"{where}: workingDirectory must be inside the workspace.");
                foreach (var a in job.Artifacts)
                    if (a.Path.Length == 0 || Path.IsPathRooted(a.Path) || a.Path.Split('/', '\\').Contains("..")) Bad($"{where}: artifact path '{a.Path}' must be inside the workspace.");
                switch (job.Type)
                {
                    case "command":
                        if (string.IsNullOrWhiteSpace(job.Command)) Bad($"{where}: a command job needs 'command'.");
                        if (job.Shell is not (null or "auto" or "powershell" or "pwsh" or "bash")) Bad($"{where}: shell must be auto, powershell, pwsh or bash.");
                        break;
                    case "test":
                        foreach (var c in job.Categories.Append(job.Category).Where(c => c is not null))
                            if (Adapters.Classifier.FromWord(c!) is null) Bad($"{where}: unknown test category '{c}'.");
                        if (job.Mode is not (null or "all" or "failed" or "regression")) Bad($"{where}: mode must be all, failed or regression.");
                        break;
                    case "dotnet" or "python" or "node":
                        if (job.Action is null || !Actions[job.Type].Contains(job.Action)) Bad($"{where}: action must be one of {string.Join(", ", Actions[job.Type])}.");
                        if (job.Type == "node" && job.Action == "run" && job.Args.Count == 0) Bad($"{where}: 'run' needs the script name in args.");
                        break;
                    case "deploy":
                        if (string.IsNullOrWhiteSpace(job.Target) || string.IsNullOrWhiteSpace(job.Artifact)) Bad($"{where}: a deploy job needs 'target' and 'artifact'.");
                        break;
                    case "artifact":
                        if (job.Artifacts.Count == 0) Bad($"{where}: an artifact job needs 'artifacts'.");
                        break;
                    case "quality":
                        if (job.Gate is null) Bad($"{where}: a quality job needs 'gate'.");
                        break;
                    default:
                        Bad($"{where}: unknown type '{job.Type}'. Use {string.Join(", ", JobTypes)}.");
                        break;
                }
            }
        }
        foreach (var stage in d.Stages)
            foreach (var dependency in stage.DependsOn ?? [])
                if (!stages.Contains(dependency)) Bad($"Stage '{stage.Name}' depends on unknown stage '{dependency}'.");
        if (problems.Count > 0) return problems;

        var nodes = Graph(d, Bad);
        if (problems.Count == 0) Order(nodes, Bad);
        return problems;
    }

    /// <summary>Builds the job dependency graph. "needs" names a job of the same stage, or "Stage/Job".</summary>
    public static List<JobNode> Graph(PipelineDefinition d, Action<string>? bad = null)
    {
        var nodes = new List<JobNode>();
        var byStage = d.Stages.ToDictionary(s => s.Name, s => s.Jobs.Select(j => $"{s.Name}/{j.Name}").ToList());
        string? previousStage = null;
        var order = 0;
        foreach (var stage in d.Stages)
        {
            var stageNeeds = (stage.DependsOn ?? (previousStage is null ? [] : [previousStage])).SelectMany(s => byStage[s]).ToList();
            string? previousJob = null;
            foreach (var job in stage.Jobs)
            {
                var id = $"{stage.Name}/{job.Name}";
                var needs = new List<string>(stageNeeds);
                if (!stage.Parallel && previousJob is not null) needs.Add(previousJob);
                foreach (var n in job.Needs)
                {
                    var full = n.Contains('/') ? n : $"{stage.Name}/{n}";
                    if (!byStage.Values.Any(jobs => jobs.Contains(full))) bad?.Invoke($"Job '{id}' needs unknown job '{n}'.");
                    else needs.Add(full);
                }
                nodes.Add(new JobNode(id, stage, job, needs.Distinct().ToList(), order++));
                previousJob = id;
            }
            previousStage = stage.Name;
        }
        return nodes;
    }

    /// <summary>Groups jobs into waves that could run together; reports a cycle through <paramref name="bad"/>.</summary>
    public static List<List<string>> Order(List<JobNode> nodes, Action<string>? bad = null)
    {
        var waves = new List<List<string>>();
        var done = new HashSet<string>();
        while (done.Count < nodes.Count)
        {
            var wave = nodes.Where(n => !done.Contains(n.Id) && n.Needs.All(done.Contains)).Select(n => n.Id).ToList();
            if (wave.Count == 0)
            {
                // Follow unmet dependencies until one repeats: that loop is the cycle to show.
                var path = new List<string> { nodes.First(n => !done.Contains(n.Id)).Id };
                while (true)
                {
                    var next = nodes.First(n => n.Id == path[^1]).Needs.First(x => !done.Contains(x));
                    var seen = path.IndexOf(next);
                    path.Add(next);
                    if (seen >= 0) { bad?.Invoke("Circular dependency: " + string.Join(" -> ", path.Skip(seen))); return waves; }
                }
            }
            waves.Add(wave);
            done.UnionWith(wave);
        }
        return waves;
    }
}
