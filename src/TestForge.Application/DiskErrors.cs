namespace TestForge.Application;

public class InsufficientDiskSpaceException(string message) : IOException(message);

public static class DiskErrors
{
    public static bool IsDiskFull(Exception? e)
    {
        for (; e is not null; e = e.InnerException)
        {
            if (e is InsufficientDiskSpaceException) return true;
            // ERROR_HANDLE_DISK_FULL, ERROR_DISK_FULL, and ENOSPC.
            if (e is IOException && (e.HResult is unchecked((int)0x80070027) or unchecked((int)0x80070070) || e.HResult == 28)) return true;
            if (e is System.Data.Common.DbException && (e.Message.Contains("disk is full") || e.Message.Contains("disk I/O error"))) return true;
        }
        return false;
    }

    public static string Describe(Exception e) => IsDiskFull(e)
        ? $"Not enough disk space: {e.GetBaseException().Message} Free some space (testforge cleanup can remove old runs) and try again."
        : e.Message;

    public static void RequireFreeSpace(string directory, long minimumMb)
    {
        if (minimumMb <= 0) return;
        // On Unix the drive containing a path is its mount point, which DriveInfo resolves from the path itself.
        var drive = new DriveInfo(OperatingSystem.IsWindows() ? Path.GetPathRoot(Path.GetFullPath(directory))! : Path.GetFullPath(directory));
        var free = drive.AvailableFreeSpace / 1_048_576;
        if (free < minimumMb)
            throw new InsufficientDiskSpaceException($"Only {free} MB are free where '{directory}' is stored; at least {minimumMb} MB are required (Settings > General).");
    }

    /// <summary>Writes through a temporary file so a failed write never leaves a truncated report behind.</summary>
    public static void WriteAtomically(string path, string content)
    {
        var temporary = path + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp";
        try
        {
            File.WriteAllText(temporary, content);
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            try { File.Delete(temporary); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }
}
