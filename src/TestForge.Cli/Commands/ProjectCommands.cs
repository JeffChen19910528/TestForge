using TestForge.Application;
using TestForge.Domain;

internal static class ProjectCommands
{
    public static int Run(CliContext cli)
    {
        var projects = cli.Get<ProjectService>();
        switch (cli.Arguments.Subcommand)
        {
            case "scan":
                Describe(projects.Register(cli.Arguments.Arg(2)));
                return 0;
            case "list":
                foreach (var p in cli.Get<ProjectQueries>().Registered()) Console.WriteLine($"{p.Id}  {(p.Trusted ? "trusted  " : "untrusted")}  {p.Name}  {p.RootPath}");
                return 0;
            case "trust":
            {
                var p = projects.Find(cli.Arguments.Arg(2));
                projects.Update(p.Id, null, true, null);
                Console.WriteLine($"'{p.Name}' is now trusted: TestForge may execute code from {p.RootPath}.");
                return 0;
            }
            case "remove":
            {
                var p = projects.Find(cli.Arguments.Arg(2));
                projects.Remove(p.Id, cli.Get<AppPaths>());
                Console.WriteLine($"Removed the registration of '{p.Name}'. Source files were not touched.");
                return 0;
            }
            default:
                throw cli.Arguments.Unknown();
        }
    }

    private static void Describe(Project p)
    {
        Console.WriteLine($"{p.Name}  ({p.Id})\n  Root:       {p.RootPath}\n  Languages:  {string.Join(", ", p.Scan.Languages)}");
        foreach (var t in p.Scan.Targets) Console.WriteLine($"  Target:     {t.Framework,-10} {t.Path}   [{t.Command}]");
        foreach (var m in p.Scan.MissingDependencies) Console.WriteLine($"  Missing:    {m}");
        foreach (var w in p.Scan.Warnings) Console.WriteLine($"  Warning:    {w}");
    }
}
