using System.Text;

namespace TestForge.Application;

public record LogChunk(long Offset, string Text);

public static class LogTail
{
    /// <summary>Reads a growing log from an offset; a first read returns only the tail of a very large log.</summary>
    public static LogChunk Read(string file, long? offset)
    {
        if (!File.Exists(file)) return new(0, "");
        using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        var start = Math.Clamp(offset ?? Math.Max(0, stream.Length - 500_000), 0, stream.Length);
        stream.Position = start;
        var buffer = new byte[Math.Min(500_000, stream.Length - start)];
        var read = stream.ReadAtLeast(buffer, buffer.Length, false);
        // Stop at a line break so that a multi-byte character is never split between polls.
        var end = read == 0 ? 0 : Array.LastIndexOf(buffer, (byte)'\n', read - 1, read) + 1;
        return new(start + end, Encoding.UTF8.GetString(buffer, 0, end));
    }
}
