using TestForge.Domain;

namespace TestForge.Application;

public record DefinitionBody(string Name, string Definition);

public record DefinitionView(Guid Id, string Name, string Definition);

/// <summary>API suites and browser workflows are stored, validated and rescanned the same way.</summary>
public class DefinitionService(IStoreFactory stores, ProjectService projects)
{
    public List<DefinitionView> List<T>(Guid projectId) where T : class, IDefinition
    {
        using var store = stores.Open();
        return store.Query<T>().Where(d => d.ProjectId == projectId).ToList().Select(d => new DefinitionView(d.Id, d.Name, d.Definition)).ToList();
    }

    /// <param name="kind">How the definition is called in error messages.</param>
    public Guid Save<T>(Guid projectId, Guid? id, DefinitionBody body, Action<string> validate, string kind) where T : class, IDefinition, new()
    {
        projects.Get(projectId);
        if (string.IsNullOrWhiteSpace(body.Name)) throw new ArgumentException("A name is required.");
        validate(body.Definition);
        Guid saved;
        using (var store = stores.Open())
        {
            if (List<T>(projectId).Any(x => x.Id != id && x.Name.Equals(body.Name, StringComparison.OrdinalIgnoreCase)))
                throw new ArgumentException("That name is already used.");
            var definition = id is null ? new T { ProjectId = projectId } : Find<T>(store, projectId, id.Value, kind);
            if (id is null) store.Add(definition);
            (definition.Name, definition.Definition) = (body.Name, body.Definition);
            saved = definition.Id;
            store.Save();
        }
        projects.Rescan(projectId);
        return saved;
    }

    public void Delete<T>(Guid projectId, Guid id, string kind) where T : class, IDefinition
    {
        using (var store = stores.Open())
        {
            store.Remove(Find<T>(store, projectId, id, kind));
            store.Save();
        }
        projects.Rescan(projectId);
    }

    private static T Find<T>(IStore store, Guid projectId, Guid id, string kind) where T : class, IDefinition =>
        store.Require<T>(d => d.Id == id && d.ProjectId == projectId, $"{kind} not found.");
}
