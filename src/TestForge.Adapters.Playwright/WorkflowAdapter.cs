using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Playwright;
using TestForge.Domain;
using TestForge.Simulation;

namespace TestForge.Adapters.Playwright;

public class WorkflowDefinition
{
    public string Browser { get; set; } = "chromium";
    public int ViewportWidth { get; set; } = 1280;
    public int ViewportHeight { get; set; } = 720;
    public float DeviceScaleFactor { get; set; } = 1;
    public float NavigationTimeoutMs { get; set; } = 30_000;
    public float ActionTimeoutMs { get; set; } = 10_000;
    public bool FailOnConsoleError { get; set; }
    public ServiceSpec? Service { get; set; }
    public List<MockSpec>? Mocks { get; set; }
    public DatabaseSpec? Database { get; set; }
    public List<WorkflowStep> Steps { get; set; } = [];

    public static readonly string[] Actions = ["goto", "click", "fill", "check", "uncheck", "select", "press", "expectText", "expectVisible", "expectHidden", "expectValue", "expectUrl", "expectTitle", "screenshot"];
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };

    public static WorkflowDefinition Parse(string json)
    {
        var w = JsonSerializer.Deserialize<WorkflowDefinition>(json, Json) ?? throw new InvalidDataException("Empty workflow.");
        if (w.Steps.Count == 0) throw new InvalidDataException("A workflow needs at least one step.");
        if (w.Browser is not ("chromium" or "firefox" or "webkit")) throw new InvalidDataException($"Unknown browser '{w.Browser}'.");
        if (w.Steps.FirstOrDefault(s => !Actions.Contains(s.Action)) is { } bad) throw new InvalidDataException($"Unknown action '{bad.Action}'. Supported: {string.Join(", ", Actions)}.");
        return w;
    }
}

public class WorkflowStep
{
    public string Action { get; set; } = "";
    public string? Selector { get; set; }
    public string? Value { get; set; }
    public string? Url { get; set; }
}

/// <summary>Browser workflows saved in TestForge or in *.testforge-workflow.json files.</summary>
public class WorkflowAdapter : ITestAdapter
{
    public const string Suffix = ".testforge-workflow.json";
    public string Framework => "workflow";

    private static IEnumerable<(string Name, string Json, string? File)> All(string root, IReadOnlyList<(string Name, string Json)> saved) =>
        SourceFiles.Enumerate(root).Where(f => f.EndsWith(Suffix, StringComparison.OrdinalIgnoreCase))
            .Select(f => (SourceFiles.Relative(root, f), File.ReadAllText(f), (string?)SourceFiles.Relative(root, f)))
            .Concat(saved.Select(s => (s.Name, s.Json, (string?)null)));

    public Task<IReadOnlyList<DiscoveredTest>> DiscoverAsync(string projectRoot, TestTarget target, IReadOnlyList<(string, string)> definitions, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<DiscoveredTest>>(All(projectRoot, definitions)
            .Select(w => new DiscoveredTest(w.Name, w.Name, "Workflows", TestCategory.E2E, "framework default", w.File, null)).ToList());

    public async Task<AdapterRunResult> RunAsync(RunContext context, CancellationToken ct)
    {
        var result = new AdapterRunResult();
        var index = 0;
        foreach (var (name, json, _) in All(context.ProjectRoot, context.Definitions).ToList())
        {
            if (!(context.Selection?.Contains(name) ?? true)) continue;
            ct.ThrowIfCancellationRequested();
            var directory = Path.Combine(context.OutputDirectory, $"workflow-{++index}");
            Directory.CreateDirectory(directory);
            result.Results.Add(await Execute(name, json, directory, context, ct));
        }
        return result;
    }

    private static async Task<NormalizedResult> Execute(string name, string json, string directory, RunContext context, CancellationToken ct)
    {
        var watch = Stopwatch.StartNew();
        var console = new StringBuilder();
        var consoleErrors = 0;
        NormalizedResult Row(TestStatus status, string? error, string? type = null) => new()
        {
            Key = name, Name = name, Suite = "Workflows", Status = status, DurationMs = watch.Elapsed.TotalMilliseconds,
            ErrorMessage = error, ExceptionType = type, StdOut = console.Length == 0 ? null : console.ToString()
        };

        Sandbox? sandbox = null;
        IAsyncDisposable? service = null;
        IPlaywright? playwright = null;
        IBrowser? browser = null;
        try
        {
            var workflow = WorkflowDefinition.Parse(json);
            sandbox = await Sandbox.StartAsync(workflow.Mocks, workflow.Database, context, ct);
            var variables = new Dictionary<string, string>(context.Variables);
            foreach (var kv in sandbox.Variables) variables[kv.Key] = kv.Value;
            service = await ServiceHost.StartAsync(workflow.Service, context, ct, sandbox.Environment);
            playwright = await Microsoft.Playwright.Playwright.CreateAsync();
            var type = workflow.Browser switch { "firefox" => playwright.Firefox, "webkit" => playwright.Webkit, _ => playwright.Chromium };
            try { browser = await type.LaunchAsync(new() { Headless = true }); }
            catch (PlaywrightException e) when (e.Message.Contains("Executable doesn't exist"))
            {
                return Row(TestStatus.InfrastructureError, $"The {workflow.Browser} runtime is not installed. Run: testforge browsers install {workflow.Browser}");
            }
            // Cancelling closes the browser, which aborts whatever Playwright is waiting for.
            await using var registration = ct.Register(() => _ = browser.CloseAsync());
            await using var page_context = await browser.NewContextAsync(new()
            {
                ViewportSize = new() { Width = workflow.ViewportWidth, Height = workflow.ViewportHeight },
                DeviceScaleFactor = workflow.DeviceScaleFactor
            });
            page_context.SetDefaultNavigationTimeout(workflow.NavigationTimeoutMs);
            page_context.SetDefaultTimeout(workflow.ActionTimeoutMs);
            // Requests to hosts the profile does not allow are blocked, including subresources and redirects.
            await page_context.RouteAsync("**/*", async route =>
            {
                var uri = new Uri(route.Request.Url);
                if (uri.Scheme is "data" or "blob" || HostPolicy.Deny(uri, route.Request.Method, context) is not { } denied) await route.ContinueAsync();
                else
                {
                    console.AppendLine($"[blocked] {route.Request.Method} {uri}: {denied}");
                    await route.AbortAsync("blockedbyclient");
                }
            });
            await page_context.Tracing.StartAsync(new() { Screenshots = true, Snapshots = true });
            var page = await page_context.NewPageAsync();
            page.Console += (_, m) => { if (m.Type == "error") consoleErrors++; console.AppendLine($"[console.{m.Type}] {m.Text}"); };
            page.PageError += (_, e) => { consoleErrors++; console.AppendLine($"[pageerror] {e}"); };
            page.RequestFailed += (_, r) => console.AppendLine($"[network] {r.Method} {r.Url} failed: {r.Failure}");
            page.Response += (_, r) => { if (r.Status >= 400) console.AppendLine($"[network] {r.Status} {r.Url}"); };

            var step = 0;
            try
            {
                foreach (var s in workflow.Steps)
                {
                    step++;
                    context.Log($"{name}: step {step} {s.Action} {s.Selector ?? s.Url}");
                    await Run(page, s, step, directory, context, variables);
                }
                if (workflow.FailOnConsoleError && consoleErrors > 0)
                    throw new AssertionException($"{consoleErrors} browser console error(s) were logged.");
                await page.ScreenshotAsync(new() { Path = Path.Combine(directory, "final.png") });
                await page_context.Tracing.StopAsync();
                return Row(TestStatus.Passed, null);
            }
            catch (Exception e) when (e is PlaywrightException or TimeoutException or AssertionException or InvalidOperationException)
            {
                if (ct.IsCancellationRequested) return Row(TestStatus.Cancelled, "Cancelled.");
                try
                {
                    await page.ScreenshotAsync(new() { Path = Path.Combine(directory, "failure.png") });
                    await page_context.Tracing.StopAsync(new() { Path = Path.Combine(directory, "trace.zip") });
                }
                catch (PlaywrightException) { }
                return Row(e is TimeoutException ? TestStatus.TimedOut : TestStatus.Failed, $"Step {step} ({workflow.Steps[Math.Max(0, step - 1)].Action}): {e.Message}", e.GetType().Name);
            }
        }
        catch (Exception e) when (e is PlaywrightException or InvalidOperationException or InvalidDataException or JsonException or IOException or Microsoft.Data.Sqlite.SqliteException)
        {
            return Row(ct.IsCancellationRequested ? TestStatus.Cancelled : TestStatus.InfrastructureError, e.Message);
        }
        finally
        {
            if (console.Length > 0) File.WriteAllText(Path.Combine(directory, "browser.log"), console.ToString());
            if (browser is not null) await browser.CloseAsync();
            playwright?.Dispose();
            if (service is not null) await service.DisposeAsync();
            if (sandbox is not null) await sandbox.DisposeAsync();
        }
    }

    private static async Task Run(IPage page, WorkflowStep s, int number, string directory, RunContext context, IReadOnlyDictionary<string, string> variables)
    {
        string X(string? v, string field) => Variables.Expand(v ?? throw new InvalidOperationException($"'{s.Action}' needs '{field}'."), variables);
        ILocator L() => page.Locator(X(s.Selector, "selector"));
        switch (s.Action)
        {
            case "goto":
                var url = new Uri(X(s.Url, "url"));
                if (HostPolicy.Deny(url, "GET", context) is { } denied) throw new InvalidOperationException(denied);
                await page.GotoAsync(url.ToString());
                break;
            case "click": await L().ClickAsync(); break;
            case "fill": await L().FillAsync(X(s.Value, "value")); break;
            case "check": await L().CheckAsync(); break;
            case "uncheck": await L().UncheckAsync(); break;
            case "select": await L().SelectOptionAsync(X(s.Value, "value")); break;
            case "press": await L().PressAsync(X(s.Value, "value")); break;
            case "expectVisible": await Assertions.Expect(L()).ToBeVisibleAsync(); break;
            case "expectHidden": await Assertions.Expect(L()).ToBeHiddenAsync(); break;
            case "expectText": await Assertions.Expect(L()).ToContainTextAsync(X(s.Value, "value")); break;
            case "expectValue": await Assertions.Expect(L()).ToHaveValueAsync(X(s.Value, "value")); break;
            case "expectUrl": await Assertions.Expect(page).ToHaveURLAsync(new Regex(Regex.Escape(X(s.Value, "value")))); break;
            case "expectTitle": await Assertions.Expect(page).ToHaveTitleAsync(new Regex(Regex.Escape(X(s.Value, "value")))); break;
            case "screenshot": await page.ScreenshotAsync(new() { Path = Path.Combine(directory, $"step-{number}.png"), FullPage = true }); break;
        }
    }

    private class AssertionException(string message) : Exception(message);
}
