using System.Text.Json;
using System.Text.Json.Nodes;
using TestForge.Simulation;

namespace TestForge.Adapters.Api;

public class ApiSuiteDefinition
{
    public string? BaseUrl { get; set; }
    public ServiceSpec? Service { get; set; }
    public List<MockSpec>? Mocks { get; set; }
    public DatabaseSpec? Database { get; set; }
    public List<ApiTest> Tests { get; set; } = [];

    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true, WriteIndented = true };

    public static ApiSuiteDefinition Parse(string json)
    {
        var suite = JsonSerializer.Deserialize<ApiSuiteDefinition>(json, Json) ?? throw new InvalidDataException("Empty API suite.");
        if (suite.Tests.Any(t => string.IsNullOrWhiteSpace(t.Name) || string.IsNullOrWhiteSpace(t.Url))) throw new InvalidDataException("Every API test needs a name and a url.");
        if (suite.Tests.GroupBy(t => t.Name).Any(g => g.Count() > 1)) throw new InvalidDataException("API test names must be unique within a suite.");
        return suite;
    }
}

public class ApiTest
{
    public string Name { get; set; } = "";
    public string? Category { get; set; }
    public string Method { get; set; } = "GET";
    public string Url { get; set; } = "";
    public Dictionary<string, string> Headers { get; set; } = [];
    public Dictionary<string, string> Query { get; set; } = [];
    public JsonNode? Body { get; set; }
    public int? TimeoutMs { get; set; }
    public Expectation Expect { get; set; } = new();
    /// <summary>Variable name to JSON path; later tests can use {{name}}, e.g. a login token.</summary>
    public Dictionary<string, string> Extract { get; set; } = [];
}

public class Expectation
{
    public int? Status { get; set; }
    public Dictionary<string, string> Headers { get; set; } = [];
    public List<string> BodyContains { get; set; } = [];
    public List<JsonAssertion> Json { get; set; } = [];
    public JsonNode? Schema { get; set; }
    public double? MaxMs { get; set; }
    public List<MockCallExpectation> MockCalls { get; set; } = [];
    public List<DatabaseExpectation> Database { get; set; } = [];
}
