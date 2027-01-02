using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using TestForge.Adapters;
using TestForge.Analysis;
using TestForge.Domain;

namespace TestForge.Application;

/// <summary>What one target of a run has to do.</summary>
internal record Plan(TestTarget Target, ITestAdapter? Adapter, List<TestCase> Tests, List<string>? Selection);

/// <summary>Turns a run request into per-target plans. Pure: reads nothing and changes nothing.</summary>
internal static class RunPlanner
{
    /// <summary>The key under which a failure of a whole target is recorded.</summary>
    public static string TargetKey(TestTarget target) => $"[target] {target.Framework} {target.Path}";

    public static List<Plan> Make(Project project, IEnumerable<TestCase> inventory, RunRequest request, IReadOnlyDictionary<string, ITestAdapter> adapters)
    {
        var settings = project.Settings;
        var selected = request.TestIds.ToHashSet();
        bool Wanted(TestCase t) => request.Mode switch
        {
            RunMode.Category => request.Categories.Contains(t.Category),
            RunMode.Failed => t.LastStatus.IsFailure(),
            RunMode.Selected => selected.Contains(t.Id),
            _ => true
        };
        var byTarget = inventory.ToLookup(t => (t.Framework, t.Target));
        var everything = request.Mode is RunMode.All or RunMode.Regression;
        var plans = new List<Plan>();
        foreach (var target in project.Scan.Targets.Where(t => !settings.DisabledFrameworks.Contains(t.Framework)))
        {
            var all = byTarget[(target.Framework, target.Path)].ToList();
            var wanted = all.Where(Wanted).ToList();
            // A target-level failure has no test of its own, so "failed" reruns the whole target.
            var targetFailed = request.Mode == RunMode.Failed && wanted.Any(t => t.Key == TargetKey(target));
            if (!everything && wanted.Count == 0) continue;
            var selection = everything || targetFailed || (wanted.Count == all.Count && request.Mode == RunMode.Category)
                ? null : wanted.Select(t => t.Key).ToList();
            plans.Add(new Plan(target, adapters.GetValueOrDefault(target.Framework), everything ? all : wanted, selection));
        }
        var rank = settings.CategoryOrder.Select((category, index) => (category, index)).DistinctBy(x => x.category).ToDictionary(x => x.category, x => x.index);
        int Order(Plan p) => p.Tests.Count == 0 ? 0 : p.Tests.Min(t => rank.GetValueOrDefault(t.Category, int.MaxValue));
        return plans.OrderBy(Order).ThenBy(p => p.Target.Path).ToList();
    }

    public static string Fingerprint(RunRequest request, IEnumerable<Plan> plans, ProjectSettings settings)
    {
        var text = JsonSerializer.Serialize(new
        {
            mode = request.Mode == RunMode.Regression ? RunMode.All : request.Mode,
            request.Categories,
            tests = request.TestIds.Order(),
            targets = plans.Select(p => $"{p.Target.Framework}:{p.Target.Path}").Order(),
            settings.CollectCoverage,
            settings.EnvironmentProfileId,
            settings.Environment
        });
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..16];
    }
}
