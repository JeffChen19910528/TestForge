using TestForge.Application;
using TestForge.Domain;

namespace TestForge.Pipelines;

public record RunPipeline(Dictionary<string, string>? Parameters = null, string Trigger = "manual", string? Branch = null, string? Commit = null);

public class PipelineService(IStoreFactory stores, ProjectService projects, AppPaths paths)
{
    private static readonly Lock Numbering = new();

    public static bool IsFinished(PipelineState state) => state is not (PipelineState.Queued or PipelineState.Starting or PipelineState.Running);

    public Pipeline Get(Guid id)
    {
        using var store = stores.Open();
        return store.Require<Pipeline>(p => p.Id == id, "Pipeline not found.");
    }

    public Pipeline Find(string reference)
    {
        using var store = stores.Open();
        var all = store.Query<Pipeline>().ToList();
        var matches = all.Where(p => p.Id.ToString() == reference || p.Name.Equals(reference, StringComparison.OrdinalIgnoreCase)).ToList();
        return matches.Count == 1 ? matches[0] : throw new KeyNotFoundException(matches.Count == 0 ? $"No pipeline matches '{reference}'." : $"'{reference}' matches several pipelines; use the id.");
    }

    public Pipeline Save(Guid? id, Guid projectId, string yaml, bool? enabled = null)
    {
        projects.Get(projectId);
        var definition = PipelineParser.Parse(yaml);
        using var store = stores.Open();
        var pipeline = id is null ? new Pipeline { ProjectId = projectId } : store.Require<Pipeline>(p => p.Id == id, "Pipeline not found.");
        if (store.Query<Pipeline>().Where(p => p.ProjectId == pipeline.ProjectId && p.Id != pipeline.Id).ToList()
            .Any(p => p.Name.Equals(definition.Name, StringComparison.OrdinalIgnoreCase)))
            throw new ArgumentException("This project already has a pipeline with that name.");
        if (id is null) store.Add(pipeline);
        (pipeline.Name, pipeline.Yaml, pipeline.UpdatedAt) = (definition.Name, yaml, DateTimeOffset.UtcNow);
        pipeline.Enabled = enabled ?? pipeline.Enabled;
        store.Save();
        return pipeline;
    }

    public void SetEnabled(Guid id, bool enabled)
    {
        using var store = stores.Open();
        var pipeline = store.Require<Pipeline>(p => p.Id == id, "Pipeline not found.");
        pipeline.Enabled = enabled;
        store.Save();
    }

    public Pipeline Duplicate(Guid id)
    {
        var source = Get(id);
        var definition = PipelineParser.Parse(source.Yaml);
        using var store = stores.Open();
        var taken = store.Query<Pipeline>().Where(p => p.ProjectId == source.ProjectId).ToList().Select(p => p.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var name = $"{definition.Name} copy";
        for (var i = 2; taken.Contains(name); i++) name = $"{definition.Name} copy {i}";
        definition.Name = name;
        // A copy must not start running on its own.
        return Save(null, source.ProjectId, PipelineParser.Serialize(definition), enabled: false);
    }

    public void Delete(Guid id)
    {
        var pipeline = Get(id);
        List<Guid> executions;
        using (var store = stores.Open())
        {
            var runs = store.Query<PipelineExecution>().Where(e => e.PipelineId == id).ToList();
            if (runs.Any(r => !IsFinished(r.State))) throw new InvalidOperationException("The pipeline has unfinished runs; cancel them first.");
            executions = runs.Select(r => r.Id).ToList();
            var jobs = store.Query<JobExecution>().Where(j => executions.Contains(j.ExecutionId)).ToList();
            foreach (var job in jobs) { DeleteQuietly(paths.JobLog(job.Id)); store.Remove(job); }
            foreach (var a in store.Query<PipelineArtifact>().Where(a => a.PipelineId == id).ToList()) store.Remove(a);
            foreach (var run in runs) store.Remove(run);
            foreach (var t in store.Query<PipelineTriggerState>().Where(t => t.Id == id).ToList()) store.Remove(t);
            store.Remove(store.Query<Pipeline>().First(p => p.Id == pipeline.Id));
            store.Save();
        }
        foreach (var execution in executions) DeleteQuietly(paths.PipelineArtifactDirectory(execution));
    }

    /// <param name="beforeSave">Called with the new execution id before it becomes visible to the queue.</param>
    public PipelineExecution Queue(Guid pipelineId, RunPipeline request, Action<Guid>? beforeSave = null)
    {
        var pipeline = Get(pipelineId);
        var project = projects.Get(pipeline.ProjectId);
        if (!project.Trusted)
            throw new InvalidOperationException("A pipeline executes commands and code from this project. Mark the project as trusted first if you trust its source.");
        if (!pipeline.Enabled) throw new InvalidOperationException("The pipeline is disabled.");
        var definition = PipelineParser.Parse(pipeline.Yaml);
        if (request.Trigger == "manual" && !definition.Triggers.Manual) throw new InvalidOperationException("This pipeline does not allow manual runs.");

        var parameters = definition.Parameters.ToDictionary(p => p.Name, p => p.Default);
        foreach (var (key, value) in request.Parameters ?? [])
        {
            // confirmDeploy is how a person confirms a production deployment for one run.
            if (!parameters.ContainsKey(key) && key != "confirmDeploy") throw new ArgumentException($"The pipeline has no parameter '{key}'.");
            if (value.Length > 4000) throw new ArgumentException($"Parameter '{key}' is too long.");
            parameters[key] = value;
        }
        if (definition.Parameters.FirstOrDefault(p => p.Required && string.IsNullOrEmpty(parameters[p.Name])) is { } missing)
            throw new ArgumentException($"Parameter '{missing.Name}' is required.");

        lock (Numbering)
        {
            using var store = stores.Open();
            var number = (store.Query<PipelineExecution>().Where(e => e.PipelineId == pipelineId).Max(e => (int?)e.Number) ?? 0) + 1;
            var execution = new PipelineExecution
            {
                PipelineId = pipelineId, ProjectId = pipeline.ProjectId, Number = number, Trigger = request.Trigger, Parameters = parameters,
                Branch = request.Branch, Commit = request.Commit, Definition = pipeline.Yaml,
                Version = (definition.ReleaseVersion ?? "0.0.{{number}}").Replace("{{number}}", number.ToString())
            };
            beforeSave?.Invoke(execution.Id);
            store.Add(execution);
            foreach (var node in PipelineParser.Graph(definition))
                store.Add(new JobExecution
                {
                    ExecutionId = execution.Id, Stage = node.Stage.Name, Name = node.Job.Name, Type = node.Job.Type,
                    Order = node.Order, Needs = node.Needs, AllowedFailure = node.Job.ContinueOnError
                });
            store.Save();
            return execution;
        }
    }

    /// <summary>Works from any process: the process running the execution watches the flag.</summary>
    public bool Cancel(Guid executionId)
    {
        using var store = stores.Open();
        var execution = store.Require<PipelineExecution>(e => e.Id == executionId, "Execution not found.");
        if (IsFinished(execution.State)) return false;
        execution.CancelRequested = true;
        using (var free = paths.TryLock(executionId))
            if (free is not null)
            {
                Finish(store, execution, PipelineState.Cancelled, execution.State == PipelineState.Queued ? null : "Cancelled.");
            }
        store.Save();
        return true;
    }

    /// <summary>A pinned run is never removed by cleanup.</summary>
    public PipelineExecution Pin(Guid executionId, bool pinned)
    {
        using var store = stores.Open();
        var execution = store.Require<PipelineExecution>(e => e.Id == executionId, "Execution not found.");
        execution.Pinned = pinned;
        store.Save();
        return execution;
    }

    /// <summary>Runs that were executing when TestForge stopped are marked Interrupted, never successful.</summary>
    public void Recover()
    {
        using var store = stores.Open();
        foreach (var execution in store.Query<PipelineExecution>().Where(e => e.State == PipelineState.Running || e.State == PipelineState.Starting).ToList())
        {
            using var free = paths.TryLock(execution.Id);
            if (free is not null) Finish(store, execution, PipelineState.Interrupted, "TestForge stopped while this run was executing; it did not finish.");
        }
        foreach (var deployment in store.Query<DeploymentExecution>().Where(d => d.State == PipelineState.Running).ToList())
        {
            using var free = paths.TryLock(deployment.ConfigurationId);
            if (free is null) continue;
            (deployment.State, deployment.EndedAt) = (PipelineState.Interrupted, DateTimeOffset.UtcNow);
            deployment.Log += "\nTestForge stopped during this deployment. Check the target before deploying again.";
        }
        store.Save();
    }

    internal static void Finish(IStore store, PipelineExecution execution, PipelineState state, string? error)
    {
        execution.State = state;
        execution.EndedAt = DateTimeOffset.UtcNow;
        execution.Error = error;
        foreach (var job in store.Query<JobExecution>().Where(j => j.ExecutionId == execution.Id).ToList())
        {
            if (job.State is PipelineState.Queued) job.State = PipelineState.Skipped;
            else if (job.State is PipelineState.Running or PipelineState.Starting)
                (job.State, job.EndedAt) = (state == PipelineState.Cancelled ? PipelineState.Cancelled : PipelineState.Interrupted, DateTimeOffset.UtcNow);
        }
    }

    internal static void DeleteQuietly(string path)
    {
        try
        {
            if (Directory.Exists(path)) Workspace.Delete(path);
            else File.Delete(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
