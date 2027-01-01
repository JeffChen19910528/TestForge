using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using TestForge.Domain;

namespace TestForge.Infrastructure;

public class TestForgeDbContext(DbContextOptions<TestForgeDbContext> options) : DbContext(options)
{
    protected override void ConfigureConventions(ModelConfigurationBuilder builder) =>
        // SQLite cannot order DateTimeOffset; UTC ticks sort and compare correctly.
        builder.Properties<DateTimeOffset>().HaveConversion<UtcTicks>();

    private sealed class UtcTicks() : ValueConverter<DateTimeOffset, long>(v => v.UtcTicks, v => new DateTimeOffset(v, TimeSpan.Zero));

    protected override void OnModelCreating(ModelBuilder model)
    {
        model.Entity<Project>(e => { e.ToTable("Projects"); Json(e.Property(p => p.Scan)); Json(e.Property(p => p.Settings)); });
        model.Entity<TestCase>(e => { e.ToTable("TestCases"); e.HasIndex(t => new { t.ProjectId, t.Framework, t.Target, t.Key }).IsUnique(); });
        model.Entity<TestExecution>(e =>
        {
            e.ToTable("TestExecutions");
            e.HasIndex(x => x.ProjectId);
            Json(e.Property(x => x.Request)); Json(e.Property(x => x.Environment)); Json(e.Property(x => x.GateRules)); Json(e.Property(x => x.Warnings));
        });
        model.Entity<TestExecutionItem>(e =>
        {
            e.ToTable("TestExecutionItems");
            e.HasIndex(i => i.ExecutionId);
            e.HasIndex(i => i.TestId);
            e.HasMany(i => i.Attempts).WithOne().HasForeignKey(a => a.ItemId).OnDelete(DeleteBehavior.Cascade);
            e.Navigation(i => i.Attempts).AutoInclude();
        });
        model.Entity<TestAttempt>().ToTable("TestAttempts");
        model.Entity<CoverageResult>(e => { e.ToTable("CoverageResults"); e.HasIndex(c => c.ExecutionId); Json(e.Property(c => c.UncoveredLines));
            e.Property(c => c.Classes).HasConversion(
                v => v == null ? null : JsonSerializer.Serialize(v, (JsonSerializerOptions?)null),
                v => v == null ? null : JsonSerializer.Deserialize<List<ClassCoverage>>(v, (JsonSerializerOptions?)null)); });
        model.Entity<ExecutionArtifact>(e => { e.ToTable("ExecutionArtifacts"); e.HasIndex(c => c.ExecutionId); });
        model.Entity<EnvironmentProfile>(e => { e.ToTable("EnvironmentProfiles"); Json(e.Property(p => p.AllowedHosts)); Json(e.Property(p => p.Variables)); Json(e.Property(p => p.Secrets)); });
        model.Entity<ApiSuite>().ToTable("ApiSuites");
        model.Entity<Workflow>().ToTable("Workflows");
        model.Entity<AppSettings>().ToTable("AppSettings");
        model.Entity<CleanupRun>(e => { e.ToTable("CleanupRuns"); Json(e.Property(c => c.Details)); });

        model.Entity<Pipeline>(e => { e.ToTable("Pipelines"); e.HasIndex(p => p.ProjectId); });
        model.Entity<PipelineExecution>(e => { e.ToTable("PipelineExecutions"); e.HasIndex(x => new { x.PipelineId, x.Number }).IsUnique(); Json(e.Property(x => x.Parameters)); });
        model.Entity<JobExecution>(e => { e.ToTable("JobExecutions"); e.HasIndex(j => j.ExecutionId); Json(e.Property(j => j.Needs)); });
        model.Entity<PipelineArtifact>(e => { e.ToTable("PipelineArtifacts"); e.HasIndex(a => a.ExecutionId); });
        model.Entity<PipelineTriggerState>(e => { e.ToTable("PipelineTriggers"); Json(e.Property(t => t.Refs)); Json(e.Property(t => t.NextRuns)); });
        model.Entity<DeploymentConfiguration>(e => { e.ToTable("DeploymentConfigurations"); Json(e.Property(c => c.Settings)); });
        model.Entity<DeploymentExecution>(e => { e.ToTable("DeploymentExecutions"); e.HasIndex(x => x.ConfigurationId); });

        foreach (var entity in model.Model.GetEntityTypes())
            if (entity.FindProperty("Id") is { } id && id.ClrType == typeof(Guid))
                id.ValueGenerated = Microsoft.EntityFrameworkCore.Metadata.ValueGenerated.Never;
    }

    private static void Json<T>(PropertyBuilder<T> property) where T : class, new() =>
        property.HasConversion(
            v => JsonSerializer.Serialize(v, (JsonSerializerOptions?)null),
            v => JsonSerializer.Deserialize<T>(v, (JsonSerializerOptions?)null) ?? new T(),
            new ValueComparer<T>(
                (a, b) => JsonSerializer.Serialize(a, (JsonSerializerOptions?)null) == JsonSerializer.Serialize(b, (JsonSerializerOptions?)null),
                v => JsonSerializer.Serialize(v, (JsonSerializerOptions?)null).GetHashCode(),
                v => JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(v, (JsonSerializerOptions?)null), (JsonSerializerOptions?)null)!));
}

public class DesignTimeFactory : IDesignTimeDbContextFactory<TestForgeDbContext>
{
    public TestForgeDbContext CreateDbContext(string[] args) =>
        new(new DbContextOptionsBuilder<TestForgeDbContext>().UseSqlite("Data Source=design.db").Options);
}
