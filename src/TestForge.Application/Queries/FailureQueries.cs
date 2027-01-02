using TestForge.Analysis;
using TestForge.Domain;

namespace TestForge.Application;

public record CurrentFailure(TestExecutionItem Item, string? Project, int FailureCount, int Executions);
public record FailureCenter(List<CurrentFailure> Failures, List<FailureAnalysis.Group> Groups, List<FlakyInfo> Flaky, int Window);

/// <summary>The failure center: what is failing now and what is flaky.</summary>
public class FailureQueries(IStoreFactory stores)
{
    public FailureCenter Center(Guid? projectId)
    {
        using var store = stores.Open();
        var names = store.Query<Project>().Select(p => new { p.Id, p.Name }).ToList().ToDictionary(p => p.Id, p => p.Name);
        var window = store.Settings().FlakyWindow;
        var completed = store.Query<TestExecution>().Where(e => e.State == RunState.Completed);
        if (projectId is { } only) completed = completed.Where(e => e.ProjectId == only);
        var ids = completed.Select(e => e.Id).ToList();
        // A history needs only these columns; messages, traces and output are loaded for the failing tests alone.
        // Ordered by id, which decides the order of entries that tie, for example tests of the same run.
        var histories = store.Query<TestExecutionItem>().Where(i => ids.Contains(i.ExecutionId) && i.TestId != null).OrderBy(i => i.Id)
            .Select(i => new TestExecutionItem
            {
                Id = i.Id, TestId = i.TestId, Key = i.Key, Framework = i.Framework, Status = i.Status, Flaky = i.Flaky, StartedAt = i.StartedAt
            }).ToList()
            .GroupBy(i => i.TestId!.Value).ToDictionary(g => g.Key, g => g.OrderBy(i => i.StartedAt).ToList());

        // A test's current state is its most recent result, whichever run produced it.
        var failingIds = histories.Values.Select(h => h[^1]).Where(i => i.Status.IsFailure()).Select(i => i.Id).ToList();
        var full = store.Query<TestExecutionItem>().Where(i => failingIds.Contains(i.Id)).ToList().ToDictionary(i => i.Id);
        var current = failingIds.Select(id => full[id]).ToList();

        var failureCounts = current.ToDictionary(i => i.TestId!.Value, i => histories[i.TestId!.Value].Count(x => x.Status.IsFailure()));
        return new FailureCenter(
            current.OrderByDescending(i => i.StartedAt)
                .Select(i => new CurrentFailure(i, names.GetValueOrDefault(i.ProjectId), failureCounts[i.TestId!.Value], histories[i.TestId!.Value].Count)).ToList(),
            FailureAnalysis.Summarize(current.Select(i => (names.GetValueOrDefault(i.ProjectId) ?? "?", i))),
            histories.Values.Select(h => Flakiness.Analyze(h, window)).Where(f => f.IsFlaky).OrderByDescending(f => f.FailureRate).ToList(),
            window);
    }
}
