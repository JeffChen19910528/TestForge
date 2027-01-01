using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using TestForge.Adapters;

namespace TestForge.Simulation;

public class MockSpec
{
    public string Name { get; set; } = "";
    /// <summary>Variable that receives the mock's base URL.</summary>
    public string? Variable { get; set; }
    /// <summary>Environment variable that hands the URL to the service under test.</summary>
    public string? Env { get; set; }
    /// <summary>Nothing listens, to simulate a dependency that refuses connections.</summary>
    public bool Offline { get; set; }
    public List<MockRoute> Routes { get; set; } = [];
}

public class MockRoute
{
    public string Method { get; set; } = "GET";
    public string Path { get; set; } = "/";
    public int Status { get; set; } = 200;
    public JsonNode? Body { get; set; }
    public Dictionary<string, string> Headers { get; set; } = [];
    public int DelayMs { get; set; }
    /// <summary>How often the route answers before the next matching route takes over; unlimited when null.</summary>
    public int? Times { get; set; }
    /// <summary>"reset" drops the connection; "hang" never answers, to provoke the caller's timeout.</summary>
    public string? Fault { get; set; }
}

public class DatabaseSpec
{
    /// <summary>sqlite (default), postgres or sqlserver. The last two run in a Docker container of their own.</summary>
    public string Provider { get; set; } = "sqlite";
    public string? Image { get; set; }
    public bool AcceptEula { get; set; }
    public string Variable { get; set; } = "databasePath";
    public string? Env { get; set; }
    public List<string> Schema { get; set; } = [];
    public string? SchemaFile { get; set; }
    public List<string> Seed { get; set; } = [];
    public string? SeedFile { get; set; }
    /// <summary>"suite" (default) keeps data between tests; "test" resets before each one.</summary>
    public string Reset { get; set; } = "suite";
}

public class MockCallExpectation
{
    public string Mock { get; set; } = "";
    public string? Method { get; set; }
    public string? Path { get; set; }
    public int Count { get; set; } = 1;
    /// <summary>Only requests whose body contains all of these, and carry these headers, are counted.</summary>
    public List<string> BodyContains { get; set; } = [];
    public Dictionary<string, string> Headers { get; set; } = [];
}

public class DatabaseExpectation
{
    public string Query { get; set; } = "";
    public JsonNode? ScalarEquals { get; set; }
}

public record MockCall(string Method, string Path, string Body, IReadOnlyDictionary<string, string> Headers);

/// <summary>Simulated dependencies and a throw-away database that exist only for the duration of one suite.</summary>
public sealed class Sandbox : IAsyncDisposable
{
    private readonly List<WebApplication> _servers = [];
    private readonly Dictionary<string, ConcurrentQueue<MockCall>> _calls = [];
    private DatabaseSpec? _database;
    private ContainerDatabase? _server;
    private Action<string> _log = _ => { };
    private string _databasePath = "";
    private string[] _schema = [], _seed = [];

    public Dictionary<string, string> Variables { get; } = [];
    public Dictionary<string, string> Environment { get; } = [];

    public static async Task<Sandbox> StartAsync(IReadOnlyList<MockSpec>? mocks, DatabaseSpec? database, RunContext context, CancellationToken ct)
    {
        var sandbox = new Sandbox { _log = context.Log };
        if (mocks is not { Count: > 0 } && database is null) return sandbox;
        // Simulated dependencies and seeded data must never be pointed at by a run against production.
        if (context.IsProduction) throw new InvalidOperationException("Mocks and disposable databases are refused while a production environment profile is selected.");
        try
        {
            foreach (var mock in mocks ?? [])
            {
                if (string.IsNullOrWhiteSpace(mock.Name)) throw new InvalidOperationException("Every mock needs a name.");
                var url = mock.Offline ? $"http://127.0.0.1:{UnusedPort()}" : await sandbox.Serve(mock, ct);
                if (mock.Variable is { Length: > 0 }) sandbox.Variables[mock.Variable] = url;
                if (mock.Env is { Length: > 0 }) sandbox.Environment[mock.Env] = url;
                context.Log($"Mock '{mock.Name}' at {url}{(mock.Offline ? " (offline: connections are refused)" : "")}");
            }
            if (database is not null) await sandbox.CreateDatabase(database, context, ct);
            return sandbox;
        }
        catch
        {
            await sandbox.DisposeAsync();
            throw;
        }
    }

    private static int UnusedPort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    private async Task<string> Serve(MockSpec mock, CancellationToken ct)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.ConfigureKestrel(o => o.Listen(IPAddress.Loopback, 0));
        builder.Logging.ClearProviders();
        var app = builder.Build();
        var calls = _calls[mock.Name] = new ConcurrentQueue<MockCall>();
        var used = new int[mock.Routes.Count];
        app.Run(async http =>
        {
            using var reader = new StreamReader(http.Request.Body);
            var body = await reader.ReadToEndAsync();
            var path = http.Request.Path.Value ?? "/";
            calls.Enqueue(new MockCall(http.Request.Method, path, body,
                http.Request.Headers.ToDictionary(h => h.Key, h => h.Value.ToString(), StringComparer.OrdinalIgnoreCase)));
            // Request history in the run log; headers are left out because they may carry credentials.
            _log($"Mock '{mock.Name}' received {http.Request.Method} {path} ({body.Length} chars)");
            MockRoute? route = null;
            lock (used)
                for (var i = 0; i < mock.Routes.Count && route is null; i++)
                {
                    var r = mock.Routes[i];
                    if (!r.Method.Equals(http.Request.Method, StringComparison.OrdinalIgnoreCase) || r.Path != path || used[i] >= (r.Times ?? int.MaxValue)) continue;
                    used[i]++;
                    route = r;
                }
            if (route is null)
            {
                http.Response.StatusCode = 501;
                await http.Response.WriteAsync($"Mock '{mock.Name}' has no route for {http.Request.Method} {path}.");
                return;
            }
            try
            {
                if (route.DelayMs > 0) await Task.Delay(route.DelayMs, http.RequestAborted);
                if (route.Fault == "hang") await Task.Delay(Timeout.Infinite, http.RequestAborted);
            }
            catch (OperationCanceledException) { return; }
            if (route.Fault == "reset") { http.Abort(); return; }
            http.Response.StatusCode = route.Status;
            foreach (var (name, value) in route.Headers) http.Response.Headers[name] = value;
            if (route.Body is null) return;
            var text = route.Body is JsonValue v && v.TryGetValue<string>(out var s) ? s : route.Body.ToJsonString();
            http.Response.ContentType ??= route.Body is JsonValue ? "text/plain; charset=utf-8" : "application/json";
            await http.Response.WriteAsync(text);
        });
        foreach (var route in mock.Routes)
            if (route.Fault is not (null or "reset" or "hang")) throw new InvalidOperationException($"Unknown mock fault '{route.Fault}'.");
        _servers.Add(app);
        await app.StartAsync(ct);
        return app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
    }

    private async Task CreateDatabase(DatabaseSpec spec, RunContext context, CancellationToken ct)
    {
        string[] Statements(List<string> inline, string? file)
        {
            if (file is null) return [.. inline];
            var full = Path.GetFullPath(Path.Combine(context.ProjectRoot, file));
            if (!Paths.IsInside(context.ProjectRoot, full)) throw new InvalidOperationException($"Database script '{file}' is outside the project.");
            return [.. inline, File.ReadAllText(full)];
        }
        if (spec.Reset is not ("suite" or "test")) throw new InvalidOperationException("database.reset must be 'suite' or 'test'.");
        _database = spec;
        _schema = Statements(spec.Schema, spec.SchemaFile);
        _seed = Statements(spec.Seed, spec.SeedFile);
        if (spec.Provider is "postgres" or "sqlserver")
        {
            _server = await ContainerDatabase.StartAsync(spec, context, ct);
            await _server.ResetAsync(_schema.Concat(_seed), ct);
            Variables[spec.Variable] = _server.Url;
            Variables[spec.Variable + "ConnectionString"] = _server.ConnectionString;
            if (spec.Env is { Length: > 0 }) (Environment[spec.Env], Environment[spec.Env + "_CONNECTION_STRING"]) = (_server.Url, _server.ConnectionString);
            return;
        }
        if (spec.Provider != "sqlite") throw new InvalidOperationException($"Unknown database provider '{spec.Provider}'. Use sqlite, postgres or sqlserver.");
        // Always a new file in the run's scratch space: there is no way to aim this at an existing database.
        _databasePath = Path.Combine(context.WorkDirectory, $"disposable-{Guid.NewGuid():N}.db");
        ResetDatabase();
        Variables[spec.Variable] = _databasePath;
        if (spec.Env is { Length: > 0 }) Environment[spec.Env] = _databasePath;
        context.Log($"Disposable SQLite database: {_databasePath}");
    }

    private SqliteConnection Open()
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = _databasePath, Pooling = false }.ToString());
        connection.Open();
        return connection;
    }

    private void ResetDatabase()
    {
        using var connection = Open();
        void Execute(string sql)
        {
            using var command = connection.CreateCommand();
            command.CommandText = sql;
            command.ExecuteNonQuery();
        }
        var existing = new List<(string Type, string Name)>();
        using (var command = connection.CreateCommand())
        {
            command.CommandText = "select type, name from sqlite_master where name not like 'sqlite_%' and type in ('table','view','trigger')";
            using var reader = command.ExecuteReader();
            while (reader.Read()) existing.Add((reader.GetString(0), reader.GetString(1)));
        }
        Execute("PRAGMA foreign_keys=OFF");
        foreach (var (type, name) in existing.OrderBy(e => e.Type == "table" ? 1 : 0)) Execute($"drop {type} if exists \"{name.Replace("\"", "\"\"")}\"");
        foreach (var statement in _schema.Concat(_seed)) Execute(statement);
    }

    public void BeforeTest()
    {
        foreach (var queue in _calls.Values) queue.Clear();
        if (_database?.Reset != "test") return;
        // Adapters call this between tests without a synchronization context, so blocking cannot deadlock.
        if (_server is not null) _server.ResetAsync(_schema.Concat(_seed), CancellationToken.None).GetAwaiter().GetResult();
        else ResetDatabase();
    }

    public List<string> Verify(IEnumerable<MockCallExpectation> calls, IEnumerable<DatabaseExpectation> data)
    {
        var failures = new List<string>();
        foreach (var expected in calls)
        {
            if (!_calls.TryGetValue(expected.Mock, out var seen)) { failures.Add($"No running mock is called '{expected.Mock}'."); continue; }
            var count = seen.Count(c => (expected.Method is null || c.Method.Equals(expected.Method, StringComparison.OrdinalIgnoreCase)) && (expected.Path is null || c.Path == expected.Path)
                && expected.BodyContains.All(c.Body.Contains) && expected.Headers.All(h => c.Headers.TryGetValue(h.Key, out var v) && v == h.Value));
            if (count != expected.Count) failures.Add($"Mock '{expected.Mock}' received {count} call(s) to {expected.Method} {expected.Path}, expected {expected.Count}.");
        }
        foreach (var expected in data)
        {
            if (_database is null) { failures.Add("A database expectation needs a 'database' block."); break; }
            try
            {
                string? actual;
                if (_server is not null) actual = _server.ScalarAsync(expected.Query, CancellationToken.None).GetAwaiter().GetResult();
                else
                {
                    using var connection = Open();
                    using var command = connection.CreateCommand();
                    command.CommandText = expected.Query;
                    actual = Convert.ToString(command.ExecuteScalar(), CultureInfo.InvariantCulture);
                }
                var wanted = expected.ScalarEquals?.ToString() ?? "";
                if (actual != wanted) failures.Add($"Query '{expected.Query}' returned '{actual}', expected '{wanted}'.");
            }
            catch (Exception e) when (e is SqliteException or InvalidOperationException) { failures.Add($"Query '{expected.Query}' failed: {e.Message}"); }
        }
        return failures;
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var server in _servers)
        {
            // Hanging mock requests must not delay shutdown.
            using var limit = new CancellationTokenSource(TimeSpan.FromMilliseconds(500));
            await server.StopAsync(limit.Token);
            await server.DisposeAsync();
        }
        _servers.Clear();
        if (_server is not null) await _server.DisposeAsync();
        if (_databasePath.Length > 0)
            foreach (var file in new[] { _databasePath, _databasePath + "-wal", _databasePath + "-shm", _databasePath + "-journal" })
                try { File.Delete(file); }
                catch (IOException) { /* a process still holds it; the scratch directory is removed after the run */ }
    }
}
