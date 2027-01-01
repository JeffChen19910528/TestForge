using TestForge.Adapters;
using TestForge.Application;

namespace TestForge.Pipelines;

public record HookState(bool Repository, List<string> Installed, List<string> Preserved);

/// <summary>
/// Optional git hooks that make TestForge look at a repository immediately instead of at the next poll.
/// An existing hook is renamed, still runs first, and is put back on removal.
/// </summary>
public class GitHooks(AppPaths paths, IProcessRunner processes)
{
    private static readonly string[] Names = ["post-commit", "post-merge", "post-checkout", "post-rewrite", "pre-push"];
    private const string Signature = "# TestForge managed hook";
    private const string Original = ".testforge-original";

    private async Task<string> Directory_(string project, CancellationToken ct)
    {
        var directory = (await Git.Run(processes, project, ["rev-parse", "--git-path", "hooks"], ct)).Trim();
        var full = Path.GetFullPath(Path.Combine(project, directory));
        // A repository may point its hooks at a shared folder elsewhere on the machine; that is left alone.
        if (!Paths.IsInside(project, full)) throw new InvalidOperationException($"This repository keeps its hooks outside the project ({full}); TestForge will not change them.");
        return full;
    }

    public async Task<HookState> Status(string project, CancellationToken ct)
    {
        try
        {
            var directory = await Directory_(project, ct);
            var installed = Names.Where(n => Ours(Path.Combine(directory, n))).ToList();
            return new(true, installed, installed.Where(n => File.Exists(Path.Combine(directory, n + Original))).ToList());
        }
        catch (InvalidOperationException) { return new(false, [], []); }
    }

    private static bool Ours(string file) => File.Exists(file) && File.ReadAllText(file).Contains(Signature);

    public async Task<HookState> Install(string project, Guid pipeline, CancellationToken ct)
    {
        var directory = await Directory_(project, ct);
        Directory.CreateDirectory(directory);
        // An AppImage runs from a temporary mount; the file the user started is what stays.
        var executable = Environment.GetEnvironmentVariable("APPIMAGE") ?? Environment.ProcessPath ?? "testforge";
        // Run through "dotnet testforge.dll" the process path is the runtime, not TestForge.
        var prefix = Path.GetFileNameWithoutExtension(executable).Equals("dotnet", StringComparison.OrdinalIgnoreCase)
            ? $"{Quote(executable)} {Quote(Path.Combine(AppContext.BaseDirectory, "testforge.dll"))}" : Quote(executable);
        foreach (var name in Names)
        {
            var hook = Path.Combine(directory, name);
            if (File.Exists(hook) && !Ours(hook))
            {
                if (File.Exists(hook + Original)) throw new InvalidOperationException($"{name} and {name}{Original} both exist; resolve this by hand.");
                File.Move(hook, hook + Original);
            }
            var ids = Ids(hook).Append(pipeline.ToString()).Distinct().ToList();
            var script = $"""
                #!/bin/sh
                {Signature}
                # pipelines: {string.Join(' ', ids)}
                input=""
                [ "{name}" = "pre-push" ] && input=$(cat)
                [ "{name}" = "post-rewrite" ] && input=$(cat)
                if [ -x "$0{Original}" ]; then
                  printf '%s\n' "$input" | "$0{Original}" "$@" || exit $?
                fi
                for id in {string.Join(' ', ids)}; do
                  {prefix} pipeline check "$id" --data {Quote(paths.Root)} >/dev/null 2>&1 &
                done
                exit 0

                """.Replace("\r\n", "\n");
            await File.WriteAllTextAsync(hook, script, ct);
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(hook, (UnixFileMode)0b111_101_101);
        }
        return await Status(project, ct);
    }

    public async Task<HookState> Remove(string project, Guid pipeline, CancellationToken ct)
    {
        var directory = await Directory_(project, ct);
        foreach (var name in Names)
        {
            var hook = Path.Combine(directory, name);
            if (!Ours(hook)) continue;
            var remaining = Ids(hook).Where(i => i != pipeline.ToString()).ToList();
            if (remaining.Count > 0)
            {
                var text = File.ReadAllText(hook).Replace($" {pipeline}", "").Replace($"{pipeline} ", "");
                File.WriteAllText(hook, text);
                continue;
            }
            File.Delete(hook);
            if (File.Exists(hook + Original)) File.Move(hook + Original, hook);
        }
        return await Status(project, ct);
    }

    private static IEnumerable<string> Ids(string hook) => !Ours(hook) ? [] :
        File.ReadLines(hook).FirstOrDefault(l => l.StartsWith("# pipelines: "))?[13..].Split(' ', StringSplitOptions.RemoveEmptyEntries) ?? [];

    private static string Quote(string value) => "'" + value.Replace('\\', '/').Replace("'", "'\\''") + "'";
}
