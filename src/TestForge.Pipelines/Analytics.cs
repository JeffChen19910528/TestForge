using TestForge.Application;
using TestForge.Domain;

namespace TestForge.Pipelines;

public record DayPoint(string Date, int Passed, int Failed, int Other, double? AverageBuildMs, double? AverageTestMs);
public record JobFailures(string Pipeline, string Job, int Failures, int Runs);
public record PipelineAnalytics(int Pipelines, int Active, int Passed, int Failed, int Cancelled, int Total, double? SuccessRate,
    double? AverageDurationMs, List<DayPoint> Days, List<JobFailures> MostFailing);

public class AnalyticsService(IStoreFactory stores)
{
    private static bool IsFailure(PipelineState s) => s is PipelineState.Failed or PipelineState.TimedOut or PipelineState.InfrastructureError or PipelineState.Interrupted;

    public PipelineAnalytics Compute(Guid? pipelineId = null, int days = 30, DateTimeOffset? now = null)
    {
        var since = (now ?? DateTimeOffset.UtcNow).AddDays(-Math.Clamp(days, 1, 365));
        using var store = stores.Open();
        var pipelines = store.Query<Pipeline>().ToList();
        var query = store.Query<PipelineExecution>().Where(e => e.QueuedAt >= since);
        if (pipelineId is { } only) query = query.Where(e => e.PipelineId == only);
        var runs = query.ToList();
        var ids = runs.Select(r => r.Id).ToList();
        var jobs = store.Query<JobExecution>().Where(j => ids.Contains(j.ExecutionId)).ToList();
        var passed = runs.Count(r => r.State == PipelineState.Passed);
        var failed = runs.Count(r => IsFailure(r.State));
        double? Average(IEnumerable<double> values) => values.Any() ? values.Average() : null;
        var byRun = jobs.ToLookup(j => j.ExecutionId);
        double? Spent(IEnumerable<PipelineExecution> set, string[] types) => Average(set
            .Select(r => byRun[r.Id].Where(j => types.Contains(j.Type) && j.EndedAt is not null).ToList())
            .Where(j => j.Count > 0).Select(j => j.Sum(x => x.DurationMs)));

        var trend = runs.GroupBy(r => r.QueuedAt.ToLocalTime().ToString("yyyy-MM-dd")).OrderBy(g => g.Key).Select(g => new DayPoint(g.Key,
            g.Count(r => r.State == PipelineState.Passed), g.Count(r => IsFailure(r.State)), g.Count(r => r.State != PipelineState.Passed && !IsFailure(r.State)),
            Spent(g, ["dotnet", "python", "node", "command"]), Spent(g, ["test"]))).ToList();

        var owner = runs.ToDictionary(r => r.Id, r => r.PipelineId);
        var names = pipelines.ToDictionary(p => p.Id, p => p.Name);
        var mostFailing = jobs.Where(j => j.State != PipelineState.Skipped).GroupBy(j => (Pipeline: owner[j.ExecutionId], Job: $"{j.Stage}/{j.Name}"))
            .Select(g => new JobFailures(names.GetValueOrDefault(g.Key.Pipeline) ?? "", g.Key.Job, g.Count(j => IsFailure(j.State)), g.Count()))
            .Where(f => f.Failures > 0).OrderByDescending(f => f.Failures).ThenBy(f => f.Job).Take(10).ToList();

        return new(pipelines.Count, runs.Count(r => !PipelineService.IsFinished(r.State)), passed, failed,
            runs.Count(r => r.State == PipelineState.Cancelled), runs.Count,
            passed + failed == 0 ? null : 100.0 * passed / (passed + failed),
            Average(runs.Where(r => r.EndedAt is not null && r.StartedAt is not null).Select(r => r.DurationMs)), trend, mostFailing);
    }
}
