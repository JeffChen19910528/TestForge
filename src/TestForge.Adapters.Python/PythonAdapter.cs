using System.Text.Json;
using System.Text.RegularExpressions;
using TestForge.Domain;

namespace TestForge.Adapters.Python;

/// <summary>pytest and unittest, with Coverage.py when it is installed in the interpreter used.</summary>
public class PythonAdapter(string framework) : ITestAdapter
{
    public string Framework => framework;
    private bool IsPytest => framework == "pytest";

    public Task<IReadOnlyList<DiscoveredTest>> DiscoverAsync(string projectRoot, TestTarget target, IReadOnlyList<(string, string)> definitions, CancellationToken ct)
    {
        var directory = Path.GetFullPath(Path.Combine(projectRoot, target.Path));
        var found = new List<DiscoveredTest>();
        foreach (var file in SourceFiles.Enumerate(directory))
        {
            ct.ThrowIfCancellationRequested();
            var name = Path.GetFileName(file);
            if (!name.EndsWith(".py") || !(name.StartsWith("test") || (IsPytest && name.EndsWith("_test.py")))) continue;
            found.AddRange(Scan(File.ReadAllText(file), SourceFiles.Relative(directory, file), SourceFiles.Relative(projectRoot, file), IsPytest));
        }
        return Task.FromResult<IReadOnlyList<DiscoveredTest>>(found.DistinctBy(t => t.Key).ToList());
    }

    public static IEnumerable<DiscoveredTest> Scan(string source, string targetRelative, string projectRelative, bool pytest)
    {
        string? type = null;
        var typeIsTestCase = false;
        var typeMarks = new List<string>();
        var marks = new List<string>();
        var fileMarks = Regex.Matches(source, @"^pytestmark\s*=.*?mark\.(\w+)", RegexOptions.Multiline).Select(m => m.Groups[1].Value).ToList();
        var module = targetRelative[..^3].Replace('/', '.');
        var lines = source.Split('\n');
        string? quote = null;
        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i].TrimEnd('\r');
            // Skip the inside of docstrings, which often contain example code.
            if (quote is not null) { if (line.Contains(quote)) quote = null; continue; }
            var triple = Regex.Match(line, "\"\"\"|'''");
            if (triple.Success && line.IndexOf(triple.Value, triple.Index + 3, StringComparison.Ordinal) < 0) { quote = triple.Value; continue; }

            var mark = Regex.Match(line, @"^\s*@pytest\.mark\.(\w+)");
            if (mark.Success) { marks.Add(mark.Groups[1].Value); continue; }
            var cls = Regex.Match(line, @"^class\s+(\w+)\s*(\(.*\))?\s*:");
            if (cls.Success)
            {
                type = cls.Groups[1].Value;
                typeIsTestCase = cls.Groups[2].Value.Contains("TestCase");
                typeMarks = [.. marks];
                marks.Clear();
                continue;
            }
            var def = Regex.Match(line, @"^(\s*)(?:async\s+)?def\s+(test\w*)\s*\(");
            if (!def.Success)
            {
                if (line.Length > 0 && !char.IsWhiteSpace(line[0]) && !line.StartsWith('@') && !line.StartsWith('#') && !line.StartsWith(')')) { type = null; marks.Clear(); }
                continue;
            }
            var indent = def.Groups[1].Length;
            var name = def.Groups[2].Value;
            var inClass = indent > 0 && type is not null;
            var include = pytest
                ? indent == 0 || (inClass && indent <= 4 && (type!.StartsWith("Test") || typeIsTestCase))
                : inClass && indent <= 4 && typeIsTestCase;
            if (include)
            {
                var key = pytest
                    ? inClass ? $"{targetRelative}::{type}::{name}" : $"{targetRelative}::{name}"
                    : $"{module}.{type}.{name}";
                var suite = inClass ? $"{module}.{type}" : module;
                var tags = marks.Concat(inClass ? typeMarks : []).Concat(fileMarks);
                var (category, reason) = Classifier.Classify(tags, projectRelative, suite, TestCategory.Unit);
                yield return new DiscoveredTest(key, name, suite, category, reason, projectRelative, i + 1);
            }
            marks.Clear();
        }
    }

    public async Task<AdapterRunResult> RunAsync(RunContext context, CancellationToken ct)
    {
        var result = new AdapterRunResult();
        var python = FindPython(context);
        var scripts = Path.Combine(context.WorkDirectory, "py");
        Extract(scripts);
        var report = Path.Combine(context.OutputDirectory, "results.json");
        var data = Path.Combine(context.WorkDirectory, ".coverage");
        var env = new Dictionary<string, string>
        {
            ["PYTHONDONTWRITEBYTECODE"] = "1",
            ["TESTFORGE_RESULTS"] = report,
            ["PYTHONPATH"] = context.Environment.TryGetValue("PYTHONPATH", out var existing) ? scripts + Path.PathSeparator + existing : scripts
        };

        var modules = IsPytest ? "import pytest" : "import unittest";
        var probe = await context.Processes.RunAsync(context.Spec(python, ["-c", modules]), ct);
        if (probe.StartError is not null || probe.ExitCode != 0)
        {
            result.InfrastructureError = probe.StartError is not null
                ? $"Python was not found ({probe.StartError}). Install Python 3.9+ or set the interpreter path in project settings."
                : $"{framework} is not installed for {python}. Run: {python} -m pip install {framework}";
            return result;
        }
        var coverage = false;
        if (context.Settings.CollectCoverage)
        {
            coverage = (await context.Processes.RunAsync(context.Spec(python, ["-c", "import coverage"]), ct)).ExitCode == 0;
            if (!coverage) result.Warnings.Add($"Coverage unavailable: install Coverage.py with '{python} -m pip install coverage'.");
        }

        List<string> args = [];
        if (coverage)
            args.AddRange(["-m", "coverage", "run", $"--data-file={data}", "--branch", "--source=.",
                "--omit=*/test_*.py,*_test.py,*/tests/*,*conftest.py,*/.venv/*,*/venv/*"]);
        if (IsPytest)
        {
            args.AddRange(["-m", "pytest", "-p", "tf_pytest_plugin", "-p", "no:cacheprovider", "--rootdir", "."]);
            if (context.Selection is { } keys) args.AddRange(keys);
        }
        else
        {
            args.Add(Path.Combine(scripts, "tf_unittest_runner.py"));
            if (context.Selection is { } keys)
            {
                var list = Path.Combine(context.WorkDirectory, "selection.json");
                File.WriteAllText(list, JsonSerializer.Serialize(keys));
                env["TESTFORGE_SELECTION"] = list;
            }
        }

        var process = await context.Processes.RunAsync(context.Spec(python, args, extra: env), ct);
        if (!Results.CheckProcess(result, process, File.Exists(report), framework)) return result;
        Read(report, result);

        if (coverage)
        {
            var xml = Path.Combine(context.OutputDirectory, "coverage.xml");
            var export = await context.Processes.RunAsync(context.Spec(python, ["-m", "coverage", "xml", $"--data-file={data}", "-o", xml]), ct);
            var json = Path.Combine(context.OutputDirectory, "coverage.json");
            await context.Processes.RunAsync(context.Spec(python, ["-m", "coverage", "json", $"--data-file={data}", "-o", json]), ct);
            if (File.Exists(xml)) result.Coverage = CoverageParsers.Cobertura(xml, context.ProjectRoot);
            if (result.Coverage is not null && File.Exists(json)) result.Coverage = CoverageParsers.PythonClasses(result.Coverage, json, context.ProjectRoot);
            if (result.Coverage is null) result.Warnings.Add("Coverage.py could not create a report: " + Results.Tail(export.StdOut + export.StdErr, 500));
        }
        return result;
    }

    public static void Read(string path, AdapterRunResult result)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        var rows = doc.RootElement.GetProperty("results").EnumerateArray().Select(r =>
        {
            string? Text(string n) => r.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String && v.GetString()!.Length > 0 ? v.GetString() : null;
            var raw = r.GetProperty("key").GetString()!;
            var key = Regex.Replace(raw, @"\[.*\]$", "");
            var cut = key.Contains("::") ? key.LastIndexOf("::", StringComparison.Ordinal) : key.LastIndexOf('.');
            return new NormalizedResult
            {
                Key = key,
                Name = cut < 0 ? key : key[(cut + (key.Contains("::") ? 2 : 1))..],
                Suite = cut < 0 ? "" : key[..cut],
                Status = Enum.Parse<TestStatus>(r.GetProperty("status").GetString()!),
                DurationMs = r.TryGetProperty("durationMs", out var d) ? d.GetDouble() : 0,
                ErrorMessage = Text("errorMessage"), ExceptionType = Text("exceptionType"), StackTrace = Text("stackTrace"),
                StdOut = Text("stdOut"), StdErr = Text("stdErr"),
                SourceLine = r.TryGetProperty("sourceLine", out var l) ? l.GetInt32() : null
            };
        });
        result.Results.AddRange(Results.Aggregate(rows.ToList()));
        var errors = doc.RootElement.GetProperty("errors").EnumerateArray().Select(e => e.GetString()).ToList();
        if (errors.Count > 0) result.InfrastructureError = "Test collection failed:\n" + Results.Tail(string.Join("\n", errors));
    }

    private static string FindPython(RunContext context)
    {
        if (!string.IsNullOrWhiteSpace(context.Settings.PythonPath)) return context.Settings.PythonPath;
        string[] relative = OperatingSystem.IsWindows() ? ["Scripts/python.exe"] : ["bin/python"];
        foreach (var root in new[] { context.TargetDirectory, context.ProjectRoot })
            foreach (var venv in new[] { ".venv", "venv" })
                foreach (var r in relative)
                {
                    var candidate = Path.Combine(root, venv, r);
                    if (File.Exists(candidate)) return candidate;
                }
        return OperatingSystem.IsWindows() ? "python" : "python3";
    }

    private static void Extract(string directory)
    {
        Directory.CreateDirectory(directory);
        var assembly = typeof(PythonAdapter).Assembly;
        foreach (var name in assembly.GetManifestResourceNames().Where(n => n.EndsWith(".py")))
        {
            var file = name.Split('.')[^2] + ".py";
            using var stream = assembly.GetManifestResourceStream(name)!;
            using var target = File.Create(Path.Combine(directory, file));
            stream.CopyTo(target);
        }
    }
}
