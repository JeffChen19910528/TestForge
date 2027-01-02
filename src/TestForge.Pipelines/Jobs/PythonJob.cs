using TestForge.Adapters;
using TestForge.Domain;

namespace TestForge.Pipelines;

public sealed class PythonJob(JobShell shell, IProcessRunner processes) : IJobHandler
{
    public string Type => "python";

    public async Task<JobOutcome> RunAsync(JobContext c, CancellationToken ct)
    {
        var venv = Path.Combine(c.Workspace, ".venv", OperatingSystem.IsWindows() ? "Scripts/python.exe" : "bin/python");
        var system = c.Project.Settings.PythonPath ?? "python";
        var directory = shell.WorkingDirectory(c);
        var extra = c.Job.Args.Select(a => Variables.Expand(a, c.Variables)).ToList();
        if (c.Job.Action == "install")
        {
            if (!File.Exists(venv))
            {
                var created = await shell.RunAsync(c, system, ["-m", "venv", "--system-site-packages", Path.Combine(c.Workspace, ".venv")], ct);
                if (created.State != PipelineState.Passed) return created;
            }
            var install = new List<string> { "-m", "pip", "install", "--disable-pip-version-check" };
            if (File.Exists(Path.Combine(directory, "requirements.txt"))) install.AddRange(["-r", "requirements.txt"]);
            install.AddRange(extra);
            if (install.Count == 4) { c.Log("No requirements.txt and no args: the virtual environment is ready."); return new(PipelineState.Passed, 0); }
            return await shell.RunAsync(c, venv, install, ct);
        }
        var python = File.Exists(venv) ? venv : system;
        var build = await processes.RunAsync(new ProcessSpec(python, ["-c", "import build.__main__"], directory), ct);
        var out_ = Path.Combine(c.Workspace, "dist");
        return await shell.RunAsync(c, python, build.ExitCode == 0
            ? ["-m", "build", "--wheel", "--outdir", out_, .. extra]
            : ["-m", "pip", "wheel", ".", "--no-deps", "--disable-pip-version-check", "-w", out_, .. extra], ct);
    }
}
