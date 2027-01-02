using TestForge.Adapters;
using TestForge.Api;
using TestForge.Application;
using TestForge.Infrastructure;

internal static class MaintenanceCommands
{
    public static async Task<int> Doctor(CliContext cli)
    {
        var checks = await TestForge.Api.Doctor.RunAsync(cli.Get<AppPaths>(), cli.Get<IProcessRunner>(), cli.Cancellation);
        foreach (var c in checks) Console.WriteLine($"{(c.Ok ? "OK     " : c.Required ? "FAIL   " : "MISSING")} {c.Name}: {c.Detail}");
        return checks.Any(c => c is { Ok: false, Required: true }) ? 3 : 0;
    }

    public static int BackUp(CliContext cli)
    {
        var destination = cli.Arguments.Arg(1);
        Backup.Create(cli.Get<AppPaths>(), destination);
        Console.WriteLine($"Backup written to {Path.GetFullPath(destination)}.");
        return 0;
    }

    public static int Cleanup(CliContext cli)
    {
        var apply = cli.Arguments.Flag("--apply");
        cli.Arguments.NoMoreThan(1);
        var cleanup = cli.Get<CleanupService>();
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
}
