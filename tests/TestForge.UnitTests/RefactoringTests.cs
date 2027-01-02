using TestForge.Adapters;
using TestForge.Application;
using TestForge.Domain;
using TestForge.Pipelines;
using TestForge.Testing;

namespace TestForge.UnitTests;

public class BaselineTests
{
    [Fact]
    public void Single_pass_picks_the_same_baseline_as_the_rule_applied_run_by_run()
    {
        var random = new Random(7);
        for (var round = 0; round < 200; round++)
        {
            var start = DateTimeOffset.UnixEpoch;
            var newestFirst = Enumerable.Range(0, random.Next(0, 30)).Select(_ => new TestExecution
            {
                // Few distinct times and configurations, so that ties and repeats happen.
                QueuedAt = start.AddMinutes(random.Next(0, 10)),
                Fingerprint = random.Next(0, 3).ToString(),
                State = random.Next(0, 3) == 0 ? RunState.Faulted : RunState.Completed
            }).OrderByDescending(e => e.QueuedAt).ToList();

            var all = Baselines.ForAll(newestFirst);

            foreach (var run in newestFirst)
            {
                var earlier = newestFirst.Where(x => x.State == RunState.Completed && x.QueuedAt < run.QueuedAt).ToList();
                var expected = earlier.FirstOrDefault(x => x.Fingerprint == run.Fingerprint) ?? earlier.FirstOrDefault();
                Assert.Same(expected, all.GetValueOrDefault(run.Id));
            }
        }
    }
}

public class LineIndexTests
{
    [Theory]
    [InlineData("")]
    [InlineData("one")]
    [InlineData("a\nb\r\nc\n\n")]
    [InlineData("\nleading")]
    public void Matches_counting_the_line_breaks_before_the_position(string text)
    {
        var index = new LineIndex(text);
        for (var i = 0; i <= text.Length; i++) Assert.Equal(1 + text[..i].Count(c => c == '\n'), index.LineOf(i));
    }
}

/// <summary>IIS and Windows service deployments need an administrator to run for real; their command sequences do not.</summary>
public sealed class ServiceDeploymentTargetTests : IDisposable
{
    private sealed class Recorder : IProcessRunner
    {
        public List<string> Commands { get; } = [];
        public Func<string, int> Exit { get; set; } = _ => 0;

        public Task<ProcessResult> RunAsync(ProcessSpec spec, CancellationToken ct)
        {
            var command = $"{Path.GetFileName(spec.FileName)} {string.Join(' ', spec.Arguments)}";
            Commands.Add(command);
            return Task.FromResult(new ProcessResult(Exit(command), "", "", false, false, TimeSpan.Zero));
        }

        public IAsyncDisposable Start(ProcessSpec spec) => throw new NotSupportedException();
    }

    private readonly TempProject _files = new();
    private readonly Recorder _processes = new();

    public void Dispose() => _files.Dispose();

    private DeploymentRun Release(DeploymentConfiguration c, string content)
    {
        _files.Write($"staging/app.exe", content);
        return new DeploymentRun(c, new PipelineArtifact { Version = "1.0.0" }, Path.Combine(_files.Root, "staging"), [], [], _ => { });
    }

    private DeploymentConfiguration Configuration(string target, Dictionary<string, string> settings) =>
        new() { Target = target, Settings = new(settings) { ["path"] = Path.Combine(_files.Root, "site") } };

    private AppPaths Data => new(Path.Combine(_files.Root, "data"));

    [Fact]
    public async Task Windows_service_is_created_once_and_restored_when_the_new_release_does_not_start()
    {
        var target = new WindowsServiceTarget(_processes, Data);
        var c = Configuration("windows-service", new() { ["serviceName"] = "Demo", ["executable"] = "app.exe", ["arguments"] = "--port 1" });
        var executable = Path.Combine(c.Settings["path"], "app.exe");
        _processes.Exit = command => command.StartsWith("sc.exe query") ? 1060 : 0;

        await target.DeployAsync(Release(c, "one"), default);
        Assert.Equal(["sc.exe stop Demo", "sc.exe query Demo", $"sc.exe create Demo binPath= \"{executable}\" --port 1 start= auto", "sc.exe start Demo"], _processes.Commands);

        _processes.Commands.Clear();
        var starts = 0;
        _processes.Exit = command => command == "sc.exe start Demo" && starts++ == 0 ? 1 : 0;
        var error = await Assert.ThrowsAnyAsync<Exception>(() => target.DeployAsync(Release(c, "two"), default));

        Assert.Equal("The previous release was restored.", error.Message);
        Assert.Equal("one", File.ReadAllText(executable));
        Assert.Equal(["sc.exe stop Demo", "sc.exe query Demo", "sc.exe start Demo", "sc.exe stop Demo", "sc.exe query Demo", "sc.exe start Demo"], _processes.Commands);
    }

    [Fact]
    public async Task Iis_stops_and_starts_the_application_pool_around_the_copy()
    {
        var c = Configuration("iis", new() { ["appPool"] = "Site" });

        await new IisTarget(_processes, Data).DeployAsync(Release(c, "one"), default);

        Assert.Equal(2, _processes.Commands.Count);
        Assert.EndsWith("stop apppool /apppool.name:Site", _processes.Commands[0]);
        Assert.EndsWith("start apppool /apppool.name:Site", _processes.Commands[1]);
        Assert.Equal("one", File.ReadAllText(Path.Combine(c.Settings["path"], "app.exe")));
    }
}
