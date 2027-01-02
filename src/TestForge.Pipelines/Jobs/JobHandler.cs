using TestForge.Adapters;
using TestForge.Application;
using TestForge.Domain;

namespace TestForge.Pipelines;

public record JobOutcome(PipelineState State, int? ExitCode = null, string? Error = null, Guid? TestExecutionId = null);

public record JobContext(Project Project, PipelineExecution Execution, JobExecution Record, JobDefinition Job, string Workspace, string Scripts,
    Dictionary<string, string> Environment, Dictionary<string, string> Variables, TimeSpan Timeout, Action<string> Log);

/// <summary>
/// One job type of a pipeline. A new type is a class implementing this, registered in the composition root.
/// </summary>
public interface IJobHandler
{
    string Type { get; }
    Task<JobOutcome> RunAsync(JobContext c, CancellationToken ct);
}

/// <summary>Runs the processes of a job inside its workspace, within its limits.</summary>
public sealed class JobShell(IProcessRunner processes, ResourceGate gate)
{
    public string WorkingDirectory(JobContext c)
    {
        var directory = Path.GetFullPath(Path.Combine(c.Workspace, Variables.Expand(c.Job.WorkingDirectory ?? ".", c.Variables)));
        if (directory != Path.GetFullPath(c.Workspace) && !Paths.IsInside(c.Workspace, directory)) throw new InvalidOperationException("workingDirectory is outside the workspace.");
        if (!Directory.Exists(directory)) throw new InvalidOperationException($"workingDirectory '{c.Job.WorkingDirectory}' does not exist.");
        return directory;
    }

    public async Task<JobOutcome> RunAsync(JobContext c, string file, IReadOnlyList<string> arguments, CancellationToken ct)
    {
        using var slot = await gate.AcquireAsync(ct);
        var result = await processes.RunAsync(new ProcessSpec(file, arguments, WorkingDirectory(c))
        {
            Environment = c.Environment, Timeout = c.Timeout, MaxMemoryMb = c.Job.MaxMemoryMb ?? c.Project.Settings.MaxMemoryMb, OnLine = c.Log
        }, ct);
        if (!result.Started) return new(PipelineState.InfrastructureError, Error: result.StartError);
        if (result.Cancelled) return new(PipelineState.Cancelled);
        if (result.MemoryExceeded) return new(PipelineState.Failed, result.ExitCode, $"The memory limit was exceeded (peak {result.PeakMemoryBytes / 1_048_576} MB).");
        if (result.TimedOut) return new(PipelineState.TimedOut, Error: $"Timed out after {c.Timeout.TotalSeconds:F0} s.");
        return result.ExitCode == 0 ? new(PipelineState.Passed, 0) : new(PipelineState.Failed, result.ExitCode, $"Exit code {result.ExitCode}.");
    }
}
