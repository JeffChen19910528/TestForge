using TestForge.Adapters;
using TestForge.Discovery;
using TestForge.Domain;

namespace TestForge.Application;

public class ProjectService(IStoreFactory stores, IEnumerable<ITestAdapter> adapters)
{
    private readonly Dictionary<string, ITestAdapter> _adapters = adapters.ToDictionary(a => a.Framework);
    private static readonly object Gate = new();

    public Project Register(string path, string? name = null)
    {
        if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path)) throw new DirectoryNotFoundException($"Project directory does not exist: {path}");
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        if (Path.GetPathRoot(root) == root) throw new ArgumentException("A drive root cannot be registered as a project.");
        Guid id;
        using (var store = stores.Open())
        {
            var existing = store.Query<Project>().ToList().FirstOrDefault(p => string.Equals(p.RootPath, root, Paths.Comparison));
            if (existing is not null) id = existing.Id;
            else
            {
                var project = new Project { Name = string.IsNullOrWhiteSpace(name) ? Path.GetFileName(root) : name.Trim(), RootPath = root };
                store.Add(project);
                store.Save();
                id = project.Id;
            }
        }
        return Rescan(id);
    }

    public Project Get(Guid id)
    {
        using var store = stores.Open();
        return store.Query<Project>().FirstOrDefault(p => p.Id == id) ?? throw new KeyNotFoundException("Project not found.");
    }

    /// <summary>Finds a project by id, name or path.</summary>
    public Project Find(string reference)
    {
        using var store = stores.Open();
        var all = store.Query<Project>().ToList();
        var matches = all.Where(p => p.Id.ToString() == reference || p.Id.ToString("N").StartsWith(reference, StringComparison.OrdinalIgnoreCase) && reference.Length >= 6
            || p.Name.Equals(reference, StringComparison.OrdinalIgnoreCase)
            || (Directory.Exists(reference) && p.RootPath.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(reference)), Paths.Comparison))).ToList();
        return matches.Count switch
        {
            1 => matches[0],
            0 => throw new KeyNotFoundException($"No registered project matches '{reference}'."),
            _ => throw new ArgumentException($"'{reference}' matches several projects; use the id.")
        };
    }

    /// <summary>Re-reads the project tree and refreshes the test inventory. Executes nothing.</summary>
    public Project Rescan(Guid id)
    {
        lock (Gate)
        {
            using var store = stores.Open();
            var project = store.Query<Project>().FirstOrDefault(p => p.Id == id) ?? throw new KeyNotFoundException("Project not found.");
            var scan = ProjectScanner.Scan(project.RootPath);
            if (store.Query<ApiSuite>().Any(s => s.ProjectId == id) && !scan.Targets.Any(t => t.Framework == "api"))
                scan.Targets.Add(new TestTarget { Framework = "api", Command = "HTTP requests" });
            if (store.Query<Workflow>().Any(s => s.ProjectId == id) && !scan.Targets.Any(t => t.Framework == "workflow"))
                scan.Targets.Add(new TestTarget { Framework = "workflow", Command = "browser workflow" });

            var existing = store.Query<TestCase>().Where(t => t.ProjectId == id).ToList();
            var byId = existing.GroupBy(t => (t.Framework, t.Target, t.Key)).ToDictionary(g => g.Key, g => g.First());
            var seen = new HashSet<Guid>();
            var failedTargets = new HashSet<(string, string)>();
            foreach (var target in scan.Targets)
            {
                if (!_adapters.TryGetValue(target.Framework, out var adapter)) continue;
                IReadOnlyList<DiscoveredTest> found;
                try { found = adapter.DiscoverAsync(project.RootPath, target, Definitions(store, id, target.Framework), default).GetAwaiter().GetResult(); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException)
                {
                    scan.Warnings.Add($"Test discovery failed for {target.Framework} {target.Path}: {e.Message}");
                    failedTargets.Add((target.Framework, target.Path));
                    continue;
                }
                foreach (var d in found)
                {
                    if (!byId.TryGetValue((target.Framework, target.Path, d.Key), out var test))
                    {
                        test = new TestCase { ProjectId = id, Framework = target.Framework, Target = target.Path, Key = d.Key };
                        byId[(target.Framework, target.Path, d.Key)] = test;
                        store.Add(test);
                    }
                    seen.Add(test.Id);
                    test.Name = d.Name;
                    test.Suite = d.Suite;
                    test.SourceFile = d.SourceFile;
                    test.SourceLine = d.SourceLine;
                    if (test.CategoryReason != "manual") (test.Category, test.CategoryReason) = (d.Category, d.CategoryReason);
                }
            }
            // Tests that vanished from source leave the inventory; their execution history stays.
            foreach (var stale in existing.Where(t => !seen.Contains(t.Id) && t.CategoryReason != "runtime" && !failedTargets.Contains((t.Framework, t.Target))))
                store.Remove(stale);
            foreach (var stale in existing.Where(t => t.CategoryReason == "runtime" && !scan.Targets.Any(x => x.Framework == t.Framework && x.Path == t.Target)))
                store.Remove(stale);
            project.Scan = scan;
            project.LastScannedAt = DateTimeOffset.UtcNow;
            store.Save();
            return project;
        }
    }

    public static IReadOnlyList<(string Name, string Json)> Definitions(IStore store, Guid projectId, string framework) => framework switch
    {
        "api" => store.Query<ApiSuite>().Where(s => s.ProjectId == projectId).ToList().Select(s => (s.Name, s.Definition)).ToList(),
        "workflow" => store.Query<Workflow>().Where(s => s.ProjectId == projectId).ToList().Select(s => (s.Name, s.Definition)).ToList(),
        _ => []
    };

    public void Update(Guid id, string? name, bool? trusted, ProjectSettings? settings)
    {
        using var store = stores.Open();
        var project = store.Query<Project>().FirstOrDefault(p => p.Id == id) ?? throw new KeyNotFoundException("Project not found.");
        if (!string.IsNullOrWhiteSpace(name)) project.Name = name.Trim();
        if (trusted is { } t) project.Trusted = t;
        if (settings is not null)
        {
            if (settings.TimeoutSeconds is < 1 or > 86_400) throw new ArgumentException("Timeout must be between 1 and 86400 seconds.");
            if (settings.RetryCount is < 0 or > 10) throw new ArgumentException("Retry count must be between 0 and 10.");
            if (settings.MaxParallelTargets is < 1 or > 16) throw new ArgumentException("Parallelism must be between 1 and 16.");
            project.Settings = settings;
        }
        store.Save();
    }

    /// <summary>Removes TestForge's records only. Nothing under the project directory is touched.</summary>
    public void Remove(Guid id, AppPaths paths)
    {
        using var projectLock = paths.TryLock(id) ?? throw new InvalidOperationException("The project is running; cancel the execution first.");
        using var store = stores.Open();
        var project = store.Query<Project>().FirstOrDefault(p => p.Id == id) ?? throw new KeyNotFoundException("Project not found.");
        var executions = store.Query<TestExecution>().Where(e => e.ProjectId == id).ToList();
        var ids = executions.Select(e => e.Id).ToList();
        foreach (var item in store.Query<TestExecutionItem>().Where(i => ids.Contains(i.ExecutionId)).ToList()) store.Remove(item);
        foreach (var c in store.Query<CoverageResult>().Where(i => ids.Contains(i.ExecutionId)).ToList()) store.Remove(c);
        foreach (var a in store.Query<ExecutionArtifact>().Where(i => ids.Contains(i.ExecutionId)).ToList()) store.Remove(a);
        foreach (var t in store.Query<TestCase>().Where(t => t.ProjectId == id).ToList()) store.Remove(t);
        foreach (var s in store.Query<ApiSuite>().Where(t => t.ProjectId == id).ToList()) store.Remove(s);
        foreach (var w in store.Query<Workflow>().Where(t => t.ProjectId == id).ToList()) store.Remove(w);
        foreach (var e in executions)
        {
            store.Remove(e);
            if (Directory.Exists(paths.Execution(e.Id))) Directory.Delete(paths.Execution(e.Id), true);
            File.Delete(paths.Log(e.Id));
        }
        store.Remove(project);
        store.Save();
    }
}
