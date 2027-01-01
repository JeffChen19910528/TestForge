using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using NJsonSchema;
using TestForge.Domain;
using TestForge.Simulation;

namespace TestForge.Adapters.Api;

/// <summary>HTTP tests described in *.testforge-api.json files or saved in TestForge.</summary>
public class ApiAdapter : ITestAdapter
{
    public const string Suffix = ".testforge-api.json";
    public string Framework => "api";

    private static IEnumerable<(string Name, string Json, string? File)> Suites(string root, IReadOnlyList<(string Name, string Json)> saved) =>
        SourceFiles.Enumerate(root).Where(f => f.EndsWith(Suffix, StringComparison.OrdinalIgnoreCase))
            .Select(f => (SourceFiles.Relative(root, f), File.ReadAllText(f), (string?)SourceFiles.Relative(root, f)))
            .Concat(saved.Select(s => (s.Name, s.Json, (string?)null)));

    public Task<IReadOnlyList<DiscoveredTest>> DiscoverAsync(string projectRoot, TestTarget target, IReadOnlyList<(string, string)> definitions, CancellationToken ct)
    {
        var found = new List<DiscoveredTest>();
        foreach (var (name, json, file) in Suites(projectRoot, definitions))
        {
            ApiSuiteDefinition suite;
            try { suite = ApiSuiteDefinition.Parse(json); }
            catch (Exception e) when (e is JsonException or InvalidDataException) { throw new InvalidDataException($"API suite '{name}' is invalid: {e.Message}"); }
            foreach (var test in suite.Tests)
            {
                var explicitCategory = test.Category is null ? null : Classifier.FromWord(test.Category);
                found.Add(new DiscoveredTest($"{name}::{test.Name}", test.Name, name, explicitCategory ?? TestCategory.Api,
                    explicitCategory is null ? "framework default" : "suite definition", file, null));
            }
        }
        return Task.FromResult<IReadOnlyList<DiscoveredTest>>(found);
    }

    public async Task<AdapterRunResult> RunAsync(RunContext context, CancellationToken ct)
    {
        var result = new AdapterRunResult();
        foreach (var (name, json, _) in Suites(context.ProjectRoot, context.Definitions).ToList())
        {
            var suite = ApiSuiteDefinition.Parse(json);
            var selected = suite.Tests.Where(t => context.Selection?.Contains($"{name}::{t.Name}") ?? true).ToList();
            if (selected.Count == 0) continue;
            Sandbox? sandbox = null;
            IAsyncDisposable? service = null;
            try
            {
                sandbox = await Sandbox.StartAsync(suite.Mocks, suite.Database, context, ct);
                var variables = new Dictionary<string, string>(context.Variables);
                foreach (var kv in sandbox.Variables) variables[kv.Key] = kv.Value;
                service = await ServiceHost.StartAsync(suite.Service is null ? null : suite.Service with { Args = suite.Service.Args?.Select(x => Variables.Expand(x, variables)).ToArray() },
                    context, ct, sandbox.Environment);
                using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = true }) { Timeout = Timeout.InfiniteTimeSpan };
                foreach (var test in suite.Tests)
                {
                    // Unselected tests that only supply variables (a login) still run, but are not reported.
                    var report = selected.Contains(test);
                    if (!report && (context.Selection is null || test.Extract.Count == 0)) continue;
                    ct.ThrowIfCancellationRequested();
                    sandbox.BeforeTest();
                    var row = await Execute(http, suite, name, test, variables, context, sandbox, ct);
                    context.Log($"{row.Status,-8} {test.Method} {test.Name} ({row.DurationMs:F0} ms) {row.ErrorMessage}");
                    if (report) result.Results.Add(row);
                }
            }
            catch (Exception e) when (e is InvalidOperationException or IOException or System.ComponentModel.Win32Exception or Microsoft.Data.Sqlite.SqliteException)
            {
                var done = result.Results.Select(r => r.Key).ToHashSet();
                result.Results.AddRange(selected.Where(t => !done.Contains($"{name}::{t.Name}")).Select(t => Row(name, t, TestStatus.InfrastructureError, 0, e.Message)));
            }
            finally
            {
                if (service is not null) await service.DisposeAsync();
                if (sandbox is not null) await sandbox.DisposeAsync();
            }
        }
        return result;
    }

    private static NormalizedResult Row(string suite, ApiTest test, TestStatus status, double ms, string? error, string? output = null) => new()
    {
        Key = $"{suite}::{test.Name}", Name = test.Name, Suite = suite, Status = status, DurationMs = ms, ErrorMessage = error, StdOut = output,
        ExceptionType = status == TestStatus.Failed ? "AssertionFailure" : null
    };

    private static async Task<NormalizedResult> Execute(HttpClient http, ApiSuiteDefinition suite, string suiteName, ApiTest test,
        Dictionary<string, string> variables, RunContext context, Sandbox sandbox, CancellationToken ct)
    {
        string X(string s) => Variables.Expand(s, variables);
        var watch = Stopwatch.StartNew();
        try
        {
            var url = X(test.Url);
            if (!url.Contains("://")) url = X(suite.BaseUrl ?? throw new InvalidOperationException("Relative url without baseUrl.")).TrimEnd('/') + "/" + url.TrimStart('/');
            if (test.Query.Count > 0)
                url += (url.Contains('?') ? "&" : "?") + string.Join('&', test.Query.Select(q => $"{Uri.EscapeDataString(q.Key)}={Uri.EscapeDataString(X(q.Value))}"));
            var uri = new Uri(url);
            if (HostPolicy.Deny(uri, test.Method, context) is { } denied) return Row(suiteName, test, TestStatus.InfrastructureError, 0, denied);

            using var request = new HttpRequestMessage(new HttpMethod(test.Method.ToUpperInvariant()), uri);
            if (test.Body is not null)
            {
                var text = test.Body is JsonValue v && v.TryGetValue<string>(out var s) ? s : test.Body.ToJsonString();
                request.Content = new StringContent(X(text), Encoding.UTF8, "application/json");
            }
            foreach (var (key, value) in test.Headers)
                if (!request.Headers.TryAddWithoutValidation(key, X(value)) && request.Content is not null)
                {
                    request.Content.Headers.Remove(key);
                    request.Content.Headers.TryAddWithoutValidation(key, X(value));
                }

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(test.TimeoutMs ?? 30_000);
            HttpResponseMessage response;
            string body;
            try
            {
                response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
                body = await ReadLimited(response, timeout.Token);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                return Row(suiteName, test, TestStatus.TimedOut, watch.Elapsed.TotalMilliseconds, $"No response within {test.TimeoutMs ?? 30_000} ms.");
            }
            var ms = watch.Elapsed.TotalMilliseconds;
            using (response)
            {
                var failures = await Check(test.Expect, response, body, ms, X);
                failures.AddRange(sandbox.Verify(test.Expect.MockCalls, test.Expect.Database));
                JsonNode? parsed = null;
                if (test.Extract.Count > 0)
                {
                    parsed = TryParse(body);
                    foreach (var (variable, path) in test.Extract)
                        if (JsonPath.TryGet(parsed, path, out var found) && found is not null)
                            variables[variable] = found is JsonValue fv && fv.TryGetValue<string>(out var str) ? str : found.ToJsonString();
                        else failures.Add($"Could not extract '{variable}' from {path}.");
                }
                var transcript = $"{request.Method} {uri}\n-> {(int)response.StatusCode} {response.ReasonPhrase}\n{Results.Tail(body, 4000)}";
                return Row(suiteName, test, failures.Count == 0 ? TestStatus.Passed : TestStatus.Failed, ms,
                    failures.Count == 0 ? null : string.Join("\n", failures), transcript);
            }
        }
        catch (HttpRequestException e) { return Row(suiteName, test, TestStatus.InfrastructureError, watch.Elapsed.TotalMilliseconds, $"Request failed: {e.Message}"); }
        catch (Exception e) when (e is InvalidOperationException or UriFormatException or FormatException)
        {
            return Row(suiteName, test, TestStatus.InfrastructureError, watch.Elapsed.TotalMilliseconds, e.Message);
        }
    }

    private static async Task<string> ReadLimited(HttpResponseMessage response, CancellationToken ct)
    {
        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        var buffer = new MemoryStream();
        var chunk = new byte[16384];
        int read;
        while ((read = await stream.ReadAsync(chunk, ct)) > 0)
        {
            if (buffer.Length + read > 5_000_000) throw new InvalidOperationException("Response body exceeds 5 MB.");
            buffer.Write(chunk, 0, read);
        }
        return Encoding.UTF8.GetString(buffer.ToArray());
    }

    private static JsonNode? TryParse(string body)
    {
        try { return JsonNode.Parse(body); } catch (JsonException) { return null; }
    }

    private static async Task<List<string>> Check(Expectation expect, HttpResponseMessage response, string body, double ms, Func<string, string> expand)
    {
        var failures = new List<string>();
        var status = (int)response.StatusCode;
        if (expect.Status is { } s) { if (status != s) failures.Add($"Expected status {s}, got {status}."); }
        else if (status >= 400) failures.Add($"Got error status {status} and no expected status was declared.");
        foreach (var (name, value) in expect.Headers)
        {
            var actual = response.Headers.TryGetValues(name, out var h) || response.Content.Headers.TryGetValues(name, out h) ? string.Join(", ", h) : null;
            if (actual is null || !actual.Contains(expand(value), StringComparison.OrdinalIgnoreCase))
                failures.Add($"Header '{name}' expected to contain '{value}', got '{actual ?? "<missing>"}'.");
        }
        foreach (var text in expect.BodyContains)
            if (!body.Contains(expand(text))) failures.Add($"Body does not contain '{text}'.");
        if (expect.Json.Count > 0 || expect.Schema is not null)
        {
            var json = TryParse(body);
            if (json is null) { failures.Add("Response body is not valid JSON."); return failures; }
            failures.AddRange(expect.Json.Select(a => a.Check(json, expand)).OfType<string>());
            if (expect.Schema is not null)
            {
                var schema = await JsonSchema.FromJsonAsync(expect.Schema.ToJsonString());
                failures.AddRange(schema.Validate(body).Select(e => $"Schema: {e.Path} {e.Kind}."));
            }
        }
        if (expect.MaxMs is { } max && ms > max) failures.Add($"Response took {ms:F0} ms, limit is {max:F0} ms.");
        return failures;
    }
}
