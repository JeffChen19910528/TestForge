namespace TestForge.Domain;

public class Project
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "";
    public string RootPath { get; set; } = "";
    /// <summary>Set by the user. Nothing from this project is executed until it is true.</summary>
    public bool Trusted { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? LastScannedAt { get; set; }
    public ScanResult Scan { get; set; } = new();
    public ProjectSettings Settings { get; set; } = new();
}

public class ScanResult
{
    public List<string> Languages { get; set; } = [];
    public List<TestTarget> Targets { get; set; } = [];
    public List<string> ProjectFiles { get; set; } = [];
    public List<string> Dependencies { get; set; } = [];
    public List<string> EntryPoints { get; set; } = [];
    public List<string> ApiSpecifications { get; set; } = [];
    public List<string> CoverageConfigurations { get; set; } = [];
    public List<string> MissingDependencies { get; set; } = [];
    public List<string> Warnings { get; set; } = [];
}

/// <summary>One runnable unit: a framework applied to a directory or project file.</summary>
public class TestTarget
{
    public string Framework { get; set; } = "";
    /// <summary>Path relative to the project root (a .csproj, or a directory; "." is the root).</summary>
    public string Path { get; set; } = ".";
    public string Command { get; set; } = "";
}

public class ProjectSettings
{
    public int TimeoutSeconds { get; set; } = 600;
    public int? MaxMemoryMb { get; set; }
    public int RetryCount { get; set; }
    public int MaxParallelTargets { get; set; } = 1;
    public bool CollectCoverage { get; set; } = true;
    public string? PythonPath { get; set; }
    public Guid? EnvironmentProfileId { get; set; }
    public List<string> DisabledFrameworks { get; set; } = [];
    public List<TestCategory> CategoryOrder { get; set; } =
        [TestCategory.Unit, TestCategory.Component, TestCategory.Service, TestCategory.Api, TestCategory.Integration, TestCategory.E2E];
    /// <summary>Extra environment variables passed to test processes.</summary>
    public Dictionary<string, string> Environment { get; set; } = [];
    public QualityGatePolicy QualityGate { get; set; } = new();
}

public class QualityGatePolicy
{
    public int? MaxFailedTests { get; set; } = 0;
    public bool NoNewFailures { get; set; } = true;
    public bool NoNewSkipped { get; set; }
    public bool NoCriticalFailures { get; set; } = true;
    public double? MinLineCoverage { get; set; }
    public double? MinBranchCoverage { get; set; }
    public double? MaxDurationSeconds { get; set; }
}

public class TestCase
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid ProjectId { get; set; }
    /// <summary>Framework-native identifier, unique within (project, framework, target).</summary>
    public string Key { get; set; } = "";
    public string Name { get; set; } = "";
    public string Suite { get; set; } = "";
    public string Framework { get; set; } = "";
    public string Target { get; set; } = ".";
    public TestCategory Category { get; set; }
    /// <summary>Why this category was chosen; "manual" is never overwritten by discovery.</summary>
    public string CategoryReason { get; set; } = "";
    public bool Critical { get; set; }
    public string? SourceFile { get; set; }
    public int? SourceLine { get; set; }
    public TestStatus LastStatus { get; set; } = TestStatus.NotRun;
    public double? LastDurationMs { get; set; }
    public DateTimeOffset? LastRunAt { get; set; }
}

public class TestExecution
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid ProjectId { get; set; }
    public RunMode Mode { get; set; }
    public RunState State { get; set; } = RunState.Queued;
    public DateTimeOffset QueuedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? StartedAt { get; set; }
    public DateTimeOffset? EndedAt { get; set; }
    public RunRequest Request { get; set; } = new();
    /// <summary>Runs are directly comparable only when this matches.</summary>
    public string Fingerprint { get; set; } = "";
    public Dictionary<string, string> Environment { get; set; } = [];
    public int Total { get; set; }
    public int Passed { get; set; }
    public int Failed { get; set; }
    public int Skipped { get; set; }
    public int TimedOut { get; set; }
    public int Cancelled { get; set; }
    public int Errors { get; set; }
    public int NotRun { get; set; }
    public int Flaky { get; set; }
    public double? LineCoverage { get; set; }
    public double? BranchCoverage { get; set; }
    public GateStatus GateStatus { get; set; } = GateStatus.NotEvaluated;
    public List<GateRuleResult> GateRules { get; set; } = [];
    public List<string> Warnings { get; set; } = [];
    /// <summary>Pinned executions are never removed by cleanup.</summary>
    public bool Pinned { get; set; }
    public bool IsFullRun => Mode is RunMode.All or RunMode.Regression;
    public double DurationMs => StartedAt is { } s && EndedAt is { } e ? (e - s).TotalMilliseconds : 0;
}

public class RunRequest
{
    public RunMode Mode { get; set; } = RunMode.All;
    public List<TestCategory> Categories { get; set; } = [];
    public List<Guid> TestIds { get; set; } = [];
}

public record GateRuleResult(string Rule, GateStatus Status, string Detail);

public class TestExecutionItem
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid ExecutionId { get; set; }
    public Guid ProjectId { get; set; }
    public Guid? TestId { get; set; }
    public string Key { get; set; } = "";
    public string Name { get; set; } = "";
    public string Suite { get; set; } = "";
    public string Framework { get; set; } = "";
    public string Target { get; set; } = ".";
    public TestCategory Category { get; set; }
    public bool Critical { get; set; }
    public TestStatus Status { get; set; }
    public DateTimeOffset StartedAt { get; set; }
    public DateTimeOffset EndedAt { get; set; }
    public double DurationMs { get; set; }
    public string? ErrorMessage { get; set; }
    public string? ExceptionType { get; set; }
    public string? StackTrace { get; set; }
    public string? StdOut { get; set; }
    public string? StdErr { get; set; }
    public string? SourceFile { get; set; }
    public int? SourceLine { get; set; }
    public int RetryCount { get; set; }
    public bool Flaky { get; set; }
    public List<TestAttempt> Attempts { get; set; } = [];
}

public class TestAttempt
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid ItemId { get; set; }
    public int Number { get; set; }
    public TestStatus Status { get; set; }
    public double DurationMs { get; set; }
    public string? ErrorMessage { get; set; }
}

public class CoverageResult
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid ExecutionId { get; set; }
    public string Framework { get; set; } = "";
    public string File { get; set; } = "";
    public string Module { get; set; } = "";
    public int LinesCovered { get; set; }
    public int LinesTotal { get; set; }
    public int BranchesCovered { get; set; }
    public int BranchesTotal { get; set; }
    public int MethodsCovered { get; set; }
    public int MethodsTotal { get; set; }
    public List<int> UncoveredLines { get; set; } = [];
    /// <summary>Null when the framework's coverage data has no class information.</summary>
    public List<ClassCoverage>? Classes { get; set; }
}

public record ClassCoverage(string Name, int LinesCovered, int LinesTotal);

public class ExecutionArtifact
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid ExecutionId { get; set; }
    public string Kind { get; set; } = "";
    public string Name { get; set; } = "";
    /// <summary>Relative to the execution's artifact directory.</summary>
    public string RelativePath { get; set; } = "";
    public long Size { get; set; }
}

public class EnvironmentProfile
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "";
    public bool IsProduction { get; set; }
    /// <summary>Hosts other than loopback that API and browser tests may contact.</summary>
    public List<string> AllowedHosts { get; set; } = [];
    public Dictionary<string, string> Variables { get; set; } = [];
    /// <summary>Values are encrypted at rest.</summary>
    public Dictionary<string, string> Secrets { get; set; } = [];
}

/// <summary>A named test definition stored with a project rather than in its source tree.</summary>
public interface IDefinition
{
    Guid Id { get; set; }
    Guid ProjectId { get; set; }
    string Name { get; set; }
    string Definition { get; set; }
}

public class ApiSuite : IDefinition
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid ProjectId { get; set; }
    public string Name { get; set; } = "";
    public string Definition { get; set; } = "{}";
}

public class Workflow : IDefinition
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid ProjectId { get; set; }
    public string Name { get; set; } = "";
    public string Definition { get; set; } = "{}";
}

public class AppSettings
{
    public int Id { get; set; } = 1;
    public int MaxParallelExecutions { get; set; } = 2;
    public int ArtifactRetentionDays { get; set; } = 30;
    public int LogRetentionDays { get; set; } = 30;
    public int FlakyWindow { get; set; } = 10;
    /// <summary>Execution records older than this are removed by cleanup; 0 keeps them forever.</summary>
    public int RecordRetentionDays { get; set; }
    public int KeepLatestPerProject { get; set; } = 5;
    /// <summary>Applied when a project sets no memory limit of its own.</summary>
    public int? DefaultMaxMemoryMb { get; set; }
    public int MinFreeSpaceMb { get; set; } = 500;
    public int MaxParallelPipelines { get; set; } = 2;
    public int MaxParallelJobs { get; set; } = 4;
}

public class CleanupRun
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public DateTimeOffset At { get; set; } = DateTimeOffset.UtcNow;
    public string Trigger { get; set; } = "";
    public int Executions { get; set; }
    public int Files { get; set; }
    public long Bytes { get; set; }
    public List<string> Details { get; set; } = [];
}

public enum PipelineState { Queued, Starting, Running, Passed, Failed, Cancelled, TimedOut, InfrastructureError, Skipped, Interrupted }

public class Pipeline
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid ProjectId { get; set; }
    public string Name { get; set; } = "";
    /// <summary>Stages, jobs and triggers are defined here; executions keep their own copy.</summary>
    public string Yaml { get; set; } = "";
    public bool Enabled { get; set; } = true;
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public class PipelineExecution
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid PipelineId { get; set; }
    public Guid ProjectId { get; set; }
    public int Number { get; set; }
    public PipelineState State { get; set; } = PipelineState.Queued;
    public string Trigger { get; set; } = "manual";
    public string? Branch { get; set; }
    public string? Commit { get; set; }
    public string Version { get; set; } = "";
    public Dictionary<string, string> Parameters { get; set; } = [];
    /// <summary>The YAML exactly as it was when the run was queued.</summary>
    public string Definition { get; set; } = "";
    public bool CancelRequested { get; set; }
    public bool Pinned { get; set; }
    public DateTimeOffset QueuedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? StartedAt { get; set; }
    public DateTimeOffset? EndedAt { get; set; }
    public string? Error { get; set; }
    public double DurationMs => StartedAt is { } s && EndedAt is { } e ? (e - s).TotalMilliseconds : 0;
}

public class JobExecution
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid ExecutionId { get; set; }
    public string Stage { get; set; } = "";
    public string Name { get; set; } = "";
    public string Type { get; set; } = "";
    public int Order { get; set; }
    public List<string> Needs { get; set; } = [];
    public PipelineState State { get; set; } = PipelineState.Queued;
    public int Attempts { get; set; }
    public int? ExitCode { get; set; }
    public DateTimeOffset? StartedAt { get; set; }
    public DateTimeOffset? EndedAt { get; set; }
    public string? Error { get; set; }
    public Guid? TestExecutionId { get; set; }
    public bool AllowedFailure { get; set; }
    public double DurationMs => StartedAt is { } s && EndedAt is { } e ? (e - s).TotalMilliseconds : 0;
}

public class PipelineArtifact
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid PipelineId { get; set; }
    public Guid ExecutionId { get; set; }
    public Guid ProjectId { get; set; }
    public string Name { get; set; } = "";
    public string Type { get; set; } = "build";
    public string Version { get; set; } = "";
    public string Platform { get; set; } = "";
    /// <summary>Relative to the execution's artifact directory.</summary>
    public string RelativePath { get; set; } = "";
    public long Size { get; set; }
    public string Sha256 { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

/// <summary>What the triggers of one pipeline last saw, so that events run once and schedules survive restarts.</summary>
public class PipelineTriggerState
{
    public Guid Id { get; set; }
    public Dictionary<string, string> Refs { get; set; } = [];
    public string Files { get; set; } = "";
    public DateTimeOffset? FilesChangedAt { get; set; }
    public Dictionary<string, long> NextRuns { get; set; } = [];
    public string? WebhookSecret { get; set; }
}

public class DeploymentConfiguration
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid ProjectId { get; set; }
    public string Name { get; set; } = "";
    public string Target { get; set; } = "directory";
    public Dictionary<string, string> Settings { get; set; } = [];
    public bool IsProduction { get; set; }
    /// <summary>Lets a pipeline deploy to production without a per-run confirmation.</summary>
    public bool AllowAutomatic { get; set; }
    public Guid? EnvironmentProfileId { get; set; }
}

public class DeploymentExecution
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid ConfigurationId { get; set; }
    public Guid? PipelineExecutionId { get; set; }
    public Guid ArtifactId { get; set; }
    public PipelineState State { get; set; } = PipelineState.Running;
    public DateTimeOffset StartedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? EndedAt { get; set; }
    public bool RolledBack { get; set; }
    public string Log { get; set; } = "";
}
