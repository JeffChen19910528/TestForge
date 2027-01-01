using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using TestForge.Adapters;

namespace TestForge.Simulation;

/// <summary>
/// A PostgreSQL or SQL Server that TestForge starts in its own Docker container for one suite and removes
/// afterwards. There is deliberately no way to point it at an existing server, so that resetting and
/// cleaning up can never touch real data. SQL runs through the client tools inside the container.
/// </summary>
public sealed partial class ContainerDatabase : IAsyncDisposable
{
    private const string Label = "testforge.disposable";
    private readonly RunContext _context;
    private readonly bool _postgres;
    private readonly string _container = "testforge-db-" + Guid.NewGuid().ToString("N")[..12];
    private readonly string _password = "Tf1!" + Convert.ToHexString(RandomNumberGenerator.GetBytes(12));
    private bool _started;

    [GeneratedRegex(@"^[a-z0-9][a-z0-9_./:-]{0,200}$")] private static partial Regex ImageRule();

    private ContainerDatabase(RunContext context, bool postgres) => (_context, _postgres) = (context, postgres);

    public int Port { get; private set; }
    public string ConnectionString => _postgres
        ? $"Host=127.0.0.1;Port={Port};Database=testforge;Username=postgres;Password={_password}"
        : $"Server=127.0.0.1,{Port};Database=testforge;User Id=sa;Password={_password};TrustServerCertificate=True";
    public string Url => _postgres ? $"postgresql://postgres:{_password}@127.0.0.1:{Port}/testforge" : $"sqlserver://sa:{_password}@127.0.0.1:{Port}/testforge";

    public static async Task<ContainerDatabase> StartAsync(DatabaseSpec spec, RunContext context, CancellationToken ct)
    {
        var postgres = spec.Provider == "postgres";
        if (!postgres && !spec.AcceptEula)
            throw new InvalidOperationException("SQL Server needs \"acceptEula\": true in the database block: read and accept Microsoft's licence terms first.");
        var image = spec.Image ?? (postgres ? "postgres:17-alpine" : "mcr.microsoft.com/mssql/server:2022-latest");
        if (!ImageRule().IsMatch(image)) throw new InvalidOperationException($"'{image}' is not a valid image name.");
        var database = new ContainerDatabase(context, postgres);
        try
        {
            await database.RemoveAbandoned(ct);
            await database.Start(image, ct);
            return database;
        }
        catch
        {
            await database.DisposeAsync();
            throw;
        }
    }

    private async Task<ProcessResult> Docker(IReadOnlyList<string> args, CancellationToken ct, Dictionary<string, string>? env = null, int seconds = 120)
    {
        var r = await _context.Processes.RunAsync(new ProcessSpec("docker", args, _context.WorkDirectory)
        {
            Timeout = TimeSpan.FromSeconds(seconds), Environment = env ?? []
        }, ct);
        ct.ThrowIfCancellationRequested();
        return r.Started ? r : throw new InvalidOperationException($"Docker is required for a {(_postgres ? "PostgreSQL" : "SQL Server")} database but could not be started: {r.StartError}");
    }

    /// <summary>Removes containers left behind by a TestForge process that no longer exists.</summary>
    private async Task RemoveAbandoned(CancellationToken ct)
    {
        var list = await Docker(["ps", "-a", "--filter", $"label={Label}", "--format", "{{.ID}} {{.Label \"" + Label + "\"}}"], ct);
        foreach (var parts in list.StdOut.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(l => l.Split(' ')))
        {
            if (parts.Length != 2 || !parts[1].StartsWith(Environment.MachineName + ":") || !int.TryParse(parts[1].Split(':')[1], out var owner)) continue;
            try { using var process = System.Diagnostics.Process.GetProcessById(owner); }
            catch (ArgumentException) { await Docker(["rm", "-f", "-v", parts[0]], ct); }
        }
    }

    private async Task Start(string image, CancellationToken ct)
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        Port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();

        // The password travels in the environment of the docker client, not on its command line.
        var env = _postgres ? new Dictionary<string, string> { ["POSTGRES_PASSWORD"] = _password, ["POSTGRES_DB"] = "testforge" }
            : new Dictionary<string, string> { ["MSSQL_SA_PASSWORD"] = _password, ["ACCEPT_EULA"] = "Y" };
        _context.Log($"Starting a disposable {(_postgres ? "PostgreSQL" : "SQL Server")} container from {image}...");
        var run = await Docker(["run", "-d", "--name", _container, "--label", $"{Label}={Environment.MachineName}:{Environment.ProcessId}",
            "-p", $"127.0.0.1:{Port}:{(_postgres ? 5432 : 1433)}", .. env.Keys.SelectMany(k => new[] { "-e", k }), image], ct, env, 900);
        if (run.ExitCode != 0) throw new InvalidOperationException("The database container could not be started: " + run.StdErr.Trim());
        _started = true;

        var deadline = DateTime.UtcNow.AddSeconds(120);
        while (true)
        {
            // PostgreSQL listens on TCP only once its initialisation has finished.
            var ready = _postgres
                ? await Docker(["exec", _container, "pg_isready", "-h", "127.0.0.1", "-U", "postgres", "-d", "testforge"], ct)
                : await SqlServer(["-Q", "SELECT 1"], "master", ct);
            if (ready.ExitCode == 0) break;
            if (DateTime.UtcNow > deadline) throw new InvalidOperationException("The database did not become ready within 120 s: " + (ready.StdOut + ready.StdErr).Trim());
            await Task.Delay(1000, ct);
        }
        _context.Log($"Disposable database ready on 127.0.0.1:{Port}.");
    }

    private Task<ProcessResult> SqlServer(string[] args, string database, CancellationToken ct) =>
        // The password is read from the container's own environment.
        Docker(["exec", _container, "sh", "-c", "SQLCMDPASSWORD=\"$MSSQL_SA_PASSWORD\" exec /opt/mssql-tools18/bin/sqlcmd -C -b -S localhost -U sa -d \"$0\" \"$@\"", database, .. args], ct);

    private async Task Execute(string sql, string database, CancellationToken ct)
    {
        var file = Path.Combine(_context.WorkDirectory, $"sql-{Guid.NewGuid():N}.sql");
        await File.WriteAllTextAsync(file, sql, ct);
        try
        {
            var copy = await Docker(["cp", file, $"{_container}:/tmp/testforge.sql"], ct);
            if (copy.ExitCode != 0) throw new InvalidOperationException(copy.StdErr.Trim());
            var r = _postgres
                ? await Docker(["exec", _container, "psql", "-h", "127.0.0.1", "-U", "postgres", "-d", database, "-v", "ON_ERROR_STOP=1", "-q", "-f", "/tmp/testforge.sql"], ct)
                : await SqlServer(["-i", "/tmp/testforge.sql"], database, ct);
            if (r.ExitCode != 0) throw new InvalidOperationException("SQL failed: " + (r.StdErr + r.StdOut).Trim());
        }
        finally { File.Delete(file); }
    }

    /// <summary>Drops and recreates the database, then applies the schema and the seed data.</summary>
    public async Task ResetAsync(IEnumerable<string> statements, CancellationToken ct)
    {
        var system = _postgres ? "postgres" : "master";
        await Execute(_postgres ? "DROP DATABASE IF EXISTS testforge WITH (FORCE);\nCREATE DATABASE testforge;"
            : "IF DB_ID('testforge') IS NOT NULL BEGIN ALTER DATABASE testforge SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE testforge; END\nGO\nCREATE DATABASE testforge;", system, ct);
        var script = string.Join(_postgres ? ";\n" : "\nGO\n", statements.Select(s => s.TrimEnd().TrimEnd(';')));
        if (script.Length > 0) await Execute(script + (_postgres ? ";" : ""), "testforge", ct);
    }

    /// <summary>The first column of the first row, as text; empty when there is no row.</summary>
    public async Task<string> ScalarAsync(string query, CancellationToken ct)
    {
        var r = _postgres
            ? await Docker(["exec", _container, "psql", "-h", "127.0.0.1", "-U", "postgres", "-d", "testforge", "-v", "ON_ERROR_STOP=1", "-tAc", query], ct)
            : await SqlServer(["-h", "-1", "-W", "-Q", "SET NOCOUNT ON; " + query], "testforge", ct);
        if (r.ExitCode != 0) throw new InvalidOperationException((r.StdErr + r.StdOut).Trim());
        return r.StdOut.Split('\n').Select(l => l.TrimEnd('\r')).FirstOrDefault() ?? "";
    }

    public async ValueTask DisposeAsync()
    {
        // Also when cancelled: the container must not outlive the run.
        if (!_started && Port == 0) return;
        try { await Docker(["rm", "-f", "-v", _container], CancellationToken.None); }
        catch (InvalidOperationException) { }
    }
}
