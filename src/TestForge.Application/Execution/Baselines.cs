using TestForge.Domain;

namespace TestForge.Application;

/// <summary>
/// Which earlier run a run is compared against: the newest completed one with the same configuration, otherwise the
/// newest completed one. Reports and cleanup must agree on this.
/// </summary>
internal static class Baselines
{
    public static TestExecution? Find(IStore store, TestExecution current)
    {
        var earlier = store.Query<TestExecution>()
            .Where(e => e.ProjectId == current.ProjectId && e.Id != current.Id && e.State == RunState.Completed && e.QueuedAt < current.QueuedAt)
            .OrderByDescending(e => e.QueuedAt);
        return earlier.FirstOrDefault(e => e.Fingerprint == current.Fingerprint) ?? earlier.FirstOrDefault();
    }

    /// <summary>The baseline of every run of one project, in a single pass.</summary>
    public static Dictionary<Guid, TestExecution> ForAll(IReadOnlyList<TestExecution> newestFirst)
    {
        var result = new Dictionary<Guid, TestExecution>();
        var byFingerprint = new Dictionary<string, TestExecution>();
        TestExecution? latest = null;
        foreach (var sameTime in newestFirst.Reverse().GroupBy(e => e.QueuedAt))
        {
            foreach (var run in sameTime)
                if ((byFingerprint.GetValueOrDefault(run.Fingerprint) ?? latest) is { } baseline) result[run.Id] = baseline;
            // Among runs queued at the same instant, the first of the list wins, so it is assigned last.
            foreach (var run in sameTime.Where(e => e.State == RunState.Completed))
                latest = byFingerprint[run.Fingerprint] = run;
        }
        return result;
    }
}
