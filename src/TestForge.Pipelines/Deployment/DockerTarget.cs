using System.Text.RegularExpressions;
using TestForge.Adapters;
using TestForge.Application;
using TestForge.Domain;

namespace TestForge.Pipelines;

/// <summary>Builds an image from the artifact and replaces the container TestForge made for this configuration.</summary>
public sealed class DockerTarget(IProcessRunner processes, AppPaths paths) : IDeploymentTarget
{
    public string Name => "docker";
    public string[] Required => ["image", "containerName"];

    public Task PreCheckAsync(DeploymentConfiguration c, List<string> problems, CancellationToken ct) =>
        processes.Probe("docker", ["version", "--format", "{{.Server.Version}}"], paths.Root, "Docker is not available", problems, ct);

    public async Task DeployAsync(DeploymentRun run, CancellationToken ct)
    {
        var (c, artifact, staging, variables, secrets, log) = run;
        var name = c.Settings["containerName"];
        var image = $"{c.Settings["image"]}:{Regex.Replace(artifact.Version, "[^A-Za-z0-9_.-]", "-")}-{artifact.Id.ToString("N")[..8]}";
        var dockerfile = c.Settings.GetValueOrDefault("dockerfile", "Dockerfile");
        if (!File.Exists(Path.Combine(staging, dockerfile))) throw new InvalidOperationException($"The artifact does not contain '{dockerfile}'.");

        async Task<(string Label, string Image)?> Current()
        {
            var r = await processes.RunAsync(new ProcessSpec("docker",
                ["container", "inspect", "--format", "{{index .Config.Labels \"testforge.deployment\"}}|{{.Config.Image}}", name], staging), ct);
            if (r.ExitCode != 0) return null;
            var parts = r.StdOut.Trim().Split('|');
            return (parts[0], parts[^1]);
        }
        var previous = await Current();
        if (previous is { } p && p.Label != c.Id.ToString("N"))
            throw new InvalidOperationException($"A container named '{name}' exists and was not created by this deployment; it will not be removed.");

        await processes.Run("docker", ["build", "-t", image, "-f", dockerfile, "."], staging, log, ct);
        var environment = variables.Concat(secrets).ToDictionary(x => x.Key, x => x.Value);
        string[] RunArguments(string which) =>
        [
            "run", "-d", "--name", name, "--restart", "unless-stopped", "--label", $"testforge.deployment={c.Id:N}",
            .. c.Settings.GetValueOrDefault("ports", "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .SelectMany(port => new[] { "-p", port.Count(ch => ch == ':') == 2 ? port : "127.0.0.1:" + port }),
            // Values come from the client's environment, so that secrets never appear on a command line.
            .. environment.Keys.SelectMany(key => new[] { "-e", key }),
            which
        ];
        try
        {
            if (previous is not null) await processes.Run("docker", ["rm", "-f", name], staging, log, ct);
            await processes.Run("docker", RunArguments(image), staging, log, ct, environment);
            await DeploymentSteps.HealthCheck(c, log, ct);
            await Task.Delay(1000, ct);
            var state = await processes.RunAsync(new ProcessSpec("docker", ["container", "inspect", "--format", "{{.State.Running}} {{.State.Restarting}}", name], staging), ct);
            if (state.StdOut.Trim() != "true false") throw new InvalidOperationException("The container is not running.");
        }
        catch (Exception e) when (previous is not null && DeploymentSteps.RollsBack(c))
        {
            log($"Deployment failed: {e.Message} Restoring the previous container.");
            using var restore = new CancellationTokenSource(TimeSpan.FromMinutes(5));
            await processes.Run("docker", ["rm", "-f", name], staging, log, restore.Token, required: false);
            await processes.Run("docker", RunArguments(previous.Value.Image), staging, log, restore.Token, environment);
            throw new RolledBackException("The previous container was restored.");
        }
    }
}
