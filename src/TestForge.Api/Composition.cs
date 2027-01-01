using Microsoft.Extensions.DependencyInjection;
using TestForge.Adapters;
using TestForge.Adapters.Api;
using TestForge.Adapters.DotNet;
using TestForge.Adapters.JavaScript;
using TestForge.Adapters.Messaging;
using TestForge.Adapters.Playwright;
using TestForge.Adapters.Python;
using TestForge.Application;
using TestForge.Execution;
using TestForge.Infrastructure;
using TestForge.Pipelines;

namespace TestForge.Api;

public static class Composition
{
    /// <summary>The single place where adapters are registered. A new framework is added here.</summary>
    public static IServiceCollection AddTestForge(this IServiceCollection services, AppPaths paths)
    {
        services.AddSingleton(paths);
        services.AddSingleton<IStoreFactory, StoreFactory>();
        services.AddSingleton<ISecretProtector, SecretProtector>();
        services.AddSingleton<IProcessRunner, ProcessRunner>();
        foreach (var framework in new[] { "xunit", "nunit", "mstest" }) services.AddSingleton<ITestAdapter>(new DotNetAdapter(framework));
        foreach (var framework in new[] { "pytest", "unittest" }) services.AddSingleton<ITestAdapter>(new PythonAdapter(framework));
        foreach (var framework in new[] { "vitest", "jest" }) services.AddSingleton<ITestAdapter>(new JavaScriptAdapter(framework));
        services.AddSingleton<ITestAdapter, PlaywrightTestAdapter>();
        services.AddSingleton<ITestAdapter, ApiAdapter>();
        services.AddSingleton<ITestAdapter, WorkflowAdapter>();
        services.AddSingleton<ITestAdapter, MessagingAdapter>();
        services.AddSingleton<ResourceGate>();
        services.AddSingleton<LocalAuth>();
        services.AddSingleton<ProjectService>();
        services.AddSingleton<ExecutionService>();
        services.AddSingleton<ExecutionQueue>();
        services.AddSingleton<CleanupService>();
        services.AddSingleton<IRetention, PipelineRetention>();
        services.AddSingleton<PipelineService>();
        services.AddSingleton<ArtifactStore>();
        services.AddSingleton<DeploymentService>();
        services.AddSingleton<JobRunner>();
        services.AddSingleton<PipelineRunner>();
        services.AddSingleton<GitHooks>();
        services.AddSingleton<TriggerService>();
        services.AddSingleton<PipelineQueue>();
        services.AddSingleton<AnalyticsService>();
        return services;
    }
}
