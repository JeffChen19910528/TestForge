using System.Text.Json;
using TestForge.Adapters.Api;
using TestForge.Application;
using TestForge.Domain;

namespace TestForge.Api;

public record PostmanImport(Guid Id, string Name, int Tests, IReadOnlyList<string> Warnings);
public record OpenApiSuggestion(string File, string? Definition, string? Error);

/// <summary>Turns Postman collections and OpenAPI files into API suites.</summary>
public class ApiImportService(IStoreFactory stores, ProjectService projects)
{
    public PostmanImport Postman(Guid projectId, string collection)
    {
        projects.Get(projectId);
        var (definition, warnings) = Importers.Postman(collection);
        using var store = stores.Open();
        var suite = new ApiSuite { ProjectId = projectId, Name = "Postman import " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"), Definition = JsonSerializer.Serialize(definition, ApiSuiteDefinition.Json) };
        store.Add(suite);
        store.Save();
        projects.Rescan(projectId);
        return new PostmanImport(suite.Id, suite.Name, definition.Tests.Count, warnings.ToList());
    }

    /// <summary>Suggested suites for the specifications found in the project. Nothing is stored.</summary>
    public List<OpenApiSuggestion> OpenApi(Guid projectId)
    {
        var project = projects.Get(projectId);
        return project.Scan.ApiSpecifications.Select(relative =>
        {
            try
            {
                var text = File.ReadAllText(Path.Combine(project.RootPath, relative));
                if (!relative.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                {
                    var yaml = new YamlDotNet.Serialization.DeserializerBuilder().Build().Deserialize<object>(text);
                    text = new YamlDotNet.Serialization.SerializerBuilder().JsonCompatible().Build().Serialize(yaml);
                }
                var suite = Importers.OpenApi(System.Text.Json.Nodes.JsonNode.Parse(text)!, null);
                return new OpenApiSuggestion(relative, JsonSerializer.Serialize(suite, ApiSuiteDefinition.Json), null);
            }
            catch (Exception e) when (e is IOException or JsonException or InvalidDataException or YamlDotNet.Core.YamlException)
            {
                return new OpenApiSuggestion(relative, null, e.Message);
            }
        }).ToList();
    }
}
