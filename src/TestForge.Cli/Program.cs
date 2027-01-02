using System.Runtime.InteropServices;
using Microsoft.Extensions.DependencyInjection;
using TestForge.Api;
using TestForge.Application;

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

var arguments = new CliArguments(args);
try
{
    var paths = new AppPaths(arguments.Single("--data") is { } data ? Path.GetFullPath(data) : AppPaths.DefaultRoot());
    if (arguments.Command is "" or "help" or "--help" or "-h") { Console.WriteLine(Help); return 0; }
    switch (arguments.Command)
    {
        case "--version":
            Console.WriteLine(typeof(Server).Assembly.GetName().Version!.ToString(3));
            return 0;
        case "serve": return await ServerCommands.Serve(paths, arguments);
        case "open": return ServerCommands.Open(paths, arguments);
        case "token": return ServerCommands.Token(paths, arguments);
        case "browsers": return ServerCommands.Browsers(arguments);
        case "restore": return ServerCommands.Restore(paths, arguments);
    }

    await using var provider = new ServiceCollection().AddLogging().AddTestForge(paths).BuildServiceProvider();
    // Opens the database, so that it is created and upgraded before any command looks at it.
    provider.GetRequiredService<IStoreFactory>();
    using var cancel = new CancellationTokenSource();
    Console.CancelKeyPress += (_, e) => { e.Cancel = true; Console.Error.WriteLine("Cancelling..."); cancel.Cancel(); };
    // Test processes run in their own process groups on Unix, so termination has to be passed on to them.
    using var terminate = PosixSignalRegistration.Create(PosixSignal.SIGTERM, c => { c.Cancel = true; cancel.Cancel(); });
    using var hangup = OperatingSystem.IsWindows() ? null : PosixSignalRegistration.Create(PosixSignal.SIGHUP, c => { c.Cancel = true; cancel.Cancel(); });
    var cli = new CliContext(provider, arguments, cancel.Token);

    return (arguments.Command, arguments.Subcommand) switch
    {
        ("doctor", _) => await MaintenanceCommands.Doctor(cli),
        ("backup", _) => MaintenanceCommands.BackUp(cli),
        ("cleanup", _) => MaintenanceCommands.Cleanup(cli),
        ("project", "scan" or "list" or "trust" or "remove") => ProjectCommands.Run(cli),
        ("test", "discover") => TestCommands.Discover(cli),
        ("test", "run") => await TestCommands.Run(cli),
        ("coverage", _) => TestCommands.Coverage(cli),
        ("report", _) => TestCommands.Report(cli),
        ("history", _) => TestCommands.History(cli),
        ("pin" or "unpin", _) => TestCommands.Pin(cli),
        ("pipeline", _) => await PipelineCommands.Run(cli),
        ("deploy", _) => await PipelineCommands.Deploy(cli),
        _ => throw arguments.Unknown()
    };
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
