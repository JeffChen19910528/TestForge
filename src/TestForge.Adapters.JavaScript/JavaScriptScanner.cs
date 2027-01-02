using System.Text.RegularExpressions;
using TestForge.Domain;

namespace TestForge.Adapters.JavaScript;

public static partial class JavaScriptScanner
{
    [GeneratedRegex(@"\.(test|spec)\.[cm]?[jt]sx?$")]
    private static partial Regex TestFile();

    [GeneratedRegex(@"(?<comment>//[^\n]*|/\*[\s\S]*?\*/)|(?<call>(?<![\w.])(?<fn>describe|it|test)(?:\.(?:describe|skip|only|concurrent|serial|parallel))*\s*\(\s*(?<q>['""`])(?<title>(?:\\.|(?!\k<q>)[^\\])*)\k<q>)|(?<string>'(?:\\.|[^'\\\n])*'|""(?:\\.|[^""\\\n])*""|`(?:\\.|[^`\\])*`)|(?<open>\{)|(?<close>\})")]
    private static partial Regex Token();

    public static List<DiscoveredTest> Directory(string projectRoot, TestTarget target, bool e2e, CancellationToken ct)
    {
        var directory = Path.GetFullPath(Path.Combine(projectRoot, target.Path));
        var found = new List<DiscoveredTest>();
        foreach (var file in SourceFiles.Enumerate(directory).Where(f => TestFile().IsMatch(f)))
        {
            ct.ThrowIfCancellationRequested();
            var source = File.ReadAllText(file);
            // Playwright specs and unit specs share the extension; the import tells them apart.
            if (source.Contains("@playwright/test") != e2e) continue;
            found.AddRange(Scan(source, SourceFiles.Relative(directory, file), SourceFiles.Relative(projectRoot, file), e2e));
        }
        return found.DistinctBy(t => t.Key).ToList();
    }

    public static IEnumerable<DiscoveredTest> Scan(string source, string targetRelative, string projectRelative, bool e2e)
    {
        var lines = new LineIndex(source);
        var depth = 0;
        var blocks = new List<(string Title, int Depth)>();
        string? pending = null;
        foreach (Match m in Token().Matches(source))
        {
            if (m.Groups["open"].Success)
            {
                depth++;
                if (pending is not null) { blocks.Add((pending, depth)); pending = null; }
            }
            else if (m.Groups["close"].Success)
            {
                blocks.RemoveAll(b => b.Depth >= depth);
                depth--;
            }
            else if (m.Groups["call"].Success)
            {
                var title = m.Groups["title"].Value.Replace("\\'", "'").Replace("\\\"", "\"");
                if (m.Value.StartsWith("describe") || m.Value.StartsWith("test.describe")) { pending = title; continue; }
                var chain = blocks.Select(b => b.Title).ToList();
                var suite = chain.Count > 0 ? string.Join(" > ", chain) : targetRelative;
                var (category, reason) = e2e
                    ? (TestCategory.E2E, "framework default")
                    : Classifier.Classify(Regex.Matches(string.Join(' ', chain.Append(title)), @"@(\w+)").Select(x => x.Groups[1].Value),
                        projectRelative, "", Regex.IsMatch(projectRelative, @"\.[jt]sx$") ? TestCategory.Component : TestCategory.Unit);
                yield return new DiscoveredTest($"{targetRelative}::{string.Join(" > ", chain.Append(title))}", title, suite, category, reason,
                    projectRelative, lines.LineOf(m.Index));
            }
        }
    }
}
