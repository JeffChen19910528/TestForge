using Microsoft.Extensions.DependencyInjection;
using TestForge.Application;

/// <summary>The command line, consumed option by option.</summary>
internal sealed class CliArguments(string[] raw)
{
    private readonly List<string> _remaining = raw.ToList();

    public int Count => _remaining.Count;
    public string this[int i] => _remaining[i];
    public string Command => _remaining.Count > 0 ? _remaining[0] : "";
    public string Subcommand => _remaining.Count > 1 ? _remaining[1] : "";
    /// <summary>Everything as typed, for error messages.</summary>
    public string Typed => string.Join(' ', raw);
    public IEnumerable<string> From(int i) => _remaining.Skip(i);

    public string Arg(int i) => i < _remaining.Count ? _remaining[i] : throw new ArgumentException("Missing argument. Run 'testforge help'.");

    public bool Flag(string name) => _remaining.Remove(name);

    /// <summary>The value of the first occurrence of an option, or null.</summary>
    public string? Option(string name)
    {
        var i = _remaining.IndexOf(name);
        if (i < 0) return null;
        if (i + 1 >= _remaining.Count) throw new ArgumentException($"{name} needs a value.");
        var value = _remaining[i + 1];
        _remaining.RemoveRange(i, 2);
        return value;
    }

    /// <summary>The values of every occurrence of an option.</summary>
    public List<string> Options(string name)
    {
        var values = new List<string>();
        while (Option(name) is { } value) values.Add(value);
        return values;
    }

    /// <summary>An option that counts only when given exactly once.</summary>
    public string? Single(string name) => Options(name) is [var value] ? value : null;

    /// <summary>Rejects anything beyond the first <paramref name="expected"/> words.</summary>
    public void NoMoreThan(int expected)
    {
        if (_remaining.Count > expected) throw new ArgumentException($"Unknown argument '{_remaining[expected]}'.");
    }

    public ArgumentException Unknown() => new($"Unknown command '{Typed}'. Run 'testforge help'.");
}

/// <summary>What a command that works on the local data gets.</summary>
internal sealed record CliContext(IServiceProvider Services, CliArguments Arguments, CancellationToken Cancellation)
{
    public T Get<T>() where T : notnull => Services.GetRequiredService<T>();
    public IStore OpenStore() => Get<IStoreFactory>().Open();
}
