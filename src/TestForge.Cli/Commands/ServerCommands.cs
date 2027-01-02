using System.Diagnostics;
using Microsoft.Extensions.Hosting;
using TestForge.Api;
using TestForge.Application;
using TestForge.Infrastructure;

/// <summary>Commands that do not need the application services: the dashboard, sign-in, browsers and restore.</summary>
internal static class ServerCommands
{
    public static async Task<int> Serve(AppPaths paths, CliArguments arguments)
    {
        var open = arguments.Flag("--open");
        var port = Port(arguments);
        arguments.NoMoreThan(1);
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

    public static int Open(AppPaths paths, CliArguments arguments)
    {
        OpenSignedIn(paths, $"http://localhost:{Port(arguments)}");
        return 0;
    }

    public static int Token(AppPaths paths, CliArguments arguments)
    {
        var auth = new LocalAuth(paths, new SecretProtector(paths));
        // Printed to this user's own terminal only; it signs in the web page and authorizes scripts.
        Console.WriteLine(arguments.Flag("--rotate") ? auth.Rotate() : auth.MasterToken);
        return 0;
    }

    public static int Browsers(CliArguments arguments)
    {
        if (arguments.Arg(1) != "install") throw new ArgumentException("Usage: testforge browsers install [chromium|firefox|webkit]");
        return Microsoft.Playwright.Program.Main(["install", .. arguments.From(2)]) == 0 ? 0 : 3;
    }

    public static int Restore(AppPaths paths, CliArguments arguments)
    {
        Backup.Restore(paths, arguments.Arg(1));
        Console.WriteLine($"Restored into {paths.Root}.");
        return 0;
    }

    private static int Port(CliArguments arguments) => arguments.Single("--port") is { } p ? int.Parse(p) : 5180;

    private static void OpenSignedIn(AppPaths paths, string url)
    {
        // The address carries a code that works once and briefly, never the token itself.
        var code = new LocalAuth(paths, new SecretProtector(paths)).CreateLoginCode();
        Process.Start(new ProcessStartInfo($"{url}/#code={code}") { UseShellExecute = true });
    }
}
