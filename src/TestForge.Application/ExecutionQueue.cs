using System.Collections.Concurrent;
using TestForge.Domain;

namespace TestForge.Application;

/// <summary>Runs executions in the background, at most <see cref="AppSettings.MaxParallelExecutions"/> at a time.</summary>
public class ExecutionQueue(ExecutionService executions, IStoreFactory stores)
{
    private readonly ConcurrentDictionary<Guid, CancellationTokenSource> _pending = new();
    private readonly System.Threading.Channels.Channel<Guid> _channel = System.Threading.Channels.Channel.CreateUnbounded<Guid>();

    public TestExecution Enqueue(Guid projectId, RunRequest request)
    {
        var execution = executions.Create(projectId, request);
        _pending[execution.Id] = new CancellationTokenSource();
        _channel.Writer.TryWrite(execution.Id);
        return execution;
    }

    public bool Cancel(Guid executionId)
    {
        if (!_pending.TryGetValue(executionId, out var source)) return false;
        source.Cancel();
        return true;
    }

    public async Task ProcessAsync(CancellationToken stopping)
    {
        var waiting = new List<Guid>();
        var active = new List<Task>();
        Task<bool>? arrival = null;
        try
        {
            while (!stopping.IsCancellationRequested)
            {
                while (_channel.Reader.TryRead(out var id)) waiting.Add(id);
                active.RemoveAll(t => t.IsCompleted);
                // An idle queue reads nothing from the database.
                var limit = waiting.Count > 0 ? Limit() : 0;
                // A cancelled entry must not wait for a slot: recording the cancellation costs nothing.
                foreach (var id in waiting.ToList())
                {
                    var source = _pending[id];
                    if (!source.IsCancellationRequested && active.Count >= limit) continue;
                    waiting.Remove(id);
                    active.Add(Task.Run(() => Run(id, source.Token), CancellationToken.None));
                }
                arrival = arrival is null || arrival.IsCompleted ? _channel.Reader.WaitToReadAsync(stopping).AsTask() : arrival;
                // Only a waiting entry needs polling, for a free slot or its cancellation.
                var wake = active.Append(arrival);
                if (waiting.Count > 0) wake = wake.Append(Task.Delay(250, stopping));
                await Task.WhenAny(wake);
                stopping.ThrowIfCancellationRequested();
            }
        }
        catch (OperationCanceledException) { }
        // Shutting down: stop the test processes and record every pending execution as cancelled.
        foreach (var source in _pending.Values) source.Cancel();
        while (_channel.Reader.TryRead(out var id)) waiting.Add(id);
        active.AddRange(waiting.Select(id => Task.Run(() => Run(id, _pending[id].Token))));
        await Task.WhenAll(active);
    }

    private async Task Run(Guid id, CancellationToken ct)
    {
        try { await executions.RunAsync(id, ct); }
        // RunAsync records failures itself; if even that is impossible the queue must keep serving others.
        catch (Exception e) { Console.Error.WriteLine($"Execution {id} could not be recorded: {DiskErrors.Describe(e)}"); }
        finally { _pending.TryRemove(id, out _); }
    }

    private int Limit()
    {
        try
        {
            using var store = stores.Open();
            return Math.Clamp(store.Settings().MaxParallelExecutions, 1, 16);
        }
        catch (Exception e) when (e is System.Data.Common.DbException or IOException) { return 1; }
    }
}
