using TestForge.Domain;

namespace TestForge.Adapters;

public static class Results
{
    private static int Severity(TestStatus s) => s switch
    {
        TestStatus.InfrastructureError => 6, TestStatus.TimedOut => 5, TestStatus.Failed => 4,
        TestStatus.Cancelled => 3, TestStatus.Passed => 2, TestStatus.Skipped => 1, _ => 0
    };

    /// <summary>Folds parameterised rows (or several browsers) into one result per key; the worst status wins.</summary>
    public static IEnumerable<NormalizedResult> Aggregate(IEnumerable<NormalizedResult> results) =>
        results.GroupBy(r => r.Key).Select(g =>
        {
            if (g.Count() == 1) return g.First();
            var worst = g.OrderByDescending(r => Severity(r.Status)).First();
            string? Join(Func<NormalizedResult, string?> f)
            {
                var text = string.Join("\n", g.Select(f).Where(v => !string.IsNullOrEmpty(v)));
                return text.Length == 0 ? null : text;
            }
            return worst with { DurationMs = g.Sum(r => r.DurationMs), StdOut = Join(r => r.StdOut), StdErr = Join(r => r.StdErr) };
        });

    public static string Tail(string text, int chars = 4000) => text.Length <= chars ? text : text[^chars..];

    /// <summary>Records why a whole target could not produce results, if the process tells us.</summary>
    public static bool CheckProcess(AdapterRunResult result, ProcessResult process, bool haveReport, string what)
    {
        if (process.StartError is not null) result.InfrastructureError = process.StartError;
        else if (process.MemoryExceeded) result.InfrastructureError = $"{what} exceeded the memory limit (peak {process.PeakMemoryBytes / 1_048_576} MB) and its process tree was terminated. Raise the limit in the project settings if this is expected.";
        else if (process.TimedOut) { result.TimedOut = true; result.InfrastructureError = $"{what} exceeded the timeout and its process tree was terminated."; }
        else if (process.Cancelled) result.InfrastructureError = $"{what} was cancelled.";
        else if (!haveReport) result.InfrastructureError = $"{what} produced no result report (exit code {process.ExitCode}).\n{Tail(process.StdOut + process.StdErr)}";
        return result.InfrastructureError is null;
    }
}

public record ServiceSpec(string Command, string[]? Args, string ReadyUrl, int? StartTimeoutSeconds);

public static class ServiceHost
{
    /// <summary>Starts the application under test if a definition asks for it and waits until it answers.</summary>
    public static async Task<IAsyncDisposable?> StartAsync(ServiceSpec? spec, RunContext context, CancellationToken ct, IReadOnlyDictionary<string, string>? environment = null)
    {
        if (spec is null) return null;
        var url = new Uri(spec.ReadyUrl);
        if (!url.IsLoopback) throw new InvalidOperationException("service.readyUrl must be a loopback address.");
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(2) };
        async Task<bool> Answers()
        {
            try { using var r = await http.GetAsync(url, ct); return (int)r.StatusCode < 500; }
            catch (HttpRequestException) { return false; }
            catch (TaskCanceledException) when (!ct.IsCancellationRequested) { return false; }
        }
        if (await Answers())
            throw new InvalidOperationException($"{url} is already answering before the service was started; refusing to test an unknown process. Stop it or remove the 'service' block.");
        context.Log($"Starting service: {spec.Command} {string.Join(' ', spec.Args ?? [])}");
        var handle = context.Processes.Start(context.Spec(spec.Command, spec.Args ?? [], context.ProjectRoot, environment));
        var deadline = DateTime.UtcNow.AddSeconds(spec.StartTimeoutSeconds ?? 30);
        try
        {
            while (DateTime.UtcNow < deadline)
            {
                if (await Answers()) return handle;
                await Task.Delay(200, ct);
            }
            throw new InvalidOperationException($"The service did not answer at {url} in time.");
        }
        catch { await handle.DisposeAsync(); throw; }
    }
}

public static class HostPolicy
{
    /// <summary>Returns why a request must not be sent, or null when it is allowed.</summary>
    public static string? Deny(Uri url, string method, RunContext context)
    {
        if (url.Scheme is not ("http" or "https")) return $"Scheme '{url.Scheme}' is not allowed.";
        if (context.IsProduction && method.ToUpperInvariant() is not ("GET" or "HEAD" or "OPTIONS"))
            return $"The selected environment is marked production; {method} requests are blocked.";
        if (url.IsLoopback || context.AllowedHosts.Contains(url.Host, StringComparer.OrdinalIgnoreCase)) return null;
        return $"Host '{url.Host}' is external. Add it to the allowed hosts of the project's environment profile.";
    }
}

public static class Variables
{
    public static string Expand(string text, IReadOnlyDictionary<string, string> variables) =>
        System.Text.RegularExpressions.Regex.Replace(text, @"\{\{\s*([\w.\-]+)\s*\}\}", m =>
            variables.TryGetValue(m.Groups[1].Value, out var v) ? v
            : throw new InvalidOperationException($"Variable '{{{{{m.Groups[1].Value}}}}}' is not defined in the environment profile."));
}
