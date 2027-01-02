using TestForge.Domain;

namespace TestForge.Application;

public record ProfileBody(string Name, bool IsProduction, List<string>? AllowedHosts, Dictionary<string, string>? Variables, Dictionary<string, string>? Secrets);

/// <summary>A profile as it leaves the application: secret values are write-only and shown as a mask.</summary>
public record ProfileView(Guid Id, string Name, bool IsProduction, List<string> AllowedHosts, Dictionary<string, string> Variables, Dictionary<string, string> Secrets)
{
    public static ProfileView Of(EnvironmentProfile p) =>
        new(p.Id, p.Name, p.IsProduction, p.AllowedHosts, p.Variables, p.Secrets.Keys.ToDictionary(k => k, _ => SecretMasker.Mask));
}

public class ProfileService(IStoreFactory stores, ISecretProtector protector)
{
    public List<ProfileView> List()
    {
        using var store = stores.Open();
        return store.Query<EnvironmentProfile>().ToList().Select(ProfileView.Of).ToList();
    }

    /// <summary>A secret sent back as the mask keeps its stored value.</summary>
    public ProfileView Save(Guid? id, ProfileBody body)
    {
        if (string.IsNullOrWhiteSpace(body.Name)) throw new ArgumentException("A name is required.");
        using var store = stores.Open();
        var profile = id is null ? new EnvironmentProfile() : store.Require<EnvironmentProfile>(p => p.Id == id, "Profile not found.");
        if (id is null) store.Add(profile);
        profile.Name = body.Name.Trim();
        profile.IsProduction = body.IsProduction;
        profile.AllowedHosts = body.AllowedHosts?.Select(h => h.Trim()).Where(h => h.Length > 0).ToList() ?? [];
        profile.Variables = body.Variables ?? [];
        profile.Secrets = (body.Secrets ?? []).ToDictionary(kv => kv.Key, kv => kv.Value != SecretMasker.Mask ? protector.Protect(kv.Value)
            : profile.Secrets.TryGetValue(kv.Key, out var old) ? old : throw new ArgumentException($"Enter a value for secret '{kv.Key}'."));
        store.Save();
        return ProfileView.Of(profile);
    }

    public void Delete(Guid id)
    {
        using var store = stores.Open();
        if (store.Query<Project>().Select(p => p.Settings).ToList().Any(s => s.EnvironmentProfileId == id))
            throw new InvalidOperationException("The profile is used by a project.");
        store.Remove(store.Require<EnvironmentProfile>(p => p.Id == id, "Profile not found."));
        store.Save();
    }
}
