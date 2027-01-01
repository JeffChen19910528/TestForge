using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using TestForge.Adapters;
using TestForge.Application;
using TestForge.Domain;

namespace TestForge.Pipelines;

public class ArtifactStore(IStoreFactory stores, AppPaths paths)
{
    /// <summary>Collects one declared artifact: a single file is copied; a directory or several files are zipped.</summary>
    public PipelineArtifact Collect(PipelineExecution execution, string workspace, ArtifactDefinition definition, string? platform)
    {
        var pattern = definition.Path.Replace('\\', '/').TrimEnd('/');
        var direct = Path.GetFullPath(Path.Combine(workspace, pattern));
        List<FileInfo> files;
        string baseDirectory;
        if (!pattern.Contains('*') && Directory.Exists(direct))
        {
            if (!Paths.IsInside(workspace, direct) || new DirectoryInfo(direct).LinkTarget is not null) throw new InvalidOperationException($"Artifact '{pattern}' is outside the workspace.");
            (files, baseDirectory) = (Workspace.Files(direct).ToList(), direct);
        }
        else
        {
            var expression = Glob.ToRegex(pattern);
            files = Workspace.Files(workspace).Where(f => expression.IsMatch(Path.GetRelativePath(workspace, f.FullName).Replace('\\', '/'))).ToList();
            baseDirectory = workspace;
        }
        files = files.Where(f => Paths.IsInside(workspace, f.FullName)).ToList();
        if (files.Count == 0) throw new InvalidOperationException($"No files match the artifact path '{definition.Path}'.");

        var single = files.Count == 1 && !Directory.Exists(direct);
        var requested = definition.Name ?? (single ? files[0].Name : Path.GetFileName(pattern.Replace("*", "").TrimEnd('/', '.')));
        var name = string.Concat((requested.Length == 0 ? "artifact" : requested).Split(Path.GetInvalidFileNameChars()));
        if (name is "" or "." or "..") name = "artifact";
        var fileName = single ? files[0].Name : name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) ? name : name + ".zip";

        var directory = paths.PipelineArtifactDirectory(execution.Id);
        var id = Guid.NewGuid();
        var relative = $"{id.ToString("N")[..8]}/{fileName}";
        var destination = Path.Combine(directory, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        if (single) files[0].CopyTo(destination);
        else
        {
            using var zip = ZipFile.Open(destination, ZipArchiveMode.Create);
            foreach (var file in files)
            {
                var entry = zip.CreateEntryFromFile(file.FullName, Path.GetRelativePath(baseDirectory, file.FullName).Replace('\\', '/'));
                // Keep the executable bit so that an extracted Linux build can still run.
                if (!OperatingSystem.IsWindows()) entry.ExternalAttributes = ((int)File.GetUnixFileMode(file.FullName) | 0x8000) << 16;
            }
        }
        return Record(execution, id, definition.Name ?? name, definition.Type, relative, destination, platform);
    }

    public PipelineArtifact WriteManifest(PipelineExecution execution, string pipeline)
    {
        List<PipelineArtifact> artifacts;
        using (var store = stores.Open()) artifacts = store.Query<PipelineArtifact>().Where(a => a.ExecutionId == execution.Id && a.Type != "manifest").ToList();
        var directory = paths.PipelineArtifactDirectory(execution.Id);
        var destination = Path.Combine(directory, "release-manifest.json");
        Directory.CreateDirectory(directory);
        DiskErrors.WriteAtomically(destination, JsonSerializer.Serialize(new
        {
            pipeline, execution = execution.Id, execution.Number, execution.Version, execution.Commit, execution.Branch, createdAt = DateTimeOffset.UtcNow,
            artifacts = artifacts.Select(a => new { a.Name, a.Type, a.Platform, a.Size, a.Sha256 })
        }, new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true }));
        return Record(execution, Guid.NewGuid(), "release-manifest", "manifest", "release-manifest.json", destination, null);
    }

    private PipelineArtifact Record(PipelineExecution execution, Guid id, string name, string type, string relative, string file, string? platform)
    {
        var artifact = new PipelineArtifact
        {
            Id = id, PipelineId = execution.PipelineId, ExecutionId = execution.Id, ProjectId = execution.ProjectId, Name = name, Type = type,
            Version = execution.Version, RelativePath = relative, Size = new FileInfo(file).Length, Sha256 = Hash(file),
            Platform = platform ?? RuntimeInformation.RuntimeIdentifier
        };
        using var store = stores.Open();
        store.Add(artifact);
        store.Save();
        return artifact;
    }

    public static string Hash(string file)
    {
        using var stream = File.OpenRead(file);
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    }

    /// <summary>The stored file of an artifact, only if it is still inside its directory and unchanged.</summary>
    public string Resolve(PipelineArtifact artifact, bool verify = false)
    {
        var root = paths.PipelineArtifactDirectory(artifact.ExecutionId);
        var file = Path.GetFullPath(Path.Combine(root, artifact.RelativePath));
        if (!Paths.IsInside(root, file) || !File.Exists(file)) throw new KeyNotFoundException("The artifact file is gone.");
        if (verify && Hash(file) != artifact.Sha256) throw new InvalidOperationException($"Artifact '{artifact.Name}' no longer matches its recorded SHA-256.");
        return file;
    }
}
