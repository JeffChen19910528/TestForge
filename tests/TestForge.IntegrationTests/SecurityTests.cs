using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using TestForge.Api;
using TestForge.Application;
using TestForge.Domain;
using TestForge.Pipelines;
using TestForge.Testing;

namespace TestForge.IntegrationTests;

/// <summary>The real server: who may call it, and what an unauthenticated caller can reach.</summary>
public sealed class SecurityTests : IAsyncLifetime
{
    private readonly string _home = Directory.CreateTempSubdirectory("tf-sec-").FullName;
    private readonly TempProject _project = new();
    private WebApplication _app = null!;
    private HttpClient _anonymous = null!;
    private Guid _pipeline;
    private Guid _projectId;

    public async Task InitializeAsync()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        _app = Server.Build(new AppPaths(_home), port);
        await _app.StartAsync();
        _anonymous = new HttpClient { BaseAddress = new Uri($"http://localhost:{port}") };
        _anonymous.DefaultRequestHeaders.Add("X-TestForge", "1");
        _project.Write("a.txt", "a");
        var projects = _app.Services.GetRequiredService<ProjectService>();
        _projectId = projects.Register(_project.Root).Id;
        projects.Update(_projectId, null, true, null);
        _pipeline = _app.Services.GetRequiredService<PipelineService>()
            .Save(null, _projectId, "name: hooked\ntriggers: {webhook: true}\nstages:\n - name: s\n   jobs: [{name: j, command: echo hi}]").Id;
    }

    public async Task DisposeAsync()
    {
        await _app.StopAsync();
        await _app.DisposeAsync();
        _anonymous.Dispose();
        _project.Dispose();
        try { Directory.Delete(_home, true); } catch (IOException) { }
    }

    [Theory]
    [InlineData("GET", "/api/projects")]
    [InlineData("GET", "/api/pipelines")]
    [InlineData("GET", "/api/pipeline-artifacts")]
    [InlineData("GET", "/api/settings")]
    [InlineData("GET", "/api/doctor")]
    [InlineData("POST", "/api/pipelines")]
    [InlineData("POST", "/api/projects")]
    [InlineData("DELETE", "/api/deployments/00000000-0000-0000-0000-000000000000")]
    public async Task Nothing_is_served_without_a_token(string method, string path)
    {
        using var request = new HttpRequestMessage(new HttpMethod(method), path) { Content = JsonContent.Create(new { }) };
        Assert.Equal(HttpStatusCode.Unauthorized, (await _anonymous.SendAsync(request)).StatusCode);
        request.Dispose();
    }

    [Fact]
    public async Task A_login_code_gives_one_session_and_a_forged_token_gives_nothing()
    {
        var code = _app.Services.GetRequiredService<LocalAuth>().CreateLoginCode();
        var first = await _anonymous.PostAsJsonAsync("/api/auth/session", new { code });
        var session = (await first.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("token").GetString();
        Assert.Equal(HttpStatusCode.Unauthorized, (await _anonymous.PostAsJsonAsync("/api/auth/session", new { code })).StatusCode);

        async Task<HttpStatusCode> With(string token)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "/api/projects") { Headers = { Authorization = new("Bearer", token) } };
            return (await _anonymous.SendAsync(request)).StatusCode;
        }
        Assert.Equal(HttpStatusCode.OK, await With(session!));
        Assert.Equal(HttpStatusCode.Unauthorized, await With("session.9999999999.x.y"));
        // A path that only looks like an exempt one is still protected.
        Assert.Equal(HttpStatusCode.Unauthorized, (await _anonymous.GetAsync("/api/hooksx")).StatusCode);
    }

    [Fact]
    public async Task A_webhook_needs_its_own_secret_and_cannot_be_used_for_anything_else()
    {
        var secret = _app.Services.GetRequiredService<TriggerService>().WebhookSecret(_pipeline);
        async Task<HttpResponseMessage> Call(Guid id, string? value)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/hooks/{id}");
            if (value is not null) request.Headers.Add("X-TestForge-Webhook", value);
            using var plain = new HttpClient { BaseAddress = _anonymous.BaseAddress };
            return await plain.SendAsync(request);
        }
        Assert.Equal(HttpStatusCode.Forbidden, (await Call(_pipeline, null)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Call(_pipeline, "wrong")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Call(Guid.NewGuid(), secret)).StatusCode);
        Assert.Equal(HttpStatusCode.Accepted, (await Call(_pipeline, secret)).StatusCode);
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/projects") { Headers = { Authorization = new("Bearer", secret) } };
        Assert.Equal(HttpStatusCode.Unauthorized, (await _anonymous.SendAsync(request)).StatusCode);
    }

    [Fact]
    public async Task A_tampered_artifact_record_cannot_read_outside_its_directory()
    {
        var stores = _app.Services.GetRequiredService<IStoreFactory>();
        var artifact = new PipelineArtifact { ProjectId = _projectId, ExecutionId = Guid.NewGuid(), Name = "x", RelativePath = "../../auth.token" };
        using (var store = stores.Open()) { store.Add(artifact); store.Save(); }
        var auth = _app.Services.GetRequiredService<LocalAuth>();
        using var request = new HttpRequestMessage(HttpMethod.Get, $"/api/pipeline-artifacts/{artifact.Id}") { Headers = { Authorization = new("Bearer", auth.MasterToken) } };
        Assert.Equal(HttpStatusCode.NotFound, (await _anonymous.SendAsync(request)).StatusCode);
    }

    [Fact]
    public void Branch_names_and_parameters_are_data_not_commands()
    {
        var pipelines = _app.Services.GetRequiredService<PipelineService>();
        Assert.Throws<ArgumentException>(() => pipelines.Queue(_pipeline, new RunPipeline(new() { ["notDeclared"] = "x" })));
        Assert.False(Git.IsCommitId("HEAD; rm -rf /"));
        Assert.False(Git.IsCommitId("--upload-pack=x"));
    }
}
