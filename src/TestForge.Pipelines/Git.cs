using System.Text.RegularExpressions;
using TestForge.Adapters;

namespace TestForge.Pipelines;

/// <summary>The few git commands TestForge needs. Arguments are passed as a list; no shell is involved.</summary>
public static partial class Git
{
    [GeneratedRegex("^[0-9a-fA-F]{7,64}$")] private static partial Regex CommitRule();
    public static bool IsCommitId(string text) => CommitRule().IsMatch(text);

    public static async Task<string> Run(IProcessRunner processes, string directory, IReadOnlyList<string> args, CancellationToken ct)
    {
        var r = await processes.RunAsync(new ProcessSpec("git", args, directory) { Timeout = TimeSpan.FromMinutes(5) }, ct);
        ct.ThrowIfCancellationRequested();
        return r.Started && r.ExitCode == 0 ? r.StdOut
            : throw new InvalidOperationException($"git {args[0]} failed: {r.StartError ?? r.StdErr.Trim()}");
    }

    public static async Task<(string Commit, string? Branch)?> Head(IProcessRunner processes, string directory, CancellationToken ct)
    {
        if (!Directory.Exists(Path.Combine(directory, ".git")) && !File.Exists(Path.Combine(directory, ".git"))) return null;
        try
        {
            var commit = (await Run(processes, directory, ["rev-parse", "--verify", "HEAD"], ct)).Trim();
            var branch = (await Run(processes, directory, ["rev-parse", "--abbrev-ref", "HEAD"], ct)).Trim();
            return (commit, branch == "HEAD" ? null : branch);
        }
        catch (InvalidOperationException) { return null; }
    }

    /// <summary>Local and remote-tracking branches with their commits.</summary>
    public static async Task<Dictionary<string, string>> Refs(IProcessRunner processes, string directory, CancellationToken ct) =>
        (await Run(processes, directory, ["for-each-ref", "--format=%(refname) %(objectname)", "refs/heads", "refs/remotes"], ct))
        .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Select(l => l.Split(' ')).Where(p => p.Length == 2 && !p[0].EndsWith("/HEAD")).ToDictionary(p => p[0], p => p[1]);
}
