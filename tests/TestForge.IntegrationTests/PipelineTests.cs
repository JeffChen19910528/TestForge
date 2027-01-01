using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using TestForge.Application;
using TestForge.Domain;
using TestForge.Pipelines;
using TestForge.Testing;

namespace TestForge.IntegrationTests;

/// <summary>The CI/CD engine with real processes, files, git repositories and a real database.</summary>
public sealed class PipelineTests : IDisposable
{
    private readonly TestHost _host = new();
    private readonly List<IDisposable> _temp = [];
    private static readonly string Sleep = OperatingSystem.IsWindows() ? "Start-Sleep -Seconds 60" : "sleep 60";

    public void Dispose()
    {
        _host.Dispose();
        foreach (var t in _temp) t.Dispose();
    }

    private (Project Project, TempProject Files) Project(params (string Name, string Content)[] files)
    {
        var temp = new TempProject();
        _temp.Add(temp);
        temp.Write("readme.txt", "hello");
        foreach (var (name, content) in files) temp.Write(name, content);
        return (_host.Register(temp.Root), temp);
    }

    private Pipeline Save(Project project, string stages, string head = "") =>
        _host.Get<PipelineService>().Save(null, project.Id, $"name: p{Guid.NewGuid():N}\n{head}\nstages:\n{stages}");

    private static string Job(string name, string command, string extra = "") => $"  - name: {name}\n    jobs:\n      - name: j\n        command: {command}\n{extra}";

    private async Task<(PipelineExecution Run, Dictionary<string, JobExecution> Jobs)> Run(Pipeline pipeline, CancellationToken cancel = default, Dictionary<string, string>? parameters = null)
    {
        var queued = _host.Get<PipelineService>().Queue(pipeline.Id, new RunPipeline(parameters));
        var run = await _host.Get<PipelineRunner>().RunAsync(queued.Id, CancellationToken.None, userCancel: cancel);
        using var store = _host.Get<IStoreFactory>().Open();
        return (run, store.Query<JobExecution>().Where(j => j.ExecutionId == run.Id).ToList().GroupBy(j => j.Stage).ToDictionary(g => g.Key, g => g.First()));
    }

    private string Log(JobExecution job) => File.ReadAllText(_host.Get<AppPaths>().JobLog(job.Id));

    private List<PipelineArtifact> Artifacts(Guid run)
    {
        using var store = _host.Get<IStoreFactory>().Open();
        return store.Query<PipelineArtifact>().Where(a => a.ExecutionId == run).ToList();
    }

    /// <summary>An environment variable as the job's default shell writes it (bash scripts run with "set -u").</summary>
    private static string Variable(string name) => OperatingSystem.IsWindows() ? "$env:" + name : "$" + name;

    [Fact]
    public async Task Builds_in_a_copy_publishes_verified_artifacts_and_survives_a_restart()
    {
        var (project, files) = Project();
        var pipeline = Save(project, Job("build", "|\n          mkdir out\n          echo built-" + Variable("PARAM_flavour") + " > out/result.txt\n          echo extra > out/second.txt",
            "        artifacts:\n          - path: out\n            name: drop\n"), "parameters: [{name: flavour, default: sweet}]");
        var (run, jobs) = await Run(pipeline);

        Assert.True(run.State == PipelineState.Passed, run.Error + " " + Log(jobs["build"]));
        Assert.False(Directory.Exists(Path.Combine(files.Root, "out")));
        Assert.False(Directory.Exists(_host.Get<AppPaths>().Workspace(run.Id)));
        var artifacts = Artifacts(run.Id);
        var drop = artifacts.Single(a => a.Name == "drop");
        var path = _host.Get<ArtifactStore>().Resolve(drop, verify: true);
        using (var zip = ZipFile.OpenRead(path)) Assert.Equal(["result.txt", "second.txt"], zip.Entries.Select(e => e.Name).Order());
        Assert.Contains(drop.Sha256, File.ReadAllText(_host.Get<ArtifactStore>().Resolve(artifacts.Single(a => a.Type == "manifest"))));

        _host.Restart();
        using var store = _host.Get<IStoreFactory>().Open();
        Assert.Equal(PipelineState.Passed, store.Query<PipelineExecution>().Single(e => e.Id == run.Id).State);
        File.AppendAllText(path, "tampered");
        Assert.Throws<InvalidOperationException>(() => _host.Get<ArtifactStore>().Resolve(drop, verify: true));
    }

    [Fact]
    public async Task Failures_skip_dependents_retries_repeat_and_conditions_react()
    {
        var (project, _) = Project();
        var pipeline = Save(project,
            Job("flaky", "exit 3", "        retry: 2\n") +
            Job("after", "echo never") +
            Job("report", "echo reporting", "        if: failure()\n") +
            "  - name: tolerated\n    dependsOn: []\n    jobs:\n      - {name: j, command: exit 1, continueOnError: true}\n" +
            "  - name: continues\n    dependsOn: [tolerated]\n    jobs:\n      - {name: j, command: echo ran}\n");
        var (run, jobs) = await Run(pipeline);

        Assert.Equal(PipelineState.Failed, run.State);
        Assert.Equal((PipelineState.Failed, 3, 3), (jobs["flaky"].State, jobs["flaky"].Attempts, jobs["flaky"].ExitCode));
        Assert.Equal(PipelineState.Skipped, jobs["after"].State);
        Assert.Equal(PipelineState.Passed, jobs["report"].State);
        Assert.Equal(PipelineState.Passed, jobs["continues"].State);
    }

    [Fact]
    public async Task Parallel_jobs_overlap_and_a_timeout_stops_the_process_tree()
    {
        var (project, _) = Project();
        var pipeline = Save(project,
            "  - name: both\n    parallel: true\n    jobs:\n" +
            $"      - {{name: a, command: {Sleep}, timeoutSeconds: 6}}\n      - {{name: b, command: {Sleep}, timeoutSeconds: 6}}\n");
        var watch = Stopwatch.StartNew();
        var (run, _) = await Run(pipeline);
        Assert.Equal(PipelineState.TimedOut, run.State);
        Assert.InRange(watch.Elapsed.TotalSeconds, 5, 30);
    }

    [Fact]
    public async Task Cancellation_stops_the_job_and_skips_the_rest()
    {
        var (project, _) = Project();
        var pipeline = Save(project, Job("slow", Sleep) + Job("after", "echo never"));
        var service = _host.Get<PipelineService>();
        var queued = service.Queue(pipeline.Id, new RunPipeline());
        var running = _host.Get<PipelineRunner>().RunAsync(queued.Id, CancellationToken.None);
        await Task.Delay(2500);
        var watch = Stopwatch.StartNew();
        Assert.True(service.Cancel(queued.Id));
        var run = await running;
        Assert.Equal(PipelineState.Cancelled, run.State);
        Assert.True(watch.Elapsed.TotalSeconds < 15);
        using var store = _host.Get<IStoreFactory>().Open();
        Assert.Equal([PipelineState.Cancelled, PipelineState.Skipped], store.Query<JobExecution>().Where(j => j.ExecutionId == run.Id).OrderBy(j => j.Order).Select(j => j.State).ToList());
    }

    [Fact]
    public async Task A_run_left_running_is_marked_interrupted_and_a_queued_one_stays_queued()
    {
        var (project, _) = Project();
        var pipeline = Save(project, Job("build", "echo hi"));
        var service = _host.Get<PipelineService>();
        var stuck = service.Queue(pipeline.Id, new RunPipeline());
        var waiting = service.Queue(pipeline.Id, new RunPipeline());
        using (var store = _host.Get<IStoreFactory>().Open())
        {
            store.Query<PipelineExecution>().Single(e => e.Id == stuck.Id).State = PipelineState.Running;
            store.Query<JobExecution>().Single(j => j.ExecutionId == stuck.Id).State = PipelineState.Running;
            store.Save();
        }
        _host.Restart();
        _host.Get<PipelineService>().Recover();

        using var after = _host.Get<IStoreFactory>().Open();
        Assert.Equal(PipelineState.Interrupted, after.Query<PipelineExecution>().Single(e => e.Id == stuck.Id).State);
        Assert.Equal(PipelineState.Interrupted, after.Query<JobExecution>().Single(j => j.ExecutionId == stuck.Id).State);
        Assert.Equal(PipelineState.Queued, after.Query<PipelineExecution>().Single(e => e.Id == waiting.Id).State);
    }

    [Fact]
    public async Task Untrusted_projects_run_nothing_and_secrets_never_reach_logs()
    {
        var temp = new TempProject().Write("a.txt", "a");
        _temp.Add(temp);
        var untrusted = _host.Get<ProjectService>().Register(temp.Root);
        var blocked = Save(untrusted, Job("build", "echo hi"));
        Assert.Throws<InvalidOperationException>(() => _host.Get<PipelineService>().Queue(blocked.Id, new RunPipeline()));

        using (var store = _host.Get<IStoreFactory>().Open())
        {
            store.Add(new EnvironmentProfile { Name = "ci", Secrets = new() { ["API_KEY"] = _host.Get<ISecretProtector>().Protect("s3cr3t-value-42") } });
            store.Save();
        }
        var (project, _) = Project();
        var pipeline = Save(project, Job("show", "|\n          echo \"key=" + Variable("API_KEY") + "\"", "        artifacts: [{path: readme.txt}]\n"), "profile: ci");
        var (run, jobs) = await Run(pipeline);
        Assert.Equal(PipelineState.Passed, run.State);
        Assert.DoesNotContain("s3cr3t-value-42", Log(jobs["show"]));
        Assert.Contains("key=***", Log(jobs["show"]));
    }

    [Fact]
    public async Task Test_and_quality_jobs_use_the_real_test_engine()
    {
        var (project, _) = Project(("test_math.py", "import unittest\nclass T(unittest.TestCase):\n    def test_ok(self): self.assertEqual(1, 1)\n    def test_bad(self): self.assertEqual(1, 2)\n"));
        var pipeline = Save(project,
            "  - name: test\n    jobs:\n      - {name: j, type: test}\n" +
            "  - name: gate\n    jobs:\n      - {name: j, type: quality, if: always(), gate: {maxFailedTests: 0}}\n");
        var (run, jobs) = await Run(pipeline);
        Assert.Equal(PipelineState.Failed, run.State);
        Assert.NotNull(jobs["test"].TestExecutionId);
        Assert.Contains("1 passed, 1 failed", jobs["test"].Error);
        Assert.Contains("maxFailedTests", jobs["gate"].Error);
        Assert.Contains(Artifacts(run.Id), a => a.Type == "report");
    }

    [Fact]
    public async Task Git_file_and_schedule_triggers_fire_once_per_change()
    {
        var (project, files) = Project();
        void Git(params string[] args)
        {
            var info = new ProcessStartInfo("git", ["-c", "user.name=t", "-c", "user.email=t@example.invalid", "-c", "commit.gpgsign=false", .. args]) { WorkingDirectory = files.Root, RedirectStandardOutput = true, RedirectStandardError = true };
            using var p = Process.Start(info)!;
            p.WaitForExit();
            Assert.Equal(0, p.ExitCode);
        }
        Git("init", "-q", "-b", "main");
        Git("add", ".");
        Git("commit", "-qm", "one");
        var pipeline = Save(project, Job("build", "echo hi"),
            "triggers:\n  commit: {branches: [main]}\n  branch: {}\n  files: {paths: ['src/**'], debounceSeconds: 5}\n  schedule: [{everyMinutes: 60}]");
        var triggers = _host.Get<TriggerService>();
        var now = DateTimeOffset.UtcNow;
        async Task<string> Check(int seconds) => string.Join(",", (await triggers.CheckAsync(pipeline.Id, default, now.AddSeconds(seconds))).Select(e => e.Trigger));
        void Drain()
        {
            using var store = _host.Get<IStoreFactory>().Open();
            foreach (var e in store.Query<PipelineExecution>().ToList()) e.State = PipelineState.Passed;
            store.Save();
        }

        Assert.Equal("", await Check(0));
        files.Write("readme.txt", "two");
        Git("commit", "-qam", "two");
        Assert.Equal("commit", await Check(1));
        Assert.Equal("", await Check(2));
        Drain();
        Git("branch", "feature");
        Assert.Equal("branch", await Check(3));
        Drain();
        files.Write("src/a.txt", "x");
        Assert.Equal("", await Check(4));
        Assert.Equal("files", await Check(10));
        Drain();
        _host.Restart();
        triggers = _host.Get<TriggerService>();
        Assert.Equal("schedule", await Check(3700));
    }

    [Fact]
    public async Task Hooks_preserve_existing_ones_and_commit_workspaces_build_the_committed_tree()
    {
        var (project, files) = Project();
        var processes = _host.Get<TestForge.Adapters.IProcessRunner>();
        async Task G(params string[] args) => await TestForge.Pipelines.Git.Run(processes, files.Root, ["-c", "user.name=t", "-c", "user.email=t@example.invalid", .. args], default);
        await G("init", "-q", "-b", "main");
        await G("add", ".");
        await G("commit", "-qm", "one");
        var hook = Path.Combine(files.Root, ".git", "hooks", "post-commit");
        File.WriteAllText(hook, "#!/bin/sh\necho original\n");
        var hooks = _host.Get<GitHooks>();
        var id = Guid.NewGuid();
        var state = await hooks.Install(files.Root, id, default);
        Assert.Contains("post-commit", state.Preserved);
        Assert.Contains(id.ToString(), File.ReadAllText(hook));
        await hooks.Install(files.Root, id, default);
        await hooks.Remove(files.Root, id, default);
        Assert.Equal("#!/bin/sh\necho original\n", File.ReadAllText(hook));
        Assert.Empty((await hooks.Status(files.Root, default)).Installed);
        File.Delete(hook);

        files.Write("readme.txt", "uncommitted change");
        var pipeline = Save(project, Job("read", "cat readme.txt"), "workspace: commit");
        var (run, jobs) = await Run(pipeline);
        Assert.True(run.State == PipelineState.Passed, run.Error);
        Assert.Contains("hello", Log(jobs["read"]));
        Assert.NotNull(run.Commit);
    }

    [Fact]
    public async Task Directory_deployment_protects_foreign_files_verifies_health_and_rolls_back()
    {
        var (project, files) = Project(("site/version.txt", "one"));
        var pipeline = Save(project, Job("pack", "echo ok", "        artifacts: [{path: site, name: site}]\n"));
        var target = Directory.CreateTempSubdirectory("tf-deploy-").FullName;
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        using var health = new HttpListener();
        health.Prefixes.Add($"http://localhost:{port}/");
        health.Start();
        var healthy = true;
        _ = Task.Run(async () =>
        {
            while (health.IsListening)
            {
                try
                {
                    var context = await health.GetContextAsync();
                    // Reports what is really deployed, so a bad release fails the check.
                    context.Response.StatusCode = healthy || File.ReadAllText(Path.Combine(target, "version.txt")) == "one" ? 200 : 500;
                    context.Response.Close();
                }
                catch (Exception e) when (e is HttpListenerException or ObjectDisposedException or IOException) { }
            }
        });
        try
        {
            var deployments = _host.Get<DeploymentService>();
            var configuration = deployments.Save(new DeploymentConfiguration
            {
                ProjectId = project.Id, Name = "local", Target = "directory",
                Settings = new() { ["path"] = target, ["healthUrl"] = $"http://localhost:{port}/", ["healthTimeoutSeconds"] = "3" }
            });
            var (first, _) = await Run(pipeline);
            var one = Artifacts(first.Id).Single(a => a.Name == "site");

            File.WriteAllText(Path.Combine(target, "precious.txt"), "mine");
            var refused = await deployments.DeployAsync(configuration.Id, one.Id, false, null, null, default);
            Assert.Equal(PipelineState.Failed, refused.State);
            Assert.True(File.Exists(Path.Combine(target, "precious.txt")));
            File.Delete(Path.Combine(target, "precious.txt"));

            var ok = await deployments.DeployAsync(configuration.Id, one.Id, false, null, null, default);
            Assert.True(ok.State == PipelineState.Passed, ok.Log);
            files.Write("site/version.txt", "two");
            var (second, _) = await Run(pipeline);
            healthy = false;
            var bad = await deployments.DeployAsync(configuration.Id, Artifacts(second.Id).Single(a => a.Name == "site").Id, false, null, null, default);
            Assert.Equal((PipelineState.Failed, true), (bad.State, bad.RolledBack));
            Assert.Equal("one", File.ReadAllText(Path.Combine(target, "version.txt")));

            configuration.IsProduction = true;
            deployments.Save(configuration);
            await Assert.ThrowsAsync<InvalidOperationException>(() => deployments.DeployAsync(configuration.Id, one.Id, false, null, null, default));
            Assert.Throws<ArgumentException>(() => deployments.Save(new DeploymentConfiguration { ProjectId = project.Id, Name = "bad", Settings = new() { ["path"] = files.Root } }));
        }
        finally
        {
            health.Stop();
            Directory.Delete(target, true);
        }
    }

    [Fact]
    public async Task Cleanup_keeps_pinned_and_newest_runs_and_removes_expired_ones()
    {
        var (project, _) = Project();
        var pipeline = Save(project, Job("b", "echo hi", "        artifacts: [{path: readme.txt}]\n"));
        var runs = new List<PipelineExecution>();
        for (var i = 0; i < 3; i++) runs.Add((await Run(pipeline)).Run);
        using (var store = _host.Get<IStoreFactory>().Open())
        {
            var settings = store.Query<AppSettings>().FirstOrDefault();
            if (settings is null) store.Add(settings = new AppSettings());
            (settings.RecordRetentionDays, settings.KeepLatestPerProject) = (1, 1);
            store.Query<PipelineExecution>().Single(e => e.Id == runs[0].Id).Pinned = true;
            store.Save();
        }
        _host.Get<CleanupService>().Run("manual", DateTimeOffset.UtcNow.AddDays(5));
        using var after = _host.Get<IStoreFactory>().Open();
        Assert.Equal([1, 3], after.Query<PipelineExecution>().Select(e => e.Number).ToList().Order());
        Assert.False(Directory.Exists(_host.Get<AppPaths>().PipelineArtifactDirectory(runs[1].Id)));
        Assert.True(Directory.Exists(_host.Get<AppPaths>().PipelineArtifactDirectory(runs[0].Id)));
    }
}
