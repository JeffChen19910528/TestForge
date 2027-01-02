using TestForge.Adapters;

namespace TestForge.Application;

/// <summary>Remembers the largest memory use of any test process tree. TestForge's own memory is not included.</summary>
internal sealed class MeteredRunner(IProcessRunner inner) : IProcessRunner
{
    private long _peak;
    public long PeakMemoryBytes => Interlocked.Read(ref _peak);

    public async Task<ProcessResult> RunAsync(ProcessSpec spec, CancellationToken ct)
    {
        var result = await inner.RunAsync(spec, ct);
        long seen;
        while ((seen = PeakMemoryBytes) < result.PeakMemoryBytes && Interlocked.CompareExchange(ref _peak, result.PeakMemoryBytes, seen) != seen) { }
        return result;
    }

    public IAsyncDisposable Start(ProcessSpec spec) => inner.Start(spec);
}
