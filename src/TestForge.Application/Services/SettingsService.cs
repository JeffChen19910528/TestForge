using TestForge.Domain;

namespace TestForge.Application;

public class SettingsService(IStoreFactory stores)
{
    public AppSettings Get()
    {
        using var store = stores.Open();
        return store.Settings();
    }

    public AppSettings Update(AppSettings input)
    {
        if (input.MaxParallelExecutions is < 1 or > 16 || input.FlakyWindow is < 2 or > 100 || input.ArtifactRetentionDays < 0 || input.LogRetentionDays < 0
            || input.MaxParallelPipelines is < 1 or > 16 || input.MaxParallelJobs is < 1 or > 32
            || input.RecordRetentionDays < 0 || input.KeepLatestPerProject < 1 || input.MinFreeSpaceMb < 0 || input.DefaultMaxMemoryMb is < 64)
            throw new ArgumentException("A setting is out of range.");
        using var store = stores.Open();
        var settings = store.Query<AppSettings>().FirstOrDefault();
        if (settings is null) { settings = new AppSettings(); store.Add(settings); }
        (settings.MaxParallelExecutions, settings.ArtifactRetentionDays, settings.LogRetentionDays, settings.FlakyWindow) =
            (input.MaxParallelExecutions, input.ArtifactRetentionDays, input.LogRetentionDays, input.FlakyWindow);
        (settings.RecordRetentionDays, settings.KeepLatestPerProject, settings.DefaultMaxMemoryMb, settings.MinFreeSpaceMb) =
            (input.RecordRetentionDays, input.KeepLatestPerProject, input.DefaultMaxMemoryMb, input.MinFreeSpaceMb);
        (settings.MaxParallelPipelines, settings.MaxParallelJobs) = (input.MaxParallelPipelines, input.MaxParallelJobs);
        store.Save();
        return settings;
    }
}
