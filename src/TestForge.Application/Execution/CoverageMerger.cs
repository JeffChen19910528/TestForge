using TestForge.Adapters;
using TestForge.Domain;

namespace TestForge.Application;

/// <summary>Combines the coverage several targets measured into one entry per file.</summary>
internal static class CoverageMerger
{
    public static List<CoverageResult> Merge(Guid executionId, IEnumerable<TargetOutcome> outcomes) =>
        outcomes.Where(o => o.Coverage is not null)
            .SelectMany(o => o.Coverage!.Select(f => (o.Plan.Target.Framework, File: f)))
            .GroupBy(x => x.File.File, Paths.Comparer)
            .Select(g =>
            {
                // A line is uncovered only if no target covered it.
                var uncovered = g.Select(x => x.File.UncoveredLines.AsEnumerable()).Aggregate((a, b) => a.Intersect(b)).ToList();
                var total = g.Max(x => x.File.LinesTotal);
                return new CoverageResult
                {
                    ExecutionId = executionId,
                    Framework = string.Join(",", g.Select(x => x.Framework).Distinct()),
                    File = g.Key,
                    Module = g.Key.Contains('/') ? g.Key[..g.Key.LastIndexOf('/')] : ".",
                    LinesTotal = total,
                    LinesCovered = g.Count() == 1 ? g.First().File.LinesCovered : total - uncovered.Count,
                    BranchesTotal = g.Max(x => x.File.BranchesTotal),
                    BranchesCovered = g.Max(x => x.File.BranchesCovered),
                    MethodsTotal = g.Max(x => x.File.MethodsTotal),
                    MethodsCovered = g.Max(x => x.File.MethodsCovered),
                    UncoveredLines = uncovered,
                    // Targets measuring the same class keep the better measurement, like branches and methods.
                    Classes = g.All(x => x.File.Classes is null) ? null : g.SelectMany(x => x.File.Classes ?? [])
                        .GroupBy(c => c.Name).Select(c => c.MaxBy(x => x.LinesCovered)!).OrderBy(c => c.Name).ToList()
                };
            }).ToList();
}
