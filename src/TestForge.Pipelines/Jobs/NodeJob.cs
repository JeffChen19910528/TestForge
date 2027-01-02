using TestForge.Adapters;
using TestForge.Domain;

namespace TestForge.Pipelines;

public sealed class NodeJob(JobShell shell) : IJobHandler
{
    public string Type => "node";

    public async Task<JobOutcome> RunAsync(JobContext c, CancellationToken ct)
    {
        var extra = c.Job.Args.Select(a => Variables.Expand(a, c.Variables)).ToList();
        var locked = File.Exists(Path.Combine(shell.WorkingDirectory(c), "package-lock.json"));
        List<string> args = c.Job.Action switch
        {
            "install" => [locked ? "ci" : "install", "--no-audit", "--no-fund", .. extra],
            "build" => ["run", "build", .. extra],
            "test" => ["test", .. extra],
            "pack" => ["pack", "--pack-destination", Path.Combine(c.Workspace, "dist"), .. extra],
            _ => ["run", .. extra]
        };
        if (c.Job.Action == "pack") Directory.CreateDirectory(Path.Combine(c.Workspace, "dist"));
        if (!OperatingSystem.IsWindows()) return await shell.RunAsync(c, "npm", args, ct);
        // npm is a batch file on Windows; its script is run with node so that no command interpreter is involved.
        var cli = (System.Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Where(Path.IsPathRooted).Where(d => File.Exists(Path.Combine(d, "node.exe")))
            .Select(d => Path.Combine(d, "node_modules", "npm", "bin", "npm-cli.js")).FirstOrDefault(File.Exists);
        return cli is null ? new(PipelineState.InfrastructureError, Error: "npm was not found beside node.exe on PATH.")
            : await shell.RunAsync(c, "node", [cli, .. args], ct);
    }
}
