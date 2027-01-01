using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using TestForge.Adapters;

namespace TestForge.Execution;

public partial class ProcessRunner : IProcessRunner
{
    private static readonly TimeSpan SampleEvery = TimeSpan.FromMilliseconds(200);

    /// <summary>Credentials in TestForge's own environment are not handed to the code under test.</summary>
    [GeneratedRegex("TOKEN|SECRET|PASSWORD|PASSWD|API_?KEY|PRIVATE_KEY|CREDENTIAL", RegexOptions.IgnoreCase)]
    private static partial Regex SensitiveName();

    public async Task<ProcessResult> RunAsync(ProcessSpec spec, CancellationToken ct)
    {
        var watch = Stopwatch.StartNew();
        var stdout = new Capture(spec.MaxOutputChars, spec.OnLine);
        var stderr = new Capture(spec.MaxOutputChars, spec.OnLine);
        if (ct.IsCancellationRequested) return new ProcessResult(-1, "", "", false, true, TimeSpan.Zero);
        Running running;
        try { running = Launch(spec, stdout, stderr); }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or IOException or InvalidOperationException)
        {
            return new ProcessResult(-1, "", e.Message, false, false, watch.Elapsed, $"Could not start '{spec.FileName}': {e.Message}");
        }

        var timedOut = false;
        var cancelled = false;
        await using (running)
        {
            using var timeout = new CancellationTokenSource(spec.Timeout);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, timeout.Token, running.MemoryExceededToken);
            try { await running.Process.WaitForExitAsync(linked.Token); }
            catch (OperationCanceledException)
            {
                cancelled = ct.IsCancellationRequested;
                timedOut = !cancelled && !running.MemoryExceededToken.IsCancellationRequested;
            }
        }
        var code = running.ExitCode;
        return new ProcessResult(code, stdout.ToString(), stderr.ToString(), timedOut, cancelled, watch.Elapsed)
        {
            MemoryExceeded = running.MemoryExceededToken.IsCancellationRequested,
            PeakMemoryBytes = running.PeakMemoryBytes
        };
    }

    public IAsyncDisposable Start(ProcessSpec spec) =>
        Launch(spec, new Capture(spec.MaxOutputChars, spec.OnLine), new Capture(spec.MaxOutputChars, spec.OnLine));

    private static Running Launch(ProcessSpec spec, Capture stdout, Capture stderr)
    {
        var file = Resolve(spec.FileName, spec.Environment);
        // On Unix the child leads its own process group, so the whole tree can be signalled even after parents exit.
        var group = !OperatingSystem.IsWindows() && File.Exists("/usr/bin/setsid");
        var info = new ProcessStartInfo(group ? "/usr/bin/setsid" : file)
        {
            WorkingDirectory = spec.WorkingDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        if (group) info.ArgumentList.Add(file);
        foreach (var a in spec.Arguments) info.ArgumentList.Add(a);
        foreach (var key in info.Environment.Keys.Where(k => SensitiveName().IsMatch(k)).ToList()) info.Environment.Remove(key);
        info.Environment["PYTHONIOENCODING"] = "utf-8";
        info.Environment["PYTHONUTF8"] = "1";
        info.Environment["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
        info.Environment["DOTNET_NOLOGO"] = "1";
        info.Environment["DOTNET_CLI_UI_LANGUAGE"] = "en";
        info.Environment["MSBUILDDISABLENODEREUSE"] = "1";
        info.Environment["DOTNET_CLI_USE_MSBUILD_SERVER"] = "0";
        info.Environment["NO_COLOR"] = "1";
        info.Environment["FORCE_COLOR"] = "0";
        foreach (var kv in spec.Environment) info.Environment[kv.Key] = kv.Value;

        var process = new Process { StartInfo = info };
        process.OutputDataReceived += (_, e) => stdout.Add(e.Data);
        process.ErrorDataReceived += (_, e) => stderr.Add(e.Data);
        process.Start();
        var job = OperatingSystem.IsWindows() ? JobObject.Create(process, spec.MaxMemoryMb) : null;
        process.StandardInput.Close();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        return new Running(process, job, group ? process.Id : 0, spec.MaxMemoryMb, spec.OnLine);
    }

    /// <summary>Finds an executable on PATH, never in the working directory (which belongs to the project).</summary>
    private static string Resolve(string file, IReadOnlyDictionary<string, string> env)
    {
        if (Path.IsPathRooted(file)) return file;
        var path = env.TryGetValue("PATH", out var p) ? p : Environment.GetEnvironmentVariable("PATH") ?? "";
        // Most Linux distributions only ship "python3"; definitions written as "python" must work on both systems.
        string[] names = !OperatingSystem.IsWindows() && file == "python" ? ["python", "python3"] : [file];
        string[] extensions = OperatingSystem.IsWindows() && !Path.HasExtension(file) ? [".exe"] : [""];
        foreach (var name in names)
            foreach (var dir in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries).Where(Path.IsPathRooted))
                foreach (var ext in extensions)
                {
                    var candidate = Path.Combine(dir, name + ext);
                    if (File.Exists(candidate)) return candidate;
                }
        throw new IOException($"'{file}' was not found on PATH");
    }

    private sealed class Running : IAsyncDisposable
    {
        private readonly JobObject? _job;
        private readonly int _group;
        private readonly CancellationTokenSource _exceeded = new();
        private readonly CancellationTokenSource _stop = new();
        private readonly Task _monitor;

        public Running(Process process, JobObject? job, int group, int? maxMemoryMb, Action<string>? onLine)
        {
            (Process, _job, _group) = (process, job, group);
            MemoryExceededToken = _exceeded.Token;
            _monitor = Monitor(maxMemoryMb, onLine);
        }

        public Process Process { get; }
        public int ExitCode { get; private set; } = -1;
        public long PeakMemoryBytes { get; private set; }
        public CancellationToken MemoryExceededToken { get; }

        private async Task Monitor(int? limitMb, Action<string>? onLine)
        {
            try
            {
                while (!_stop.IsCancellationRequested)
                {
                    var used = TreeMemory();
                    if (used > PeakMemoryBytes) PeakMemoryBytes = used;
                    if (limitMb is > 0 && used > limitMb.Value * 1_048_576L)
                    {
                        onLine?.Invoke($"[TestForge: memory limit of {limitMb} MB exceeded ({used / 1_048_576} MB); terminating the process tree]");
                        _exceeded.Cancel();
                        Kill();
                        return;
                    }
                    await Task.Delay(SampleEvery, _stop.Token);
                }
            }
            catch (OperationCanceledException) { }
        }

        private long TreeMemory()
        {
            if (_job is not null) return _job.ProcessIds().Sum(WorkingSet);
            if (_group == 0) return WorkingSet(Process.Id);
            long total = 0;
            foreach (var dir in Directory.EnumerateDirectories("/proc"))
            {
                if (!int.TryParse(Path.GetFileName(dir), out var pid)) continue;
                try
                {
                    // The fields after the parenthesised command name are: state, ppid, pgrp.
                    var stat = File.ReadAllText($"{dir}/stat");
                    var fields = stat[(stat.LastIndexOf(')') + 2)..].Split(' ');
                    if (int.Parse(fields[2]) == _group) total += WorkingSet(pid);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
            return total;
        }

        private static long WorkingSet(int pid)
        {
            try { using var p = System.Diagnostics.Process.GetProcessById(pid); return p.WorkingSet64; }
            catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { return 0; }
        }

        private void Kill()
        {
            try { if (!Process.HasExited) Process.Kill(entireProcessTree: true); }
            catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception or AggregateException) { }
            if (_group > 0) _ = kill(-_group, 9);
        }

        public async ValueTask DisposeAsync()
        {
            _stop.Cancel();
            await _monitor;
            // Kill whatever is left of the tree, including children that outlived their parent.
            Kill();
            _job?.Dispose();
            try
            {
                using var grace = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                await Process.WaitForExitAsync(grace.Token);
                ExitCode = Process.ExitCode;
            }
            catch (OperationCanceledException) { }
            Process.Dispose();
        }

        [DllImport("libc", SetLastError = true)] private static extern int kill(int pid, int signal);
    }

    private sealed class Capture(int limit, Action<string>? onLine)
    {
        private readonly StringBuilder _text = new();
        private bool _truncated;

        public void Add(string? line)
        {
            if (line is null) return;
            lock (_text)
            {
                if (_truncated) return;
                if (_text.Length + line.Length > limit)
                {
                    _truncated = true;
                    line = "[TestForge: output limit reached, further output discarded]";
                }
                _text.AppendLine(line);
            }
            onLine?.Invoke(line);
        }

        public override string ToString() { lock (_text) return _text.ToString(); }
    }
}

/// <summary>Windows job that kills every descendant when closed, with a hard commit limit as a backstop.</summary>
internal sealed class JobObject : IDisposable
{
    private IntPtr _handle;

    public static JobObject? Create(Process process, int? maxMemoryMb)
    {
        var handle = CreateJobObjectW(IntPtr.Zero, null);
        if (handle == IntPtr.Zero) return null;
        var info = new ExtendedLimit();
        info.Basic.LimitFlags = 0x2000; // KILL_ON_JOB_CLOSE
        if (maxMemoryMb is > 0)
        {
            // The sampled working-set limit does the reporting. This only stops a runaway between two samples,
            // and is far higher because committed memory is much larger than resident memory.
            info.Basic.LimitFlags |= 0x200; // JOB_MEMORY
            info.JobMemoryLimit = (UIntPtr)(((ulong)maxMemoryMb.Value * 4 + 1024) * 1024 * 1024);
        }
        if (!SetInformationJobObject(handle, 9, ref info, (uint)Marshal.SizeOf<ExtendedLimit>()) || !AssignProcessToJobObject(handle, process.Handle))
        {
            CloseHandle(handle);
            return null;
        }
        return new JobObject { _handle = handle };
    }

    public IEnumerable<int> ProcessIds()
    {
        const int capacity = 512;
        var buffer = Marshal.AllocHGlobal(8 + capacity * IntPtr.Size);
        try
        {
            if (!QueryInformationJobObject(_handle, 3, buffer, 8 + capacity * IntPtr.Size, IntPtr.Zero)) return [];
            var count = Marshal.ReadInt32(buffer, 4);
            return Enumerable.Range(0, count).Select(i => (int)Marshal.ReadIntPtr(buffer, 8 + i * IntPtr.Size)).ToArray();
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    public void Dispose()
    {
        if (_handle != IntPtr.Zero) CloseHandle(_handle);
        _handle = IntPtr.Zero;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BasicLimit
    {
        public long PerProcessUserTimeLimit, PerJobUserTimeLimit;
        public uint LimitFlags;
        public UIntPtr MinimumWorkingSetSize, MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public UIntPtr Affinity;
        public uint PriorityClass, SchedulingClass;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ExtendedLimit
    {
        public BasicLimit Basic;
        public ulong ReadOps, WriteOps, OtherOps, ReadBytes, WriteBytes, OtherBytes;
        public UIntPtr ProcessMemoryLimit, JobMemoryLimit, PeakProcessMemoryUsed, PeakJobMemoryUsed;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern IntPtr CreateJobObjectW(IntPtr attributes, string? name);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool SetInformationJobObject(IntPtr job, int infoClass, ref ExtendedLimit info, uint length);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool QueryInformationJobObject(IntPtr job, int infoClass, IntPtr info, int length, IntPtr returned);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
}
