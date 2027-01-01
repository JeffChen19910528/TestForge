using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using RabbitMQ.Client.Exceptions;
using TestForge.Domain;
using TestForge.Simulation;

namespace TestForge.Adapters.Messaging;

public class MessagingSuite
{
    public BrokerSpec Broker { get; set; } = new();
    public ServiceSpec? Service { get; set; }
    public List<MockSpec>? Mocks { get; set; }
    public DatabaseSpec? Database { get; set; }
    public List<MessagingTest> Tests { get; set; } = [];

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };

    public static MessagingSuite Parse(string json)
    {
        var suite = JsonSerializer.Deserialize<MessagingSuite>(json, Json) ?? throw new InvalidDataException("Empty message suite.");
        if (!Brokers.Types.ContainsKey(suite.Broker.Type)) throw new InvalidDataException($"Unsupported broker '{suite.Broker.Type}'. Supported: {string.Join(", ", Brokers.Types.Keys)}.");
        if (suite.Tests.Any(t => string.IsNullOrWhiteSpace(t.Name) || t.Expect.Queue.Length == 0)) throw new InvalidDataException("Every message test needs a name and expect.queue.");
        if (suite.Tests.GroupBy(t => t.Name).Any(g => g.Count() > 1)) throw new InvalidDataException("Message test names must be unique.");
        return suite;
    }
}

public class BrokerSpec
{
    public string Type { get; set; } = "rabbitmq";
    /// <summary>Defaults to the local address of the broker type.</summary>
    public string? Url { get; set; }
}

public class MessagingTest
{
    public string Name { get; set; } = "";
    public string? Category { get; set; }
    public List<string> Queues { get; set; } = [];
    public List<Binding> Bindings { get; set; } = [];
    public Publication? Publish { get; set; }
    public MessageExpectation Expect { get; set; } = new();
}

public class Binding
{
    public string Queue { get; set; } = "";
    public string Exchange { get; set; } = "amq.topic";
    public string RoutingKey { get; set; } = "";
}

public class Publication
{
    public string Exchange { get; set; } = "";
    public string RoutingKey { get; set; } = "";
    public JsonNode? Body { get; set; }
    public Dictionary<string, string> Headers { get; set; } = [];
}

public class MessageExpectation
{
    public string Queue { get; set; } = "";
    public int TimeoutMs { get; set; } = 5000;
    /// <summary>The queue must stay empty for the whole timeout.</summary>
    public bool None { get; set; }
    public List<string> BodyContains { get; set; } = [];
    public List<JsonAssertion> Json { get; set; } = [];
    public Dictionary<string, string> Headers { get; set; } = [];
    public List<MockCallExpectation> MockCalls { get; set; } = [];
    public List<DatabaseExpectation> Database { get; set; } = [];
}

/// <summary>Publishes to and consumes from a real broker, as described by *.testforge-mq.json files.</summary>
public class MessagingAdapter : ITestAdapter
{
    public const string Suffix = ".testforge-mq.json";
    public string Framework => "mq";

    private static IEnumerable<(string Name, string Json)> Suites(string root) =>
        SourceFiles.Enumerate(root).Where(f => f.EndsWith(Suffix, StringComparison.OrdinalIgnoreCase)).Select(f => (SourceFiles.Relative(root, f), File.ReadAllText(f)));

    public Task<IReadOnlyList<DiscoveredTest>> DiscoverAsync(string projectRoot, TestTarget target, IReadOnlyList<(string, string)> definitions, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<DiscoveredTest>>(Suites(projectRoot).SelectMany(file => MessagingSuite.Parse(file.Json).Tests.Select(t =>
        {
            var category = t.Category is null ? null : Classifier.FromWord(t.Category);
            return new DiscoveredTest($"{file.Name}::{t.Name}", t.Name, file.Name, category ?? TestCategory.Integration,
                category is null ? "framework default" : "suite definition", file.Name, null);
        })).ToList());

    public async Task<AdapterRunResult> RunAsync(RunContext context, CancellationToken ct)
    {
        var result = new AdapterRunResult();
        foreach (var (name, json) in Suites(context.ProjectRoot).ToList())
        {
            var suite = MessagingSuite.Parse(json);
            var selected = suite.Tests.Where(t => context.Selection?.Contains($"{name}::{t.Name}") ?? true).ToList();
            if (selected.Count == 0) continue;
            Sandbox? sandbox = null;
            IAsyncDisposable? service = null;
            try
            {
                sandbox = await Sandbox.StartAsync(suite.Mocks, suite.Database, context, ct);
                var variables = new Dictionary<string, string>(context.Variables);
                foreach (var kv in sandbox.Variables) variables[kv.Key] = kv.Value;
                // Unique per run, so queues named with it never collide with anything else on the broker.
                variables["runId"] = Guid.NewGuid().ToString("N")[..12];
                var (schemes, defaultUrl) = Brokers.Types[suite.Broker.Type];
                var url = new Uri(Variables.Expand(suite.Broker.Url ?? defaultUrl, variables));
                if (!schemes.Contains(url.Scheme)) throw new InvalidOperationException($"A {suite.Broker.Type} url must use {string.Join(" or ", schemes)}.");
                if (context.IsProduction) throw new InvalidOperationException("Message tests publish and consume; they are refused while a production profile is selected.");
                if (!url.IsLoopback && !context.AllowedHosts.Contains(url.Host, StringComparer.OrdinalIgnoreCase))
                    throw new InvalidOperationException($"Broker host '{url.Host}' is external. Add it to the allowed hosts of the project's environment profile.");
                var env = new Dictionary<string, string>(sandbox.Environment) { ["TESTFORGE_RUN_ID"] = variables["runId"] };
                service = await ServiceHost.StartAsync(suite.Service, context, ct, env);
                await using var broker = await Brokers.ConnectAsync(suite.Broker.Type, url, ct);
                foreach (var test in selected)
                {
                    ct.ThrowIfCancellationRequested();
                    sandbox.BeforeTest();
                    var row = await Execute(broker, name, test, variables, sandbox, ct);
                    context.Log($"{row.Status,-8} {test.Name} ({row.DurationMs:F0} ms) {row.ErrorMessage}");
                    result.Results.Add(row);
                }
            }
            catch (Exception e) when (e is InvalidOperationException or IOException or BrokerUnreachableException or OperationInterruptedException or AlreadyClosedException
                or UriFormatException or TimeoutException or StackExchange.Redis.RedisException or Confluent.Kafka.KafkaException)
            {
                var message = e is BrokerUnreachableException or StackExchange.Redis.RedisConnectionException or Confluent.Kafka.KafkaException { Error.IsLocalError: true }
                    ? $"The message broker is not reachable: {e.GetBaseException().Message} Start one or set broker.url."
                    : e.Message;
                var done = result.Results.Select(r => r.Key).ToHashSet();
                result.Results.AddRange(selected.Where(t => !done.Contains($"{name}::{t.Name}")).Select(t => Row(name, t, TestStatus.InfrastructureError, 0, message)));
            }
            finally
            {
                if (service is not null) await service.DisposeAsync();
                if (sandbox is not null) await sandbox.DisposeAsync();
            }
        }
        return result;
    }

    private static NormalizedResult Row(string suite, MessagingTest test, TestStatus status, double ms, string? error, string? output = null) => new()
    {
        Key = $"{suite}::{test.Name}", Name = test.Name, Suite = suite, Status = status, DurationMs = ms, ErrorMessage = error, StdOut = output,
        ExceptionType = status == TestStatus.Failed ? "AssertionFailure" : null
    };

    private static async Task<NormalizedResult> Execute(IMessageBroker broker, string suite, MessagingTest test,
        Dictionary<string, string> variables, Sandbox sandbox, CancellationToken ct)
    {
        string X(string s) => Variables.Expand(s, variables);
        var watch = Stopwatch.StartNew();
        foreach (var queue in test.Queues) await broker.DeclareQueueAsync(X(queue), ct);
        foreach (var b in test.Bindings) await broker.BindAsync(X(b.Queue), X(b.Exchange), X(b.RoutingKey), ct);
        if (test.Publish is { } p)
        {
            var body = p.Body is JsonValue v && v.TryGetValue<string>(out var s) ? s : p.Body?.ToJsonString() ?? "";
            await broker.PublishAsync(X(p.Exchange), X(p.RoutingKey), X(body), p.Headers.ToDictionary(h => h.Key, h => X(h.Value)), ct);
        }
        var message = await broker.ReceiveAsync(X(test.Expect.Queue), TimeSpan.FromMilliseconds(test.Expect.TimeoutMs), ct);

        var failures = new List<string>();
        if (test.Expect.None)
        {
            if (message is not null) failures.Add($"Expected no message, but received: {Results.Tail(message.Body, 500)}");
        }
        else if (message is null)
            return Row(suite, test, TestStatus.TimedOut, watch.Elapsed.TotalMilliseconds, $"No message arrived on '{X(test.Expect.Queue)}' within {test.Expect.TimeoutMs} ms.");
        else
        {
            foreach (var text in test.Expect.BodyContains)
                if (!message.Body.Contains(X(text))) failures.Add($"Body does not contain '{text}'.");
            foreach (var (key, value) in test.Expect.Headers)
                if (!message.Headers.TryGetValue(key, out var actual) || actual != X(value)) failures.Add($"Header '{key}' expected '{value}'.");
            if (test.Expect.Json.Count > 0)
            {
                JsonNode? document = null;
                try { document = JsonNode.Parse(message.Body); } catch (JsonException) { failures.Add("The message body is not valid JSON."); }
                if (document is not null) failures.AddRange(test.Expect.Json.Select(a => a.Check(document, X)).OfType<string>());
            }
        }
        failures.AddRange(sandbox.Verify(test.Expect.MockCalls, test.Expect.Database));
        return Row(suite, test, failures.Count == 0 ? TestStatus.Passed : TestStatus.Failed, watch.Elapsed.TotalMilliseconds,
            failures.Count == 0 ? null : string.Join("\n", failures), message is null ? null : Results.Tail(message.Body));
    }
}
