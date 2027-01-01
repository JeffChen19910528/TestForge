using TestForge.Domain;

namespace TestForge.Adapters;

public record ProcessSpec(string FileName, IReadOnlyList<string> Arguments, string WorkingDirectory)
{
    public IReadOnlyDictionary<string, string> Environment { get; init; } = new Dictionary<string, string>();
    public TimeSpan Timeout { get; init; } = TimeSpan.FromMinutes(10);
    public int MaxOutputChars { get; init; } = 2_000_000;
    public int? MaxMemoryMb { get; init; }
    public Action<string>? OnLine { get; init; }
}

public record ProcessResult(int ExitCode, string StdOut, string StdErr, bool TimedOut, bool Cancelled, TimeSpan Duration, string? StartError = null)
{
    public bool Started => StartError is null;
    /// <summary>The process tree was terminated because it used more than its memory limit.</summary>
    public bool MemoryExceeded { get; init; }
    /// <summary>Highest sampled resident memory of the process tree; 0 if it ended before the first sample.</summary>
    public long PeakMemoryBytes { get; init; }
}

public interface IProcessRunner
{
    Task<ProcessResult> RunAsync(ProcessSpec spec, CancellationToken ct);
    /// <summary>Starts a long-running helper (such as the service under test). Disposing kills its process tree.</summary>
    IAsyncDisposable Start(ProcessSpec spec);
}

public record DiscoveredTest(string Key, string Name, string Suite, TestCategory Category, string CategoryReason, string? SourceFile, int? SourceLine);

public record NormalizedResult
{
    public required string Key { get; init; }
    public required string Name { get; init; }
    public string Suite { get; init; } = "";
    public required TestStatus Status { get; init; }
    public double DurationMs { get; init; }
    public string? ErrorMessage { get; init; }
    public string? ExceptionType { get; init; }
    public string? StackTrace { get; init; }
    public string? StdOut { get; init; }
    public string? StdErr { get; init; }
    public string? SourceFile { get; init; }
    public int? SourceLine { get; init; }
}

public record FileCoverage(string File, int LinesCovered, int LinesTotal, int BranchesCovered, int BranchesTotal, int MethodsCovered, int MethodsTotal, List<int> UncoveredLines)
{
    /// <summary>Null when the coverage tool reports no class information; never derived from line numbers.</summary>
    public List<ClassCoverage>? Classes { get; init; }
}

public class AdapterRunResult
{
    public List<NormalizedResult> Results { get; } = [];
    /// <summary>Null means coverage was not measured, which is different from zero coverage.</summary>
    public List<FileCoverage>? Coverage { get; set; }
    public List<string> Warnings { get; } = [];
    /// <summary>Set when the target as a whole could not be run (missing tool, build failure, crash).</summary>
    public string? InfrastructureError { get; set; }
    public bool TimedOut { get; set; }
}

public class RunContext
{
    public required string ProjectRoot { get; init; }
    public required TestTarget Target { get; init; }
    public required ProjectSettings Settings { get; init; }
    /// <summary>Directory for reports and artifacts of this target. Outside the user's source tree.</summary>
    public required string OutputDirectory { get; init; }
    /// <summary>Scratch directory, deleted after the run.</summary>
    public required string WorkDirectory { get; init; }
    public required IProcessRunner Processes { get; init; }
    public required Action<string> Log { get; init; }
    /// <summary>Test keys to run; null runs everything in the target.</summary>
    public IReadOnlyList<string>? Selection { get; init; }
    public IReadOnlyDictionary<string, string> Environment { get; init; } = new Dictionary<string, string>();
    /// <summary>Variables and secrets of the selected profile, for {{name}} substitution.</summary>
    public IReadOnlyDictionary<string, string> Variables { get; init; } = new Dictionary<string, string>();
    public IReadOnlyList<string> AllowedHosts { get; init; } = [];
    public bool IsProduction { get; init; }
    /// <summary>Saved API suites or browser workflows (name, JSON) for adapters that use them.</summary>
    public IReadOnlyList<(string Name, string Json)> Definitions { get; init; } = [];

    public string TargetDirectory
    {
        get
        {
            var full = Path.GetFullPath(Path.Combine(ProjectRoot, Target.Path));
            return Directory.Exists(full) ? full : Path.GetDirectoryName(full)!;
        }
    }

    public ProcessSpec Spec(string file, IReadOnlyList<string> args, string? cwd = null, IReadOnlyDictionary<string, string>? extra = null)
    {
        var env = new Dictionary<string, string>(Environment);
        foreach (var kv in extra ?? new Dictionary<string, string>()) env[kv.Key] = kv.Value;
        return new ProcessSpec(file, args, cwd ?? TargetDirectory)
        {
            Environment = env,
            Timeout = TimeSpan.FromSeconds(Math.Max(1, Settings.TimeoutSeconds)),
            MaxMemoryMb = Settings.MaxMemoryMb,
            OnLine = Log
        };
    }
}

public interface ITestAdapter
{
    string Framework { get; }
    /// <summary>Static, read-only test discovery. Must not execute anything from the project.</summary>
    Task<IReadOnlyList<DiscoveredTest>> DiscoverAsync(string projectRoot, TestTarget target, IReadOnlyList<(string Name, string Json)> definitions, CancellationToken ct);
    Task<AdapterRunResult> RunAsync(RunContext context, CancellationToken ct);
}
