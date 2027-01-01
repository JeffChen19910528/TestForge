using TestForge.Domain;

namespace TestForge.Application;

/// <summary>
/// One limit on concurrently running process trees, shared by test runs and pipeline jobs.
/// The size follows <see cref="AppSettings.MaxParallelExecutions"/> while running.
/// </summary>
public class ResourceGate(IStoreFactory stores)
{
    private readonly Lock _sync = new();
    private int _used;

    public int InUse { get { lock (_sync) return _used; } }

    public async Task<IDisposable> AcquireAsync(CancellationToken ct)
    {
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var limit = Limit();
            lock (_sync)
                if (_used < limit)
                {
                    _used++;
                    return new Lease(this);
                }
            await Task.Delay(100, ct);
        }
    }

    private int Limit()
    {
        try
        {
            using var store = stores.Open();
            return Math.Clamp(store.Query<AppSettings>().FirstOrDefault()?.MaxParallelExecutions ?? 2, 1, 16);
        }
        catch (Exception e) when (e is System.Data.Common.DbException or IOException) { return 1; }
    }

    private sealed class Lease(ResourceGate owner) : IDisposable
    {
        private int _released;
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _released, 1) == 0) lock (owner._sync) owner._used--;
        }
    }
}
