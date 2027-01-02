using System.Linq.Expressions;
using TestForge.Domain;

namespace TestForge.Application;

public static class StoreExtensions
{
    /// <summary>The saved application settings, or the defaults when none were saved yet.</summary>
    public static AppSettings Settings(this IStore store) => store.Query<AppSettings>().FirstOrDefault() ?? new AppSettings();

    public static T Require<T>(this IStore store, Expression<Func<T, bool>> match, string missing) where T : class =>
        store.Query<T>().FirstOrDefault(match) ?? throw new KeyNotFoundException(missing);

    /// <summary>Removes executions with everything recorded for them. Files are the caller's concern.</summary>
    public static void RemoveExecutions(this IStore store, IReadOnlyCollection<Guid> executionIds)
    {
        if (executionIds.Count == 0) return;
        var ids = executionIds.ToList();
        store.RemoveAll<TestExecutionItem>(i => ids.Contains(i.ExecutionId));
        store.RemoveAll<CoverageResult>(c => ids.Contains(c.ExecutionId));
        store.RemoveAll<ExecutionArtifact>(a => ids.Contains(a.ExecutionId));
        store.RemoveAll<TestExecution>(e => ids.Contains(e.Id));
    }

    public static void RemoveAll<T>(this IStore store, Expression<Func<T, bool>> match) where T : class
    {
        foreach (var entity in store.Query<T>().Where(match).ToList()) store.Remove(entity);
    }
}

/// <summary>The values an environment profile hands to a run.</summary>
public record ProfileValues(Dictionary<string, string> Plain, Dictionary<string, string> Secrets)
{
    /// <summary>Plain variables overlaid with the decrypted secrets.</summary>
    public Dictionary<string, string> Combined()
    {
        var all = new Dictionary<string, string>(Plain);
        foreach (var secret in Secrets) all[secret.Key] = secret.Value;
        return all;
    }

    public SecretMasker Masker() => new(Secrets.Values);

    public static ProfileValues From(EnvironmentProfile? profile, ISecretProtector protector) => new(
        new Dictionary<string, string>(profile?.Variables ?? []),
        profile?.Secrets.ToDictionary(s => s.Key, s => protector.Unprotect(s.Value)) ?? []);
}
