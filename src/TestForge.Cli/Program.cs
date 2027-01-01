using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using TestForge.Adapters;
using TestForge.Analysis;
using TestForge.Api;
using TestForge.Application;
using TestForge.Domain;
using TestForge.Infrastructure;
using TestForge.Pipelines;
using TestForge.Reporting;

const string Help = """
    TestForge - offline test discovery, execution and reporting

      testforge serve [--port 5180] [--open]      Start the local dashboard
      testforge open [--port 5180]                Sign in to a running dashboard in the browser
      testforge token [--rotate]                  Show (or replace) the API token of this user
      testforge pipeline list
      testforge pipeline validate <file.yml>
      testforge pipeline import <project> <file.yml>
      testforge pipeline export <pipeline> [--output <file>]
      testforge pipeline run <pipeline> [--param name=value]...
      testforge pipeline history <pipeline>
      testforge pipeline cancel <execution-id>
      testforge pipeline check <pipeline>         Evaluate git, file and schedule triggers now
      testforge pipeline hooks <pipeline> status|install|remove
      testforge deploy <deployment-id> <artifact-id> [--confirm <name>]
      testforge project scan <path>               Register (or rescan) a project
      testforge project list
      testforge project trust <project>           Allow TestForge to execute this project's code
      testforge project remove <project>          Forget a project (files are not touched)
      testforge test discover <project>
      testforge test run <project> [--all | --type <category>... | --failed | --regression | --test <key>...]
                                   [--trust]
      testforge coverage <project>
      testforge report <execution-id> [--format html|json|xml|csv] [--output <file>]
      testforge history <project>
      testforge pin <execution-id> | unpin <execution-id>
      testforge cleanup [--apply]                 Show expired data; --apply removes it
      testforge doctor
      testforge browsers install [chromium|firefox|webkit]
      testforge backup <file.zip>
      testforge restore <file.zip>

    <project> is a name, path or id. <category> is unit, component, service, api, integration or e2e.
    Exit codes: 0 passed, 1 tests failed, 2 quality gate failed, 3 execution error or timeout,
                4 usage error, 5 cancelled.
    Data is stored in TESTFORGE_HOME (default: the user's local application data).
    """;

var arguments = args.ToList();

bool Flag(string name) => arguments.Remove(name);
List<string> Options(string name)
{
    var values = new List<string>();
    for (var i = arguments.IndexOf(name); i >= 0; i = arguments.IndexOf(name))
    {
        if (i + 1 >= arguments.Count) throw new ArgumentException($"{name} needs a value.");
        values.Add(arguments[i + 1]);
        arguments.RemoveRange(i, 2);
    }
    return values;
}

AppPaths paths = null!;
try
{
    paths = new AppPaths(Options("--data") is [var data] ? Path.GetFullPath(data) : AppPaths.DefaultRoot());
    if (arguments.Count == 0 || arguments[0] is "help" or "--help" or "-h") { Console.WriteLine(Help); return 0; }
    if (arguments[0] == "--version") { Console.WriteLine(typeof(Server).Assembly.GetName().Version!.ToString(3)); return 0; }
    string Arg(int i) => i < arguments.Count ? arguments[i] : throw new ArgumentException("Missing argument. Run 'testforge help'.");

    if (arguments[0] == "serve")
    {
        var open = Flag("--open");
        var port = Options("--port") is [var p] ? int.Parse(p) : 5180;
        if (arguments.Count > 1) throw new ArgumentException($"Unknown argument '{arguments[1]}'.");
        var url = $"http://localhost:{port}";
        void Browse() { if (open) OpenSignedIn(paths, url); }
        await using var app = Server.Build(paths, port);
        try { await app.StartAsync(); }
        catch (IOException e)
        {
            Console.Error.WriteLine($"Cannot listen on {url}: {e.Message}\nIs TestForge already running? Use --port to choose another.");
            Browse();
            return 3;
        }
        Console.WriteLine($"TestForge is running at {url} (data: {paths.Root}). Press Ctrl+C to stop.");
        Browse();
        await app.WaitForShutdownAsync();
        return 0;
    }
    if (arguments[0] == "open")
    {
        var port = Options("--port") is [var p] ? int.Parse(p) : 5180;
        OpenSignedIn(paths, $"http://localhost:{port}");
        return 0;
    }
    if (arguments[0] == "token")
    {
        var auth = new LocalAuth(paths, new SecretProtector(paths));
        // Printed to this user's own terminal only; it signs in the web page and authorizes scripts.
        Console.WriteLine(Flag("--rotate") ? auth.Rotate() : auth.MasterToken);
        return 0;
    }
    if (arguments[0] == "browsers")
    {
        if (Arg(1) != "install") throw new ArgumentException("Usage: testforge browsers install [chromium|firefox|webkit]");
        return Microsoft.Playwright.Program.Main(["install", .. arguments.Skip(2)]) == 0 ? 0 : 3;
    }
    if (arguments[0] == "restore")
    {
        Backup.Restore(paths, Arg(1));
        Console.WriteLine($"Restored into {paths.Root}.");
        return 0;
    }

    await using var provider = new ServiceCollection().AddLogging().AddTestForge(paths).BuildServiceProvider();
    var stores = provider.GetRequiredService<IStoreFactory>();
    var projects = provider.GetRequiredService<ProjectService>();
    var executions = provider.GetRequiredService<ExecutionService>();
    using var cancel = new CancellationTokenSource();
    Console.CancelKeyPress += (_, e) => { e.Cancel = true; Console.Error.WriteLine("Cancelling..."); cancel.Cancel(); };
    // Test processes run in their own process groups on Unix, so termination has to be passed on to them.
    using var terminate = PosixSignalRegistration.Create(PosixSignal.SIGTERM, c => { c.Cancel = true; cancel.Cancel(); });
    using var hangup = OperatingSystem.IsWindows() ? null : PosixSignalRegistration.Create(PosixSignal.SIGHUP, c => { c.Cancel = true; cancel.Cancel(); });

    switch (arguments[0], arguments.Count > 1 ? arguments[1] : "")
    {
        case ("doctor", _):
        {
            var checks = await Doctor.RunAsync(paths, provider.GetRequiredService<IProcessRunner>(), cancel.Token);
            foreach (var c in checks) Console.WriteLine($"{(c.Ok ? "OK     " : c.Required ? "FAIL   " : "MISSING")} {c.Name}: {c.Detail}");
            return checks.Any(c => c is { Ok: false, Required: true }) ? 3 : 0;
        }
        case ("backup", _):
            Backup.Create(paths, Arg(1));
            Console.WriteLine($"Backup written to {Path.GetFullPath(Arg(1))}.");
            return 0;
        case ("project", "scan"):
            Describe(projects.Register(Arg(2)));
            return 0;
        case ("project", "list"):
        {
            using var s = stores.Open();
            foreach (var p in s.Query<Project>().ToList()) Console.WriteLine($"{p.Id}  {(p.Trusted ? "trusted  " : "untrusted")}  {p.Name}  {p.RootPath}");
            return 0;
        }
        case ("project", "trust"):
        {
            var p = projects.Find(Arg(2));
            projects.Update(p.Id, null, true, null);
            Console.WriteLine($"'{p.Name}' is now trusted: TestForge may execute code from {p.RootPath}.");
            return 0;
        }
        case ("project", "remove"):
        {
            var p = projects.Find(Arg(2));
            projects.Remove(p.Id, paths);
            Console.WriteLine($"Removed the registration of '{p.Name}'. Source files were not touched.");
            return 0;
        }
        case ("test", "discover"):
        {
            var p = projects.Rescan(projects.Find(Arg(2)).Id);
            using var s = stores.Open();
            var tests = s.Query<TestCase>().Where(t => t.ProjectId == p.Id).ToList();
            foreach (var t in tests.OrderBy(t => t.Framework).ThenBy(t => t.Key)) Console.WriteLine($"{t.Category,-12} {t.Framework,-10} {t.Key}");
            Console.WriteLine($"{tests.Count} test(s).");
            foreach (var w in p.Scan.Warnings) Console.WriteLine("warning: " + w);
            return 0;
        }
        case ("test", "run"):
        {
            var trust = Flag("--trust");
            var types = Options("--type");
            var keys = Options("--test");
            var failed = Flag("--failed");
            var regression = Flag("--regression");
            var all = Flag("--all");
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
                using var s = stores.Open();
                var tests = s.Query<TestCase>().Where(t => t.ProjectId == project.Id).ToList();
                request.Mode = RunMode.Selected;
                request.TestIds = keys.SelectMany(k => tests.Where(t => t.Key == k || t.Id.ToString() == k) is var m && m.Any() ? m.Select(t => t.Id) : throw new ArgumentException($"No test '{k}'.")).ToList();
            }
            var created = executions.Create(project.Id, request);
            var result = await executions.RunAsync(created.Id, cancel.Token, Console.WriteLine);
            foreach (var rule in result.GateRules) Console.WriteLine($"  [{rule.Status}] {rule.Rule}: {rule.Detail}");
            foreach (var w in result.Warnings) Console.WriteLine("warning: " + w);
            Console.WriteLine($"Execution id: {result.Id}");
            return ExitCode(result);
        }
        case ("coverage", _):
        {
            var p = projects.Find(Arg(1));
            using var s = stores.Open();
            var latest = s.Query<TestExecution>().Where(e => e.ProjectId == p.Id && e.State == RunState.Completed).ToList()
                .Where(e => e.LineCoverage is not null && e.IsFullRun).MaxBy(e => e.QueuedAt);
            if (latest is null) { Console.WriteLine("Coverage is unavailable: no completed full run has measured it."); return 0; }
            Console.WriteLine($"Line {latest.LineCoverage:F1}%  Branch {(latest.BranchCoverage is { } b ? $"{b:F1}%" : "unavailable")}  ({latest.StartedAt:u})");
            foreach (var c in s.Query<CoverageResult>().Where(c => c.ExecutionId == latest.Id).ToList().OrderBy(c => c.File))
                Console.WriteLine($"  {(c.LinesTotal == 0 ? "   n/a" : $"{100.0 * c.LinesCovered / c.LinesTotal,5:F1}%")}  {c.File}");
            return 0;
        }
        case ("report", _):
        {
            var format = Options("--format") is [var f] ? f : "html";
            var output = Options("--output") is [var o] ? o : null;
            var (content, _) = ReportWriter.Write(executions.Report(Guid.Parse(Arg(1))), format);
            if (output is null) Console.WriteLine(content);
            else { DiskErrors.WriteAtomically(output, content); Console.WriteLine($"Report written to {Path.GetFullPath(output)}."); }
            return 0;
        }
        case ("pin", _) or ("unpin", _):
        {
            using var s = stores.Open();
            var id = Guid.Parse(Arg(1));
            var execution = s.Query<TestExecution>().FirstOrDefault(e => e.Id == id) ?? throw new KeyNotFoundException("Execution not found.");
            execution.Pinned = arguments[0] == "pin";
            s.Save();
            Console.WriteLine($"Execution {id} is {(execution.Pinned ? "pinned: cleanup keeps it" : "no longer pinned")}.");
            return 0;
        }
        case ("cleanup", _):
        {
            var apply = Flag("--apply");
            if (arguments.Count > 1) throw new ArgumentException($"Unknown argument '{arguments[1]}'.");
            var cleanup = provider.GetRequiredService<CleanupService>();
            if (!apply)
            {
                var plan = cleanup.Preview();
                foreach (var item in plan.Items) Console.WriteLine($"{item.Kind,-10} {item.Bytes,12:N0} B  {item.Path}  ({item.Reason})");
                foreach (var reason in plan.Protected) Console.WriteLine("kept: " + reason);
                Console.WriteLine($"Would remove {plan.Executions} execution(s) and {plan.Files} file set(s), {plan.Bytes:N0} bytes. Run 'testforge cleanup --apply' to delete.");
                return 0;
            }
            var done = cleanup.Run("manual");
            foreach (var line in done.Details) Console.WriteLine(line);
            Console.WriteLine($"Removed {done.Executions} execution(s) and {done.Files} file set(s), {done.Bytes:N0} bytes.");
            return done.Details.Any(l => l.StartsWith("FAILED")) ? 3 : 0;
        }
        case ("history", _):
        {
            var p = projects.Find(Arg(1));
            using var s = stores.Open();
            foreach (var e in s.Query<TestExecution>().Where(e => e.ProjectId == p.Id).ToList().OrderByDescending(e => e.QueuedAt))
                Console.WriteLine($"{e.Id}  {e.QueuedAt.ToLocalTime():yyyy-MM-dd HH:mm}  {e.Mode,-10} {e.State,-9} pass {e.Passed} fail {e.Failed} skip {e.Skipped} error {e.Errors + e.TimedOut}  gate {e.GateStatus}");
            return 0;
        }
        case ("pipeline", _):
            return await Commands.Pipeline(provider, arguments, args, cancel.Token);
        case ("deploy", _):
        {
            var confirm = Options("--confirm") is [var c] ? c : null;
            var id = Guid.Parse(Arg(1));
            string name;
            using (var s = stores.Open()) name = (s.Query<DeploymentConfiguration>().FirstOrDefault(d => d.Id == id) ?? throw new KeyNotFoundException("Deployment not found.")).Name;
            var result = await provider.GetRequiredService<DeploymentService>().DeployAsync(id, Guid.Parse(Arg(2)), confirm == name, null, Console.WriteLine, cancel.Token);
            return result.State == PipelineState.Passed ? 0 : result.State == PipelineState.Cancelled ? 5 : 3;
        }
        default:
            throw new ArgumentException($"Unknown command '{string.Join(' ', args)}'. Run 'testforge help'.");
    }
}
catch (Exception e) when (e is ArgumentException or KeyNotFoundException or DirectoryNotFoundException or FormatException or FileNotFoundException or InvalidDataException or InvalidOperationException)
{
    Console.Error.WriteLine("error: " + e.Message);
    return 4;
}
catch (Exception e)
{
    Console.Error.WriteLine("error: " + DiskErrors.Describe(e));
    return 3;
}

static int ExitCode(TestExecution e) =>
    e.State == RunState.Cancelled ? 5
    : e.State == RunState.Faulted || e.Errors > 0 || e.TimedOut > 0 ? 3
    : e.Failed > 0 ? 1
    : e.GateStatus == GateStatus.Failed ? 2
    // A run that executed nothing proves nothing.
    : e.Total == 0 ? 3
    : 0;

static void OpenSignedIn(AppPaths paths, string url)
{
    // The address carries a code that works once and briefly, never the token itself.
    var code = new LocalAuth(paths, new SecretProtector(paths)).CreateLoginCode();
    Process.Start(new ProcessStartInfo($"{url}/#code={code}") { UseShellExecute = true });
}

static void Describe(Project p)
{
    Console.WriteLine($"{p.Name}  ({p.Id})\n  Root:       {p.RootPath}\n  Languages:  {string.Join(", ", p.Scan.Languages)}");
    foreach (var t in p.Scan.Targets) Console.WriteLine($"  Target:     {t.Framework,-10} {t.Path}   [{t.Command}]");
    foreach (var m in p.Scan.MissingDependencies) Console.WriteLine($"  Missing:    {m}");
    foreach (var w in p.Scan.Warnings) Console.WriteLine($"  Warning:    {w}");
}
