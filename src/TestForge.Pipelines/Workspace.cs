using TestForge.Adapters;

namespace TestForge.Pipelines;

/// <summary>The copy of a project that a pipeline run builds in, so the user's tree is never written to.</summary>
public static class Workspace
{
    private static readonly string[] Ignored = [".git", ".vs", "TestResults", "__pycache__", ".pytest_cache"];

    public static void Copy(string source, string destination, CancellationToken ct)
    {
        var root = Path.GetFullPath(source);
        Walk(new DirectoryInfo(root), destination);

        void Walk(DirectoryInfo from, string to)
        {
            ct.ThrowIfCancellationRequested();
            Directory.CreateDirectory(to);
            // bin and obj are build output only beside a .NET project; elsewhere they may be source.
            var dotnet = from.EnumerateFiles("*.*proj").Any();
            foreach (var entry in from.EnumerateFileSystemInfos())
            {
                var target = Path.Combine(to, entry.Name);
                if (entry.LinkTarget is { } link)
                {
                    // Relative links inside the project (node_modules/.bin) are recreated; others are left out.
                    if (!Path.IsPathRooted(link) && Path.GetFullPath(Path.Combine(from.FullName, link)).StartsWith(root + Path.DirectorySeparatorChar, Paths.Comparison) && !OperatingSystem.IsWindows())
                        File.CreateSymbolicLink(target, link);
                }
                else if (entry is DirectoryInfo directory)
                {
                    if (Ignored.Contains(entry.Name) || (dotnet && entry.Name is "bin" or "obj")) continue;
                    Walk(directory, target);
                }
                else ((FileInfo)entry).CopyTo(target, true);
            }
        }
    }

    /// <summary>Files below a directory, without following links.</summary>
    public static IEnumerable<FileInfo> Files(string directory) => !Directory.Exists(directory) ? [] :
        new DirectoryInfo(directory).EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = true });

    public static void Delete(string path)
    {
        var directory = new DirectoryInfo(path);
        if (!directory.Exists) return;
        if (directory.LinkTarget is null)
        {
            foreach (var child in directory.EnumerateDirectories()) Delete(child.FullName);
            foreach (var file in directory.EnumerateFiles())
            {
                if (file.LinkTarget is null && file.IsReadOnly) file.IsReadOnly = false;
                file.Delete();
            }
        }
        directory.Delete();
    }
}
