using TestForge.Application;
using TestForge.Domain;

namespace TestForge.Pipelines;

public record PipelineRow(Pipeline Pipeline, string? Project, PipelineExecution? Last);
public record PipelineRunRow(PipelineExecution Execution, string Pipeline);
public record PipelineRunDetail(PipelineExecution Execution, string? Pipeline, string? Project, List<JobExecution> Jobs, List<PipelineArtifact> Artifacts);

/// <summary>Read models of pipelines, their runs and their artifacts.</summary>
public class PipelineQueries(IStoreFactory stores)
{
    public List<PipelineRow> Pipelines()
    {
        using var store = stores.Open();
        var projects = store.Query<Project>().Select(p => new { p.Id, p.Name }).ToList().ToDictionary(p => p.Id, p => p.Name);
        var lastIds = store.Query<PipelineExecution>().Select(e => new { e.Id, e.PipelineId, e.Number }).ToList()
            .GroupBy(e => e.PipelineId).Select(g => g.MaxBy(e => e.Number)!.Id).ToList();
        var last = store.Query<PipelineExecution>().Where(e => lastIds.Contains(e.Id)).ToList().ToDictionary(e => e.PipelineId);
        return store.Query<Pipeline>().ToList().OrderBy(p => p.Name)
            .Select(p => new PipelineRow(p, projects.GetValueOrDefault(p.ProjectId), last.GetValueOrDefault(p.Id))).ToList();
    }

    public List<PipelineRunRow> Runs(Guid? pipelineId, Guid? projectId, string? state, string? search)
    {
        using var store = stores.Open();
        var query = store.Query<PipelineExecution>();
        if (pipelineId is { } pipeline) query = query.Where(e => e.PipelineId == pipeline);
        if (projectId is { } project) query = query.Where(e => e.ProjectId == project);
        if (!string.IsNullOrEmpty(state))
        {
            // Only the exact name of a state matches.
            if (!Enum.TryParse<PipelineState>(state, out var wanted) || wanted.ToString() != state) return [];
            query = query.Where(e => e.State == wanted);
        }
        query = query.OrderByDescending(e => e.QueuedAt);
        var names = store.Query<Pipeline>().Select(p => new { p.Id, p.Name }).ToList().ToDictionary(p => p.Id, p => p.Name);
        // A search also looks at pipeline names, so it cannot be limited before it is applied.
        var rows = (string.IsNullOrWhiteSpace(search) ? query.Take(500) : query).AsEnumerable()
            .Select(e => new PipelineRunRow(e, names.GetValueOrDefault(e.PipelineId) ?? ""));
        if (!string.IsNullOrWhiteSpace(search))
            rows = rows.Where(r => new[] { r.Pipeline, r.Execution.Version, r.Execution.Branch, r.Execution.Commit, r.Execution.Trigger }
                .Any(v => v?.Contains(search, StringComparison.OrdinalIgnoreCase) == true));
        return rows.Take(500).ToList();
    }

    /// <summary>In the order they were created.</summary>
    public List<Pipeline> All()
    {
        using var store = stores.Open();
        return store.Query<Pipeline>().ToList();
    }

    /// <summary>The latest runs of one pipeline, newest first.</summary>
    public List<PipelineExecution> History(Guid pipelineId)
    {
        using var store = stores.Open();
        return store.Query<PipelineExecution>().Where(e => e.PipelineId == pipelineId).OrderByDescending(e => e.Number).Take(100).ToList();
    }

    public PipelineRunDetail Run(Guid executionId)
    {
        using var store = stores.Open();
        var execution = store.Require<PipelineExecution>(e => e.Id == executionId, "Execution not found.");
        return new PipelineRunDetail(execution,
            store.Query<Pipeline>().FirstOrDefault(p => p.Id == execution.PipelineId)?.Name,
            store.Query<Project>().FirstOrDefault(p => p.Id == execution.ProjectId)?.Name,
            store.Query<JobExecution>().Where(j => j.ExecutionId == executionId).OrderBy(j => j.Order).ToList(),
            store.Query<PipelineArtifact>().Where(a => a.ExecutionId == executionId).OrderBy(a => a.CreatedAt).ToList());
    }

    public List<PipelineArtifact> Artifacts(Guid? projectId)
    {
        using var store = stores.Open();
        return store.Query<PipelineArtifact>().Where(a => projectId == null || a.ProjectId == projectId).OrderByDescending(a => a.CreatedAt).Take(500).ToList();
    }

    public PipelineArtifact Artifact(Guid artifactId)
    {
        using var store = stores.Open();
        return store.Require<PipelineArtifact>(a => a.Id == artifactId, "Artifact not found.");
    }
}
