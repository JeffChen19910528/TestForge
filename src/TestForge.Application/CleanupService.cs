using TestForge.Adapters;
using TestForge.Domain;

namespace TestForge.Application;

public record CleanupItem(string Kind, string Path, long Bytes, Guid? ExecutionId, string Reason);

public record CleanupPlan(List<CleanupItem> Items, int Executions, int Files, long Bytes, List<string> Protected);

/// <summary>Cleanup rules of another subsystem's data.</summary>
public interface IRetention
{
    (List<CleanupItem> Items, List<string> Protected) Preview(IStore store, AppSettings settings, DateTimeOffset now);
    void Forget(IStore store, CleanupItem item);
}

/// <summary>Removes expired data from TestForge's own data directory. Project directories are never touched.</summary>
public class CleanupService(IStoreFactory stores, AppPaths paths, IEnumerable<IRetention> extensions)
{
    public CleanupPlan Preview(DateTimeOffset? now = null)
    {
        var time = now ?? DateTimeOffset.UtcNow;
        using var store = stores.Open();
        var settings = store.Query<AppSettings>().FirstOrDefault() ?? new AppSettings();
        var executions = store.Query<TestExecution>().ToList();
        var items = new List<CleanupItem>();
        var kept = new List<string>();

        // Expired records, except pinned ones, the newest runs, unfinished runs and baselines still in use.
        var expired = new List<TestExecution>();
        if (settings.RecordRetentionDays > 0)
            foreach (var project in executions.GroupBy(e => e.ProjectId))
            {
                var ordered = project.OrderByDescending(e => e.QueuedAt).ToList();
                var keep = ordered.Take(Math.Max(1, settings.KeepLatestPerProject))
                    .Concat(ordered.Where(e => e.Pinned || e.State is RunState.Queued or RunState.Running || time - e.QueuedAt <= TimeSpan.FromDays(settings.RecordRetentionDays)))
                    .ToHashSet();
                foreach (var e in keep.ToList())
                {
                    var earlier = ordered.Where(x => x.State == RunState.Completed && x.QueuedAt < e.QueuedAt).ToList();
                    if ((earlier.FirstOrDefault(x => x.Fingerprint == e.Fingerprint) ?? earlier.FirstOrDefault()) is { } baseline && keep.Add(baseline))
                        kept.Add($"Execution {baseline.Id}: comparison baseline of a retained run.");
                }
                kept.AddRange(keep.Where(e => e.Pinned).Select(e => $"Execution {e.Id}: pinned."));
                expired.AddRange(ordered.Where(e => !keep.Contains(e)));
            }

        var expiredIds = expired.Select(e => e.Id).ToHashSet();
        foreach (var e in expired)
            items.Add(new CleanupItem("execution", paths.Execution(e.Id), Size(paths.Execution(e.Id)) + Size(paths.Log(e.Id)), e.Id,
                $"Older than {settings.RecordRetentionDays} days."));

        var byId = executions.ToDictionary(e => e.Id.ToString("N"));
        bool Old(TestExecution e, int days) => days > 0 && !e.Pinned && time - e.QueuedAt > TimeSpan.FromDays(days);
        foreach (var directory in Entries(paths.Artifacts, directories: true))
        {
            var known = byId.GetValueOrDefault(Path.GetFileName(directory));
            if (known is null) items.Add(new("orphan", directory, Size(directory), null, "No execution record refers to it."));
            else if (!expiredIds.Contains(known.Id) && Old(known, settings.ArtifactRetentionDays))
                items.Add(new("artifacts", directory, Size(directory), known.Id, $"Artifacts older than {settings.ArtifactRetentionDays} days; results are kept."));
        }
        foreach (var log in Entries(paths.Logs, directories: false))
        {
            var known = byId.GetValueOrDefault(Path.GetFileNameWithoutExtension(log));
            if (known is null) items.Add(new("orphan", log, Size(log), null, "No execution record refers to it."));
            else if (!expiredIds.Contains(known.Id) && Old(known, settings.LogRetentionDays))
                items.Add(new("log", log, Size(log), known.Id, $"Log older than {settings.LogRetentionDays} days."));
        }
        // Scratch space left by a crash. A running execution still owns its directory.
        foreach (var directory in Entries(paths.Work, directories: true))
            if (!byId.TryGetValue(Path.GetFileName(directory), out var owner) || owner.State is not (RunState.Queued or RunState.Running))
                items.Add(new("temporary", directory, Size(directory), null, "Leftover scratch directory."));

        foreach (var extension in extensions)
        {
            var (more, protectedItems) = extension.Preview(store, settings, time);
            items.AddRange(more);
            kept.AddRange(protectedItems);
        }

        return new CleanupPlan(items, expired.Count, items.Count(i => i.Kind != "execution"), items.Sum(i => i.Bytes), kept.Distinct().ToList());
    }

    public CleanupRun Run(string trigger, DateTimeOffset? now = null)
    {
        var plan = Preview(now);
        var record = new CleanupRun { Trigger = trigger };
        using var store = stores.Open();
        foreach (var item in plan.Items)
        {
            try
            {
                if (item.Kind == "execution")
                {
                    var id = item.ExecutionId!.Value;
                    Delete(paths.Execution(id));
                    Delete(paths.Log(id));
                    foreach (var x in store.Query<TestExecutionItem>().Where(i => i.ExecutionId == id).ToList()) store.Remove(x);
                    foreach (var x in store.Query<CoverageResult>().Where(i => i.ExecutionId == id).ToList()) store.Remove(x);
                    foreach (var x in store.Query<ExecutionArtifact>().Where(i => i.ExecutionId == id).ToList()) store.Remove(x);
                    foreach (var x in store.Query<TestExecution>().Where(i => i.Id == id).ToList()) store.Remove(x);
                    record.Executions++;
                }
                else
                {
                    Delete(item.Path);
                    foreach (var extension in extensions) extension.Forget(store, item);
                    if (item.Kind == "artifacts")
                        foreach (var x in store.Query<ExecutionArtifact>().Where(a => a.ExecutionId == item.ExecutionId).ToList()) store.Remove(x);
                    record.Files++;
                }
                record.Bytes += item.Bytes;
                record.Details.Add($"{item.Kind}: {Path.GetRelativePath(paths.Root, item.Path)} ({item.Reason})");
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                record.Details.Add($"FAILED {Path.GetRelativePath(paths.Root, item.Path)}: {e.Message}");
            }
        }
        if (record.Details.Count > 500) record.Details = [.. record.Details.Take(500), $"... {record.Details.Count - 500} more"];
        if (plan.Items.Count > 0 || trigger != "startup") store.Add(record);
        store.Save();
        return record;
    }

    private void Delete(string path)
    {
        // A second line of defence: nothing outside the data directory is ever removed.
        if (!Paths.IsInside(paths.Root, path)) throw new IOException($"Refusing to delete outside the data directory: {path}");
        if (Directory.Exists(path)) DeleteTree(new DirectoryInfo(path));
        else if (File.Exists(path)) File.Delete(path);
    }

    /// <summary>
    /// Removes links (including Windows junctions, which the recursive framework delete fails on) without entering them.
    /// </summary>
    private static void DeleteTree(DirectoryInfo directory)
    {
        if (!directory.Attributes.HasFlag(FileAttributes.ReparsePoint))
        {
            foreach (var child in directory.EnumerateDirectories()) DeleteTree(child);
            foreach (var file in directory.EnumerateFiles()) file.Delete();
        }
        directory.Delete();
    }

    public static string[] Entries(string directory, bool directories) =>
        !Directory.Exists(directory) ? [] : directories ? Directory.GetDirectories(directory) : Directory.GetFiles(directory);

    public static long Size(string path)
    {
        if (File.Exists(path)) return new FileInfo(path).Length;
        if (!Directory.Exists(path)) return 0;
        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
        return new DirectoryInfo(path).EnumerateFiles("*", options).Sum(f => f.Length);
    }
}
