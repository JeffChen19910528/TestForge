using System.Xml.Linq;

namespace TestForge.Adapters;

public static class CoverageParsers
{
    /// <summary>Parses Cobertura XML. Files are returned relative to <paramref name="root"/> where possible.</summary>
    /// <param name="withClasses">True only when the producer's class elements are real classes (coverlet). Coverage.py writes one per file.</param>
    public static List<FileCoverage> Cobertura(string path, string root, bool withClasses = false)
    {
        var classes = new Dictionary<(string File, string Name), Dictionary<int, long>>();
        var doc = Load(path);
        if (doc.Root?.Name.LocalName != "coverage") throw new InvalidDataException($"Not a Cobertura report: {path}");
        var sources = doc.Root.Element("sources")?.Elements("source").Select(e => e.Value.Trim()).Where(s => s.Length > 0).ToList() ?? [];
        var files = new Dictionary<string, Acc>(Paths.Comparer);
        foreach (var cls in doc.Descendants("class"))
        {
            var raw = (string?)cls.Attribute("filename") ?? "";
            if (raw.Length == 0) continue;
            var full = Path.IsPathRooted(raw) ? raw
                : sources.Select(s => Path.Combine(s, raw)).FirstOrDefault(File.Exists) ?? Path.Combine(sources.FirstOrDefault() ?? root, raw);
            var file = Normalize(full, root);
            if (!files.TryGetValue(file, out var acc)) files[file] = acc = new Acc();
            // Compiler-generated state machines and closures belong to the class that declares them.
            var name = (string?)cls.Attribute("name") ?? "";
            var cut = new[] { name.IndexOf('/'), name.IndexOf(".<", StringComparison.Ordinal) }.Where(i => i >= 0).DefaultIfEmpty(-1).Min();
            if (cut >= 0) name = name[..cut];
            Dictionary<int, long>? members = null;
            if (withClasses && name.Length > 0 && !classes.TryGetValue((file, name), out members)) classes[(file, name)] = members = [];
            foreach (var line in cls.Element("lines")?.Elements("line") ?? [])
            {
                var number = (int)line.Attribute("number")!;
                if (members is not null) members[number] = Math.Max(members.GetValueOrDefault(number), (long)line.Attribute("hits")!);
                acc.Lines[number] = Math.Max(acc.Lines.GetValueOrDefault(number), (long)line.Attribute("hits")!);
                var condition = (string?)line.Attribute("condition-coverage");
                var open = condition?.IndexOf('(') ?? -1;
                if (open < 0) continue;
                var parts = condition![(open + 1)..].TrimEnd(')').Split('/');
                acc.Branches[number] = (int.Parse(parts[0]), int.Parse(parts[1]));
            }
            foreach (var m in cls.Element("methods")?.Elements("method") ?? [])
            {
                acc.MethodsTotal++;
                if (m.Descendants("line").Any(l => (long)l.Attribute("hits")! > 0)) acc.MethodsCovered++;
            }
        }
        var byFile = classes.ToLookup(c => c.Key.File);
        return files.Select(f => f.Value.ToCoverage(f.Key) with
        {
            Classes = !withClasses ? null : byFile[f.Key].Where(c => c.Value.Count > 0)
                .Select(c => new Domain.ClassCoverage(c.Key.Name, c.Value.Count(l => l.Value > 0), c.Value.Count)).OrderBy(c => c.Name).ToList()
        }).ToList();
    }

    /// <summary>Adds the classes Coverage.py reports in its JSON output (7.5 and later); older versions report none.</summary>
    public static List<FileCoverage> PythonClasses(List<FileCoverage> files, string jsonPath, string root)
    {
        using var json = System.Text.Json.JsonDocument.Parse(File.ReadAllText(jsonPath));
        var found = new Dictionary<string, List<Domain.ClassCoverage>>(Paths.Comparer);
        foreach (var file in json.RootElement.GetProperty("files").EnumerateObject())
        {
            if (!file.Value.TryGetProperty("classes", out var classes)) continue;
            found[Normalize(Path.GetFullPath(Path.Combine(root, file.Name)), root)] = classes.EnumerateObject()
                .Where(c => c.Name.Length > 0)
                .Select(c => new Domain.ClassCoverage(c.Name, c.Value.GetProperty("summary").GetProperty("covered_lines").GetInt32(),
                    c.Value.GetProperty("summary").GetProperty("num_statements").GetInt32()))
                .Where(c => c.LinesTotal > 0).OrderBy(c => c.Name).ToList();
        }
        return files.Select(f => found.TryGetValue(f.File, out var c) ? f with { Classes = c } : f).ToList();
    }

    public static List<FileCoverage> Lcov(string path, string root)
    {
        var result = new List<FileCoverage>();
        Acc? acc = null;
        string file = "";
        int branchesHit = 0, branches = 0, fnHit = 0, fn = 0;
        foreach (var line in File.ReadLines(path))
        {
            var colon = line.IndexOf(':');
            var tag = colon < 0 ? line : line[..colon];
            var value = colon < 0 ? "" : line[(colon + 1)..];
            switch (tag)
            {
                case "SF":
                    acc = new Acc(); branchesHit = branches = fnHit = fn = 0;
                    file = Normalize(Path.IsPathRooted(value) ? value : Path.Combine(root, value), root);
                    break;
                case "DA" when acc is not null:
                    var p = value.Split(',');
                    acc.Lines[int.Parse(p[0])] = long.Parse(p[1]);
                    break;
                case "BRF": branches = int.Parse(value); break;
                case "BRH": branchesHit = int.Parse(value); break;
                case "FNF": fn = int.Parse(value); break;
                case "FNH": fnHit = int.Parse(value); break;
                case "end_of_record" when acc is not null:
                    var c = acc.ToCoverage(file);
                    result.Add(c with { BranchesCovered = branchesHit, BranchesTotal = branches, MethodsCovered = fnHit, MethodsTotal = fn });
                    acc = null;
                    break;
            }
        }
        return result;
    }

    public static XDocument Load(string path)
    {
        // DTDs are ignored and external entities never resolved: reports come from untrusted projects.
        using var reader = System.Xml.XmlReader.Create(path, new System.Xml.XmlReaderSettings { DtdProcessing = System.Xml.DtdProcessing.Ignore, XmlResolver = null });
        return XDocument.Load(reader);
    }

    private static string Normalize(string full, string root)
    {
        full = Path.GetFullPath(full);
        var rel = Path.GetRelativePath(root, full);
        return (rel.StartsWith("..") || Path.IsPathRooted(rel) ? full : rel).Replace('\\', '/');
    }

    private class Acc
    {
        public readonly SortedDictionary<int, long> Lines = [];
        public readonly Dictionary<int, (int Hit, int Total)> Branches = [];
        public int MethodsCovered, MethodsTotal;
        public FileCoverage ToCoverage(string file) => new(file, Lines.Count(l => l.Value > 0), Lines.Count,
            Branches.Values.Sum(b => b.Hit), Branches.Values.Sum(b => b.Total), MethodsCovered, MethodsTotal,
            Lines.Where(l => l.Value == 0).Select(l => l.Key).ToList());
    }
}
