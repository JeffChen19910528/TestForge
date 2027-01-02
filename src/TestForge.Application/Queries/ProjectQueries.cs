using TestForge.Adapters;
using TestForge.Domain;

namespace TestForge.Application;

public record NamedProject(Guid Id, string Name);
public record OverviewRow(NamedProject Project, int Tests, TestExecution? Latest);
public record Overview(int Projects, int Tests, int Passed, int Failed, int Skipped, double? LineCoverage, TestExecution? Latest, List<OverviewRow> Rows);
public record CoveragePoint(Guid Id, DateTimeOffset? StartedAt, double? Line, double? Branch);
public record CoverageOverview(TestExecution? Latest, List<CoverageResult> Files, List<CoveragePoint> Trend);
public record SourceSnippet(string Path, int? Line, int Start, string[] Lines);

/// <summary>Read models of projects and their tests.</summary>
public class ProjectQueries(IStoreFactory stores)
{
    public List<Project> All()
    {
        using var store = stores.Open();
        return store.Query<Project>().ToList().OrderBy(p => p.Name).ToList();
    }

    /// <summary>In the order they were registered.</summary>
    public List<Project> Registered()
    {
        using var store = stores.Open();
        return store.Query<Project>().ToList();
    }

    public Overview Overview()
    {
        using var store = stores.Open();
        var projects = store.Query<Project>().Select(p => new NamedProject(p.Id, p.Name)).ToList();
        // The newest finished run of each project is chosen from small rows; only the chosen runs are loaded in full.
        var latestIds = store.Query<TestExecution>().Where(e => e.State != RunState.Queued && e.State != RunState.Running)
            .Select(e => new { e.Id, e.ProjectId, e.QueuedAt }).ToList()
            .GroupBy(e => e.ProjectId).Select(g => g.MaxBy(e => e.QueuedAt)!.Id).ToList();
        var latest = store.Query<TestExecution>().Where(e => latestIds.Contains(e.Id)).ToList().ToDictionary(e => e.ProjectId);
        var tests = store.Query<TestCase>().Where(t => t.CategoryReason != "runtime").GroupBy(t => t.ProjectId)
            .Select(g => new { g.Key, Count = g.Count() }).ToDictionary(g => g.Key, g => g.Count);
        var runs = latest.Values.ToList();
        var covered = store.Query<TestExecution>().Where(ExecutionFilters.CompletedFullRun).Where(e => e.LineCoverage != null)
            .Select(e => new { e.ProjectId, e.QueuedAt, e.LineCoverage }).ToList()
            .GroupBy(e => e.ProjectId).Select(g => g.MaxBy(e => e.QueuedAt)!).ToList();
        return new Overview(projects.Count, tests.Values.Sum(),
            runs.Sum(r => r.Passed), runs.Sum(r => r.Failed + r.TimedOut + r.Errors), runs.Sum(r => r.Skipped),
            // Mean over the projects that measured coverage; null when none did.
            covered.Count == 0 ? null : covered.Average(r => r.LineCoverage!.Value),
            runs.MaxBy(r => r.QueuedAt),
            projects.Select(p => new OverviewRow(p, tests.GetValueOrDefault(p.Id), latest.GetValueOrDefault(p.Id))).ToList());
    }

    public CoverageOverview Coverage(Guid projectId)
    {
        using var store = stores.Open();
        var runs = store.Query<TestExecution>().Where(e => e.ProjectId == projectId).Where(ExecutionFilters.CompletedFullRun)
            .OrderBy(e => e.QueuedAt).ToList();
        var latest = runs.LastOrDefault(e => e.LineCoverage is not null);
        var files = latest is null ? [] : store.Query<CoverageResult>().Where(c => c.ExecutionId == latest.Id).ToList();
        return new CoverageOverview(latest, files,
            runs.TakeLast(30).Select(e => new CoveragePoint(e.Id, e.StartedAt, e.LineCoverage, e.BranchCoverage)).ToList());
    }

    public List<TestCase> Tests(Guid projectId)
    {
        using var store = stores.Open();
        return store.Query<TestCase>().Where(t => t.ProjectId == projectId).ToList()
            .OrderBy(t => t.Framework).ThenBy(t => t.Suite).ThenBy(t => t.Name).ToList();
    }

    public List<TestExecutionItem> History(Guid testId)
    {
        using var store = stores.Open();
        return store.Query<TestExecutionItem>().Where(i => i.TestId == testId).OrderByDescending(i => i.StartedAt).Take(50).ToList();
    }

    /// <summary>The lines around a test, read only from inside its project directory.</summary>
    public SourceSnippet Source(Guid testId)
    {
        using var store = stores.Open();
        var test = store.Require<TestCase>(t => t.Id == testId, "Test not found.");
        var root = store.Query<Project>().First(p => p.Id == test.ProjectId).RootPath;
        if (test.SourceFile is null) throw new KeyNotFoundException("No source location is known for this test.");
        var file = Path.GetFullPath(Path.Combine(root, test.SourceFile));
        if (!Paths.IsInside(root, file) || !File.Exists(file) || new FileInfo(file).Length > 2_000_000)
            throw new KeyNotFoundException("Source file is not available.");
        var start = Math.Max(1, (test.SourceLine ?? 1) - 5);
        return new SourceSnippet(file, test.SourceLine, start, File.ReadLines(file).Skip(start - 1).Take(40).ToArray());
    }

    public TestCase UpdateTest(Guid testId, TestCategory? category, bool? critical)
    {
        using var store = stores.Open();
        var test = store.Require<TestCase>(t => t.Id == testId, "Test not found.");
        if (category is { } c) (test.Category, test.CategoryReason) = (c, "manual");
        if (critical is { } value) test.Critical = value;
        store.Save();
        return test;
    }
}
