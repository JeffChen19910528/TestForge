using System.Diagnostics;
using TestForge.Adapters;
using TestForge.Execution;

namespace TestForge.IntegrationTests;

public class ProcessRunnerTests
{
    private static ProcessSpec Node(string script, int timeoutSeconds = 30) =>
        new("node", ["-e", script], Path.GetTempPath()) { Timeout = TimeSpan.FromSeconds(timeoutSeconds) };

    private static bool Alive(int pid)
    {
        try { using var p = Process.GetProcessById(pid); return !p.HasExited; }
        catch (ArgumentException) { return false; }
    }

    private const string SpawnChildThenWait = "const c=require('child_process').spawn(process.execPath,['-e','setInterval(()=>{},1000)'],{stdio:'ignore'});console.log(c.pid);setInterval(()=>{},1000)";

    [Fact]
    public async Task Captures_output_and_exit_code()
    {
        var r = await new ProcessRunner().RunAsync(Node("console.log('out');console.error('err');process.exit(3)"), default);
        Assert.Equal((3, "out", "err", false), (r.ExitCode, r.StdOut.Trim(), r.StdErr.Trim(), r.TimedOut));
    }

    [Fact]
    public async Task Timeout_kills_the_whole_process_tree()
    {
        var r = await new ProcessRunner().RunAsync(Node(SpawnChildThenWait, 6), default);
        Assert.True(r.TimedOut);
        var child = int.Parse(r.StdOut.Trim());
        await Task.Delay(500);
        Assert.False(Alive(child), "child process survived the timeout");
    }

    [Fact]
    public async Task Cancellation_is_not_reported_as_timeout()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(1));
        var r = await new ProcessRunner().RunAsync(Node("setInterval(()=>{},1000)"), cts.Token);
        Assert.Equal((true, false), (r.Cancelled, r.TimedOut));
    }

    [Fact]
    public async Task Output_is_limited()
    {
        var r = await new ProcessRunner().RunAsync(Node("for(let i=0;i<10000;i++)console.log('x'.repeat(100))") with { MaxOutputChars = 5000 }, default);
        Assert.True(r.StdOut.Length < 5200);
        Assert.Contains("output limit reached", r.StdOut);
    }

    [Fact]
    public async Task Inherited_credentials_are_not_passed_on()
    {
        Environment.SetEnvironmentVariable("TF_PROBE_API_KEY", "inherited");
        var spec = Node("console.log(process.env.TF_PROBE_API_KEY ?? 'absent', process.env.TF_EXPLICIT_TOKEN)") with
        {
            Environment = new Dictionary<string, string> { ["TF_EXPLICIT_TOKEN"] = "configured" }
        };
        var r = await new ProcessRunner().RunAsync(spec, default);
        Assert.Equal("absent configured", r.StdOut.Trim());
    }

    [Fact]
    public async Task Missing_executable_is_reported_not_thrown()
    {
        var r = await new ProcessRunner().RunAsync(new ProcessSpec("no-such-tool-tf", [], Path.GetTempPath()), default);
        Assert.False(r.Started);
    }
}
