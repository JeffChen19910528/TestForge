using Microsoft.Extensions.Logging;
using TestForge.Application;
using TestForge.Domain;

namespace TestForge.Pipelines;

/// <summary>
/// The queue is the database: queued executions survive restarts. At most MaxParallelPipelines run at once,
/// and one pipeline never runs twice at the same time.
/// </summary>
public class PipelineQueue(IStoreFactory stores, PipelineRunner runner, TriggerService triggers, PipelineService pipelines, ILogger<PipelineQueue> logger)
{
    public async Task ProcessAsync(CancellationToken stopping)
    {
        var active = new Dictionary<Guid, (Guid Pipeline, Task Task)>();
        pipelines.Recover();
        var watching = WatchTriggers(stopping);
        while (!stopping.IsCancellationRequested)
        {
            try
            {
                foreach (var done in active.Where(a => a.Value.Task.IsCompleted).ToList()) active.Remove(done.Key);
                List<PipelineExecution> queued;
                int limit;
                using (var store = stores.Open())
                {
                    limit = Math.Clamp(store.Query<AppSettings>().FirstOrDefault()?.MaxParallelPipelines ?? 2, 1, 16);
                    queued = store.Query<PipelineExecution>().Where(e => e.State == PipelineState.Queued).ToList().OrderBy(e => e.QueuedAt).ToList();
                }
                foreach (var execution in queued)
                {
                    if (active.Count >= limit) break;
                    if (active.ContainsKey(execution.Id) || active.Values.Any(a => a.Pipeline == execution.PipelineId)) continue;
                    var id = execution.Id;
                    active[id] = (execution.PipelineId, Task.Run(() => runner.RunAsync(id, stopping), CancellationToken.None));
                }
            }
            catch (Exception e) { logger.LogError(e, "The pipeline queue could not be processed"); }
            try { await Task.Delay(500, stopping); } catch (OperationCanceledException) { }
        }
        await watching;
        try { await Task.WhenAll(active.Values.Select(a => a.Task)); }
        catch (Exception e) { logger.LogError(e, "A pipeline did not stop cleanly"); }
    }

    private async Task WatchTriggers(CancellationToken stopping)
    {
        while (!stopping.IsCancellationRequested)
        {
            try
            {
                await triggers.CheckAllAsync(stopping);
                await Task.Delay(3000, stopping);
            }
            catch (OperationCanceledException) { }
            catch (Exception e)
            {
                logger.LogError(e, "Triggers could not be checked");
                try { await Task.Delay(3000, stopping); } catch (OperationCanceledException) { }
            }
        }
    }
}
