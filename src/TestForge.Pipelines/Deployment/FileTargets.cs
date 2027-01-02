using System.Text;
using System.Text.Json;
using TestForge.Adapters;
using TestForge.Application;
using TestForge.Domain;

namespace TestForge.Pipelines;

/// <summary>The file that records which configuration deployed into a directory.</summary>
internal static class DeploymentMarker
{
    public static Guid? Owner(string directory)
    {
        try
        {
            using var json = JsonDocument.Parse(File.ReadAllText(Path.Combine(directory, DeploymentService.Marker)));
            return json.RootElement.GetProperty("configuration").GetGuid();
        }
        catch (Exception e) when (e is IOException or JsonException or KeyNotFoundException or InvalidOperationException or FormatException) { return null; }
    }

    /// <summary>Replaces the contents of <paramref name="target"/>; a null artifact restores a backup.</summary>
    public static void ReplaceContents(Guid configuration, PipelineArtifact? artifact, string from, string target)
    {
        Directory.CreateDirectory(target);
        // The marker goes first so that an interrupted deployment can still be repeated.
        var marker = Path.Combine(target, DeploymentService.Marker);
        File.WriteAllText(marker, JsonSerializer.Serialize(new { configuration, artifact = artifact?.Id, version = artifact?.Version, at = DateTimeOffset.UtcNow }));
        foreach (var entry in new DirectoryInfo(target).EnumerateFileSystemInfos().Where(e => e.Name != DeploymentService.Marker))
        {
            if (entry is DirectoryInfo d) Workspace.Delete(d.FullName);
            else entry.Delete();
        }
        var previousMarker = artifact is null ? Path.Combine(from, DeploymentService.Marker) : null;
        Workspace.Copy(from, target, CancellationToken.None);
        if (artifact is null && !File.Exists(previousMarker)) File.WriteAllText(marker, JsonSerializer.Serialize(new { configuration }));
    }
}

/// <summary>
/// Copies the release into a directory, keeping the previous one for rollback. Derived targets stop and start
/// whatever serves that directory.
/// </summary>
public abstract class FileDeploymentTarget(IProcessRunner processes, AppPaths paths) : IDeploymentTarget
{
    protected IProcessRunner Processes => processes;
    protected AppPaths Data => paths;

    public abstract string Name { get; }
    public abstract string[] Required { get; }

    public virtual Task PreCheckAsync(DeploymentConfiguration c, List<string> problems, CancellationToken ct)
    {
        var path = c.Settings["path"];
        if (Directory.Exists(path) && Directory.EnumerateFileSystemEntries(path).Any() && DeploymentMarker.Owner(path) != c.Id)
            problems.Add($"'{path}' is not empty and was not deployed by this configuration, so it will not be replaced.");
        return Task.CompletedTask;
    }

    /// <summary>Where the files go and what runs from them.</summary>
    protected record Site(DeploymentRun Run, string Target, string ServiceName, string Executable)
    {
        public DeploymentConfiguration Configuration => Run.Configuration;
    }

    protected virtual Task StopAsync(Site site, CancellationToken ct) => Task.CompletedTask;
    protected virtual Task StartAsync(Site site, CancellationToken ct) => Task.CompletedTask;
    /// <summary>Checked after the health check of a new release.</summary>
    protected virtual Task VerifyAsync(Site site, CancellationToken ct) => Task.CompletedTask;

    public async Task DeployAsync(DeploymentRun run, CancellationToken ct)
    {
        var c = run.Configuration;
        var target = Path.TrimEndingDirectorySeparator(Path.GetFullPath(c.Settings["path"]));
        var backup = Path.Combine(paths.DeploymentData, c.Id.ToString("N"), "previous");
        var hadPrevious = DeploymentMarker.Owner(target) == c.Id;
        var executable = c.Settings.GetValueOrDefault("executable") is { } relative ? Path.Combine(target, relative) : "";
        var site = new Site(run, target, c.Settings.GetValueOrDefault("serviceName") ?? "", executable);

        if (executable.Length > 0 && !File.Exists(Path.Combine(run.Staging, c.Settings["executable"])))
            throw new InvalidOperationException($"The artifact does not contain '{c.Settings["executable"]}'.");
        await StopAsync(site, ct);
        try
        {
            if (hadPrevious) { PipelineService.DeleteQuietly(backup); Workspace.Copy(target, backup, ct); }
            DeploymentMarker.ReplaceContents(c.Id, run.Artifact, run.Staging, target);
            run.Log($"Files copied to {target}.");
            await StartAsync(site, ct);
            await DeploymentSteps.HealthCheck(c, run.Log, ct);
            await VerifyAsync(site, ct);
        }
        catch (Exception e) when (hadPrevious && DeploymentSteps.RollsBack(c) && Directory.Exists(backup))
        {
            run.Log($"Deployment failed: {e.Message} Restoring the previous release.");
            using var restore = new CancellationTokenSource(TimeSpan.FromMinutes(5));
            await StopAsync(site, ct);
            DeploymentMarker.ReplaceContents(c.Id, null, backup, target);
            await StartAsync(site, ct);
            throw new RolledBackException("The previous release was restored.");
        }
    }

    protected void RequireAdministratorOnWindows(List<string> problems, out bool isWindows)
    {
        isWindows = OperatingSystem.IsWindows();
        if (!isWindows) problems.Add($"{Name} deployment needs Windows.");
        else if (!Environment.IsPrivilegedProcess) problems.Add($"{Name} deployment needs TestForge to run as administrator.");
    }
}

public sealed class DirectoryTarget(IProcessRunner processes, AppPaths paths) : FileDeploymentTarget(processes, paths)
{
    public override string Name => "directory";
    public override string[] Required => ["path"];
}

public sealed class IisTarget(IProcessRunner processes, AppPaths paths) : FileDeploymentTarget(processes, paths)
{
    public override string Name => "iis";
    public override string[] Required => ["path", "appPool"];

    private static string AppCmd => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "inetsrv", "appcmd.exe");

    public override async Task PreCheckAsync(DeploymentConfiguration c, List<string> problems, CancellationToken ct)
    {
        await base.PreCheckAsync(c, problems, ct);
        RequireAdministratorOnWindows(problems, out var windows);
        if (!windows) return;
        if (!File.Exists(AppCmd)) problems.Add("IIS is not installed (appcmd.exe was not found).");
        else await Processes.Probe(AppCmd, ["list", "apppool", $"/name:{c.Settings["appPool"]}"], Data.Root, "The application pool was not found", problems, ct);
    }

    protected override Task StopAsync(Site site, CancellationToken ct) =>
        Processes.Run(AppCmd, ["stop", "apppool", $"/apppool.name:{site.Configuration.Settings["appPool"]}"], site.Run.Staging, site.Run.Log, ct, required: false);

    protected override Task StartAsync(Site site, CancellationToken ct) =>
        Processes.Run(AppCmd, ["start", "apppool", $"/apppool.name:{site.Configuration.Settings["appPool"]}"], site.Target, site.Run.Log, ct);
}

public sealed class WindowsServiceTarget(IProcessRunner processes, AppPaths paths) : FileDeploymentTarget(processes, paths)
{
    public override string Name => "windows-service";
    public override string[] Required => ["path", "serviceName", "executable"];

    public override async Task PreCheckAsync(DeploymentConfiguration c, List<string> problems, CancellationToken ct)
    {
        await base.PreCheckAsync(c, problems, ct);
        RequireAdministratorOnWindows(problems, out _);
    }

    protected override async Task StopAsync(Site site, CancellationToken ct)
    {
        await Processes.Run("sc.exe", ["stop", site.ServiceName], site.Run.Staging, site.Run.Log, ct, required: false);
        await Task.Delay(2000, ct);
    }

    protected override async Task StartAsync(Site site, CancellationToken ct)
    {
        var query = await Processes.RunAsync(new ProcessSpec("sc.exe", ["query", site.ServiceName], site.Target), ct);
        if (query.ExitCode == 1060)
            await Processes.Run("sc.exe", ["create", site.ServiceName, "binPath=", $"\"{site.Executable}\" {site.Configuration.Settings.GetValueOrDefault("arguments")}".TrimEnd(), "start=", "auto"], site.Target, site.Run.Log, ct);
        await Processes.Run("sc.exe", ["start", site.ServiceName], site.Target, site.Run.Log, ct);
    }
}

public sealed class SystemdTarget(IProcessRunner processes, AppPaths paths) : FileDeploymentTarget(processes, paths)
{
    public override string Name => "systemd";
    public override string[] Required => ["path", "serviceName", "executable"];

    private static string[] Scope(DeploymentConfiguration c) => c.Settings.GetValueOrDefault("scope", "user") == "system" ? [] : ["--user"];

    public override async Task PreCheckAsync(DeploymentConfiguration c, List<string> problems, CancellationToken ct)
    {
        await base.PreCheckAsync(c, problems, ct);
        if (!OperatingSystem.IsLinux()) problems.Add("systemd deployment needs Linux.");
        else await Processes.Probe("systemctl", [.. Scope(c), "show-environment"], Data.Root, "systemd is not available", problems, ct);
    }

    protected override Task StopAsync(Site site, CancellationToken ct) =>
        Processes.Run("systemctl", [.. Scope(site.Configuration), "stop", site.ServiceName], site.Run.Staging, site.Run.Log, ct, required: false);

    protected override async Task StartAsync(Site site, CancellationToken ct)
    {
        WriteUnit(site.Configuration, site.Target, site.Executable, site.Run.Variables);
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(site.Executable, File.GetUnixFileMode(site.Executable) | UnixFileMode.UserExecute);
        var scope = Scope(site.Configuration);
        await Processes.Run("systemctl", [.. scope, "daemon-reload"], site.Target, site.Run.Log, ct);
        await Processes.Run("systemctl", [.. scope, "enable", site.ServiceName], site.Target, site.Run.Log, ct);
        await Processes.Run("systemctl", [.. scope, "restart", site.ServiceName], site.Target, site.Run.Log, ct);
    }

    protected override async Task VerifyAsync(Site site, CancellationToken ct)
    {
        await Task.Delay(1000, ct);
        await Processes.Run("systemctl", [.. Scope(site.Configuration), "is-active", site.ServiceName], site.Target, site.Run.Log, ct);
    }

    private static void WriteUnit(DeploymentConfiguration c, string target, string executable, Dictionary<string, string> env)
    {
        var directory = c.Settings.GetValueOrDefault("scope", "user") == "system" ? "/etc/systemd/system"
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config", "systemd", "user");
        var unit = Path.Combine(directory, c.Settings["serviceName"] + ".service");
        var header = $"# Managed by TestForge deployment {c.Id:N}";
        if (File.Exists(unit) && !File.ReadLines(unit).Contains(header))
            throw new InvalidOperationException($"{unit} exists and is not managed by this deployment; it will not be overwritten.");
        static string Quote(string v) => "\"" + v.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("%", "%%").Replace("\n", " ") + "\"";
        var text = new StringBuilder($"{header}\n[Unit]\nDescription={c.Settings["serviceName"]}\n\n[Service]\n")
            .Append($"WorkingDirectory={target}\nExecStart={Quote(executable)} {c.Settings.GetValueOrDefault("arguments")}\nRestart=on-failure\n");
        // Secrets are deliberately not written here: a unit file is plain text.
        foreach (var (key, value) in env) text.Append($"Environment={Quote($"{key}={value}")}\n");
        text.Append($"\n[Install]\nWantedBy={(directory.StartsWith("/etc") ? "multi-user.target" : "default.target")}\n");
        Directory.CreateDirectory(directory);
        File.WriteAllText(unit, text.ToString());
    }
}
