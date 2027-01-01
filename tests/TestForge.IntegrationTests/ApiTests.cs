using Microsoft.Extensions.DependencyInjection;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Hosting;
using TestForge.Api;
using TestForge.Application;
using TestForge.Testing;

namespace TestForge.IntegrationTests;

public sealed class ApiTests : IAsyncLifetime
{
    private readonly string _home = Directory.CreateTempSubdirectory("tf-api-").FullName;
    private WebApplication _app = null!;
    private HttpClient _http = null!;

    public async Task InitializeAsync()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        _app = Server.Build(new AppPaths(_home), port);
        await _app.StartAsync();
        _http = new HttpClient { BaseAddress = new Uri($"http://localhost:{port}") };
        _http.DefaultRequestHeaders.Add("X-TestForge", "1");
        var token = _app.Services.GetRequiredService<LocalAuth>().MasterToken;
        _http.DefaultRequestHeaders.Authorization = new("Bearer", token);
    }

    public async Task DisposeAsync()
    {
        await _app.StopAsync();
        await _app.DisposeAsync();
        _http.Dispose();
        try { Directory.Delete(_home, true); } catch (IOException) { }
    }

    private async Task<JsonElement> Json(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, text);
        return JsonDocument.Parse(text).RootElement;
    }

    [Fact]
    public async Task Rejects_foreign_hosts_and_unmarked_writes()
    {
        using var rebound = new HttpRequestMessage(HttpMethod.Get, "/api/projects") { Headers = { Host = "evil.example" } };
        Assert.Equal(HttpStatusCode.Forbidden, (await _http.SendAsync(rebound)).StatusCode);
        using var plain = new HttpClient { BaseAddress = _http.BaseAddress };
        Assert.Equal(HttpStatusCode.Forbidden, (await plain.PostAsJsonAsync("/api/projects", new { path = _home })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _http.GetAsync($"/api/projects/{Guid.NewGuid()}")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await _http.PostAsJsonAsync("/api/projects", new { path = "Z:/does/not/exist" })).StatusCode);
    }

    [Fact]
    public async Task No_other_origin_is_granted_access_and_only_loopback_listens()
    {
        using var preflight = new HttpRequestMessage(HttpMethod.Options, "/api/projects");
        preflight.Headers.Add("Origin", "https://evil.example");
        preflight.Headers.Add("Access-Control-Request-Method", "POST");
        preflight.Headers.Add("Access-Control-Request-Headers", "x-testforge");
        var answer = await _http.SendAsync(preflight);
        Assert.False(answer.Headers.Contains("Access-Control-Allow-Origin"));
        Assert.False(answer.Headers.Contains("Access-Control-Allow-Headers"));
        using var read = new HttpRequestMessage(HttpMethod.Get, "/api/projects") { Headers = { { "Origin", "https://evil.example" } } };
        Assert.False((await _http.SendAsync(read)).Headers.Contains("Access-Control-Allow-Origin"));

        var port = _http.BaseAddress!.Port;
        var listeners = System.Net.NetworkInformation.IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Where(e => e.Port == port).ToList();
        Assert.NotEmpty(listeners);
        Assert.All(listeners, e => Assert.True(IPAddress.IsLoopback(e.Address), e.ToString()));
    }

    [Fact]
    public async Task Register_run_and_report_over_http()
    {
        var project = await Json(await _http.PostAsJsonAsync("/api/projects", new { path = Repo.Example("python-unittest") }));
        var id = project.GetProperty("id").GetString();
        var run = await _http.PostAsJsonAsync($"/api/projects/{id}/executions", new { mode = "All" });
        Assert.Equal(HttpStatusCode.BadRequest, run.StatusCode);
        await Json(await _http.PutAsJsonAsync($"/api/projects/{id}", new { trusted = true }));
        var execution = await Json(await _http.PostAsJsonAsync($"/api/projects/{id}/executions", new { mode = "All" }));
        var executionId = execution.GetProperty("id").GetString();

        JsonElement detail = default;
        for (var i = 0; i < 300; i++)
        {
            detail = await Json(await _http.GetAsync($"/api/executions/{executionId}"));
            if (detail.GetProperty("execution").GetProperty("state").GetString() is "Completed" or "Faulted") break;
            await Task.Delay(200);
        }
        var summary = detail.GetProperty("execution");
        Assert.Equal("Completed", summary.GetProperty("state").GetString());
        Assert.Equal((2, 1, 1), (summary.GetProperty("passed").GetInt32(), summary.GetProperty("failed").GetInt32(), summary.GetProperty("skipped").GetInt32()));
        var report = await _http.GetAsync($"/api/executions/{executionId}/report/csv");
        Assert.Equal("attachment", report.Content.Headers.ContentDisposition!.DispositionType);
        Assert.Contains("test_joins_words", await report.Content.ReadAsStringAsync());
        var log = await Json(await _http.GetAsync($"/api/executions/{executionId}/log"));
        Assert.Contains("Completed", log.GetProperty("text").GetString());
        var overview = await Json(await _http.GetAsync("/api/overview"));
        Assert.Equal(1, overview.GetProperty("projects").GetInt32());
        var failures = await Json(await _http.GetAsync("/api/failures"));
        Assert.Equal(1, failures.GetProperty("failures").GetArrayLength());
    }

    [Fact]
    public async Task Secrets_are_write_only_and_definitions_are_validated()
    {
        var profile = await Json(await _http.PostAsJsonAsync("/api/profiles", new { name = "p", secrets = new Dictionary<string, string> { ["TOKEN"] = "abc123xyz" } }));
        var listed = await _http.GetStringAsync("/api/profiles");
        Assert.DoesNotContain("abc123xyz", listed);
        Assert.Contains("********", listed);
        await Json(await _http.PutAsJsonAsync($"/api/profiles/{profile.GetProperty("id").GetString()}", new { name = "p2", secrets = new Dictionary<string, string> { ["TOKEN"] = "********" } }));

        var project = await Json(await _http.PostAsJsonAsync("/api/projects", new { path = Repo.Example("python-unittest") }));
        var id = project.GetProperty("id").GetString();
        var bad = await _http.PostAsJsonAsync($"/api/projects/{id}/workflows", new { name = "w", definition = "{\"steps\":[]}" });
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        await Json(await _http.PostAsJsonAsync($"/api/projects/{id}/suites", new { name = "s", definition = "{\"tests\":[{\"name\":\"a\",\"url\":\"http://localhost:1/\"}]}" }));
        var tests = await Json(await _http.GetAsync($"/api/projects/{id}/tests"));
        Assert.Contains(tests.EnumerateArray(), t => t.GetProperty("key").GetString() == "s::a");
    }

    [Fact]
    public async Task Imports_postman_and_openapi()
    {
        using var source = new TempProject()
            .Write("openapi.yaml", "openapi: 3.0.0\nservers:\n  - url: http://localhost:1\npaths:\n  /items:\n    get:\n      responses:\n        '200':\n          description: ok\n")
            .Write("swagger.json", "{ broken");
        var project = await Json(await _http.PostAsJsonAsync("/api/projects", new { path = source.Root }));
        var id = project.GetProperty("id").GetString();
        var specs = (await Json(await _http.GetAsync($"/api/projects/{id}/openapi"))).EnumerateArray().ToDictionary(x => x.GetProperty("file").GetString()!);
        Assert.Contains("GET /items", specs["openapi.yaml"].GetProperty("definition").GetString());
        Assert.False(string.IsNullOrEmpty(specs["swagger.json"].GetProperty("error").GetString()));

        var imported = await Json(await _http.PostAsync($"/api/projects/{id}/import/postman",
            new StringContent("{\"item\":[{\"name\":\"ping\",\"request\":{\"method\":\"GET\",\"url\":\"http://localhost:1/ping\"}}]}")));
        Assert.Equal(1, imported.GetProperty("tests").GetInt32());
        var tests = await Json(await _http.GetAsync($"/api/projects/{id}/tests"));
        Assert.Equal("ping", Assert.Single(tests.EnumerateArray()).GetProperty("name").GetString());
    }
}
