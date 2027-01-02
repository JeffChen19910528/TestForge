using TestForge.Domain;

namespace TestForge.Adapters;

public static class Paths
{
    /// <summary>File names are case-insensitive on Windows only.</summary>
    public static readonly StringComparison Comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
    public static readonly StringComparer Comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    /// <summary>True when <paramref name="path"/> is below <paramref name="root"/>, following a final symlink.</summary>
    public static bool IsInside(string root, string path)
    {
        var prefix = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)) + Path.DirectorySeparatorChar;
        var full = Path.GetFullPath(path);
        if (File.Exists(full) && File.ResolveLinkTarget(full, returnFinalTarget: true) is { } target) full = target.FullName;
        return full.StartsWith(prefix, Comparison);
    }
}

public static class SourceFiles
{
    public static readonly HashSet<string> IgnoredDirectories = new(StringComparer.OrdinalIgnoreCase)
    {
        "bin", "obj", "node_modules", ".git", ".vs", ".idea", ".venv", "venv", "env", "__pycache__", ".pytest_cache",
        "dist", "build", "coverage", "TestResults", "playwright-report", "test-results", ".next"
    };

    /// <summary>Walks a tree without following junctions or symlinks and skipping generated folders.</summary>
    public static IEnumerable<string> Enumerate(string root, int maxFiles = 50_000)
    {
        var pending = new Stack<string>();
        pending.Push(root);
        var count = 0;
        while (pending.Count > 0)
        {
            var dir = pending.Pop();
            string[] files, dirs;
            try { files = Directory.GetFiles(dir); dirs = Directory.GetDirectories(dir); }
            catch (Exception e) when (e is UnauthorizedAccessException or IOException) { continue; }
            foreach (var f in files) { if (++count > maxFiles) yield break; yield return f; }
            foreach (var d in dirs)
                if (!IgnoredDirectories.Contains(Path.GetFileName(d)) && (File.GetAttributes(d) & FileAttributes.ReparsePoint) == 0)
                    pending.Push(d);
        }
    }

    public static string Relative(string root, string path) => Path.GetRelativePath(root, path).Replace('\\', '/');
}

/// <summary>Line numbers of positions in one text. The text is read once, however many positions are asked for.</summary>
public sealed class LineIndex
{
    private readonly List<int> _breaks = [];

    public LineIndex(string text)
    {
        for (var i = text.IndexOf('\n'); i >= 0; i = text.IndexOf('\n', i + 1)) _breaks.Add(i);
    }

    /// <summary>The 1-based line of the character at <paramref name="index"/>.</summary>
    public int LineOf(int index)
    {
        var found = _breaks.BinarySearch(index);
        return (found < 0 ? ~found : found) + 1;
    }
}

public static class Classifier
{
    /// <summary>Explicit tags win, then path and name conventions, then the framework default.</summary>
    public static (TestCategory Category, string Reason) Classify(IEnumerable<string> tags, string path, string suite, TestCategory fallback)
    {
        foreach (var tag in tags)
            if (FromWord(tag) is { } t) return (t, $"tag '{tag}'");
        if (System.Text.RegularExpressions.Regex.IsMatch($"{path}/{suite}", "e2e|end.?to.?end", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
            return (TestCategory.E2E, "naming convention");
        var segments = path.Split('/', '\\');
        // A folder or project is about a level of testing when its name ends in that word: "api", "App.IntegrationTests".
        foreach (var folder in segments.SkipLast(1).Reverse())
        {
            var last = Words(folder).LastOrDefault(w => !w.Equals("test", StringComparison.OrdinalIgnoreCase) && !w.Equals("tests", StringComparison.OrdinalIgnoreCase));
            if (last is not null && FromWord(last) is { } c) return (c, $"folder '{folder}'");
        }
        // File and class names mostly name the subject (OrderServiceTests), so only unambiguous words count there.
        foreach (var word in Words($"{segments[^1]}/{suite}").Reverse())
            if (FromWord(word) is TestCategory.Unit or TestCategory.Integration) return (FromWord(word)!.Value, $"name contains '{word}'");
        return (fallback, "framework default");
    }

    private static IEnumerable<string> Words(string text) =>
        System.Text.RegularExpressions.Regex.Split(text, @"[/\\._+\-\s>]|(?<=[a-z0-9])(?=[A-Z])").Where(w => w.Length > 0);

    public static TestCategory? FromWord(string word) => word.Trim().ToLowerInvariant() switch
    {
        "unit" or "unittests" => TestCategory.Unit,
        "component" or "components" => TestCategory.Component,
        "service" or "servicetest" => TestCategory.Service,
        "integration" or "integrationtests" => TestCategory.Integration,
        "api" => TestCategory.Api,
        "e2e" or "endtoend" => TestCategory.E2E,
        _ => null
    };
}
