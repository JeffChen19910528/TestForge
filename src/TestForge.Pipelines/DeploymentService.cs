using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using TestForge.Adapters;
using TestForge.Application;
using TestForge.Domain;

namespace TestForge.Pipelines;

/// <summary>
/// Deploys an artifact to a configured local target. A directory is only replaced when it is empty or was
/// created by the same configuration; services, units and containers are only touched when TestForge made them
/// or, for existing Windows services and IIS application pools, when the user named them explicitly.
/// What each kind of target does is in its <see cref="IDeploymentTarget"/>.
/// </summary>
public partial class DeploymentService(IStoreFactory stores, ProjectService projects, ArtifactStore artifacts, IEnumerable<IDeploymentTarget> targets,
    ISecretProtector protector, AppPaths paths)
{
    public const string Marker = ".testforge-deploy.json";

    private static readonly string[] Optional = ["healthUrl", "healthTimeoutSeconds", "rollback", "arguments", "ports", "dockerfile", "scope"];

    private readonly List<IDeploymentTarget> _targets = targets.ToList();

    private IDeploymentTarget? Target(string name) => _targets.FirstOrDefault(t => t.Name == name);

    [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9_.-]{0,80}$")] private static partial Regex SafeName();
    [GeneratedRegex("^[a-z0-9][a-z0-9_./-]{0,120}$")] private static partial Regex ImageName();
    [GeneratedRegex(@"^(127\.0\.0\.1:|0\.0\.0\.0:)?\d{1,5}:\d{1,5}$")] private static partial Regex Port();

    public List<string> Validate(DeploymentConfiguration c)
    {
        var problems = new List<string>();
        if (string.IsNullOrWhiteSpace(c.Name) || c.Name.Length > 80) problems.Add("A name of up to 80 characters is required.");
        if (Target(c.Target) is not { Required: var required }) return [.. problems, $"Unknown target '{c.Target}'. Use {string.Join(", ", _targets.Select(t => t.Name))}."];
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
        if (store.Query<Project>().Select(p => p.RootPath).ToList().Any(root => Within(root, full) || Within(full, root)))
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
        if (problems.Count == 0) await Target(c.Target)!.PreCheckAsync(c, problems, ct);
        return problems;
    }

    public DeploymentConfiguration Get(Guid id)
    {
        using var store = stores.Open();
        return store.Require<DeploymentConfiguration>(d => d.Id == id, "Deployment not found.");
    }

    public List<DeploymentConfiguration> List(Guid? projectId)
    {
        using var store = stores.Open();
        return store.Query<DeploymentConfiguration>().Where(d => projectId == null || d.ProjectId == projectId).ToList().OrderBy(d => d.Name).ToList();
    }

    public List<DeploymentExecution> History(Guid configurationId)
    {
        using var store = stores.Open();
        return store.Query<DeploymentExecution>().Where(d => d.ConfigurationId == configurationId).OrderByDescending(d => d.StartedAt).Take(100).ToList();
    }

    public void Delete(Guid id)
    {
        using var store = stores.Open();
        store.Remove(store.Require<DeploymentConfiguration>(d => d.Id == id, "Deployment not found."));
        store.RemoveAll<DeploymentExecution>(d => d.ConfigurationId == id);
        store.Save();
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

        var values = ProfileValues.From(profile, protector);
        var masker = values.Masker();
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

            await Target(c.Target)!.DeployAsync(new DeploymentRun(c, artifact, staging, values.Plain, values.Secrets, Log), ct);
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
}
