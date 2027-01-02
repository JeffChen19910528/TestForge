namespace TestForge.Pipelines;

/// <summary>The author's own script, in PowerShell or bash.</summary>
public sealed class CommandJob(JobShell shell) : IJobHandler
{
    public string Type => "command";

    // The author's script goes into a file of its own. Nothing is pasted into a command line, and parameters
    // reach it only as environment variables.
    public async Task<JobOutcome> RunAsync(JobContext c, CancellationToken ct)
    {
        var interpreter = c.Job.Shell is null or "auto" ? (OperatingSystem.IsWindows() ? "powershell" : "bash") : c.Job.Shell;
        Directory.CreateDirectory(c.Scripts);
        var stem = Path.Combine(c.Scripts, c.Record.Id.ToString("N"));
        if (interpreter == "bash")
        {
            var script = stem + ".sh";
            await File.WriteAllTextAsync(script, "set -euo pipefail\n" + c.Job.Command!.Replace("\r\n", "\n") + "\n", ct);
            return await shell.RunAsync(c, "bash", [script], ct);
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
        return await shell.RunAsync(c, interpreter == "pwsh" ? "pwsh" : "powershell",
            ["-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", wrapper, body], ct);
    }
}
