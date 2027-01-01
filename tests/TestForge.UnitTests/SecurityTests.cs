using System.Text.Json.Nodes;
using TestForge.Adapters;
using TestForge.Adapters.Api;
using TestForge.Adapters.Playwright;
using TestForge.Simulation;
using TestForge.Application;
using TestForge.Domain;

namespace TestForge.UnitTests;

public class SecurityTests
{
    [Theory]
    [InlineData("Authorization: Bearer abc.def.ghi", "abc.def.ghi")]
    [InlineData("password=hunter22", "hunter22")]
    [InlineData("{\"api_key\": \"k-123456\"}", "k-123456")]
    [InlineData("value is s3cr3t-value here", "s3cr3t-value")]
    public void Masker_hides_secrets(string text, string secret) =>
        Assert.DoesNotContain(secret, new SecretMasker(["s3cr3t-value"]).Apply(text));

    [Fact]
    public void Masker_leaves_ordinary_text_alone() => Assert.Equal("3 tests passed", new SecretMasker([]).Apply("3 tests passed"));

    private static RunContext Context(bool production = false, params string[] hosts) => new()
    {
        ProjectRoot = ".", Target = new(), Settings = new(), OutputDirectory = ".", WorkDirectory = ".", Processes = null!, Log = _ => { },
        AllowedHosts = hosts, IsProduction = production
    };

    [Theory]
    [InlineData("http://localhost:1/x", "DELETE", false, true)]
    [InlineData("http://127.0.0.1/x", "POST", false, true)]
    [InlineData("https://api.example.test/x", "GET", false, false)]
    [InlineData("file:///etc/passwd", "GET", false, false)]
    [InlineData("http://localhost/x", "POST", true, false)]
    [InlineData("http://localhost/x", "GET", true, true)]
    public void Host_policy(string url, string method, bool production, bool allowed) =>
        Assert.Equal(allowed, HostPolicy.Deny(new Uri(url), method, Context(production)) is null);

    [Fact]
    public void Allowed_hosts_open_external_access() =>
        Assert.Null(HostPolicy.Deny(new Uri("https://api.example.test/x"), "GET", Context(false, "API.example.test")));

    [Fact]
    public void Undefined_variable_is_an_error() =>
        Assert.Throws<InvalidOperationException>(() => Variables.Expand("{{nope}}", new Dictionary<string, string>()));

    [Fact]
    public void Postman_import_keeps_folders_and_drops_literal_tokens()
    {
        var (suite, warnings) = Importers.Postman("""
            {"item":[{"name":"users","item":[{"name":"list","event":[{}],"request":{"method":"GET","url":{"raw":"{{base}}/users"},
              "auth":{"type":"bearer","bearer":[{"key":"token","value":"real-token-123"}]}}}]}]}
            """);
        var test = Assert.Single(suite.Tests);
        Assert.Equal(("users / list", "{{base}}/users", "Bearer {{token}}"), (test.Name, test.Url, test.Headers["Authorization"]));
        Assert.Equal(2, warnings.Count);
        Assert.Throws<InvalidDataException>(() => Importers.Postman("{}"));
    }

    [Fact]
    public void OpenApi_operations_become_requests()
    {
        var suite = Importers.OpenApi(JsonNode.Parse("""{"paths":{"/a/{id}":{"get":{"responses":{"200":{}}},"parameters":[]},"/b":{"post":{"responses":{"201":{}}}}}}""")!, "http://localhost");
        Assert.Equal(["GET /a/{id}", "POST /b"], suite.Tests.Select(t => t.Name));
        Assert.Equal("/a/{{id}}", suite.Tests[0].Url);
        Assert.Equal(201, suite.Tests[1].Expect.Status);
    }

    [Fact]
    public void Definitions_are_validated()
    {
        Assert.Throws<InvalidDataException>(() => ApiSuiteDefinition.Parse("""{"tests":[{"name":"a","url":"/"},{"name":"a","url":"/"}]}"""));
        Assert.Throws<InvalidDataException>(() => WorkflowDefinition.Parse("""{"steps":[{"action":"eval"}]}"""));
        Assert.Throws<InvalidDataException>(() => WorkflowDefinition.Parse("""{"browser":"ie","steps":[{"action":"goto"}]}"""));
    }

    [Fact]
    public void Json_path_reads_arrays_and_length()
    {
        var node = JsonNode.Parse("""{"items":[{"n":1},{"n":2}]}""");
        Assert.True(JsonPath.TryGet(node, "$.items[1].n", out var n));
        Assert.Equal(2, (int)n!);
        Assert.True(JsonPath.TryGet(node, "$.items.length", out var length));
        Assert.Equal(2, (int)length!);
        Assert.False(JsonPath.TryGet(node, "$.items[5]", out _));
    }
}
