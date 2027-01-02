using TestForge.Adapters;
using TestForge.Domain;

namespace TestForge.Pipelines;

/// <summary>One release being put onto a configured target.</summary>
/// <param name="Staging">The verified artifact, unpacked.</param>
/// <param name="Variables">Plain variables of the environment profile.</param>
public record DeploymentRun(DeploymentConfiguration Configuration, PipelineArtifact Artifact, string Staging,
    Dictionary<string, string> Variables, Dictionary<string, string> Secrets, Action<string> Log);

/// <summary>
/// One kind of place an artifact can be deployed to. A new kind is a class implementing this, registered in the
/// composition root; <see cref="DeploymentService"/> does not change.
/// </summary>
public interface IDeploymentTarget
{
    string Name { get; }
    /// <summary>Settings without which a configuration of this kind is invalid.</summary>
    string[] Required { get; }
    /// <summary>Adds to <paramref name="problems"/> why a deployment could not run now. Changes nothing.</summary>
    Task PreCheckAsync(DeploymentConfiguration configuration, List<string> problems, CancellationToken ct);
    Task DeployAsync(DeploymentRun run, CancellationToken ct);
}

/// <summary>The deployment failed and the previous release is running again.</summary>
internal sealed class RolledBackException(string message) : Exception(message);

internal static class DeploymentSteps
{
    public static bool RollsBack(DeploymentConfiguration c) => c.Settings.GetValueOrDefault("rollback", "true") != "false";

    public static async Task Run(this IProcessRunner processes, string file, string[] args, string directory, Action<string> log, CancellationToken ct,
        Dictionary<string, string>? environment = null, bool required = true)
    {
        var r = await processes.RunAsync(new ProcessSpec(file, args, directory)
        {
            Timeout = TimeSpan.FromMinutes(15), OnLine = log, Environment = environment ?? []
        }, ct);
        ct.ThrowIfCancellationRequested();
        if (required && (!r.Started || r.TimedOut || r.ExitCode != 0))
            throw new InvalidOperationException($"{Path.GetFileName(file)} {args.FirstOrDefault()} failed: {r.StartError ?? $"exit code {r.ExitCode}"}");
    }

    /// <summary>Reports a tool that a target needs but that does not answer.</summary>
    public static async Task Probe(this IProcessRunner processes, string file, string[] args, string directory, string what, List<string> problems, CancellationToken ct)
    {
        var r = await processes.RunAsync(new ProcessSpec(file, args, directory) { Timeout = TimeSpan.FromSeconds(30) }, ct);
        if (!r.Started || r.ExitCode != 0) problems.Add($"{what}: {r.StartError ?? (r.StdErr + r.StdOut).Trim()}");
    }

    public static async Task HealthCheck(DeploymentConfiguration c, Action<string> log, CancellationToken ct)
    {
        if (c.Settings.GetValueOrDefault("healthUrl") is not { Length: > 0 } url) return;
        var seconds = int.TryParse(c.Settings.GetValueOrDefault("healthTimeoutSeconds"), out var t) ? Math.Clamp(t, 1, 600) : 30;
        using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(5) };
        var deadline = DateTimeOffset.UtcNow.AddSeconds(seconds);
        var last = "no response";
        while (DateTimeOffset.UtcNow < deadline)
        {
            try
            {
                using var response = await http.GetAsync(url, ct);
                if (response.IsSuccessStatusCode) { log($"Health check passed: {url} answered {(int)response.StatusCode}."); return; }
                last = $"status {(int)response.StatusCode}";
            }
            catch (Exception e) when (e is HttpRequestException || (e is TaskCanceledException && !ct.IsCancellationRequested)) { last = e.Message; }
            await Task.Delay(500, ct);
        }
        throw new InvalidOperationException($"Health check failed after {seconds} s: {last}");
    }
}
