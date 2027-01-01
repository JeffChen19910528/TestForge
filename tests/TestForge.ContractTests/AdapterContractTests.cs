using TestForge.Domain;
using TestForge.Testing;

namespace TestForge.ContractTests;

/// <summary>
/// Every adapter, run against a real example project with the real framework: what static discovery
/// finds must be exactly what execution reports, statuses must be normalised, and the source stays untouched.
/// </summary>
public abstract class AdapterContract
{
    private static Dictionary<string, long> Snapshot(string root) =>
        Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}node_modules{Path.DirectorySeparatorChar}"))
            .ToDictionary(f => f, f => File.GetLastWriteTimeUtc(f).Ticks);

    protected static async Task Verify(string example, int passed, int failed, int skipped, string? coveredFile, string? coveredClass = null)
    {
        var root = Repo.Example(example);
        var before = Snapshot(root);
        using var host = new TestHost();
        var id = host.Register(root).Id;
        var discovered = host.Tests(id).Select(t => t.Key).Order().ToList();
        var (execution, items) = await host.Run(id);

        var errors = string.Join("\n", items.Where(i => i.Status is TestStatus.InfrastructureError or TestStatus.TimedOut).Select(i => i.ErrorMessage));
        Assert.True(errors.Length == 0, errors);
        Assert.Equal((passed, failed, skipped), (execution.Passed, execution.Failed, execution.Skipped));
        Assert.Equal(discovered, items.Select(i => i.Key).Order().ToList());
        Assert.All(items.Where(i => i.Status == TestStatus.Failed), i => Assert.False(string.IsNullOrEmpty(i.ErrorMessage)));
        Assert.Equal(before, Snapshot(root));

        if (coveredFile is null) Assert.Null(execution.LineCoverage);
        else
        {
            Assert.NotNull(execution.LineCoverage);
            Assert.Contains(host.Get<TestForge.Application.ExecutionService>().Report(execution.Id).Coverage, c => c.File == coveredFile && c.LinesCovered > 0);
        }
        if (coveredClass is not null)
        {
            var classes = host.Get<TestForge.Application.ExecutionService>().Report(execution.Id).Coverage.SelectMany(c => c.Classes ?? []).ToList();
            Assert.Contains(classes, c => c.Name.EndsWith(coveredClass) && c.LinesCovered > 0);
        }

        // Selecting a single test must run exactly that test.
        var one = host.Tests(id).First(t => t.LastStatus == TestStatus.Passed);
        var (_, selected) = await host.Run(id, new RunRequest { Mode = RunMode.Selected, TestIds = [one.Id] });
        Assert.Equal((one.Key, TestStatus.Passed), (Assert.Single(selected).Key, selected[0].Status));
    }
}

public class XunitContract : AdapterContract { [Fact] public Task Runs() => Verify("dotnet-xunit", 4, 1, 1, "src/Calculator.cs", "Calculator"); }
public class NUnitContract : AdapterContract { [Fact] public Task Runs() => Verify("dotnet-nunit", 2, 1, 1, null); }
public class MSTestContract : AdapterContract { [Fact] public Task Runs() => Verify("dotnet-mstest", 2, 1, 1, null); }
public class PytestContract : AdapterContract { [Fact] public Task Runs() => Verify("python-pytest", 4, 1, 1, "shop.py"); }
public class UnittestContract : AdapterContract { [Fact] public Task Runs() => Verify("python-unittest", 2, 1, 1, "strings.py"); }
public class VitestContract : AdapterContract { [Fact] public Task Runs() => Verify("js-vitest", 2, 1, 1, "src/cart.js"); }
public class JestContract : AdapterContract { [Fact] public Task Runs() => Verify("ts-jest", 2, 0, 1, "src/temperature.js"); }
public class PlaywrightContract : AdapterContract { [Fact] public Task Runs() => Verify("playwright-web", 1, 0, 0, null); }
public class ApiAndWorkflowContract : AdapterContract { [Fact] public Task Runs() => Verify("api-service", 7, 0, 0, null); }
public class MockAndDatabaseContract : AdapterContract { [Fact] public Task Runs() => Verify("mock-service", 8, 0, 0, null); }
/// <summary>Needs a real RabbitMQ on 127.0.0.1:5672.</summary>
public class MessagingContract : AdapterContract { [Fact] public Task Runs() => Verify("mq-orders", 3, 0, 0, null); }
/// <summary>Need real Redis on 127.0.0.1:6379 and Kafka on 127.0.0.1:9092.</summary>
public class StreamingContract : AdapterContract { [Fact] public Task Runs() => Verify("mq-streams", 4, 0, 0, null); }
/// <summary>Need Docker, the database images and Redis on 127.0.0.1:6379.</summary>
public class PostgresContract : AdapterContract { [Fact] public Task Runs() => Verify("db-postgres", 2, 0, 0, null); }
public class SqlServerContract : AdapterContract { [Fact] public Task Runs() => Verify("db-sqlserver", 2, 0, 0, null); }
