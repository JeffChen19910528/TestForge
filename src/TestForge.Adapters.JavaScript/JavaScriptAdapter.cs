using System.Text.Json;
using System.Text.RegularExpressions;
using TestForge.Domain;

namespace TestForge.Adapters.JavaScript;

internal static class Node
{
    /// <summary>Finds a locally installed tool, looking upwards from the target but not above the project root.</summary>
    public static string? FindModule(RunContext context, string relative)
    {
        var root = Path.GetFullPath(context.ProjectRoot);
        for (var dir = context.TargetDirectory; dir is not null && dir.Length >= root.Length; dir = Path.GetDirectoryName(dir))
        {
            var candidate = Path.Combine(dir, "node_modules", relative);
            if (File.Exists(candidate)) return candidate;
        }
        return null;
    }
}

/// <summary>Vitest and Jest: both emit the same JSON report shape, and LCOV coverage.</summary>
public class JavaScriptAdapter(string framework) : ITestAdapter
{
    public string Framework => framework;
    private bool IsVitest => framework == "vitest";

    public Task<IReadOnlyList<DiscoveredTest>> DiscoverAsync(string projectRoot, TestTarget target, IReadOnlyList<(string, string)> definitions, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<DiscoveredTest>>(JavaScriptScanner.Directory(projectRoot, target, e2e: false, ct));

    public async Task<AdapterRunResult> RunAsync(RunContext context, CancellationToken ct)
    {
        var result = new AdapterRunResult();
        var script = Node.FindModule(context, IsVitest ? "vitest/vitest.mjs" : "jest/bin/jest.js");
        if (script is null)
        {
            result.InfrastructureError = $"{framework} is not installed in {context.Target.Path}. Run 'npm install' (or 'npm install -D {framework}') in that directory.";
            return result;
        }
        var report = Path.Combine(context.OutputDirectory, "results.json");
        var coverageDir = Path.Combine(context.OutputDirectory, "coverage");
        var coverage = context.Settings.CollectCoverage;
        if (coverage && IsVitest && Node.FindModule(context, "@vitest/coverage-v8/package.json") is null && Node.FindModule(context, "@vitest/coverage-istanbul/package.json") is null)
        {
            coverage = false;
            result.Warnings.Add("Coverage unavailable: run 'npm install -D @vitest/coverage-v8'.");
        }

        List<string> args = [script];
        if (IsVitest)
        {
            args.AddRange(["run", "--reporter=default", "--reporter=json", $"--outputFile.json={report}"]);
            if (coverage)
            {
                args.AddRange(["--coverage.enabled=true", "--coverage.reporter=lcovonly", $"--coverage.reportsDirectory={coverageDir}", "--coverage.reportOnFailure=true"]);
                if (Node.FindModule(context, "@vitest/coverage-v8/package.json") is null) args.Add("--coverage.provider=istanbul");
            }
        }
        else
        {
            args.AddRange(["--ci", "--json", $"--outputFile={report}", "--testLocationInResults", "--no-cache"]);
            if (coverage) args.AddRange(["--coverage", "--coverageReporters=lcovonly", $"--coverageDirectory={coverageDir}"]);
        }
        if (context.Selection is { } keys)
        {
            var parts = keys.Select(k => k.Split("::", 2)).ToList();
            var files = parts.Select(p => p[0]).Distinct();
            args.AddRange(IsVitest ? files : files.Select(Regex.Escape));
            var names = parts.Where(p => p.Length == 2).Select(p => Regex.Escape(p[1].Replace(" > ", " ")).Replace("\\ ", " "));
            args.AddRange(["-t", $"^(?:{string.Join('|', names)})$"]);
        }

        var process = await context.Processes.RunAsync(context.Spec("node", args, extra: new Dictionary<string, string> { ["CI"] = "1" }), ct);
        if (process.StartError is not null) process = process with { StartError = "Node.js was not found. Install Node.js 20+ and make sure 'node' is on PATH." };
        if (!Results.CheckProcess(result, process, File.Exists(report), framework)) return result;
        Read(report, context.TargetDirectory, result);

        if (coverage)
        {
            var lcov = Path.Combine(coverageDir, "lcov.info");
            if (File.Exists(lcov))
            {
                // LCOV paths are relative to the directory the tool ran in.
                result.Coverage = CoverageParsers.Lcov(lcov, context.TargetDirectory)
                    .Select(f => f with { File = SourceFiles.Relative(context.ProjectRoot, Path.GetFullPath(Path.Combine(context.TargetDirectory, f.File))) }).ToList();
            }
            else result.Warnings.Add($"{framework} did not write a coverage report.");
        }
        return result;
    }

    public static void Read(string path, string directory, AdapterRunResult result)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        var rows = new List<NormalizedResult>();
        var loadErrors = new List<string>();
        foreach (var file in doc.RootElement.GetProperty("testResults").EnumerateArray())
        {
            var name = SourceFiles.Relative(directory, file.GetProperty("name").GetString()!);
            var assertions = file.GetProperty("assertionResults").EnumerateArray().ToList();
            if (assertions.Count == 0 && file.TryGetProperty("status", out var fs) && fs.GetString() == "failed")
                loadErrors.Add($"{name}: {(file.TryGetProperty("message", out var msg) ? msg.GetString() : "failed to load")}");
            foreach (var a in assertions)
            {
                var ancestors = a.GetProperty("ancestorTitles").EnumerateArray().Select(x => x.GetString()!).Where(x => x.Length > 0).ToList();
                var title = a.GetProperty("title").GetString()!;
                var messages = a.TryGetProperty("failureMessages", out var fm) && fm.ValueKind == JsonValueKind.Array
                    ? string.Join("\n", fm.EnumerateArray().Select(x => x.GetString())) : "";
                var clean = Regex.Replace(messages, @"\x1B\[[0-9;]*m", "");
                var type = Regex.Match(clean, @"^(\w*(?:Error|Exception))\b");
                rows.Add(new NormalizedResult
                {
                    Key = $"{name}::{string.Join(" > ", ancestors.Append(title))}",
                    Name = title,
                    Suite = ancestors.Count > 0 ? string.Join(" > ", ancestors) : name,
                    Status = a.GetProperty("status").GetString() switch
                    {
                        "passed" => TestStatus.Passed,
                        "failed" => TestStatus.Failed,
                        "pending" or "skipped" or "todo" or "disabled" => TestStatus.Skipped,
                        _ => TestStatus.NotRun
                    },
                    DurationMs = a.TryGetProperty("duration", out var d) && d.ValueKind == JsonValueKind.Number ? d.GetDouble() : 0,
                    ErrorMessage = clean.Length == 0 ? null : clean.Split('\n')[0],
                    StackTrace = clean.Length == 0 ? null : clean,
                    ExceptionType = type.Success ? type.Groups[1].Value : null
                });
            }
        }
        result.Results.AddRange(Results.Aggregate(rows));
        if (loadErrors.Count > 0) result.InfrastructureError = "Test files failed to load:\n" + Results.Tail(string.Join("\n", loadErrors));
    }
}

/// <summary>Existing @playwright/test projects.</summary>
public class PlaywrightTestAdapter : ITestAdapter
{
    public string Framework => "playwright";

    public Task<IReadOnlyList<DiscoveredTest>> DiscoverAsync(string projectRoot, TestTarget target, IReadOnlyList<(string, string)> definitions, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<DiscoveredTest>>(JavaScriptScanner.Directory(projectRoot, target, e2e: true, ct));

    public async Task<AdapterRunResult> RunAsync(RunContext context, CancellationToken ct)
    {
        var result = new AdapterRunResult();
        var cli = Node.FindModule(context, "@playwright/test/cli.js");
        if (cli is null)
        {
            result.InfrastructureError = "@playwright/test is not installed. Run 'npm install' in the project, then 'npx playwright install chromium'.";
            return result;
        }
        var report = Path.Combine(context.OutputDirectory, "results.json");
        List<string> args = [cli, "test", "--reporter=list,json", $"--output={Path.Combine(context.OutputDirectory, "artifacts")}", "--trace=retain-on-failure", "--retries=0"];
        if (context.Selection is { } keys)
        {
            var parts = keys.Select(k => k.Split("::", 2)).ToList();
            args.AddRange(parts.Select(p => Regex.Escape(p[0])).Distinct());
            args.AddRange(["--grep", string.Join('|', parts.Where(p => p.Length == 2).Select(p => Regex.Escape(p[1].Replace(" > ", " ")).Replace("\\ ", " ") + "$"))]);
        }
        var env = new Dictionary<string, string> { ["PLAYWRIGHT_JSON_OUTPUT_NAME"] = report, ["CI"] = "1" };
        var process = await context.Processes.RunAsync(context.Spec("node", args, extra: env), ct);
        if (!Results.CheckProcess(result, process, File.Exists(report), "playwright test")) return result;
        Read(report, context.TargetDirectory, result);
        return result;
    }

    public static void Read(string path, string directory, AdapterRunResult result)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        var rootDir = doc.RootElement.GetProperty("config").GetProperty("rootDir").GetString()!;
        var rows = new List<NormalizedResult>();

        void Visit(JsonElement suite, List<string> titles, bool isFile)
        {
            var chain = isFile ? titles : [.. titles, suite.GetProperty("title").GetString()!];
            if (suite.TryGetProperty("specs", out var specs))
                foreach (var spec in specs.EnumerateArray())
                {
                    var file = SourceFiles.Relative(directory, Path.Combine(rootDir, spec.GetProperty("file").GetString()!));
                    var title = spec.GetProperty("title").GetString()!;
                    foreach (var test in spec.GetProperty("tests").EnumerateArray())
                    {
                        var last = test.GetProperty("results").EnumerateArray().LastOrDefault();
                        var has = last.ValueKind == JsonValueKind.Object;
                        var status = test.GetProperty("status").GetString() == "skipped" ? TestStatus.Skipped
                            : !has ? TestStatus.NotRun
                            : last.GetProperty("status").GetString() switch
                            {
                                "passed" => test.GetProperty("status").GetString() == "unexpected" ? TestStatus.Failed : TestStatus.Passed,
                                "timedOut" => TestStatus.TimedOut,
                                "skipped" => TestStatus.Skipped,
                                "interrupted" => TestStatus.Cancelled,
                                _ => test.GetProperty("status").GetString() == "expected" ? TestStatus.Passed : TestStatus.Failed
                            };
                        string? Error(string n) => has && last.TryGetProperty("error", out var e) && e.TryGetProperty(n, out var v) ? Strip(v.GetString()) : null;
                        string Stream(string n) => has && last.TryGetProperty(n, out var a)
                            ? string.Concat(a.EnumerateArray().Select(x => x.TryGetProperty("text", out var t) ? t.GetString() : "")) : "";
                        var message = Error("message");
                        // A missing browser is an environment problem, not a failing test.
                        if (message?.Contains("Executable doesn't exist") == true)
                        {
                            status = TestStatus.InfrastructureError;
                            message = "Browser runtime is missing. Run 'npx playwright install' in the project.\n" + message;
                        }
                        rows.Add(new NormalizedResult
                        {
                            Key = $"{file}::{string.Join(" > ", chain.Append(title))}",
                            Name = title,
                            Suite = chain.Count > 0 ? string.Join(" > ", chain) : file,
                            Status = status,
                            DurationMs = has ? last.GetProperty("duration").GetDouble() : 0,
                            ErrorMessage = message, StackTrace = Error("stack"),
                            StdOut = Stream("stdout"), StdErr = Stream("stderr"),
                            SourceFile = file, SourceLine = spec.GetProperty("line").GetInt32()
                        });
                    }
                }
            if (suite.TryGetProperty("suites", out var children))
                foreach (var child in children.EnumerateArray()) Visit(child, chain, false);
        }

        foreach (var suite in doc.RootElement.GetProperty("suites").EnumerateArray()) Visit(suite, [], true);
        result.Results.AddRange(Results.Aggregate(rows));
        if (doc.RootElement.TryGetProperty("errors", out var errors) && errors.GetArrayLength() > 0)
            result.InfrastructureError = string.Join("\n", errors.EnumerateArray().Select(e => Strip(e.GetProperty("message").GetString())));
    }

    private static string? Strip(string? s) => s is null ? null : Regex.Replace(s, @"\x1B\[[0-9;]*m", "");
}
