using System.Net;
using System.Net.Sockets;
using TestForge.Application;
using TestForge.Domain;
using TestForge.Execution;
using TestForge.Adapters;
using TestForge.Testing;

namespace TestForge.IntegrationTests;

public class CliTests
{
    private static async Task<(int Code, string Output)> Cli(string home, params string[] args)
    {
        var dll = Path.Combine(AppContext.BaseDirectory, "testforge.dll");
        var r = await new ProcessRunner().RunAsync(new ProcessSpec("dotnet", [dll, .. args], home)
        {
            Environment = new Dictionary<string, string> { ["TESTFORGE_HOME"] = home }
        }, default);
        return (r.ExitCode, r.StdOut + r.StdErr);
    }

    [Fact]
    public async Task Exit_codes_and_commands_suit_automation()
    {
        var home = Directory.CreateTempSubdirectory("tf-cli-").FullName;
        using var project = new TempProject().Write("test_a.py", "import unittest\nclass T(unittest.TestCase):\n    def test_ok(self):\n        pass\n    def test_no(self):\n        self.fail('no')\n");
        try
        {
            Assert.Equal(0, (await Cli(home, "help")).Code);
            var scan = await Cli(home, "project", "scan", project.Root);
            Assert.Equal(0, scan.Code);
            Assert.Contains("unittest", scan.Output);
            var untrusted = await Cli(home, "test", "run", project.Root);
            Assert.Equal(4, untrusted.Code);
            Assert.Contains("trusted", untrusted.Output);
            Assert.Equal(1, (await Cli(home, "test", "run", project.Root, "--trust")).Code);
            Assert.Equal(0, (await Cli(home, "test", "run", project.Root, "--test", "test_a.T.test_ok")).Code);
            Assert.Equal(1, (await Cli(home, "test", "run", project.Root, "--failed")).Code);
            Assert.Equal(3, (await Cli(home, "test", "run", project.Root, "--type", "e2e")).Code);
            Assert.Equal(4, (await Cli(home, "test", "run", project.Root, "--type", "nonsense")).Code);
            Assert.Equal(4, (await Cli(home, "frobnicate")).Code);
            Assert.Contains("test_a.T.test_no", (await Cli(home, "test", "discover", project.Root)).Output);
            Assert.Contains("Coverage", (await Cli(home, "coverage", project.Root)).Output);
            var history = await Cli(home, "history", project.Root);
            var id = history.Output.Split(' ', StringSplitOptions.RemoveEmptyEntries)[0].Trim();
            var report = Path.Combine(home, "r.html");
            Assert.Equal(0, (await Cli(home, "report", id, "--output", report)).Code);
            Assert.Contains("TestForge report", File.ReadAllText(report));
            Assert.Equal(0, (await Cli(home, "project", "remove", project.Root)).Code);
            Assert.True(File.Exists(Path.Combine(project.Root, "test_a.py")));
        }
        finally { Directory.Delete(home, true); }
    }
}

public class WorkflowTests
{
    private static int FreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    private static TempProject Site(string browser, string expected, string extraStep = "")
    {
        var port = FreePort();
        return new TempProject()
            .Write("server.js", "require('http').createServer((q,r)=>{r.setHeader('content-type','text/html');r.end('<title>t</title><h1>Hello</h1><img src=\"http://blocked.invalid/x.png\">')}).listen(+process.argv[2],'127.0.0.1')")
            .Write("a.testforge-workflow.json", $$"""
                {"browser":"{{browser}}","actionTimeoutMs":3000,
                 "service":{"command":"node","args":["server.js","{{port}}"],"readyUrl":"http://127.0.0.1:{{port}}/"},
                 "steps":[{"action":"goto","url":"http://127.0.0.1:{{port}}/"},{"action":"expectText","selector":"h1","value":"{{expected}}"}{{extraStep}}]}
                """);
    }

    [Theory]
    [InlineData("chromium")]
    [InlineData("firefox")]
    [InlineData("webkit")]
    public async Task Runs_in_each_browser_engine(string browser)
    {
        using var host = new TestHost();
        using var site = Site(browser, "Hello");
        var (_, items) = await host.Run(host.Register(site.Root).Id);
        var item = Assert.Single(items);
        Assert.True(item.Status == TestStatus.Passed, item.ErrorMessage);
        Assert.Contains("[blocked] GET http://blocked.invalid/x.png", item.StdOut);
    }

    [Fact]
    public async Task Failure_keeps_screenshot_trace_and_log()
    {
        using var host = new TestHost();
        using var site = Site("chromium", "Goodbye");
        var (execution, items) = await host.Run(host.Register(site.Root).Id);
        Assert.Equal(TestStatus.Failed, items.Single().Status);
        Assert.Contains("Step 2", items.Single().ErrorMessage);
        var files = Directory.GetFiles(host.Get<AppPaths>().Execution(execution.Id), "*", SearchOption.AllDirectories).Select(Path.GetFileName).ToList();
        Assert.Contains("failure.png", files);
        Assert.Contains("trace.zip", files);
        Assert.Contains("browser.log", files);
    }

    [Fact]
    public async Task External_navigation_is_refused()
    {
        using var host = new TestHost();
        using var site = Site("chromium", "Hello", ",{\"action\":\"goto\",\"url\":\"http://example.com/\"}");
        var (_, items) = await host.Run(host.Register(site.Root).Id);
        Assert.Contains("external", items.Single().ErrorMessage);
        Assert.NotEqual(TestStatus.Passed, items.Single().Status);
    }
}
