using TestForge.Application;
using TestForge.Domain;
using TestForge.Infrastructure;
using TestForge.Reporting;
using TestForge.Testing;

namespace TestForge.IntegrationTests;

public class ExecutionTests
{
    /// <summary>A unittest project whose second test fails on its first run only.</summary>
    private static TempProject Flaky() => new TempProject().Write("test_flaky.py", """
        import pathlib, unittest

        class T(unittest.TestCase):
            def test_steady(self):
                pass

            def test_second_time_lucky(self):
                marker = pathlib.Path(__file__).with_name("ran.marker")
                first = not marker.exists()
                marker.write_text("x")
                self.assertFalse(first, "first attempt")
        """);

    [Fact]
    public async Task Retry_records_both_attempts_and_marks_the_test_flaky()
    {
        using var host = new TestHost();
        using var project = Flaky();
        var id = host.Register(project.Root, s => s.RetryCount = 2).Id;
        var (execution, items) = await host.Run(id);
        var item = items.Single(i => i.Name == "test_second_time_lucky");
        Assert.Equal((TestStatus.Passed, true, 1), (item.Status, item.Flaky, item.RetryCount));
        Assert.Equal([TestStatus.Failed, TestStatus.Passed], item.Attempts.OrderBy(a => a.Number).Select(a => a.Status));
        Assert.Contains("first attempt", item.ErrorMessage);
        Assert.Equal((1, GateStatus.Warning), (execution.Flaky, execution.GateStatus));
    }

    [Fact]
    public async Task Failed_mode_reruns_only_failures_and_compares_with_the_baseline()
    {
        using var host = new TestHost();
        using var project = Flaky();
        var id = host.Register(project.Root).Id;
        var (first, _) = await host.Run(id);
        Assert.Equal((1, 1), (first.Passed, first.Failed));
        var (second, items) = await host.Run(id, new RunRequest { Mode = RunMode.Failed });
        Assert.Equal("test_second_time_lucky", Assert.Single(items).Name);
        Assert.Equal(1, second.Passed);
        var report = host.Get<ExecutionService>().Report(second.Id);
        Assert.Single(report.Regression.Fixed);
        Assert.False(report.Regression.Comparable);
    }

    [Fact]
    public async Task Selected_and_category_runs_honour_manual_classification()
    {
        using var host = new TestHost();
        using var project = Flaky();
        var id = host.Register(project.Root).Id;
        var steady = host.Tests(id).Single(t => t.Name == "test_steady");
        using (var store = host.Get<IStoreFactory>().Open())
        {
            var test = store.Query<TestCase>().First(t => t.Id == steady.Id);
            (test.Category, test.CategoryReason) = (TestCategory.Integration, "manual");
            store.Save();
        }
        host.Get<ProjectService>().Rescan(id);
        var (_, items) = await host.Run(id, new RunRequest { Mode = RunMode.Category, Categories = [TestCategory.Integration] });
        Assert.Equal("test_steady", Assert.Single(items).Name);
        var (_, selected) = await host.Run(id, new RunRequest { Mode = RunMode.Selected, TestIds = [steady.Id] });
        Assert.Equal("test_steady", Assert.Single(selected).Name);
    }

    [Fact]
    public async Task Cancellation_stops_the_run_and_never_passes_the_gate()
    {
        using var host = new TestHost();
        using var project = new TempProject().Write("test_slow.py", "import time, unittest\nclass T(unittest.TestCase):\n    def test_slow(self):\n        time.sleep(60)\n");
        var id = host.Register(project.Root).Id;
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        var started = DateTime.UtcNow;
        var (execution, items) = await host.Run(id, ct: cts.Token);
        Assert.True(DateTime.UtcNow - started < TimeSpan.FromSeconds(30));
        Assert.Equal((RunState.Cancelled, GateStatus.NotEvaluated), (execution.State, execution.GateStatus));
        Assert.All(items, i => Assert.Equal(TestStatus.Cancelled, i.Status));
    }

    [Fact]
    public async Task Timeout_is_distinguished_from_failure()
    {
        using var host = new TestHost();
        using var project = new TempProject().Write("test_slow.py", "import time, unittest\nclass T(unittest.TestCase):\n    def test_slow(self):\n        time.sleep(60)\n");
        var id = host.Register(project.Root, s => s.TimeoutSeconds = 3).Id;
        var (execution, items) = await host.Run(id);
        Assert.Equal((1, 0), (execution.TimedOut, execution.Failed));
        Assert.Contains(items, i => i.Status == TestStatus.TimedOut);
        Assert.Contains(items, i => i.Status == TestStatus.NotRun);
    }

    [Fact]
    public async Task Missing_framework_is_an_infrastructure_error_with_instructions()
    {
        using var host = new TestHost();
        using var project = new TempProject().Write("package.json", """{"devDependencies":{"jest":"29"}}""").Write("a.test.js", "test('a', () => {})");
        var id = host.Register(project.Root).Id;
        var (execution, items) = await host.Run(id);
        Assert.Equal(1, execution.Errors);
        Assert.Contains("npm install", items.Single(i => i.Status == TestStatus.InfrastructureError).ErrorMessage);
        Assert.NotEqual(GateStatus.Passed, execution.GateStatus);
    }

    [Fact]
    public void Untrusted_projects_cannot_be_executed()
    {
        using var host = new TestHost();
        using var project = Flaky();
        var registered = host.Get<ProjectService>().Register(project.Root);
        Assert.Throws<InvalidOperationException>(() => host.Get<ExecutionService>().Create(registered.Id, new RunRequest()));
    }

    [Fact]
    public async Task History_survives_restart_and_removal_keeps_source_files()
    {
        using var host = new TestHost();
        using var project = Flaky();
        var id = host.Register(project.Root).Id;
        var (execution, _) = await host.Run(id);
        host.Restart();
        var report = host.Get<ExecutionService>().Report(execution.Id);
        Assert.Equal(2, report.Items.Count);
        Assert.Contains("first attempt", ReportWriter.Write(report, "html").Content);
        host.Get<ProjectService>().Remove(id, host.Get<AppPaths>());
        Assert.True(File.Exists(Path.Combine(project.Root, "test_flaky.py")));
        Assert.Throws<KeyNotFoundException>(() => host.Get<ExecutionService>().Report(execution.Id));
    }

    [Fact]
    public async Task Profile_secrets_are_encrypted_at_rest_and_masked_everywhere()
    {
        const string secret = "zq-very-secret-value";
        using var host = new TestHost();
        using var project = new TempProject().Write("test_env.py",
            "import os, unittest\nclass T(unittest.TestCase):\n    def test_env(self):\n        print(os.environ['SERVICE_TOKEN'])\n        self.fail('token was ' + os.environ['SERVICE_TOKEN'])\n");
        var profile = new EnvironmentProfile { Name = "p" };
        profile.Secrets["SERVICE_TOKEN"] = host.Get<ISecretProtector>().Protect(secret);
        using (var store = host.Get<IStoreFactory>().Open()) { store.Add(profile); store.Save(); }
        var id = host.Register(project.Root, s => s.EnvironmentProfileId = profile.Id).Id;
        var (execution, items) = await host.Run(id);
        Assert.Contains(SecretMasker.Mask, items.Single().ErrorMessage);
        foreach (var format in ReportWriter.Formats)
            Assert.DoesNotContain(secret, ReportWriter.Write(host.Get<ExecutionService>().Report(execution.Id), format).Content);
        foreach (var file in Directory.GetFiles(host.Home, "*", SearchOption.AllDirectories))
        {
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var reader = new StreamReader(stream);
            Assert.False(reader.ReadToEnd().Contains(secret), $"plaintext secret in {file}");
        }
    }

    [Fact]
    public void Backup_restores_registrations()
    {
        using var source = new TestHost();
        using var target = new TestHost();
        using var project = Flaky();
        source.Register(project.Root);
        var zip = Path.Combine(source.Home, "b.zip");
        Backup.Create(source.Get<AppPaths>(), zip);
        Backup.Restore(target.Get<AppPaths>(), zip);
        target.Restart();
        using var store = target.Get<IStoreFactory>().Open();
        Assert.Single(store.Query<Project>().ToList());
    }
}
