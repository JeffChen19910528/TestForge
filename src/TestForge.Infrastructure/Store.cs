using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using TestForge.Application;

namespace TestForge.Infrastructure;

public class StoreFactory : IStoreFactory
{
    private readonly DbContextOptions<TestForgeDbContext> _options;

    public StoreFactory(AppPaths paths)
    {
        paths.Create();
        var connection = new SqliteConnectionStringBuilder { DataSource = paths.Database, Pooling = false }.ToString();
        _options = new DbContextOptionsBuilder<TestForgeDbContext>().UseSqlite(connection).Options;
        using var db = new TestForgeDbContext(_options);
        db.Database.Migrate();
        db.Database.ExecuteSqlRaw("PRAGMA journal_mode=WAL;");
    }

    public IStore Open() => new Store(new TestForgeDbContext(_options));

    private sealed class Store(TestForgeDbContext db) : IStore
    {
        public IQueryable<T> Query<T>() where T : class => db.Set<T>();
        public void Add<T>(T entity) where T : class => db.Add(entity);
        public void Remove<T>(T entity) where T : class => db.Remove(entity);
        public void Save() => db.SaveChanges();
        public void Dispose() => db.Dispose();
    }
}

/// <summary>DPAPI (current user) on Windows; AES-GCM with an owner-only key file elsewhere.</summary>
public class SecretProtector(AppPaths paths) : ISecretProtector
{
    public string Protect(string plain)
    {
        var data = Encoding.UTF8.GetBytes(plain);
        if (OperatingSystem.IsWindows())
            return Convert.ToBase64String(ProtectedData.Protect(data, null, DataProtectionScope.CurrentUser));
        var nonce = RandomNumberGenerator.GetBytes(12);
        var tag = new byte[16];
        var cipher = new byte[data.Length];
        using var aes = new AesGcm(Key(), 16);
        aes.Encrypt(nonce, data, cipher, tag);
        return Convert.ToBase64String([.. nonce, .. tag, .. cipher]);
    }

    public string Unprotect(string cipher)
    {
        var data = Convert.FromBase64String(cipher);
        try
        {
            if (OperatingSystem.IsWindows())
                return Encoding.UTF8.GetString(ProtectedData.Unprotect(data, null, DataProtectionScope.CurrentUser));
            var plain = new byte[data.Length - 28];
            using var aes = new AesGcm(Key(), 16);
            aes.Decrypt(data.AsSpan(0, 12), data.AsSpan(28), data.AsSpan(12, 16), plain);
            return Encoding.UTF8.GetString(plain);
        }
        catch (CryptographicException)
        {
            throw new InvalidOperationException("A stored secret cannot be decrypted (it was created by another user or machine). Enter it again.");
        }
    }

    private byte[] Key()
    {
        var file = Path.Combine(paths.Root, "secret.key");
        if (!File.Exists(file))
        {
            var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
            if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            using var stream = new FileStream(file, options);
            stream.Write(RandomNumberGenerator.GetBytes(32));
        }
        return File.ReadAllBytes(file);
    }
}

/// <summary>Configuration backup: the database and key file. Artifacts and logs are not included.</summary>
public static class Backup
{
    private static readonly string[] Names = ["testforge.db", "secret.key"];

    public static void Create(AppPaths paths, string destination)
    {
        var temp = Path.Combine(paths.Work, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        try
        {
            // VACUUM INTO gives a consistent copy even while the server is writing.
            using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = paths.Database, Pooling = false }.ToString()))
            {
                connection.Open();
                using var command = connection.CreateCommand();
                command.CommandText = "VACUUM INTO $file";
                command.Parameters.AddWithValue("$file", Path.Combine(temp, "testforge.db"));
                command.ExecuteNonQuery();
            }
            var key = Path.Combine(paths.Root, "secret.key");
            if (File.Exists(key)) File.Copy(key, Path.Combine(temp, "secret.key"));
            ZipFile.CreateFromDirectory(temp, destination);
        }
        finally { Directory.Delete(temp, true); }
    }

    public static void Restore(AppPaths paths, string source)
    {
        paths.Create();
        using var zip = ZipFile.OpenRead(source);
        if (zip.GetEntry("testforge.db") is null) throw new InvalidDataException("Not a TestForge backup.");
        if (File.Exists(paths.Database)) File.Copy(paths.Database, paths.Database + ".before-restore", true);
        foreach (var suffix in new[] { "-wal", "-shm" }) File.Delete(paths.Database + suffix);
        // Only the known names are extracted, so a crafted archive cannot write elsewhere.
        foreach (var name in Names) zip.GetEntry(name)?.ExtractToFile(Path.Combine(paths.Root, name), true);
    }
}
