using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Logging;
using TestForge.Adapters;
using TestForge.Application;
using TestForge.Domain;

namespace TestForge.Pipelines;

/// <summary>
/// Evaluates git, file and schedule triggers by looking at the current state and comparing it with what was
/// seen last, which is stored. The first look only records, and one change is queued once whether a poll or a
/// git hook notices it.
/// </summary>
public class TriggerService(IStoreFactory stores, ProjectService projects, PipelineService pipelines, IProcessRunner processes,
    ISecretProtector protector, AppPaths paths, ILogger<TriggerService> logger)
{
    public async Task CheckAllAsync(CancellationToken ct, DateTimeOffset? now = null)
    {
        List<Guid> ids;
        using (var store = stores.Open()) ids = store.Query<Pipeline>().Where(p => p.Enabled).Select(p => p.Id).ToList();
        foreach (var id in ids)
        {
            try { await CheckAsync(id, ct, now); }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                logger.LogWarning("Triggers of pipeline {Id} could not be checked: {Reason}", id, e.Message);
            }
        }
    }

    public async Task<List<PipelineExecution>> CheckAsync(Guid pipelineId, CancellationToken ct, DateTimeOffset? now = null)
    {
        var queued = new List<PipelineExecution>();
        var time = now ?? DateTimeOffset.UtcNow;
        using var @lock = paths.TryLock(pipelineId);
        if (@lock is null) return queued;
        var pipeline = pipelines.Get(pipelineId);
        var project = projects.Get(pipeline.ProjectId);
        if (!pipeline.Enabled || !project.Trusted) return queued;
        var triggers = PipelineParser.Parse(pipeline.Yaml).Triggers;

        using var store = stores.Open();
        var state = store.Query<PipelineTriggerState>().FirstOrDefault(s => s.Id == pipelineId);
        if (state is null) store.Add(state = new PipelineTriggerState { Id = pipelineId });
        var events = new List<RunPipeline>();

        if ((triggers.Commit ?? triggers.Branch ?? triggers.Push) is not null && await Git.Head(processes, project.RootPath, ct) is not null)
        {
            var refs = await Git.Refs(processes, project.RootPath, ct);
            // "Seen" is recorded even for an empty repository, so that the first commit counts as new.
            if (state.Refs.Count > 0)
                foreach (var (name, commit) in refs)
                {
                    var remote = name.StartsWith("refs/remotes/");
                    var branch = name[(remote ? "refs/remotes/" : "refs/heads/").Length..];
                    var shortName = remote ? branch[(branch.IndexOf('/') + 1)..] : branch;
                    var known = state.Refs.TryGetValue(name, out var previous);
                    if (known && previous == commit) continue;
                    var (trigger, kind) = remote ? (triggers.Push, "push") : known ? (triggers.Commit, "commit") : (triggers.Branch, "branch");
                    if (trigger is null || (trigger.Branches.Count > 0 && !trigger.Branches.Any(p => Glob.Matches(p, shortName)))) continue;
                    events.Add(new RunPipeline(null, kind, shortName, commit));
                }
            state.Refs = new(refs) { ["."] = "seen" };
        }
        else state.Refs = [];

        if (triggers.Files is { } files)
        {
            var fingerprint = Fingerprint(project.RootPath, files.Paths, ct);
            if (state.Files.Length == 0) state.Files = fingerprint;
            else if (state.Files != fingerprint) (state.Files, state.FilesChangedAt) = (fingerprint, time);
            // Waits until the files have been quiet, so that saving several files starts one run.
            else if (state.FilesChangedAt is { } changed && time - changed >= TimeSpan.FromSeconds(files.DebounceSeconds))
            {
                state.FilesChangedAt = null;
                events.Add(new RunPipeline(null, "files"));
            }
        }
        else (state.Files, state.FilesChangedAt) = ("", null);

        var next = new Dictionary<string, long>();
        foreach (var schedule in triggers.Schedule)
        {
            var key = schedule.Cron ?? $"every:{schedule.EveryMinutes}";
            DateTimeOffset? Following() => schedule.EveryMinutes is { } minutes ? time.AddMinutes(minutes)
                : CronSchedule.TryParse(schedule.Cron!, out var cron) ? cron.Next(time) : null;
            if (state.NextRuns.TryGetValue(key, out var due) && due > time.UtcTicks) next[key] = due;
            else
            {
                // Runs missed while TestForge was not running are made up once, not once per missed time.
                if (state.NextRuns.ContainsKey(key)) events.Add(new RunPipeline(null, "schedule"));
                if (Following() is { } following) next[key] = following.UtcTicks;
            }
        }
        state.NextRuns = next;

        var waiting = store.Query<PipelineExecution>().Where(e => e.PipelineId == pipelineId && e.State == PipelineState.Queued).ToList();
        store.Save();
        foreach (var request in events)
        {
            if (waiting.Any(w => w.Commit == request.Commit && w.Branch == request.Branch)) continue;
            var execution = pipelines.Queue(pipelineId, request);
            waiting.Add(execution);
            queued.Add(execution);
        }
        return queued;
    }

    private static string Fingerprint(string root, List<string> patterns, CancellationToken ct)
    {
        var expressions = patterns.Select(Glob.ToRegex).ToList();
        var text = new StringBuilder();
        var count = 0;
        var pending = new Stack<DirectoryInfo>([new DirectoryInfo(root)]);
        while (pending.TryPop(out var directory))
        {
            ct.ThrowIfCancellationRequested();
            foreach (var entry in directory.EnumerateFileSystemInfos().OrderBy(e => e.Name, StringComparer.Ordinal))
            {
                if (entry.LinkTarget is not null) continue;
                if (entry is DirectoryInfo child)
                {
                    if (child.Name is not (".git" or "node_modules" or "bin" or "obj" or ".venv" or "venv" or "__pycache__" or "TestResults" or "dist")) pending.Push(child);
                }
                else if (expressions.Any(r => r.IsMatch(Path.GetRelativePath(root, entry.FullName).Replace('\\', '/'))))
                {
                    var file = (FileInfo)entry;
                    text.Append(file.FullName).Append('|').Append(file.LastWriteTimeUtc.Ticks).Append('|').Append(file.Length).Append('\n');
                    if (++count > 20_000) throw new InvalidOperationException("The file trigger matches more than 20000 files; narrow its patterns.");
                }
            }
        }
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())));
    }

    /// <summary>What the triggers of a pipeline last saw; null until they were first looked at.</summary>
    public PipelineTriggerState? State(Guid pipelineId)
    {
        using var store = stores.Open();
        return store.Query<PipelineTriggerState>().FirstOrDefault(s => s.Id == pipelineId);
    }

    /// <summary>The secret a local webhook call must present; created on first use.</summary>
    public string WebhookSecret(Guid pipelineId, bool rotate = false)
    {
        pipelines.Get(pipelineId);
        using var store = stores.Open();
        var state = store.Query<PipelineTriggerState>().FirstOrDefault(s => s.Id == pipelineId);
        if (state is null) store.Add(state = new PipelineTriggerState { Id = pipelineId });
        if (rotate || state.WebhookSecret is null)
        {
            state.WebhookSecret = protector.Protect(Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(24)));
            store.Save();
        }
        return protector.Unprotect(state.WebhookSecret);
    }

    public PipelineExecution Webhook(Guid pipelineId, string? secret)
    {
        using (var store = stores.Open())
        {
            var state = store.Query<PipelineTriggerState>().FirstOrDefault(s => s.Id == pipelineId);
            var pipeline = store.Query<Pipeline>().FirstOrDefault(p => p.Id == pipelineId);
            // The same answer for every reason, so that a caller without the secret learns nothing.
            if (secret is null || state?.WebhookSecret is null || pipeline is null || !PipelineParser.Parse(pipeline.Yaml).Triggers.Webhook
                || !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes(protector.Unprotect(state.WebhookSecret))))
                throw new UnauthorizedAccessException("Unknown webhook.");
        }
        return pipelines.Queue(pipelineId, new RunPipeline(null, "webhook"));
    }
}
