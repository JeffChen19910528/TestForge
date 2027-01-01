using System.Text.RegularExpressions;
using TestForge.Domain;

namespace TestForge.Adapters.DotNet;

/// <summary>xUnit, NUnit and MSTest through <c>dotnet test</c> with TRX results and Coverlet coverage.</summary>
public partial class DotNetAdapter(string framework) : ITestAdapter
{
    public string Framework => framework;

    public Task<IReadOnlyList<DiscoveredTest>> DiscoverAsync(string projectRoot, TestTarget target, IReadOnlyList<(string, string)> definitions, CancellationToken ct)
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(Path.Combine(projectRoot, target.Path)))!;
        var found = new List<DiscoveredTest>();
        foreach (var file in SourceFiles.Enumerate(directory).Where(f => f.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)))
        {
            ct.ThrowIfCancellationRequested();
            found.AddRange(CSharpScanner.Scan(File.ReadAllText(file), SourceFiles.Relative(projectRoot, file)));
        }
        return Task.FromResult<IReadOnlyList<DiscoveredTest>>(found.DistinctBy(t => t.Key).ToList());
    }

    public async Task<AdapterRunResult> RunAsync(RunContext context, CancellationToken ct)
    {
        var result = new AdapterRunResult();
        // Build in a copy so that no bin/obj is ever written into the user's source tree.
        var workspace = Path.Combine(context.WorkDirectory, "src");
        Copy(context.ProjectRoot, workspace);
        var projectFile = Path.Combine(workspace, context.Target.Path);
        var reports = Path.Combine(context.OutputDirectory, "trx");
        List<string> args = ["test", projectFile, "--logger", "trx;LogFilePrefix=results", "--results-directory", reports,
            "-nodeReuse:false", "-p:UseSharedCompilation=false"];
        var collect = context.Settings.CollectCoverage && File.ReadAllText(projectFile).Contains("coverlet.collector", StringComparison.OrdinalIgnoreCase);
        if (collect) args.AddRange(["--collect", "XPlat Code Coverage"]);
        else if (context.Settings.CollectCoverage)
            result.Warnings.Add($"Coverage unavailable for {context.Target.Path}: add the 'coverlet.collector' package to the test project.");
        if (context.Selection is { } keys)
            args.AddRange(["--filter", string.Join('|', keys.Select(k => $"FullyQualifiedName={EscapeFilter(k)}"))]);

        var process = await context.Processes.RunAsync(context.Spec("dotnet", args, workspace), ct);
        // A multi-targeted project writes one TRX per target framework.
        var trx = Directory.Exists(reports) ? Directory.GetFiles(reports, "*.trx") : [];
        if (!Results.CheckProcess(result, process, trx.Length > 0, "dotnet test")) return result;

        string? runError = null;
        var parsed = new List<NormalizedResult>();
        foreach (var file in trx)
        {
            parsed.AddRange(TrxParser.Parse(file, out var error));
            runError ??= error;
        }
        result.Results.AddRange(Results.Aggregate(parsed));
        if (runError is not null) result.InfrastructureError = runError;
        else if (process.ExitCode != 0 && result.Results.All(r => r.Status is TestStatus.Passed or TestStatus.Skipped))
            result.InfrastructureError = $"dotnet test exited with code {process.ExitCode} although no test failed.\n{Results.Tail(process.StdOut + process.StdErr)}";

        if (collect)
        {
            var files = Directory.GetFiles(reports, "coverage.cobertura.xml", SearchOption.AllDirectories);
            if (files.Length > 0)
                result.Coverage = files.SelectMany(f => CoverageParsers.Cobertura(f, workspace, withClasses: true)).GroupBy(f => f.File)
                    .Select(g => g.MaxBy(f => f.LinesCovered)!).ToList();
            else result.Warnings.Add("Coverlet did not produce a coverage report.");
        }
        return result;
    }

    private static string EscapeFilter(string value) => Regex.Replace(value, @"[\\()&|=!~]", m => "\\" + m.Value);

    private static void Copy(string from, string to)
    {
        string[] skip = ["bin", "obj", ".git", ".vs", "node_modules", "TestResults"];
        Directory.CreateDirectory(to);
        foreach (var file in Directory.GetFiles(from)) File.Copy(file, Path.Combine(to, Path.GetFileName(file)), true);
        foreach (var dir in Directory.GetDirectories(from))
            if (!skip.Contains(Path.GetFileName(dir), StringComparer.OrdinalIgnoreCase) && (File.GetAttributes(dir) & FileAttributes.ReparsePoint) == 0)
                Copy(dir, Path.Combine(to, Path.GetFileName(dir)));
    }
}
