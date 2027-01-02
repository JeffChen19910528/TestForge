using System.Text.RegularExpressions;

namespace TestForge.Adapters.DotNet;

/// <summary>Finds attributed test methods by reading source; nothing is compiled or loaded.</summary>
public static partial class CSharpScanner
{
    // Comments and string literals, so braces inside them do not disturb nesting.
    [GeneratedRegex(""""//[^\n]*|/\*[\s\S]*?\*/|"""[\s\S]*?"""|@"(?:""|[^"])*"|"(?:\\.|[^"\\\n])*"|'(?:\\.|[^'\\\n])'"""")]
    private static partial Regex Noise();

    [GeneratedRegex(@"(?<ns>\bnamespace\s+(?<nsname>[\w.]+)\s*(?<nsend>[;{]))|(?<type>\b(?:class|record|struct)\s+(?<typename>[A-Za-z_]\w*))|(?<attr>(?<=(?:^|[\]\{\};])\s*)\[(?:[^\[\]]|\[[^\]]*\])*\])|(?<method>\b(?:public|internal)\s+(?:(?:static|async|virtual|override|sealed|new)\s+)*[\w<>\[\],.?]+\s+(?<mname>[A-Za-z_]\w*)\s*(?:<[^>]*>)?\()|(?<open>\{)|(?<close>\})|(?<semi>;)", RegexOptions.Multiline)]
    private static partial Regex Token();

    private static readonly Regex TestAttribute = new(@"[\[,]\s*(?:[\w.]+\.)?(Fact|Theory|Test|TestCase|TestCaseSource|TestMethod|DataTestMethod)(Attribute)?\s*[\](,]");
    private static readonly Regex Tag = new(@"(?:Trait\(\s*""Category""\s*,\s*|(?:Test)?Category\(\s*)""([^""]+)""");

    public static IEnumerable<DiscoveredTest> Scan(string source, string relativePath)
    {
        // Same-length masking keeps offsets, so attribute text can be read back from the original.
        var masked = Noise().Replace(source, m => m.Value.StartsWith('/') ? new string(' ', m.Length) : "\"" + new string('_', Math.Max(0, m.Length - 2)) + "\"");
        var lines = new LineIndex(source);
        var depth = 0;
        var types = new List<(string Name, int Depth, List<string> Tags)>();
        var spaces = new List<(string Name, int Depth)>();
        var fileSpace = "";
        var attributes = new List<string>();
        string? pendingType = null;
        List<string> pendingTags = [];

        foreach (Match m in Token().Matches(masked))
        {
            if (m.Groups["ns"].Success)
            {
                if (m.Groups["nsend"].Value == ";") fileSpace = m.Groups["nsname"].Value;
                else spaces.Add((m.Groups["nsname"].Value, ++depth));
            }
            else if (m.Groups["attr"].Success) attributes.Add(source.Substring(m.Index, m.Length));
            else if (m.Groups["type"].Success)
            {
                pendingType = m.Groups["typename"].Value;
                pendingTags = Tags(attributes);
                attributes.Clear();
            }
            else if (m.Groups["method"].Success)
            {
                if (types.Count > 0 && attributes.Any(a => TestAttribute.IsMatch(a)))
                {
                    var space = string.Join('.', new[] { fileSpace }.Concat(spaces.Select(s => s.Name)).Where(s => s.Length > 0));
                    var suite = string.Join('+', types.Select(t => t.Name));
                    if (space.Length > 0) suite = space + "." + suite;
                    var name = m.Groups["mname"].Value;
                    var (category, reason) = Classifier.Classify(Tags(attributes).Concat(types.AsEnumerable().Reverse().SelectMany(t => t.Tags)), relativePath, suite, Domain.TestCategory.Unit);
                    yield return new DiscoveredTest($"{suite}.{name}", name, suite, category, reason, relativePath, lines.LineOf(m.Index));
                }
                attributes.Clear();
            }
            else if (m.Groups["open"].Success)
            {
                depth++;
                if (pendingType is not null) types.Add((pendingType, depth, pendingTags));
                pendingType = null;
                attributes.Clear();
            }
            else if (m.Groups["close"].Success)
            {
                types.RemoveAll(t => t.Depth >= depth);
                spaces.RemoveAll(s => s.Depth >= depth);
                depth--;
                attributes.Clear();
            }
            else { pendingType = null; attributes.Clear(); }
        }
    }

    private static List<string> Tags(IEnumerable<string> attributes) =>
        attributes.SelectMany(a => Tag.Matches(a).Select(m => m.Groups[1].Value)).ToList();
}
