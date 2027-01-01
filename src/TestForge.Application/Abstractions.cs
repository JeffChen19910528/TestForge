using System.Text.RegularExpressions;

namespace TestForge.Application;

/// <summary>A unit of work over the local database.</summary>
public interface IStore : IDisposable
{
    IQueryable<T> Query<T>() where T : class;
    void Add<T>(T entity) where T : class;
    void Remove<T>(T entity) where T : class;
    void Save();
}

public interface IStoreFactory { IStore Open(); }

public interface ISecretProtector
{
    string Protect(string plain);
    string Unprotect(string cipher);
}

public class AppPaths(string root)
{
    public string Root => root;
    public string Database => Path.Combine(root, "testforge.db");
    public string Artifacts => Path.Combine(root, "artifacts");
    public string Logs => Path.Combine(root, "logs");
    public string Work => Path.Combine(root, "work");
    public string Locks => Path.Combine(root, "locks");
    public string Execution(Guid id) => Path.Combine(Artifacts, id.ToString("N"));
    public string Log(Guid id) => Path.Combine(Logs, id.ToString("N") + ".log");
    public string Workspaces => Path.Combine(root, "workspaces");
    public string PipelineLogs => Path.Combine(root, "pipeline-logs");
    public string PipelineArtifacts => Path.Combine(root, "pipeline-artifacts");
    public string DeploymentData => Path.Combine(root, "deployments");
    public string Workspace(Guid execution) => Path.Combine(Workspaces, execution.ToString("N"));
    public string PipelineArtifactDirectory(Guid execution) => Path.Combine(PipelineArtifacts, execution.ToString("N"));
    public string JobLog(Guid job) => Path.Combine(PipelineLogs, job.ToString("N") + ".log");

    public static string DefaultRoot() => Environment.GetEnvironmentVariable("TESTFORGE_HOME") is { Length: > 0 } home
        ? Path.GetFullPath(home)
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TestForge");

    public void Create()
    {
        var isNew = !Directory.Exists(root);
        foreach (var d in new[] { root, Artifacts, Logs, Work, Locks, Workspaces, PipelineLogs, PipelineArtifacts, DeploymentData })
        {
            Directory.CreateDirectory(d);
            if (OperatingSystem.IsWindows() && d == root && isNew) RestrictToCurrentUser(d);
            // Results and secrets are for the owner only; Windows inherits this from the user profile.
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(d, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    /// <summary>A data directory outside the user profile would otherwise inherit access for other accounts.</summary>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static void RestrictToCurrentUser(string directory)
    {
        var security = new System.Security.AccessControl.DirectorySecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        var inherit = System.Security.AccessControl.InheritanceFlags.ContainerInherit | System.Security.AccessControl.InheritanceFlags.ObjectInherit;
        var owners = new System.Security.Principal.IdentityReference[]
        {
            System.Security.Principal.WindowsIdentity.GetCurrent().User!,
            new System.Security.Principal.SecurityIdentifier(System.Security.Principal.WellKnownSidType.LocalSystemSid, null),
            new System.Security.Principal.SecurityIdentifier(System.Security.Principal.WellKnownSidType.BuiltinAdministratorsSid, null)
        };
        foreach (var who in owners)
            security.AddAccessRule(new System.Security.AccessControl.FileSystemAccessRule(who, System.Security.AccessControl.FileSystemRights.FullControl,
                inherit, System.Security.AccessControl.PropagationFlags.None, System.Security.AccessControl.AccessControlType.Allow));
        System.IO.FileSystemAclExtensions.SetAccessControl(new DirectoryInfo(directory), security);
    }

    /// <summary>Exclusive across processes, so the server and the CLI cannot run one project at once.</summary>
    public FileStream? TryLock(Guid projectId)
    {
        Directory.CreateDirectory(Locks);
        try { return new FileStream(Path.Combine(Locks, projectId.ToString("N") + ".lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
        catch (IOException) { return null; }
    }
}

public partial class SecretMasker(IEnumerable<string> secrets)
{
    public const string Mask = "********";
    private readonly string[] _secrets = secrets.Where(s => s.Length >= 3).OrderByDescending(s => s.Length).ToArray();

    [GeneratedRegex(@"(?<lead>\b(?:authorization|x-api-key|set-cookie|cookie)\b[""']?\s*[:=]\s*[""']?(?:(?:bearer|basic)\s+)?|\bbearer\s+|\b(?:password|passwd|pwd|secret|api[_-]?key|access[_-]?token|refresh[_-]?token)\b[""']?\s*[:=]\s*[""']?)(?<value>[^\s""'&;,<>]{4,})", RegexOptions.IgnoreCase)]
    private static partial Regex Patterns();

    [GeneratedRegex(@"(?<lead>\b[a-z][a-z0-9+.\-]*://[^/\s:@""']+:)[^/\s@""']+@", RegexOptions.IgnoreCase)]
    private static partial Regex UrlPassword();

    public string Apply(string text)
    {
        foreach (var s in _secrets) text = text.Replace(s, Mask);
        text = Patterns().Replace(text, m => m.Groups["lead"].Value + Mask);
        return UrlPassword().Replace(text, m => m.Groups["lead"].Value + Mask + "@");
    }

    public string? ApplyNullable(string? text) => text is null ? null : Apply(text);
}
