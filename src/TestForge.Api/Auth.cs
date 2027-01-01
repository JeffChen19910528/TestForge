using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using TestForge.Application;

namespace TestForge.Api;

/// <summary>
/// Local API authentication. The master token is stored encrypted for the current user (DPAPI on Windows, an
/// owner-only key on Linux), so other accounts on the machine cannot read it. Browsers receive signed session
/// tokens, never the master token.
/// </summary>
public class LocalAuth(AppPaths paths, ISecretProtector protector)
{
    private readonly Lock _sync = new();
    private readonly ConcurrentDictionary<string, bool> _usedCodes = new();
    private string TokenFile => Path.Combine(paths.Root, "auth.token");

    public string MasterToken
    {
        get
        {
            lock (_sync)
            {
                paths.Create();
                if (File.Exists(TokenFile))
                {
                    try { return protector.Unprotect(File.ReadAllText(TokenFile).Trim()); }
                    catch (Exception e) when (e is InvalidOperationException or FormatException) { /* another user's or a damaged file: replaced below */ }
                }
                return Write();
            }
        }
    }

    /// <summary>Invalidates the token and every browser session.</summary>
    public string Rotate() { lock (_sync) return Write(); }

    private string Write()
    {
        var token = Base64Url(RandomNumberGenerator.GetBytes(32));
        var options = new FileStreamOptions { Mode = FileMode.Create, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        using (var writer = new StreamWriter(new FileStream(TokenFile, options))) writer.Write(protector.Protect(token));
        return token;
    }

    /// <summary>A code that can be exchanged once, within two minutes, for a session. Safe to put in a URL.</summary>
    public string CreateLoginCode() => Sign("login", DateTimeOffset.UtcNow.AddMinutes(2));

    public string? ExchangeForSession(string presented)
    {
        var valid = Matches(presented, MasterToken) || (Verify("login", presented) && _usedCodes.TryAdd(presented, true));
        return valid ? Sign("session", DateTimeOffset.UtcNow.AddDays(30)) : null;
    }

    public bool IsAuthorized(string? header) =>
        header is not null && header.StartsWith("Bearer ", StringComparison.Ordinal) &&
        (header[7..] is var token && (Verify("session", token) || Matches(token, MasterToken)));

    public static bool Matches(string a, string b) =>
        CryptographicOperations.FixedTimeEquals(SHA256.HashData(Encoding.UTF8.GetBytes(a)), SHA256.HashData(Encoding.UTF8.GetBytes(b)));

    private string Sign(string purpose, DateTimeOffset expires)
    {
        var body = $"{purpose}.{expires.ToUnixTimeSeconds()}.{Base64Url(RandomNumberGenerator.GetBytes(9))}";
        return body + "." + Mac(body);
    }

    private bool Verify(string purpose, string token)
    {
        var cut = token.LastIndexOf('.');
        if (cut < 0) return false;
        var body = token[..cut];
        var parts = body.Split('.');
        return parts.Length == 3 && parts[0] == purpose && long.TryParse(parts[1], out var expires)
            && expires > DateTimeOffset.UtcNow.ToUnixTimeSeconds() && Matches(token[(cut + 1)..], Mac(body));
    }

    private string Mac(string body) => Base64Url(HMACSHA256.HashData(Encoding.UTF8.GetBytes(MasterToken), Encoding.UTF8.GetBytes(body)));

    private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
