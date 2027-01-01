using System.Diagnostics;
using TestForge.Application;
using TestForge.Domain;
using TestForge.Pipelines;
using TestForge.Testing;

namespace TestForge.ContractTests;

/// <summary>Needs Docker and the redis:7-alpine image.</summary>
public class DockerDeploymentTests
{
    private static (int Code, string Output) Docker(params string[] args)
    {
        using var p = Process.Start(new ProcessStartInfo("docker", args) { RedirectStandardOutput = true, RedirectStandardError = true })!;
        var output = p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        return (p.ExitCode, output.Trim());
    }

    [Fact]
    public async Task Builds_runs_replaces_and_rolls_back_a_real_container()
    {
        var name = "tf-test-" + Guid.NewGuid().ToString("N")[..8];
        var image = name + "-image";
        using var host = new TestHost();
        using var files = new TempProject().Write("site/Dockerfile", "FROM redis:7-alpine\nCMD [\"sleep\", \"600\"]\n");
        var project = host.Register(files.Root);
        var pipeline = host.Get<PipelineService>().Save(null, project.Id,
            "name: image\nstages:\n - name: pack\n   jobs: [{name: j, command: echo ok, artifacts: [{path: site, name: site}]}]");
        var deployments = host.Get<DeploymentService>();
        var configuration = deployments.Save(new DeploymentConfiguration
        {
            ProjectId = project.Id, Name = "container", Target = "docker", Settings = new() { ["containerName"] = name, ["image"] = image }
        });
        async Task<DeploymentExecution> Release()
        {
            var queued = host.Get<PipelineService>().Queue(pipeline.Id, new RunPipeline());
            await host.Get<PipelineRunner>().RunAsync(queued.Id, CancellationToken.None);
            PipelineArtifact artifact;
            using (var store = host.Get<IStoreFactory>().Open()) artifact = store.Query<PipelineArtifact>().Single(a => a.ExecutionId == queued.Id && a.Name == "site");
            return await deployments.DeployAsync(configuration.Id, artifact.Id, false, null, null, default);
        }

        try
        {
            var first = await Release();
            Assert.True(first.State == PipelineState.Passed, first.Log);
            var running = Docker("container", "inspect", "--format", "{{.Config.Image}}", name).Output;

            files.Write("site/Dockerfile", "FROM redis:7-alpine\nCMD [\"false\"]\n");
            var broken = await Release();
            Assert.True(broken.RolledBack, broken.Log);
            Assert.Equal($"true {running}", Docker("container", "inspect", "--format", "{{.State.Running}} {{.Config.Image}}", name).Output);

            // A container TestForge did not create is never removed.
            Docker("rm", "-f", name);
            Assert.Equal(0, Docker("run", "-d", "--name", name, "redis:7-alpine", "sleep", "600").Code);
            files.Write("site/Dockerfile", "FROM redis:7-alpine\nCMD [\"sleep\", \"600\"]\n");
            var refused = await Release();
            Assert.Equal(PipelineState.Failed, refused.State);
            Assert.Contains("was not created by this deployment", refused.Log);
        }
        finally
        {
            Docker("rm", "-f", name);
            foreach (var tag in Docker("images", image, "--format", "{{.Repository}}:{{.Tag}}").Output.Split('\n', StringSplitOptions.RemoveEmptyEntries)) Docker("rmi", tag);
        }
    }
}
