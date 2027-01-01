using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using TestForge.Adapters;
using TestForge.Application;
using TestForge.Domain;

namespace TestForge.Pipelines;

/// <summary>
/// Deploys an artifact to a configured local target. A directory is only replaced when it is empty or was
/// created by the same configuration; services, units and containers are only touched when TestForge made them
/// or, for existing Windows services and IIS application pools, when the user named them explicitly.
/// </summary>
public partial class DeploymentService(IStoreFactory stores, ProjectService projects, ArtifactStore artifacts, IProcessRunner processes,
    ISecretProtector protector, AppPaths paths)
{
    public const string Marker = ".testforge-deploy.json";

    public static readonly Dictionary<string, string[]> Targets = new()
    {
        ["directory"] = ["path"],
        ["iis"] = ["path", "appPool"],
        ["windows-service"] = ["path", "serviceName", "executable"],
        ["systemd"] = ["path", "serviceName", "executable"],
        ["docker"] = ["image", "containerName"]
    };
    private static readonly string[] Optional = ["healthUrl", "healthTimeoutSeconds", "rollback", "arguments", "ports", "dockerfile", "scope"];

    [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9_.-]{0,80}$")] private static partial Regex SafeName();
    [GeneratedRegex("^[a-z0-9][a-z0-9_./-]{0,120}$")] private static partial Regex ImageName();
    [GeneratedRegex(@"^(127\.0\.0\.1:|0\.0\.0\.0:)?\d{1,5}:\d{1,5}$")] private static partial Regex Port();

    public List<string> Validate(DeploymentConfiguration c)
    {
        var problems = new List<string>();
        if (string.IsNullOrWhiteSpace(c.Name) || c.Name.Length > 80) problems.Add("A name of up to 80 characters is required.");
        if (!Targets.TryGetValue(c.Target, out var required)) return [.. problems, $"Unknown target '{c.Target}'. Use {string.Join(", ", Targets.Keys)}."];
        string Get(string key) => c.Settings.GetValueOrDefault(key, "");
        foreach (var key in required) if (Get(key).Length == 0) problems.Add($"'{key}' is required for a {c.Target} deployment.");
        foreach (var key in c.Settings.Keys.Where(k => !required.Contains(k) && !Optional.Contains(k))) problems.Add($"Unknown setting '{key}'.");
        foreach (var key in new[] { "serviceName", "containerName", "appPool" })
            if (Get(key).Length > 0 && !SafeName().IsMatch(Get(key))) problems.Add($"'{key}' may only contain letters, digits, '_', '.' and '-'.");
        if (Get("image").Length > 0 && !ImageName().IsMatch(Get("image"))) problems.Add("'image' must be a lower-case image name without a tag.");
        foreach (var port in Get("ports").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            if (!Port().IsMatch(port)) problems.Add($"Port mapping '{port}' must look like 127.0.0.1:8080:80.");
        foreach (var key in new[] { "executable", "dockerfile" })
            if (Get(key) is { Length: > 0 } relative && (Path.IsPathRooted(relative) || relative.Split('/', '\\').Contains("..") || relative.Contains('"')))
                problems.Add($"'{key}' must be a path inside the artifact.");
        if (Get("arguments").Contains('\n') || Get("arguments").Contains('"')) problems.Add("'arguments' must be a single line without quotes.");
        if (Get("scope") is not ("" or "user" or "system")) problems.Add("'scope' must be user or system.");
        if (Get("healthUrl") is { Length: > 0 } url && !(Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme is "http" or "https"))
            problems.Add("'healthUrl' must be an http or https address.");
        if (required.Contains("path") && Get("path") is { Length: > 0 } path) problems.AddRange(CheckDirectory(path));
        if (c.AllowAutomatic && !c.IsProduction) problems.Add("'allow automatic' only applies to production configurations.");
        return problems;
    }

    private IEnumerable<string> CheckDirectory(string path)
    {
        if (!Path.IsPathFullyQualified(path)) { yield return "'path' must be absolute."; yield break; }
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        bool Within(string outer, string inner) => string.Equals(outer, inner, Paths.Comparison) || Paths.IsInside(outer, inner);
        if (Path.GetPathRoot(full) is { } root && string.Equals(Path.TrimEndingDirectorySeparator(root), full, Paths.Comparison) || full.Length == 0)
            yield return "'path' cannot be a drive or file system root.";
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (home.Length > 0 && Within(full, home)) yield return "'path' cannot be the user profile or a folder containing it.";
        if (Within(paths.Root, full) || Within(full, paths.Root)) yield return "'path' cannot overlap TestForge's data directory.";
        using var store = stores.Open();
        if (store.Query<Project>().ToList().Any(p => Within(p.RootPath, full) || Within(full, p.RootPath)))
            yield return "'path' cannot overlap a registered project's source directory.";
    }

    public DeploymentConfiguration Save(DeploymentConfiguration input)
    {
        projects.Get(input.ProjectId);
        var problems = Validate(input);
        if (problems.Count > 0) throw new ArgumentException(string.Join(" ", problems));
        using var store = stores.Open();
        var existing = store.Query<DeploymentConfiguration>().FirstOrDefault(d => d.Id == input.Id);
        if (store.Query<DeploymentConfiguration>().Where(d => d.ProjectId == input.ProjectId && d.Id != input.Id).ToList()
            .Any(d => d.Name.Equals(input.Name, StringComparison.OrdinalIgnoreCase))) throw new ArgumentException("This project already has a deployment with that name.");
        if (existing is null) store.Add(input);
        else
        {
            (existing.Name, existing.Target, existing.Settings) = (input.Name, input.Target, input.Settings);
            (existing.IsProduction, existing.AllowAutomatic, existing.EnvironmentProfileId) = (input.IsProduction, input.AllowAutomatic, input.EnvironmentProfileId);
        }
        store.Save();
        return existing ?? input;
    }

    /// <summary>Checks that the target could be deployed to right now, without changing anything.</summary>
    public async Task<List<string>> PreCheckAsync(DeploymentConfiguration c, CancellationToken ct)
    {
        var problems = Validate(c);
        if (problems.Count > 0) return problems;
        async Task Tool(string file, string[] args, string what)
        {
            var r = await processes.RunAsync(new ProcessSpec(file, args, paths.Root) { Timeout = TimeSpan.FromSeconds(30) }, ct);
            if (!r.Started || r.ExitCode != 0) problems.Add($"{what}: {r.StartError ?? (r.StdErr + r.StdOut).Trim()}");
        }
        if (c.Target is "directory" or "iis" or "windows-service" or "systemd")
        {
            var path = c.Settings["path"];
            if (Directory.Exists(path) && Directory.EnumerateFileSystemEntries(path).Any() && MarkerOwner(path) != c.Id)
                problems.Add($"'{path}' is not empty and was not deployed by this configuration, so it will not be replaced.");
        }
        if (c.Target is "iis" or "windows-service")
        {
            if (!OperatingSystem.IsWindows()) problems.Add($"{c.Target} deployment needs Windows.");
            else
            {
                if (!Environment.IsPrivilegedProcess) problems.Add($"{c.Target} deployment needs TestForge to run as administrator.");
                if (c.Target == "iis")
                {
                    if (!File.Exists(AppCmd)) problems.Add("IIS is not installed (appcmd.exe was not found).");
                    else await Tool(AppCmd, ["list", "apppool", $"/name:{c.Settings["appPool"]}"], "The application pool was not found");
                }
            }
        }
        if (c.Target == "systemd")
        {
            if (!OperatingSystem.IsLinux()) problems.Add("systemd deployment needs Linux.");
            else await Tool("systemctl", [.. Scope(c), "show-environment"], "systemd is not available");
        }
        if (c.Target == "docker") await Tool("docker", ["version", "--format", "{{.Server.Version}}"], "Docker is not available");
        return problems;
    }

    private static string AppCmd => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "inetsrv", "appcmd.exe");
    private static string[] Scope(DeploymentConfiguration c) => c.Settings.GetValueOrDefault("scope", "user") == "system" ? [] : ["--user"];

    private static Guid? MarkerOwner(string directory)
    {
        try
        {
            using var json = JsonDocument.Parse(File.ReadAllText(Path.Combine(directory, Marker)));
            return json.RootElement.GetProperty("configuration").GetGuid();
        }
        catch (Exception e) when (e is IOException or JsonException or KeyNotFoundException or InvalidOperationException or FormatException) { return null; }
    }

    public async Task<DeploymentExecution> DeployAsync(Guid configurationId, Guid artifactId, bool confirmed, Guid? pipelineExecutionId,
        Action<string>? output, CancellationToken ct)
    {
        DeploymentConfiguration c;
        PipelineArtifact artifact;
        EnvironmentProfile? profile;
        using (var store = stores.Open())
        {
            c = store.Query<DeploymentConfiguration>().FirstOrDefault(d => d.Id == configurationId) ?? throw new KeyNotFoundException("Deployment configuration not found.");
            artifact = store.Query<PipelineArtifact>().FirstOrDefault(a => a.Id == artifactId) ?? throw new KeyNotFoundException("Artifact not found.");
            profile = store.Query<EnvironmentProfile>().FirstOrDefault(p => p.Id == c.EnvironmentProfileId);
        }
        if (artifact.ProjectId != c.ProjectId) throw new ArgumentException("The artifact belongs to another project.");
        if (!projects.Get(c.ProjectId).Trusted) throw new InvalidOperationException("Deploying runs code from this project. Mark it as trusted first.");
        if ((c.IsProduction || profile?.IsProduction == true) && !confirmed && !c.AllowAutomatic)
            throw new InvalidOperationException($"'{c.Name}' is a production target. Confirm this deployment with its name, or enable automatic deployment in its configuration.");

        using var @lock = paths.TryLock(c.Id) ?? throw new InvalidOperationException("Another deployment to this target is running.");
        var deployment = new DeploymentExecution { ConfigurationId = c.Id, ArtifactId = artifact.Id, PipelineExecutionId = pipelineExecutionId };
        using (var store = stores.Open()) { store.Add(deployment); store.Save(); }

        var secrets = profile?.Secrets.ToDictionary(s => s.Key, s => protector.Unprotect(s.Value)) ?? [];
        var masker = new SecretMasker(secrets.Values);
        var log = new StringBuilder();
        void Log(string line)
        {
            var safe = masker.Apply(line);
            lock (log) log.AppendLine(safe);
            output?.Invoke(safe);
        }

        var staging = Path.Combine(paths.DeploymentData, c.Id.ToString("N"), "staging-" + deployment.Id.ToString("N"));
        try
        {
            Log($"Deploying {artifact.Name} {artifact.Version} to '{c.Name}' ({c.Target}).");
            var problems = await PreCheckAsync(c, ct);
            if (problems.Count > 0) throw new InvalidOperationException("Pre-check failed: " + string.Join(" ", problems));
            var file = artifacts.Resolve(artifact, verify: true);
            Log($"Artifact SHA-256 verified: {artifact.Sha256}");
            Directory.CreateDirectory(staging);
            if (file.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) ZipFile.ExtractToDirectory(file, staging);
            else File.Copy(file, Path.Combine(staging, Path.GetFileName(file)));

            var env = new Dictionary<string, string>(profile?.Variables ?? []);
            if (c.Target == "docker") await Docker(c, artifact, staging, env, secrets, Log, ct);
            else await Files(c, artifact, staging, env, Log, ct);
            deployment.State = PipelineState.Passed;
            Log("Deployment succeeded.");
        }
        catch (RolledBackException e)
        {
            (deployment.State, deployment.RolledBack) = (PipelineState.Failed, true);
            Log(e.Message);
        }
        catch (Exception e)
        {
            deployment.State = e is OperationCanceledException ? PipelineState.Cancelled : PipelineState.Failed;
            Log(e is OperationCanceledException ? "Deployment cancelled." : $"Deployment failed: {DiskErrors.Describe(e)}");
        }
        finally { PipelineService.DeleteQuietly(staging); }

        using (var store = stores.Open())
        {
            var saved = store.Query<DeploymentExecution>().First(x => x.Id == deployment.Id);
            (saved.State, saved.RolledBack, saved.EndedAt, saved.Log) = (deployment.State, deployment.RolledBack, DateTimeOffset.UtcNow, log.ToString());
            store.Save();
            return saved;
        }
    }

    private sealed class RolledBackException(string message) : Exception(message);

    private async Task Run(string file, string[] args, string directory, Action<string> log, CancellationToken ct,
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

    private async Task Files(DeploymentConfiguration c, PipelineArtifact artifact, string staging, Dictionary<string, string> env, Action<string> log, CancellationToken ct)
    {
        var target = Path.TrimEndingDirectorySeparator(Path.GetFullPath(c.Settings["path"]));
        var backup = Path.Combine(paths.DeploymentData, c.Id.ToString("N"), "previous");
        var hadPrevious = MarkerOwner(target) == c.Id;
        var name = c.Settings.GetValueOrDefault("serviceName") ?? "";
        var executable = c.Settings.GetValueOrDefault("executable") is { } relative ? Path.Combine(target, relative) : "";

        async Task Stop() 
        {
            if (c.Target == "iis") await Run(AppCmd, ["stop", "apppool", $"/apppool.name:{c.Settings["appPool"]}"], staging, log, ct, required: false);
            if (c.Target == "windows-service") { await Run("sc.exe", ["stop", name], staging, log, ct, required: false); await Task.Delay(2000, ct); }
            if (c.Target == "systemd") await Run("systemctl", [.. Scope(c), "stop", name], staging, log, ct, required: false);
        }
        async Task Start()
        {
            if (c.Target == "iis") await Run(AppCmd, ["start", "apppool", $"/apppool.name:{c.Settings["appPool"]}"], target, log, ct);
            if (c.Target == "windows-service")
            {
                var query = await processes.RunAsync(new ProcessSpec("sc.exe", ["query", name], target), ct);
                if (query.ExitCode == 1060)
                    await Run("sc.exe", ["create", name, "binPath=", $"\"{executable}\" {c.Settings.GetValueOrDefault("arguments")}".TrimEnd(), "start=", "auto"], target, log, ct);
                await Run("sc.exe", ["start", name], target, log, ct);
            }
            if (c.Target == "systemd")
            {
                WriteUnit(c, target, executable, env);
                if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(executable, File.GetUnixFileMode(executable) | UnixFileMode.UserExecute);
                await Run("systemctl", [.. Scope(c), "daemon-reload"], target, log, ct);
                await Run("systemctl", [.. Scope(c), "enable", name], target, log, ct);
                await Run("systemctl", [.. Scope(c), "restart", name], target, log, ct);
            }
        }

        if (executable.Length > 0 && !File.Exists(Path.Combine(staging, c.Settings["executable"])))
            throw new InvalidOperationException($"The artifact does not contain '{c.Settings["executable"]}'.");
        await Stop();
        try
        {
            if (hadPrevious) { PipelineService.DeleteQuietly(backup); Workspace.Copy(target, backup, ct); }
            Replace(c.Id, artifact, staging, target);
            log($"Files copied to {target}.");
            await Start();
            await HealthCheck(c, log, ct);
            if (c.Target == "systemd")
            {
                await Task.Delay(1000, ct);
                await Run("systemctl", [.. Scope(c), "is-active", name], target, log, ct);
            }
        }
        catch (Exception e) when (hadPrevious && c.Settings.GetValueOrDefault("rollback", "true") != "false" && Directory.Exists(backup))
        {
            log($"Deployment failed: {e.Message} Restoring the previous release.");
            using var restore = new CancellationTokenSource(TimeSpan.FromMinutes(5));
            await Stop();
            Replace(c.Id, null, backup, target);
            await Start();
            throw new RolledBackException("The previous release was restored.");
        }
    }

    private static void Replace(Guid configuration, PipelineArtifact? artifact, string from, string target)
    {
        Directory.CreateDirectory(target);
        // The marker goes first so that an interrupted deployment can still be repeated.
        var marker = Path.Combine(target, Marker);
        File.WriteAllText(marker, JsonSerializer.Serialize(new { configuration, artifact = artifact?.Id, version = artifact?.Version, at = DateTimeOffset.UtcNow }));
        foreach (var entry in new DirectoryInfo(target).EnumerateFileSystemInfos().Where(e => e.Name != Marker))
        {
            if (entry is DirectoryInfo d) Workspace.Delete(d.FullName);
            else entry.Delete();
        }
        var previousMarker = artifact is null ? Path.Combine(from, Marker) : null;
        Workspace.Copy(from, target, CancellationToken.None);
        if (artifact is null && !File.Exists(previousMarker)) File.WriteAllText(marker, JsonSerializer.Serialize(new { configuration }));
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

    private async Task Docker(DeploymentConfiguration c, PipelineArtifact artifact, string staging, Dictionary<string, string> variables,
        Dictionary<string, string> secrets, Action<string> log, CancellationToken ct)
    {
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

        await Run("docker", ["build", "-t", image, "-f", dockerfile, "."], staging, log, ct);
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
            if (previous is not null) await Run("docker", ["rm", "-f", name], staging, log, ct);
            await Run("docker", RunArguments(image), staging, log, ct, environment);
            await HealthCheck(c, log, ct);
            await Task.Delay(1000, ct);
            var state = await processes.RunAsync(new ProcessSpec("docker", ["container", "inspect", "--format", "{{.State.Running}} {{.State.Restarting}}", name], staging), ct);
            if (state.StdOut.Trim() != "true false") throw new InvalidOperationException("The container is not running.");
        }
        catch (Exception e) when (previous is not null && c.Settings.GetValueOrDefault("rollback", "true") != "false")
        {
            log($"Deployment failed: {e.Message} Restoring the previous container.");
            using var restore = new CancellationTokenSource(TimeSpan.FromMinutes(5));
            await Run("docker", ["rm", "-f", name], staging, log, restore.Token, required: false);
            await Run("docker", RunArguments(previous.Value.Image), staging, log, restore.Token, environment);
            throw new RolledBackException("The previous container was restored.");
        }
    }

    private static async Task HealthCheck(DeploymentConfiguration c, Action<string> log, CancellationToken ct)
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
