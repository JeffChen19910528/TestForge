using TestForge.Adapters;
using TestForge.Application;
using TestForge.Domain;
using TestForge.Reporting;

/// <summary>Discovering and running tests, and looking at the results.</summary>
internal static class TestCommands
{
    public static int Discover(CliContext cli)
    {
        var projects = cli.Get<ProjectService>();
        var project = projects.Rescan(projects.Find(cli.Arguments.Arg(2)).Id);
        var tests = cli.Get<ProjectQueries>().Tests(project.Id);
        foreach (var t in tests.OrderBy(t => t.Framework).ThenBy(t => t.Key)) Console.WriteLine($"{t.Category,-12} {t.Framework,-10} {t.Key}");
        Console.WriteLine($"{tests.Count} test(s).");
        foreach (var w in project.Scan.Warnings) Console.WriteLine("warning: " + w);
        return 0;
    }

    public static async Task<int> Run(CliContext cli)
    {
        var arguments = cli.Arguments;
        var projects = cli.Get<ProjectService>();
        var executions = cli.Get<ExecutionService>();
        var trust = arguments.Flag("--trust");
        var types = arguments.Options("--type");
        var keys = arguments.Options("--test");
        var failed = arguments.Flag("--failed");
        var regression = arguments.Flag("--regression");
        var all = arguments.Flag("--all");
        if (arguments.Count != 3) throw new ArgumentException("Usage: testforge test run <project> [options]. Unknown or missing argument.");
        if (new[] { types.Count > 0, keys.Count > 0, failed, regression, all }.Count(x => x) > 1) throw new ArgumentException("Choose only one of --all, --type, --failed, --regression, --test.");
        var project = projects.Rescan(projects.Find(arguments[2]).Id);
        if (trust) projects.Update(project.Id, null, true, null);

        var request = new RunRequest { Mode = failed ? RunMode.Failed : regression ? RunMode.Regression : RunMode.All };
        if (types.Count > 0)
        {
            request.Mode = RunMode.Category;
            request.Categories = types.Select(t => Classifier.FromWord(t) ?? throw new ArgumentException($"Unknown category '{t}'.")).ToList();
        }
        if (keys.Count > 0)
        {
            var tests = cli.Get<ProjectQueries>().Tests(project.Id);
            request.Mode = RunMode.Selected;
            request.TestIds = keys.SelectMany(k => tests.Where(t => t.Key == k || t.Id.ToString() == k) is var m && m.Any() ? m.Select(t => t.Id) : throw new ArgumentException($"No test '{k}'.")).ToList();
        }
        var created = executions.Create(project.Id, request);
        var result = await executions.RunAsync(created.Id, cli.Cancellation, Console.WriteLine);
        foreach (var rule in result.GateRules) Console.WriteLine($"  [{rule.Status}] {rule.Rule}: {rule.Detail}");
        foreach (var w in result.Warnings) Console.WriteLine("warning: " + w);
        Console.WriteLine($"Execution id: {result.Id}");
        return ExitCode(result);
    }

    public static int Coverage(CliContext cli)
    {
        var project = cli.Get<ProjectService>().Find(cli.Arguments.Arg(1));
        var coverage = cli.Get<ProjectQueries>().Coverage(project.Id);
        if (coverage.Latest is not { } latest) { Console.WriteLine("Coverage is unavailable: no completed full run has measured it."); return 0; }
        Console.WriteLine($"Line {latest.LineCoverage:F1}%  Branch {(latest.BranchCoverage is { } b ? $"{b:F1}%" : "unavailable")}  ({latest.StartedAt:u})");
        foreach (var c in coverage.Files.OrderBy(c => c.File))
            Console.WriteLine($"  {(c.LinesTotal == 0 ? "   n/a" : $"{100.0 * c.LinesCovered / c.LinesTotal,5:F1}%")}  {c.File}");
        return 0;
    }

    public static int Report(CliContext cli)
    {
        var format = cli.Arguments.Single("--format") ?? "html";
        var output = cli.Arguments.Single("--output");
        var (content, _) = ReportWriter.Write(cli.Get<ExecutionService>().Report(Guid.Parse(cli.Arguments.Arg(1))), format);
        if (output is null) Console.WriteLine(content);
        else { DiskErrors.WriteAtomically(output, content); Console.WriteLine($"Report written to {Path.GetFullPath(output)}."); }
        return 0;
    }

    public static int History(CliContext cli)
    {
        var project = cli.Get<ProjectService>().Find(cli.Arguments.Arg(1));
        foreach (var e in cli.Get<ExecutionQueries>().All(project.Id))
            Console.WriteLine($"{e.Id}  {e.QueuedAt.ToLocalTime():yyyy-MM-dd HH:mm}  {e.Mode,-10} {e.State,-9} pass {e.Passed} fail {e.Failed} skip {e.Skipped} error {e.Errors + e.TimedOut}  gate {e.GateStatus}");
        return 0;
    }

    public static int Pin(CliContext cli)
    {
        var id = Guid.Parse(cli.Arguments.Arg(1));
        var execution = cli.Get<ExecutionService>().Pin(id, cli.Arguments.Command == "pin");
        Console.WriteLine($"Execution {id} is {(execution.Pinned ? "pinned: cleanup keeps it" : "no longer pinned")}.");
        return 0;
    }

    private static int ExitCode(TestExecution e) =>
        e.State == RunState.Cancelled ? 5
        : e.State == RunState.Faulted || e.Errors > 0 || e.TimedOut > 0 ? 3
        : e.Failed > 0 ? 1
        : e.GateStatus == GateStatus.Failed ? 2
        // A run that executed nothing proves nothing.
        : e.Total == 0 ? 3
        : 0;
}
