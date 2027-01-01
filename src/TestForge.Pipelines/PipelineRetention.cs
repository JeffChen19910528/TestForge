using TestForge.Application;
using TestForge.Domain;

namespace TestForge.Pipelines;

/// <summary>
/// Cleanup rules for pipeline data. Pinned runs, the newest runs of each pipeline, unfinished runs and runs whose
/// artifacts are a current or previous release of a deployment are never removed.
/// </summary>
public class PipelineRetention(AppPaths paths) : IRetention
{
    private HashSet<Guid> Released(IStore store) => store.Query<DeploymentExecution>().Where(d => d.State == PipelineState.Passed).ToList()
        .GroupBy(d => d.ConfigurationId).SelectMany(g => g.OrderByDescending(d => d.StartedAt).Take(2)).Select(d => d.ArtifactId).ToHashSet();

    public (List<CleanupItem> Items, List<string> Protected) Preview(IStore store, AppSettings settings, DateTimeOffset now)
    {
        var items = new List<CleanupItem>();
        var kept = new List<string>();
        var runs = store.Query<PipelineExecution>().ToList();
        var released = Released(store);
        var artifacts = store.Query<PipelineArtifact>().ToList();
        var releaseRuns = artifacts.Where(a => released.Contains(a.Id)).Select(a => a.ExecutionId).ToHashSet();
        var newest = runs.GroupBy(r => r.PipelineId).SelectMany(g => g.OrderByDescending(r => r.Number).Take(Math.Max(1, settings.KeepLatestPerProject))).Select(r => r.Id).ToHashSet();
        bool Protected(PipelineExecution r) => r.Pinned || newest.Contains(r.Id) || releaseRuns.Contains(r.Id) || !PipelineService.IsFinished(r.State);

        var expired = new HashSet<Guid>();
        foreach (var run in runs)
        {
            var age = now - run.QueuedAt;
            if (releaseRuns.Contains(run.Id)) kept.Add($"Pipeline run {run.Id}: its artifact is deployed or is the rollback release.");
            if (!Protected(run) && settings.RecordRetentionDays > 0 && age > TimeSpan.FromDays(settings.RecordRetentionDays))
            {
                expired.Add(run.Id);
                items.Add(new("pipeline-run", paths.PipelineArtifactDirectory(run.Id), CleanupService.Size(paths.PipelineArtifactDirectory(run.Id)), run.Id,
                    $"Older than {settings.RecordRetentionDays} days."));
            }
            else if (!Protected(run) && settings.ArtifactRetentionDays > 0 && age > TimeSpan.FromDays(settings.ArtifactRetentionDays)
                && Directory.Exists(paths.PipelineArtifactDirectory(run.Id)))
                items.Add(new("pipeline-artifacts", paths.PipelineArtifactDirectory(run.Id), CleanupService.Size(paths.PipelineArtifactDirectory(run.Id)), run.Id,
                    $"Artifacts older than {settings.ArtifactRetentionDays} days; results are kept."));
        }

        var known = runs.ToDictionary(r => r.Id.ToString("N"));
        foreach (var directory in CleanupService.Entries(paths.PipelineArtifacts, directories: true))
            if (!known.ContainsKey(Path.GetFileName(directory)))
                items.Add(new("orphan", directory, CleanupService.Size(directory), null, "No pipeline run refers to it."));
        foreach (var directory in CleanupService.Entries(paths.Workspaces, directories: true))
        {
            var name = Path.GetFileName(directory).Split('-')[0];
            if (!known.TryGetValue(name, out var owner) || PipelineService.IsFinished(owner.State))
                items.Add(new("temporary", directory, CleanupService.Size(directory), null, "Leftover pipeline workspace."));
        }
        var jobs = store.Query<JobExecution>().Select(j => j.Id).ToList().Select(j => j.ToString("N")).ToHashSet();
        foreach (var log in CleanupService.Entries(paths.PipelineLogs, directories: false))
            if (!jobs.Contains(Path.GetFileNameWithoutExtension(log)))
                items.Add(new("orphan", log, CleanupService.Size(log), null, "No job refers to it."));
        return (items, kept);
    }

    /// <summary>Removes the records belonging to an item; the caller deletes the item's path and saves.</summary>
    public void Forget(IStore store, CleanupItem item)
    {
        if (item.ExecutionId is not { } id || item.Kind is not ("pipeline-run" or "pipeline-artifacts")) return;
        foreach (var artifact in store.Query<PipelineArtifact>().Where(a => a.ExecutionId == id).ToList()) store.Remove(artifact);
        if (item.Kind != "pipeline-run") return;
        foreach (var job in store.Query<JobExecution>().Where(j => j.ExecutionId == id).ToList())
        {
            File.Delete(paths.JobLog(job.Id));
            store.Remove(job);
        }
        foreach (var run in store.Query<PipelineExecution>().Where(r => r.Id == id).ToList()) store.Remove(run);
    }
}
