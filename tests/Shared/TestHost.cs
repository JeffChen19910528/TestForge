using Microsoft.Extensions.DependencyInjection;
using TestForge.Api;
using TestForge.Application;
using TestForge.Domain;

namespace TestForge.Testing;

/// <summary>A complete TestForge instance with its own temporary data directory.</summary>
public sealed class TestHost : IDisposable
{
    public string Home { get; } = Directory.CreateTempSubdirectory("tf-home-").FullName;
    private ServiceProvider _services;

    public TestHost() => _services = Build();

    private ServiceProvider Build() => new ServiceCollection().AddLogging().AddTestForge(new AppPaths(Home)).BuildServiceProvider();

    public T Get<T>() where T : notnull => _services.GetRequiredService<T>();

    /// <summary>Drops every in-memory object, as an application restart would.</summary>
    public void Restart()
    {
        _services.Dispose();
        _services = Build();
    }

    public Project Register(string path, Action<ProjectSettings>? configure = null)
    {
        var projects = Get<ProjectService>();
        var project = projects.Register(path);
        configure?.Invoke(project.Settings);
        projects.Update(project.Id, null, true, project.Settings);
        return projects.Get(project.Id);
    }

    public async Task<(TestExecution Execution, List<TestExecutionItem> Items)> Run(Guid projectId, RunRequest? request = null, CancellationToken ct = default)
    {
        var executions = Get<ExecutionService>();
        var created = executions.Create(projectId, request ?? new RunRequest());
        var done = await executions.RunAsync(created.Id, ct);
        return (done, executions.Report(done.Id).Items.ToList());
    }

    public List<TestCase> Tests(Guid projectId)
    {
        using var store = Get<IStoreFactory>().Open();
        return store.Query<TestCase>().Where(t => t.ProjectId == projectId).ToList();
    }

    public void Dispose()
    {
        _services.Dispose();
        try { Directory.Delete(Home, true); } catch (IOException) { }
    }
}

public static class Repo
{
    public static string Root { get; } = Find();

    public static string Example(string name) => Path.Combine(Root, "examples", name);

    private static string Find()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent)
            if (File.Exists(Path.Combine(d.FullName, "TestForge.slnx"))) return d.FullName;
        throw new InvalidOperationException("Repository root not found.");
    }
}

public sealed class TempProject : IDisposable
{
    public string Root { get; } = Directory.CreateTempSubdirectory("tf-proj-").FullName;

    public TempProject Write(string relative, string content)
    {
        var file = Path.Combine(Root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, content);
        return this;
    }

    public void Dispose()
    {
        try
        {
            // Git marks its object files read-only, which Windows refuses to delete.
            foreach (var file in Directory.EnumerateFiles(Root, "*", SearchOption.AllDirectories)) File.SetAttributes(file, FileAttributes.Normal);
            Directory.Delete(Root, true);
        }
        catch (IOException) { }
    }
}
