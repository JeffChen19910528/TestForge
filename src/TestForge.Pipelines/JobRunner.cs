using TestForge.Adapters;
using TestForge.Application;
using TestForge.Domain;

namespace TestForge.Pipelines;

public record JobOutcome(PipelineState State, int? ExitCode = null, string? Error = null, Guid? TestExecutionId = null);

public record JobContext(Project Project, PipelineExecution Execution, JobExecution Record, JobDefinition Job, string Workspace, string Scripts,
    Dictionary<string, string> Environment, Dictionary<string, string> Variables, TimeSpan Timeout, Action<string> Log);

public class JobRunner(IStoreFactory stores, ExecutionService executions, IProcessRunner processes, ResourceGate gate, DeploymentService deployments)
{
    public async Task<JobOutcome> RunAsync(JobContext c, CancellationToken ct) => c.Job.Type switch
    {
        "command" => await Command(c, ct),
        "dotnet" => await DotNet(c, ct),
        "python" => await Python(c, ct),
        "node" => await Node(c, ct),
        "test" => await Test(c, ct),
        "quality" => Quality(c),
        "deploy" => await Deploy(c, ct),
        "artifact" => new JobOutcome(PipelineState.Passed),
        _ => new JobOutcome(PipelineState.InfrastructureError, Error: $"Unknown job type '{c.Job.Type}'.")
    };

    private string Directory_(JobContext c)
    {
        var directory = Path.GetFullPath(Path.Combine(c.Workspace, Variables.Expand(c.Job.WorkingDirectory ?? ".", c.Variables)));
        if (directory != Path.GetFullPath(c.Workspace) && !Paths.IsInside(c.Workspace, directory)) throw new InvalidOperationException("workingDirectory is outside the workspace.");
        if (!Directory.Exists(directory)) throw new InvalidOperationException($"workingDirectory '{c.Job.WorkingDirectory}' does not exist.");
        return directory;
    }

    private async Task<JobOutcome> Process(JobContext c, string file, IReadOnlyList<string> arguments, CancellationToken ct)
    {
        using var slot = await gate.AcquireAsync(ct);
        var result = await processes.RunAsync(new ProcessSpec(file, arguments, Directory_(c))
        {
            Environment = c.Environment, Timeout = c.Timeout, MaxMemoryMb = c.Job.MaxMemoryMb ?? c.Project.Settings.MaxMemoryMb, OnLine = c.Log
        }, ct);
        if (!result.Started) return new(PipelineState.InfrastructureError, Error: result.StartError);
        if (result.Cancelled) return new(PipelineState.Cancelled);
        if (result.MemoryExceeded) return new(PipelineState.Failed, result.ExitCode, $"The memory limit was exceeded (peak {result.PeakMemoryBytes / 1_048_576} MB).");
        if (result.TimedOut) return new(PipelineState.TimedOut, Error: $"Timed out after {c.Timeout.TotalSeconds:F0} s.");
        return result.ExitCode == 0 ? new(PipelineState.Passed, 0) : new(PipelineState.Failed, result.ExitCode, $"Exit code {result.ExitCode}.");
    }

    // The author's script goes into a file of its own. Nothing is pasted into a command line, and parameters
    // reach it only as environment variables.
    private async Task<JobOutcome> Command(JobContext c, CancellationToken ct)
    {
        var shell = c.Job.Shell is null or "auto" ? (OperatingSystem.IsWindows() ? "powershell" : "bash") : c.Job.Shell;
        Directory.CreateDirectory(c.Scripts);
        var stem = Path.Combine(c.Scripts, c.Record.Id.ToString("N"));
        if (shell == "bash")
        {
            var script = stem + ".sh";
            await File.WriteAllTextAsync(script, "set -euo pipefail\n" + c.Job.Command!.Replace("\r\n", "\n") + "\n", ct);
            return await Process(c, "bash", [script], ct);
        }
        var body = stem + ".body.ps1";
        var wrapper = stem + ".ps1";
        await File.WriteAllTextAsync(body, c.Job.Command!, new System.Text.UTF8Encoding(true), ct);
        // Stops at the first statement that leaves a failing exit code, as a CI step is expected to.
        await File.WriteAllTextAsync(wrapper, """
            $ErrorActionPreference = 'Stop'
            $ProgressPreference = 'SilentlyContinue'
            $PSDefaultParameterValues['Out-File:Encoding'] = 'utf8'
            [Console]::OutputEncoding = [Text.Encoding]::UTF8
            $tfErrors = $null
            $tfAst = [System.Management.Automation.Language.Parser]::ParseFile($args[0], [ref]$null, [ref]$tfErrors)
            if ($tfErrors) { $tfErrors | ForEach-Object { [Console]::Error.WriteLine($_.Message) }; exit 1 }
            $tfCheck = 'if ((Test-Path variable:global:LASTEXITCODE) -and $global:LASTEXITCODE) { exit $global:LASTEXITCODE }'
            $tfText = foreach ($s in $tfAst.EndBlock.Statements) { $s.Extent.Text; $tfCheck }
            try { & ([scriptblock]::Create($tfText -join "`n")) } catch { [Console]::Error.WriteLine(($_ | Out-String)); exit 1 }
            """, ct);
        return await Process(c, shell == "pwsh" ? "pwsh" : "powershell",
            ["-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", wrapper, body], ct);
    }

    private async Task<JobOutcome> DotNet(JobContext c, CancellationToken ct)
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
        return await Process(c, "dotnet", args, ct);
    }

    private async Task<JobOutcome> Python(JobContext c, CancellationToken ct)
    {
        var venv = Path.Combine(c.Workspace, ".venv", OperatingSystem.IsWindows() ? "Scripts/python.exe" : "bin/python");
        var system = c.Project.Settings.PythonPath ?? "python";
        var directory = Directory_(c);
        var extra = c.Job.Args.Select(a => Variables.Expand(a, c.Variables)).ToList();
        if (c.Job.Action == "install")
        {
            if (!File.Exists(venv))
            {
                var created = await Process(c, system, ["-m", "venv", "--system-site-packages", Path.Combine(c.Workspace, ".venv")], ct);
                if (created.State != PipelineState.Passed) return created;
            }
            var install = new List<string> { "-m", "pip", "install", "--disable-pip-version-check" };
            if (File.Exists(Path.Combine(directory, "requirements.txt"))) install.AddRange(["-r", "requirements.txt"]);
            install.AddRange(extra);
            if (install.Count == 4) { c.Log("No requirements.txt and no args: the virtual environment is ready."); return new(PipelineState.Passed, 0); }
            return await Process(c, venv, install, ct);
        }
        var python = File.Exists(venv) ? venv : system;
        var build = await processes.RunAsync(new ProcessSpec(python, ["-c", "import build.__main__"], directory), ct);
        var out_ = Path.Combine(c.Workspace, "dist");
        return await Process(c, python, build.ExitCode == 0
            ? ["-m", "build", "--wheel", "--outdir", out_, .. extra]
            : ["-m", "pip", "wheel", ".", "--no-deps", "--disable-pip-version-check", "-w", out_, .. extra], ct);
    }

    private async Task<JobOutcome> Node(JobContext c, CancellationToken ct)
    {
        var extra = c.Job.Args.Select(a => Variables.Expand(a, c.Variables)).ToList();
        var locked = File.Exists(Path.Combine(Directory_(c), "package-lock.json"));
        List<string> args = c.Job.Action switch
        {
            "install" => [locked ? "ci" : "install", "--no-audit", "--no-fund", .. extra],
            "build" => ["run", "build", .. extra],
            "test" => ["test", .. extra],
            "pack" => ["pack", "--pack-destination", Path.Combine(c.Workspace, "dist"), .. extra],
            _ => ["run", .. extra]
        };
        if (c.Job.Action == "pack") Directory.CreateDirectory(Path.Combine(c.Workspace, "dist"));
        if (!OperatingSystem.IsWindows()) return await Process(c, "npm", args, ct);
        // npm is a batch file on Windows; its script is run with node so that no command interpreter is involved.
        var cli = (System.Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Where(Path.IsPathRooted).Where(d => File.Exists(Path.Combine(d, "node.exe")))
            .Select(d => Path.Combine(d, "node_modules", "npm", "bin", "npm-cli.js")).FirstOrDefault(File.Exists);
        return cli is null ? new(PipelineState.InfrastructureError, Error: "npm was not found beside node.exe on PATH.")
            : await Process(c, "node", [cli, .. args], ct);
    }

    private async Task<JobOutcome> Test(JobContext c, CancellationToken ct)
    {
        var categories = c.Job.Categories.Append(c.Job.Category).Where(x => x is not null).Select(x => Classifier.FromWord(x!)!.Value).ToList();
        var request = new RunRequest
        {
            Mode = categories.Count > 0 ? RunMode.Category : c.Job.Mode switch { "failed" => RunMode.Failed, "regression" => RunMode.Regression, _ => RunMode.All },
            Categories = categories
        };
        var created = executions.Create(c.Project.Id, request);
        c.Log($"Test execution {created.Id}");
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(c.Timeout);
        var result = await executions.RunAsync(created.Id, limit.Token, c.Log, c.Workspace);
        var summary = $"{result.Passed} passed, {result.Failed} failed, {result.Skipped} skipped, {result.Errors} errors, {result.TimedOut} timed out.";
        c.Log(summary);
        var state = result.State == RunState.Cancelled ? (ct.IsCancellationRequested ? PipelineState.Cancelled : PipelineState.TimedOut)
            : result.State == RunState.Faulted || result.Errors > 0 ? PipelineState.InfrastructureError
            : result.TimedOut > 0 ? PipelineState.TimedOut
            : result.Failed > 0 ? PipelineState.Failed
            : result.Total == 0 ? PipelineState.InfrastructureError
            : PipelineState.Passed;
        var error = state == PipelineState.Passed ? null : result.Total == 0 ? "No tests ran. " + string.Join(" ", result.Warnings) : summary;
        return new(state, null, error, result.Id);
    }

    private JobOutcome Quality(JobContext c)
    {
        var gate_ = c.Job.Gate!;
        using var store = stores.Open();
        var ids = store.Query<JobExecution>().Where(j => j.ExecutionId == c.Execution.Id && j.TestExecutionId != null).Select(j => j.TestExecutionId!.Value).ToList();
        var runs = store.Query<TestExecution>().Where(e => ids.Contains(e.Id)).ToList();
        var failures = new List<string>();
        void Check(bool ok, string rule, string detail)
        {
            c.Log($"[{(ok ? "Passed" : "Failed")}] {rule}: {detail}");
            if (!ok) failures.Add(rule);
        }
        if (runs.Count == 0) return new(PipelineState.Failed, Error: "There are no test results to judge: put the quality job after a test job.");
        var failed = runs.Sum(r => r.Failed + r.Errors + r.TimedOut);
        if (gate_.MaxFailedTests is { } max) Check(failed <= max, "maxFailedTests", $"{failed} failing, {max} allowed");
        // An unmeasured value never passes a threshold.
        void Coverage(double? minimum, Func<TestExecution, double?> pick, string rule)
        {
            if (minimum is not { } m) return;
            var measured = runs.Select(pick).Where(v => v is not null).Select(v => v!.Value).ToList();
            Check(measured.Count > 0 && measured.Min() >= m, rule, measured.Count == 0 ? "not measured" : $"{measured.Min():F1}% (minimum {m}%)");
        }
        Coverage(gate_.MinLineCoverage, r => r.LineCoverage, "minLineCoverage");
        Coverage(gate_.MinBranchCoverage, r => r.BranchCoverage, "minBranchCoverage");
        if (gate_.NoNewFailures)
        {
            var regressed = runs.SelectMany(r => executions.Report(r.Id).Regression.NewFailures).Count();
            Check(regressed == 0, "noNewFailures", $"{regressed} newly failing");
        }
        return failures.Count == 0 ? new(PipelineState.Passed) : new(PipelineState.Failed, Error: "Quality gate failed: " + string.Join(", ", failures));
    }

    private async Task<JobOutcome> Deploy(JobContext c, CancellationToken ct)
    {
        DeploymentConfiguration configuration;
        PipelineArtifact artifact;
        using (var store = stores.Open())
        {
            var target = Variables.Expand(c.Job.Target!, c.Variables);
            configuration = store.Query<DeploymentConfiguration>().Where(d => d.ProjectId == c.Project.Id).ToList().FirstOrDefault(d => d.Name.Equals(target, StringComparison.OrdinalIgnoreCase))
                ?? throw new InvalidOperationException($"This project has no deployment configuration called '{target}'.");
            artifact = store.Query<PipelineArtifact>().Where(a => a.ExecutionId == c.Execution.Id).ToList().FirstOrDefault(a => a.Name == c.Job.Artifact)
                ?? throw new InvalidOperationException($"This run has not published an artifact called '{c.Job.Artifact}'.");
        }
        var confirmed = c.Execution.Trigger == "manual" && c.Execution.Parameters.GetValueOrDefault("confirmDeploy") == configuration.Name;
        var deployment = await deployments.DeployAsync(configuration.Id, artifact.Id, confirmed, c.Execution.Id, c.Log, ct);
        return new(deployment.State, Error: deployment.State == PipelineState.Passed ? null : "Deployment failed; see the log.");
    }
}
