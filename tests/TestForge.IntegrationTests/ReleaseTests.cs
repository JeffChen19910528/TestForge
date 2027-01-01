using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using TestForge.Infrastructure;
using TestForge.Adapters;
using TestForge.Application;
using TestForge.Domain;
using TestForge.Execution;
using TestForge.Testing;

namespace TestForge.IntegrationTests;

public class MemoryLimitTests
{
    private const string Grow = "const a=[];setInterval(()=>a.push(Buffer.alloc(40e6,1)),40)";

    private static ProcessSpec Node(string script, int? limit) =>
        new("node", ["-e", script], Path.GetTempPath()) { Timeout = TimeSpan.FromSeconds(60), MaxMemoryMb = limit };

    [Fact]
    public async Task A_process_over_its_limit_is_terminated_and_named_as_such()
    {
        var r = await new ProcessRunner().RunAsync(Node(Grow, 300), default);
        Assert.True(r.MemoryExceeded);
        Assert.False(r.TimedOut);
        Assert.False(r.Cancelled);
        Assert.InRange(r.PeakMemoryBytes, 300L * 1_048_576, 1200L * 1_048_576);
    }

    [Fact]
    public async Task Memory_of_child_processes_counts_and_they_are_killed_too()
    {
        var script = $"const c=require('child_process').spawn(process.execPath,['-e','{Grow.Replace("'", "\\'")}'],{{stdio:'ignore'}});console.log(c.pid);setInterval(()=>{{}},1000)";
        var r = await new ProcessRunner().RunAsync(Node(script, 300), default);
        Assert.True(r.MemoryExceeded, r.StdErr);
        await Task.Delay(500);
        var pid = int.Parse(r.StdOut.Trim().Split('\n')[0]);
        Assert.Throws<ArgumentException>(() => { using var p = Process.GetProcessById(pid); if (p.HasExited) throw new ArgumentException(); });
    }

    [Fact]
    public async Task An_ordinary_process_within_its_limit_is_left_alone()
    {
        var r = await new ProcessRunner().RunAsync(Node("const a=Buffer.alloc(100e6,1);setTimeout(()=>console.log('done'),800)", 600), default);
        Assert.Equal((0, false, "done"), (r.ExitCode, r.MemoryExceeded, r.StdOut.Trim()));
        Assert.True(r.PeakMemoryBytes > 100_000_000, $"peak {r.PeakMemoryBytes}");
    }
}

public class CleanupTests
{
    private static TestExecution Add(TestHost host, Guid project, int daysOld, bool pinned = false, string fingerprint = "f", RunState state = RunState.Completed)
    {
        var execution = new TestExecution { ProjectId = project, QueuedAt = DateTimeOffset.UtcNow.AddDays(-daysOld), Pinned = pinned, Fingerprint = fingerprint, State = state };
        using var store = host.Get<IStoreFactory>().Open();
        store.Add(execution);
        store.Save();
        var paths = host.Get<AppPaths>();
        Directory.CreateDirectory(paths.Execution(execution.Id));
        File.WriteAllText(Path.Combine(paths.Execution(execution.Id), "report.txt"), "artifact");
        File.WriteAllText(paths.Log(execution.Id), "log");
        return execution;
    }

    private static void Configure(TestHost host, Action<AppSettings> change)
    {
        var settings = new AppSettings();
        change(settings);
        using var store = host.Get<IStoreFactory>().Open();
        store.Add(settings);
        store.Save();
    }

    [Fact]
    public void Preview_deletes_nothing_and_cleanup_keeps_pinned_latest_and_baselines()
    {
        using var host = new TestHost();
        using var source = new TempProject().Write("test_a.py", "import unittest\nclass A(unittest.TestCase):\n    def test_a(self): pass\n");
        var project = host.Register(source.Root).Id;
        Configure(host, s => (s.RecordRetentionDays, s.KeepLatestPerProject) = (30, 1));
        var ancient = Add(host, project, 100);
        // The run before a pinned one is its comparison baseline, so it must survive as well.
        var beforePinned = Add(host, project, 95);
        var pinned = Add(host, project, 90, pinned: true);
        var baseline = Add(host, project, 60);
        var latest = Add(host, project, 1);
        var paths = host.Get<AppPaths>();
        var orphan = Directory.CreateDirectory(Path.Combine(paths.Artifacts, Guid.NewGuid().ToString("N"))).FullName;
        var cleanup = host.Get<CleanupService>();

        var plan = cleanup.Preview();
        Assert.True(Directory.Exists(paths.Execution(ancient.Id)) && Directory.Exists(orphan), "a preview must not delete");
        Assert.Contains(plan.Items, i => i.Kind == "execution" && i.ExecutionId == ancient.Id);
        Assert.DoesNotContain(plan.Items, i => i.ExecutionId == pinned.Id || i.ExecutionId == latest.Id);
        Assert.Contains(plan.Protected, p => p.Contains(baseline.Id.ToString()));

        var record = cleanup.Run("manual");
        Assert.False(Directory.Exists(paths.Execution(ancient.Id)));
        Assert.False(File.Exists(paths.Log(ancient.Id)));
        Assert.False(Directory.Exists(orphan));
        Assert.True(Directory.Exists(paths.Execution(pinned.Id)));
        Assert.True(Directory.Exists(paths.Execution(latest.Id)));
        Assert.Equal(1, record.Executions);
        Assert.True(File.Exists(Path.Combine(source.Root, "test_a.py")), "user source must survive");
        using var store = host.Get<IStoreFactory>().Open();
        Assert.Equal(new[] { beforePinned.Id, pinned.Id, baseline.Id, latest.Id }.Order(), store.Query<TestExecution>().ToList().Select(e => e.Id).Order());
        Assert.Single(store.Query<CleanupRun>().ToList(), r => r.Trigger == "manual" && r.Details.Count > 0);
    }

    [Fact]
    public async Task A_link_inside_the_data_directory_is_removed_without_following_it()
    {
        using var host = new TestHost();
        using var precious = new TempProject().Write("keep.txt", "user data");
        var paths = host.Get<AppPaths>();
        host.Get<IStoreFactory>();
        var orphan = Directory.CreateDirectory(Path.Combine(paths.Artifacts, Guid.NewGuid().ToString("N"))).FullName;
        var link = Path.Combine(orphan, "link");
        if (OperatingSystem.IsWindows())
        {
            // A junction needs no special privilege, unlike a symbolic link.
            var r = await new ProcessRunner().RunAsync(new ProcessSpec("cmd", ["/c", "mklink", "/J", link, precious.Root], paths.Root), default);
            Assert.Equal(0, r.ExitCode);
        }
        else Directory.CreateSymbolicLink(link, precious.Root);

        host.Get<CleanupService>().Run("manual");
        Assert.False(Directory.Exists(orphan));
        Assert.Equal("user data", File.ReadAllText(Path.Combine(precious.Root, "keep.txt")));
    }
}

public class ParallelAndPersistenceTests
{
    private static TempProject Project(int n) => new TempProject().Write("test_p.py",
        $"import time, unittest\nclass P(unittest.TestCase):\n    def test_ok(self): time.sleep(1.5)\n    def test_bad(self): self.assertEqual({n}, -1)\n");

    private static TestExecution Load(TestHost host, Guid id)
    {
        using var store = host.Get<IStoreFactory>().Open();
        return store.Query<TestExecution>().First(e => e.Id == id);
    }

    private static async Task Until(Func<bool> done)
    {
        for (var i = 0; i < 600 && !done(); i++) await Task.Delay(100);
        Assert.True(done(), "timed out waiting");
    }

    [Fact]
    public async Task Parallel_runs_overlap_match_sequential_results_and_honour_cancel()
    {
        using var host = new TestHost();
        var projects = Enumerable.Range(1, 4).Select(Project).ToList();
        var ids = projects.Select(p => host.Register(p.Root).Id).ToList();
        var sequential = new List<(int, int)>();
        foreach (var id in ids.Take(3)) { var (e, _) = await host.Run(id); sequential.Add((e.Passed, e.Failed)); }

        using (var store = host.Get<IStoreFactory>().Open()) { store.Add(new AppSettings { MaxParallelExecutions = 3 }); store.Save(); }
        var queue = host.Get<ExecutionQueue>();
        using var stop = new CancellationTokenSource();
        var worker = queue.ProcessAsync(stop.Token);
        var queued = ids.Select(id => queue.Enqueue(id, new RunRequest()).Id).ToList();
        Assert.True(queue.Cancel(queued[3]));
        await Until(() => queued.All(q => Load(host, q).State is RunState.Completed or RunState.Cancelled or RunState.Faulted));
        stop.Cancel();
        await worker;

        var runs = queued.Take(3).Select(q => Load(host, q)).ToList();
        Assert.Equal(sequential, runs.Select(e => (e.Passed, e.Failed)).ToList());
        Assert.True(runs.Max(e => e.StartedAt) < runs.Min(e => e.EndedAt), "the three runs did not overlap");
        Assert.Equal(RunState.Cancelled, Load(host, queued[3]).State);
        Assert.Empty(Directory.GetDirectories(host.Get<AppPaths>().Work));
        projects.ForEach(p => p.Dispose());
    }

    [Fact]
    public async Task Records_survive_a_restart_and_a_disk_space_shortage_is_reported_not_thrown()
    {
        using var host = new TestHost();
        using var source = Project(1);
        var id = host.Register(source.Root).Id;
        var (first, _) = await host.Run(id);
        host.Restart();
        Assert.Equal((1, 1), (Load(host, first.Id).Passed, Load(host, first.Id).Failed));

        using (var store = host.Get<IStoreFactory>().Open()) { store.Add(new AppSettings { MinFreeSpaceMb = int.MaxValue }); store.Save(); }
        var (blocked, _) = await host.Run(id);
        Assert.Equal(RunState.Faulted, blocked.State);
        Assert.Contains(blocked.Warnings, w => w.StartsWith("Not enough disk space"));
    }
}

public class UpgradeTests
{
    [Fact]
    public void Settings_saved_by_1_0_0_get_usable_values_for_the_new_columns()
    {
        var home = Directory.CreateTempSubdirectory("tf-upgrade-").FullName;
        var connection = new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder { DataSource = new AppPaths(home).Database, Pooling = false }.ToString();
        var options = new DbContextOptionsBuilder<TestForgeDbContext>().UseSqlite(connection).Options;
        using (var db = new TestForgeDbContext(options))
        {
            // The schema exactly as 1.0.0 left it, with its settings row.
            db.GetService<IMigrator>().Migrate("Initial");
            db.Database.ExecuteSqlRaw("insert into AppSettings (MaxParallelExecutions, ArtifactRetentionDays, LogRetentionDays, FlakyWindow) values (3, 45, 46, 7)");
        }
        using (var store = new StoreFactory(new AppPaths(home)).Open())
        {
            var settings = store.Query<AppSettings>().Single();
            Assert.Equal((3, 45, 7), (settings.MaxParallelExecutions, settings.ArtifactRetentionDays, settings.FlakyWindow));
            Assert.Equal((0, 5, 500), (settings.RecordRetentionDays, settings.KeepLatestPerProject, settings.MinFreeSpaceMb));
            Assert.Null(settings.DefaultMaxMemoryMb);
        }
        Directory.Delete(home, true);
    }
}
