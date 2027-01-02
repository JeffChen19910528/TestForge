using TestForge.Domain;

namespace TestForge.Application;

public record ExecutionRow(TestExecution Execution, string? Project);

public class ExecutionQueries(IStoreFactory stores)
{
    public List<ExecutionRow> List(Guid? projectId, DateTimeOffset? from, DateTimeOffset? to)
    {
        using var store = stores.Open();
        var names = store.Query<Project>().Select(p => new { p.Id, p.Name }).ToList().ToDictionary(p => p.Id, p => p.Name);
        var query = store.Query<TestExecution>();
        if (projectId is { } project) query = query.Where(e => e.ProjectId == project);
        if (from is { } first) query = query.Where(e => e.QueuedAt >= first);
        if (to is { } last) query = query.Where(e => e.QueuedAt <= last);
        return query.OrderByDescending(e => e.QueuedAt).Take(500).ToList()
            .Select(e => new ExecutionRow(e, names.GetValueOrDefault(e.ProjectId))).ToList();
    }

    /// <summary>Every run of one project, newest first.</summary>
    public List<TestExecution> All(Guid projectId)
    {
        using var store = stores.Open();
        return store.Query<TestExecution>().Where(e => e.ProjectId == projectId).OrderByDescending(e => e.QueuedAt).ToList();
    }

    public List<ExecutionArtifact> Artifacts(Guid executionId)
    {
        using var store = stores.Open();
        return store.Query<ExecutionArtifact>().Where(a => a.ExecutionId == executionId).ToList();
    }

    public ExecutionArtifact Artifact(Guid artifactId)
    {
        using var store = stores.Open();
        return store.Require<ExecutionArtifact>(a => a.Id == artifactId, "Artifact not found.");
    }

    public List<CleanupRun> CleanupHistory()
    {
        using var store = stores.Open();
        return store.Query<CleanupRun>().OrderByDescending(r => r.At).Take(50).ToList();
    }
}
