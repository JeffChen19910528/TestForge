using System.Diagnostics;
using Microsoft.Playwright;
using TestForge.Adapters;
using TestForge.Application;

namespace TestForge.Api;

public record DoctorCheck(string Name, bool Ok, bool Required, string Detail, long DurationMs = 0);

public static class Doctor
{
    /// <param name="part">"tools" or "browsers" to run only those checks; anything else runs both. Browser launches
    /// are far slower on a cold file cache, so the dashboard asks for them separately.</param>
    public static async Task<List<DoctorCheck>> RunAsync(AppPaths paths, IProcessRunner processes, CancellationToken ct, string? part = null)
    {
        var checks = new List<DoctorCheck>();
        if (part != "browsers") try
        {
            paths.Create();
            var probe = Path.Combine(paths.Root, ".write-test");
            File.WriteAllText(probe, "");
            File.Delete(probe);
            var free = new DriveInfo(OperatingSystem.IsWindows() ? Path.GetPathRoot(paths.Root)! : paths.Root).AvailableFreeSpace / 1_073_741_824.0;
            checks.Add(new("Data directory", free > 1, true, $"{paths.Root} ({free:F1} GB free)"));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            checks.Add(new("Data directory", false, true, e.Message));
        }

        // The checks are independent, so they run side by side: a first launch of a browser with a cold file cache can
        // take tens of seconds, and closing one takes seconds too.
        async Task<DoctorCheck> Tool(string name, string file, string[] args, string hint)
        {
            var watch = Stopwatch.StartNew();
            var r = await processes.RunAsync(new ProcessSpec(file, args, Path.GetTempPath()) { Timeout = TimeSpan.FromSeconds(30) }, ct);
            var ok = r.Started && r.ExitCode == 0;
            return new(name, ok, false, ok ? (r.StdOut + r.StdErr).Trim().Split('\n')[^1].Trim() : hint, watch.ElapsedMilliseconds);
        }
        var python = OperatingSystem.IsWindows() ? "python" : "python3";
        var tools = part == "browsers" ? Task.FromResult(Array.Empty<DoctorCheck>()) : Task.WhenAll(
            Tool(".NET SDK", "dotnet", ["--version"], "Needed to test .NET projects: install the .NET SDK."),
            Tool("Node.js", "node", ["--version"], "Needed to test JavaScript/TypeScript projects: install Node.js 20+."),
            Tool("Python", python, ["--version"], "Needed to test Python projects: install Python 3.9+."),
            Tool("pytest", python, ["-m", "pytest", "--version"], $"Optional: {python} -m pip install pytest"),
            Tool("Coverage.py", python, ["-m", "coverage", "--version"], $"Optional: {python} -m pip install coverage"));

        async Task<List<DoctorCheck>> Browsers()
        {
            try
            {
                using var playwright = await Playwright.CreateAsync();
                async Task<DoctorCheck> Launch(string name, IBrowserType type)
                {
                    var watch = Stopwatch.StartNew();
                    try
                    {
                        await using var browser = await type.LaunchAsync(new() { Timeout = 60_000 });
                        return new($"Browser: {name}", true, false, browser.Version, watch.ElapsedMilliseconds);
                    }
                    catch (TimeoutException) { return new($"Browser: {name}", false, false, "Did not start within 60 s.", watch.ElapsedMilliseconds); }
                    catch (PlaywrightException) { return new($"Browser: {name}", false, false, $"Not installed. Run: testforge browsers install {name}", watch.ElapsedMilliseconds); }
                }
                // One at a time: on a cold file cache, launching them together made each one slower (measured on WSL2).
                return [await Launch("chromium", playwright.Chromium), await Launch("firefox", playwright.Firefox), await Launch("webkit", playwright.Webkit)];
            }
            catch (Exception e) when (e is PlaywrightException or IOException or InvalidOperationException)
            {
                return [new("Browser automation", false, false, e.Message)];
            }
        }

        var browsers = part == "tools" ? Task.FromResult(new List<DoctorCheck>()) : Browsers();
        checks.AddRange(await tools);
        checks.AddRange(await browsers);
        return checks;
    }
}
