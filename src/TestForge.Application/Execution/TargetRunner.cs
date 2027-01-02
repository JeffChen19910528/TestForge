using TestForge.Adapters;
using TestForge.Domain;

namespace TestForge.Application;

internal record TestOutcome(NormalizedResult Result, List<TestAttempt> Attempts, bool Flaky, DateTimeOffset At);

internal record TargetOutcome(Plan Plan, List<TestOutcome> Tests, List<FileCoverage>? Coverage, List<string> Warnings);

/// <summary>Runs one planned target through its adapter, with retries. Persists nothing.</summary>
internal static class TargetRunner
{
    public static async Task<TargetOutcome> RunAsync(Plan plan, RunContext context, CancellationToken ct, Action<string> log)
    {
        var warnings = new List<string>();
        var tests = new List<TestOutcome>();
        var started = DateTimeOffset.UtcNow;
        log($"--- {plan.Target.Framework} {plan.Target.Path} ---");

        if (ct.IsCancellationRequested)
        {
            foreach (var t in plan.Tests) tests.Add(new(Placeholder(t, TestStatus.Cancelled, "Cancelled before it started."), [], false, started));
            return new TargetOutcome(plan, tests, null, warnings);
        }

        var run = await Invoke(plan.Adapter, context, ct);
        warnings.AddRange(run.Warnings);
        var selected = context.Selection?.ToHashSet();
        var results = run.Results.Where(r => selected is null || selected.Contains(r.Key)).ToList();
        var attempts = results.ToDictionary(r => r.Key, r => new List<TestAttempt> { Attempt(1, r) });
        var final = results.ToDictionary(r => r.Key);
        var flaky = new HashSet<string>();

        for (var retry = 1; retry <= context.Settings.RetryCount && !ct.IsCancellationRequested; retry++)
        {
            var failing = final.Values.Where(r => r.Status is TestStatus.Failed or TestStatus.TimedOut).Select(r => r.Key).ToList();
            if (failing.Count == 0) break;
            log($"Retry {retry}: {failing.Count} failing test(s).");
            var output = Path.Combine(context.OutputDirectory, $"retry-{retry}");
            var scratch = context.WorkDirectory + $"-retry-{retry}";
            Directory.CreateDirectory(output);
            Directory.CreateDirectory(scratch);
            var again = await Invoke(plan.Adapter, Retry(context, failing, output, scratch), ct);
            var retried = failing.ToHashSet();
            foreach (var r in again.Results.Where(r => retried.Contains(r.Key)))
            {
                attempts[r.Key].Add(Attempt(retry + 1, r));
                if (r.Status != TestStatus.Passed) { final[r.Key] = r; continue; }
                flaky.Add(r.Key);
                var first = final[r.Key];
                // Keep the original error next to the eventual pass.
                final[r.Key] = r with { ErrorMessage = $"Flaky: failed before passing on attempt {retry + 1}. {first.ErrorMessage}", StackTrace = first.StackTrace };
            }
        }

        foreach (var r in final.Values) tests.Add(new(r, attempts[r.Key], flaky.Contains(r.Key), started));

        var expected = context.Selection ?? (run.InfrastructureError is null ? [] : plan.Tests.Select(t => t.Key));
        var missing = expected.Where(k => !final.ContainsKey(k)).ToList();
        var planned = plan.Tests.GroupBy(t => t.Key).ToDictionary(g => g.Key, g => g.First());
        var targetKey = RunPlanner.TargetKey(plan.Target);
        foreach (var key in missing)
        {
            if (key == targetKey || !planned.TryGetValue(key, out var test)) continue;
            var status = ct.IsCancellationRequested ? TestStatus.Cancelled : TestStatus.NotRun;
            tests.Add(new(Placeholder(test, status, run.InfrastructureError is null ? "The framework did not report this test." : "The target could not be run."), [], false, started));
        }
        if (run.InfrastructureError is { } error)
        {
            var status = ct.IsCancellationRequested ? TestStatus.Cancelled : run.TimedOut ? TestStatus.TimedOut : TestStatus.InfrastructureError;
            log(error);
            tests.Add(new(new NormalizedResult
            {
                Key = targetKey, Name = $"{plan.Target.Framework} {plan.Target.Path}", Suite = "Target",
                Status = status, ErrorMessage = error, DurationMs = (DateTimeOffset.UtcNow - started).TotalMilliseconds
            }, [], false, started));
        }
        else if (results.Count == 0) warnings.Add($"{plan.Target.Framework} {plan.Target.Path}: no tests were reported.");
        return new TargetOutcome(plan, tests, run.Coverage, warnings);
    }

    private static TestAttempt Attempt(int number, NormalizedResult r) => new() { Number = number, Status = r.Status, DurationMs = r.DurationMs, ErrorMessage = r.ErrorMessage };

    private static NormalizedResult Placeholder(TestCase t, TestStatus status, string message) =>
        new() { Key = t.Key, Name = t.Name, Suite = t.Suite, Status = status, ErrorMessage = message };

    private static RunContext Retry(RunContext c, List<string> keys, string output, string scratch) => new()
    {
        ProjectRoot = c.ProjectRoot, Target = c.Target, Settings = c.Settings, OutputDirectory = output, WorkDirectory = scratch,
        Processes = c.Processes, Log = c.Log, Selection = keys, Environment = c.Environment, Variables = c.Variables,
        AllowedHosts = c.AllowedHosts, IsProduction = c.IsProduction, Definitions = c.Definitions
    };

    private static async Task<AdapterRunResult> Invoke(ITestAdapter? adapter, RunContext context, CancellationToken ct)
    {
        if (adapter is null) return new AdapterRunResult { InfrastructureError = $"No adapter for framework '{context.Target.Framework}'." };
        try { return await adapter.RunAsync(context, ct); }
        catch (Exception e)
        {
            // A broken report or a full disk in one target must not lose the results of the others.
            return new AdapterRunResult { InfrastructureError = e is OperationCanceledException ? "Cancelled." : $"{e.GetType().Name}: {e.Message}" };
        }
    }
}
