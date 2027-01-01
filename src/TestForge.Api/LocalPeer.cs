using System.Runtime.InteropServices;

namespace TestForge.Api;

/// <summary>Finds which Linux user owns the client side of a loopback connection, from /proc/net/tcp.</summary>
public static class LocalPeer
{
    public static bool IsAllowed(int serverPort, int clientPort)
    {
        var owner = Owner(["/proc/net/tcp", "/proc/net/tcp6"], clientPort, serverPort);
        // Unknown owners (no /proc, or a forwarded connection) are left to the other checks.
        return owner is null or 0 || owner == (int)geteuid();
    }

    public static int? Owner(IEnumerable<string> tables, int localPort, int remotePort)
    {
        var local = ":" + localPort.ToString("X4");
        var remote = ":" + remotePort.ToString("X4");
        foreach (var table in tables.Where(File.Exists))
            foreach (var line in File.ReadLines(table).Skip(1))
            {
                var f = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (f.Length > 7 && f[1].EndsWith(local) && f[2].EndsWith(remote) && int.TryParse(f[7], out var uid)) return uid;
            }
        return null;
    }

    [DllImport("libc")] private static extern uint geteuid();
}
