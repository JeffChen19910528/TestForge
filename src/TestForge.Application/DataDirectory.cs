using TestForge.Adapters;

namespace TestForge.Application;

/// <summary>File system operations on TestForge's own data directory.</summary>
public static class DataDirectory
{
    public static string[] Entries(string directory, bool directories) =>
        !Directory.Exists(directory) ? [] : directories ? Directory.GetDirectories(directory) : Directory.GetFiles(directory);

    public static long Size(string path)
    {
        if (File.Exists(path)) return new FileInfo(path).Length;
        if (!Directory.Exists(path)) return 0;
        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
        return new DirectoryInfo(path).EnumerateFiles("*", options).Sum(f => f.Length);
    }

    public static void Delete(AppPaths paths, string path)
    {
        // A second line of defence: nothing outside the data directory is ever removed.
        if (!Paths.IsInside(paths.Root, path)) throw new IOException($"Refusing to delete outside the data directory: {path}");
        if (Directory.Exists(path)) DeleteTree(new DirectoryInfo(path));
        else if (File.Exists(path)) File.Delete(path);
    }

    /// <summary>
    /// Removes links (including Windows junctions, which the recursive framework delete fails on) without entering them.
    /// </summary>
    private static void DeleteTree(DirectoryInfo directory)
    {
        if (!directory.Attributes.HasFlag(FileAttributes.ReparsePoint))
        {
            foreach (var child in directory.EnumerateDirectories()) DeleteTree(child);
            foreach (var file in directory.EnumerateFiles()) file.Delete();
        }
        directory.Delete();
    }
}
