using TestForge.Adapters;

namespace TestForge.Pipelines;

public sealed class DotNetJob(JobShell shell) : IJobHandler
{
    public string Type => "dotnet";

    public async Task<JobOutcome> RunAsync(JobContext c, CancellationToken ct)
    {
        var job = c.Job;
        var args = new List<string> { job.Action! };
        if (job.Project is not null) args.Add(Variables.Expand(job.Project, c.Variables));
        if (job.Action != "restore") args.AddRange(["-c", job.Configuration ?? "Release"]);
        if (job.Runtime is not null && job.Action != "pack") args.AddRange(["-r", job.Runtime]);
        if (job.Action == "publish")
        {
            args.AddRange(["-o", Path.Combine(c.Workspace, "publish", job.Name)]);
            if (job.SelfContained is { } self) args.AddRange(["--self-contained", self ? "true" : "false"]);
        }
        if (job.Action == "pack") args.AddRange(["-o", Path.Combine(c.Workspace, "dist")]);
        args.AddRange(job.Args.Select(a => Variables.Expand(a, c.Variables)));
        return await shell.RunAsync(c, "dotnet", args, ct);
    }
}
