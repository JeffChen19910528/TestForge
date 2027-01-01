using System.Text.Json;
using System.Text.Json.Nodes;

namespace TestForge.Adapters.Api;

public static class Importers
{
    /// <summary>Converts a Postman v2 collection. Scripts are not executed or translated.</summary>
    public static (ApiSuiteDefinition Suite, List<string> Warnings) Postman(string json)
    {
        var root = JsonNode.Parse(json) as JsonObject;
        if (root?["item"] is not JsonArray items) throw new InvalidDataException("Not a Postman v2 collection (no 'item' array).");
        var suite = new ApiSuiteDefinition();
        var warnings = new List<string>();
        var names = new HashSet<string>();

        void Walk(JsonArray list, string prefix)
        {
            foreach (var item in list.OfType<JsonObject>())
            {
                var name = prefix + ((string?)item["name"] ?? "request");
                if (item["item"] is JsonArray children) { Walk(children, name + " / "); continue; }
                if (item["request"] is not JsonObject request) continue;
                if (item["event"] is not null) warnings.Add($"'{name}': Postman scripts were not imported; add assertions manually.");
                var unique = name;
                for (var i = 2; !names.Add(unique); i++) unique = $"{name} ({i})";
                var test = new ApiTest
                {
                    Name = unique,
                    Method = (string?)request["method"] ?? "GET",
                    Url = request["url"] switch { JsonValue v => v.ToString(), JsonObject o => (string?)o["raw"] ?? "", _ => "" }
                };
                foreach (var header in (request["header"] as JsonArray)?.OfType<JsonObject>() ?? [])
                    if (header["disabled"]?.GetValue<bool>() != true) test.Headers[(string)header["key"]!] = (string?)header["value"] ?? "";
                if (request["auth"] is JsonObject auth && (string?)auth["type"] == "bearer")
                {
                    var token = (auth["bearer"] as JsonArray)?.OfType<JsonObject>().FirstOrDefault(x => (string?)x["key"] == "token")?["value"];
                    // A literal token is replaced by a variable so that it is not stored in the suite.
                    var value = (string?)token ?? "";
                    if (value.Length > 0 && !value.StartsWith("{{")) { value = "{{token}}"; warnings.Add($"'{name}': literal bearer token replaced with {{{{token}}}}."); }
                    test.Headers["Authorization"] = $"Bearer {value}";
                }
                if (request["body"] is JsonObject body)
                {
                    if ((string?)body["mode"] == "raw") test.Body = JsonValue.Create((string?)body["raw"] ?? "");
                    else warnings.Add($"'{name}': body mode '{(string?)body["mode"]}' is not supported.");
                }
                if (test.Url.Length > 0) suite.Tests.Add(test);
            }
        }

        Walk(items, "");
        return (suite, warnings);
    }

    /// <summary>Lists the operations of an OpenAPI/Swagger JSON document as starting-point tests.</summary>
    public static ApiSuiteDefinition OpenApi(JsonNode document, string? baseUrl)
    {
        if (document["paths"] is not JsonObject paths) throw new InvalidDataException("No 'paths' in OpenAPI document.");
        var suite = new ApiSuiteDefinition { BaseUrl = baseUrl ?? (string?)document["servers"]?[0]?["url"] ?? "{{baseUrl}}" };
        foreach (var (path, item) in paths)
            foreach (var (method, operation) in (item as JsonObject) ?? [])
            {
                if (method is not ("get" or "post" or "put" or "patch" or "delete" or "head" or "options")) continue;
                var status = (operation?["responses"] as JsonObject)?.Select(r => int.TryParse(r.Key, out var n) ? n : 0).Where(n => n is >= 200 and < 300).DefaultIfEmpty(200).Min() ?? 200;
                suite.Tests.Add(new ApiTest
                {
                    Name = $"{method.ToUpperInvariant()} {path}",
                    Method = method.ToUpperInvariant(),
                    // {id} placeholders become variables the user has to supply.
                    Url = System.Text.RegularExpressions.Regex.Replace(path, @"\{(\w+)\}", "{{$1}}"),
                    Expect = new Expectation { Status = status }
                });
            }
        return suite;
    }
}
