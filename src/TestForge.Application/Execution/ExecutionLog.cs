namespace TestForge.Application;

/// <summary>The log file of one run. Every line is masked before it is written or shown.</summary>
internal sealed class ExecutionLog : IDisposable
{
    private readonly StreamWriter _file;
    private readonly Action<string>? _console;
    private readonly Lock _sync = new();

    public ExecutionLog(AppPaths paths, Guid executionId, Action<string>? console)
    {
        Directory.CreateDirectory(paths.Logs);
        _console = console;
        try { _file = new StreamWriter(new FileStream(paths.Log(executionId), FileMode.Append, FileAccess.Write, FileShare.ReadWrite)) { AutoFlush = true }; }
        catch (IOException) { _file = new StreamWriter(Stream.Null); }
    }

    /// <summary>Replaced once the secrets of the run are known.</summary>
    public SecretMasker Masker { get; set; } = new([]);

    public void Write(string line)
    {
        var safe = Masker.Apply(line);
        // A full disk must not turn a log line into a crash; the failure surfaces when results are saved.
        lock (_sync) { try { _file.WriteLine(safe); } catch (IOException) { } }
        _console?.Invoke(safe);
    }

    public void Dispose() => _file.Dispose();
}
