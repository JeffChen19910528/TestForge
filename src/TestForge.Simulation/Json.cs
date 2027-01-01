using System.Text.Json.Nodes;

namespace TestForge.Simulation;

public class JsonAssertion
{
    public string Path { get; set; } = "";
    public JsonNode? Value { get; set; }
    /// <summary>equals (default), exists, absent, contains.</summary>
    public string Op { get; set; } = "equals";

    /// <summary>Returns why the assertion does not hold, or null.</summary>
    public string? Check(JsonNode? document, Func<string, string> expand)
    {
        var exists = JsonPath.TryGet(document, Path, out var actual);
        var wanted = Value is JsonValue v && v.TryGetValue<string>(out var s) ? JsonValue.Create(expand(s)) : Value;
        var ok = Op switch
        {
            "exists" => exists,
            "absent" => !exists,
            "contains" => exists && (actual?.ToString().Contains(wanted?.ToString() ?? "") ?? false),
            "equals" => exists && JsonNode.DeepEquals(actual, wanted),
            _ => throw new InvalidOperationException($"Unknown assertion op '{Op}'.")
        };
        return ok ? null : $"{Path}: {Op} {wanted?.ToJsonString()} failed, actual {(exists ? actual?.ToJsonString() ?? "null" : "<missing>")}.";
    }
}

public static class JsonPath
{
    /// <summary>Supports $.a.b, $.items[0].name and $.length for arrays.</summary>
    public static bool TryGet(JsonNode? node, string path, out JsonNode? value)
    {
        value = node;
        foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(path.TrimStart('$'), @"\.?([^.\[\]]+)|\[(\d+)\]"))
        {
            if (m.Groups[2].Success)
            {
                var i = int.Parse(m.Groups[2].Value);
                if (value is not JsonArray a || i >= a.Count) return false;
                value = a[i];
            }
            else if (value is JsonObject o && o.TryGetPropertyValue(m.Groups[1].Value, out var child)) value = child;
            else if (value is JsonArray array && m.Groups[1].Value == "length") value = JsonValue.Create(array.Count);
            else return false;
        }
        return true;
    }
}
