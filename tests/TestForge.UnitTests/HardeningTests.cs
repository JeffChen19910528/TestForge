using TestForge.Adapters;
using TestForge.Api;
using TestForge.Application;
using TestForge.Execution;
using TestForge.Simulation;
using TestForge.Testing;

namespace TestForge.UnitTests;

public class HardeningTests
{
    private static RunContext Context(string root, bool production) => new()
    {
        ProjectRoot = root, Target = new() { Framework = "api" }, Settings = new(), OutputDirectory = root, WorkDirectory = root,
        Processes = new ProcessRunner(), Log = _ => { }, IsProduction = production
    };

    [Theory]
    [InlineData("amqp://shop:s3cret@broker:5672/", "amqp://shop:********@broker:5672/")]
    [InlineData("postgres://u:p%40ss@db/x and text", "postgres://u:********@db/x and text")]
    [InlineData("see http://localhost:8080/a@b", "see http://localhost:8080/a@b")]
    public void Passwords_in_urls_are_masked(string input, string expected) => Assert.Equal(expected, new SecretMasker([]).Apply(input));

    [Fact]
    public void Peer_owner_is_read_from_the_proc_table()
    {
        using var temp = new TempProject().Write("tcp", """
              sl  local_address rem_address   st tx_queue rx_queue tr tm->when retrnsmt   uid  timeout inode
               0: 0100007F:143C 0100007F:C350 01 00000000:00000000 00:00000000 00000000  1000        0 1
               1: 0100007F:C350 0100007F:143C 01 00000000:00000000 00:00000000 00000000  1001        0 2
            """);
        var table = Path.Combine(temp.Root, "tcp");
        Assert.Equal(1001, LocalPeer.Owner([table], 0xC350, 0x143C));
        Assert.Null(LocalPeer.Owner([table], 1, 2));
    }

    [Fact]
    public void Containment_rejects_siblings_and_traversal()
    {
        var root = Path.Combine(Path.GetTempPath(), "tf-root");
        Assert.True(Paths.IsInside(root, Path.Combine(root, "a", "b")));
        Assert.False(Paths.IsInside(root, root + "-sibling"));
        Assert.False(Paths.IsInside(root, Path.Combine(root, "..", "other")));
        Assert.Equal(OperatingSystem.IsWindows(), Paths.IsInside(root, Path.Combine(root.ToUpperInvariant(), "a")));
    }

    [Fact]
    public async Task Simulations_are_refused_against_production_and_scripts_must_stay_in_the_project()
    {
        using var temp = new TempProject();
        await Assert.ThrowsAsync<InvalidOperationException>(() => Sandbox.StartAsync([new MockSpec { Name = "m" }], null, Context(temp.Root, true), default));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Sandbox.StartAsync(null, new DatabaseSpec(), Context(temp.Root, true), default));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Sandbox.StartAsync(null, new DatabaseSpec { SeedFile = "../outside.sql" }, Context(temp.Root, false), default));
    }

    [Fact]
    public async Task Disposable_database_is_removed_with_its_sandbox()
    {
        using var temp = new TempProject().Write("schema.sql", "create table t(x);");
        string path;
        await using (var sandbox = await Sandbox.StartAsync(null, new DatabaseSpec { SchemaFile = "schema.sql", Seed = ["insert into t values (1)"] }, Context(temp.Root, false), default))
        {
            path = sandbox.Variables["databasePath"];
            Assert.Empty(sandbox.Verify([], [new DatabaseExpectation { Query = "select count(*) from t", ScalarEquals = 1 }]));
            Assert.NotEmpty(sandbox.Verify([], [new DatabaseExpectation { Query = "select count(*) from t", ScalarEquals = 2 }]));
        }
        Assert.False(File.Exists(path));
    }

    [Fact]
    public void Disk_full_errors_are_recognised_and_atomic_writes_leave_nothing_behind()
    {
        var full = new IOException("There is not enough space on the disk.", unchecked((int)0x80070070));
        Assert.True(DiskErrors.IsDiskFull(new InvalidOperationException("wrapped", full)));
        Assert.StartsWith("Not enough disk space", DiskErrors.Describe(full));
        Assert.True(DiskErrors.IsDiskFull(new Microsoft.Data.Sqlite.SqliteException("SQLite Error 13: 'database or disk is full'.", 13)));
        Assert.False(DiskErrors.IsDiskFull(new IOException("other")));
        Assert.Throws<InsufficientDiskSpaceException>(() => DiskErrors.RequireFreeSpace(Path.GetTempPath(), long.MaxValue / 2));

        using var temp = new TempProject().Write("target/keep.txt", "x");
        // The destination is a directory, so the final move fails after the temporary file was written.
        Assert.ThrowsAny<Exception>(() => DiskErrors.WriteAtomically(Path.Combine(temp.Root, "target"), "report"));
        Assert.Empty(Directory.GetFiles(temp.Root, "*.tmp"));
    }
}
