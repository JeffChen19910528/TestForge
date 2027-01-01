using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using TestForge.Adapters;
using TestForge.Domain;

namespace TestForge.Discovery;

/// <summary>Reads a project tree to find languages, manifests and test frameworks. Executes nothing.</summary>
public static class ProjectScanner
{
    public static ScanResult Scan(string root)
    {
        if (!Directory.Exists(root)) throw new DirectoryNotFoundException($"Project directory does not exist: {root}");
        root = Path.GetFullPath(root);
        var scan = new ScanResult();
        var files = SourceFiles.Enumerate(root).ToList();
        if (files.Count >= 50_000) scan.Warnings.Add("More than 50,000 files; only the first 50,000 were inspected.");
        var languages = new SortedSet<string>();
        var dependencies = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        string Rel(string f) => SourceFiles.Relative(root, f);

        foreach (var file in files)
        {
            var name = Path.GetFileName(file).ToLowerInvariant();
            switch (Path.GetExtension(name))
            {
                case ".cs": languages.Add("C#"); break;
                case ".py": languages.Add("Python"); break;
                case ".ts" or ".tsx": languages.Add("TypeScript"); break;
                case ".js" or ".jsx" or ".mjs" or ".cjs": languages.Add("JavaScript"); break;
                case ".sln" or ".slnx": scan.ProjectFiles.Add(Rel(file)); break;
            }
            if (name.EndsWith(".csproj")) Try(scan, Rel(file), () => DotNetProject(file, Rel(file), scan, dependencies));
            if (name == "package.json") Try(scan, Rel(file), () => NodeProject(file, root, scan, dependencies));
            if (name is "pyproject.toml" or "setup.py" or "requirements.txt" or "pytest.ini" or "setup.cfg" or "tox.ini") scan.ProjectFiles.Add(Rel(file));
            if (name is "program.cs" or "app.py" or "main.py" or "__main__.py" or "server.py") scan.EntryPoints.Add(Rel(file));
            if (Regex.IsMatch(name, @"^(openapi|swagger).*\.(json|ya?ml)$")) scan.ApiSpecifications.Add(Rel(file));
            if (name is ".coveragerc" or ".nycrc" or "coverlet.runsettings" or ".nycrc.json") scan.CoverageConfigurations.Add(Rel(file));
            if (name.EndsWith(".testforge-api.json")) AddTarget(scan, "api", ".", "HTTP requests");
            if (name.EndsWith(".testforge-workflow.json")) AddTarget(scan, "workflow", ".", "browser workflow");
            if (name.EndsWith(".testforge-mq.json")) AddTarget(scan, "mq", ".", "message broker tests");
        }
        PythonProjects(root, files, scan, dependencies);

        scan.Languages = [.. languages];
        scan.Dependencies = [.. dependencies];
        CheckRuntimes(scan);
        if (scan.Targets.Count == 0) scan.Warnings.Add("No supported test framework was detected.");
        return scan;
    }

    private static void Try(ScanResult scan, string file, Action action)
    {
        try { action(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Xml.XmlException or JsonException or InvalidOperationException)
        {
            scan.Warnings.Add($"Could not read {file}: {e.Message}");
        }
    }

    private static void AddTarget(ScanResult scan, string framework, string path, string command)
    {
        if (!scan.Targets.Any(t => t.Framework == framework && t.Path == path))
            scan.Targets.Add(new TestTarget { Framework = framework, Path = path, Command = command });
    }

    private static void DotNetProject(string file, string relative, ScanResult scan, ISet<string> dependencies)
    {
        scan.ProjectFiles.Add(relative);
        var doc = CoverageParsers.Load(file);
        var packages = doc.Descendants().Where(e => e.Name.LocalName == "PackageReference").Select(e => (string?)e.Attribute("Include") ?? "").ToList();
        packages.ForEach(p => dependencies.Add(p));
        var sdk = (string?)doc.Root?.Attribute("Sdk") ?? "";
        bool Has(string prefix) => packages.Any(p => p.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
        var framework = Has("xunit") ? "xunit" : Has("nunit") ? "nunit" : Has("MSTest") || sdk.StartsWith("MSTest.Sdk") ? "mstest" : null;
        if (framework is null) return;
        AddTarget(scan, framework, relative, $"dotnet test {relative}");
        if (!Has("coverlet.collector")) scan.MissingDependencies.Add($"{relative}: 'coverlet.collector' is not referenced, so coverage will be unavailable.");
        if (sdk.StartsWith("MSTest.Sdk")) scan.Warnings.Add($"{relative} uses MSTest.Sdk, which may require VSTest mode for TRX output.");
    }

    private static void NodeProject(string file, string root, ScanResult scan, ISet<string> dependencies)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(file), new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
        var directory = Path.GetDirectoryName(file)!;
        var relative = SourceFiles.Relative(root, directory);
        scan.ProjectFiles.Add(SourceFiles.Relative(root, file));
        var names = new HashSet<string>();
        foreach (var section in new[] { "dependencies", "devDependencies" })
            if (doc.RootElement.TryGetProperty(section, out var d) && d.ValueKind == JsonValueKind.Object)
                foreach (var p in d.EnumerateObject()) { names.Add(p.Name); dependencies.Add(p.Name); }
        if (doc.RootElement.TryGetProperty("main", out var main) && main.ValueKind == JsonValueKind.String)
            scan.EntryPoints.Add($"{relative}/{main.GetString()}".TrimStart('.', '/'));

        var found = false;
        foreach (var (package, framework, command) in new[] { ("vitest", "vitest", "vitest run"), ("jest", "jest", "jest"), ("@playwright/test", "playwright", "playwright test") })
            if (names.Contains(package)) { AddTarget(scan, framework, relative, command); found = true; }
        if (!found) return;
        var installed = false;
        for (var d = directory; d is not null && d.Length >= root.Length; d = Path.GetDirectoryName(d))
            installed |= Directory.Exists(Path.Combine(d, "node_modules"));
        if (!installed) scan.MissingDependencies.Add($"{relative}: node_modules is missing. Run 'npm install' there.");
    }

    private static void PythonProjects(string root, List<string> files, ScanResult scan, ISet<string> dependencies)
    {
        var markers = files.Where(f => Path.GetFileName(f) is "pyproject.toml" or "setup.py" or "requirements.txt" or "pytest.ini" or "setup.cfg" or "tox.ini" or "conftest.py").ToList();
        foreach (var requirements in markers.Where(f => f.EndsWith("requirements.txt")))
            Try(scan, SourceFiles.Relative(root, requirements), () =>
            {
                foreach (var line in File.ReadLines(requirements))
                    if (Regex.Match(line, @"^\s*([A-Za-z][\w.\-]*)") is { Success: true } m) dependencies.Add(m.Groups[1].Value);
            });

        var markerDirs = markers.Where(f => !f.EndsWith("conftest.py")).Select(f => Path.GetDirectoryName(f)!).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var groups = files.Where(f => Regex.IsMatch(Path.GetFileName(f), @"^(test.*|.*_test)\.py$"))
            .GroupBy(f =>
            {
                for (var d = Path.GetDirectoryName(f)!; d.Length > root.Length; d = Path.GetDirectoryName(d)!)
                    if (markerDirs.Contains(d)) return d;
                return root;
            }, StringComparer.OrdinalIgnoreCase);

        foreach (var group in groups)
        {
            var evidence = group.Concat(markers.Where(m => m.StartsWith(group.Key + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)));
            var text = string.Join('\n', evidence.Select(f => { try { return File.ReadAllText(f); } catch (IOException) { return ""; } }));
            var pytest = Regex.IsMatch(text, @"\bpytest\b") || !Regex.IsMatch(text, @"\bunittest\b");
            var framework = pytest ? "pytest" : "unittest";
            AddTarget(scan, framework, SourceFiles.Relative(root, group.Key), $"python -m {framework}");
        }
    }

    private static void CheckRuntimes(ScanResult scan)
    {
        var path = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries);
        bool Found(params string[] names) => path.Any(d => names.Any(n => File.Exists(Path.Combine(d, n)) || File.Exists(Path.Combine(d, n + ".exe"))));
        var frameworks = scan.Targets.Select(t => t.Framework).ToHashSet();
        if (frameworks.Overlaps(["xunit", "nunit", "mstest"]) && !Found("dotnet")) scan.MissingDependencies.Add("The .NET SDK ('dotnet') is not on PATH.");
        if (frameworks.Overlaps(["vitest", "jest", "playwright"]) && !Found("node")) scan.MissingDependencies.Add("Node.js ('node') is not on PATH.");
        if (frameworks.Overlaps(["pytest", "unittest"]) && !Found("python", "python3")) scan.MissingDependencies.Add("Python is not on PATH.");
    }
}
