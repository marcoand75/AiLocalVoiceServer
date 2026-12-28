using System.Diagnostics;
using System.Runtime.InteropServices;

namespace AiLocalVoiceServer.Services;

public sealed record LiveActiveRequest(
    string Method,
    string Path,
    string Kind,
    double ElapsedMs,
    DateTime StartedAt);

public sealed record LiveMemoryStats(
    long ServerRamMb,
    long EnginesRamMb,
    long TotalAppRamMb,
    int ChildProcessCount,
    long SystemTotalMb,
    long SystemUsedMb,
    long SystemFreeMb);

public sealed record LiveGpuStats(
    bool Available,
    bool CpuOnlyMode,
    string Name,
    int UtilizationPct,
    long VramTotalMb,
    long VramUsedMb,
    long VramFreeMb,
    long AppVramMb);

public sealed record LiveEnginesStats(
    bool Llm,
    bool Stt,
    bool Tts,
    bool IsOmni);

public sealed record LiveStatusSnapshot(
    DateTime Timestamp,
    string State,
    int ActiveCount,
    List<LiveActiveRequest> Active,
    LiveMemoryStats Memory,
    LiveGpuStats Gpu,
    LiveEnginesStats Engines);

/// <summary>
/// Lightweight realtime snapshot for the Overview monitor panel: active in-flight
/// requests, RAM used by AiLocalVoiceServer + llama-server/llama-tts child processes,
/// system RAM, and GPU/VRAM usage (per-process and total).
/// GPU polling is cached briefly to avoid spawning nvidia-smi excessively.
/// </summary>
public sealed class LiveTelemetryService
{
    private readonly IOperationTracker _tracker;
    private readonly IHardwareCapabilityService _hw;
    private readonly IChatInferenceService _llm;
    private readonly ISpeechToTextService _stt;
    private readonly ITextToSpeechService _tts;
    private readonly IConfiguration _config;

    private readonly object _gpuLock = new();
    private DateTime _gpuCachedAt = DateTime.MinValue;
    private LiveGpuStats? _gpuCache;
    private static readonly TimeSpan GpuCacheTtl = TimeSpan.FromSeconds(2);

    public LiveTelemetryService(
        IOperationTracker tracker,
        IHardwareCapabilityService hw,
        IChatInferenceService llm,
        ISpeechToTextService stt,
        ITextToSpeechService tts,
        IConfiguration config)
    {
        _tracker = tracker;
        _hw = hw;
        _llm = llm;
        _stt = stt;
        _tts = tts;
        _config = config;
    }

    public async Task<LiveStatusSnapshot> GetSnapshotAsync(CancellationToken ct = default)
    {
        var now = DateTime.UtcNow;
        var activeOps = _tracker.Active()
            .Select(o => new LiveActiveRequest(
                o.Method,
                o.Path,
                ClassifyPath(o.Path),
                Math.Max(0, (now - o.StartedAt).TotalMilliseconds),
                o.StartedAt))
            .ToList();

        var (serverMb, enginesMb, childCount, trackedPids) = SampleProcessMemory();
        var (sysTotal, sysUsed, sysFree) = SampleSystemMemory();
        var hw = await _hw.ProbeAsync(ct);
        var gpu = SampleGpu(hw, trackedPids);

        var llmLoaded = await _llm.IsLoaded;
        var sttLoaded = await _stt.IsLoaded;
        var ttsLoaded = await _tts.IsLoaded;

        return new LiveStatusSnapshot(
            now,
            activeOps.Count > 0 ? "busy" : "idle",
            activeOps.Count,
            activeOps,
            new LiveMemoryStats(serverMb, enginesMb, serverMb + enginesMb, childCount, sysTotal, sysUsed, sysFree),
            gpu,
            new LiveEnginesStats(llmLoaded, sttLoaded, ttsLoaded, _llm.IsOmni));
    }

    private static string ClassifyPath(string path)
    {
        var p = (path ?? string.Empty).ToLowerInvariant();
        if (p.StartsWith("/v1/voice/chat")) return "voice";
        if (p.StartsWith("/v1/chat")) return "chat";
        if (p.StartsWith("/v1/audio/speech") || p.StartsWith("/generate")) return "tts";
        if (p.StartsWith("/v1/audio/transcriptions") || p.StartsWith("/v1/audio/translations") || p.StartsWith("/transcribe")) return "stt";
        if (p.StartsWith("/api/services")) return "service";
        if (p.StartsWith("/api/models/download") || p.StartsWith("/api/tts/qwen/download")) return "download";
        return "api";
    }

    private static (long ServerMb, long EnginesMb, int ChildCount, HashSet<int> Pids) SampleProcessMemory()
    {
        var pids = new HashSet<int>();
        long serverBytes = 0;
        long enginesBytes = 0;
        int children = 0;

        try
        {
            using var self = Process.GetCurrentProcess();
            serverBytes = self.WorkingSet64;
            pids.Add(self.Id);
        }
        catch { }

        foreach (var procName in new[] { "llama-server", "llama-tts" })
        {
            try
            {
                foreach (var p in Process.GetProcessesByName(procName))
                {
                    using (p)
                    {
                        try
                        {
                            enginesBytes += p.WorkingSet64;
                            pids.Add(p.Id);
                            children++;
                        }
                        catch { }
                    }
                }
            }
            catch { }
        }

        return (serverBytes / (1024 * 1024), enginesBytes / (1024 * 1024), children, pids);
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    private sealed class MEMORYSTATUSEX
    {
        public uint dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>();
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx([In, Out] MEMORYSTATUSEX lpBuffer);

    private static (long TotalMb, long UsedMb, long FreeMb) SampleSystemMemory()
    {
        try
        {
            if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            {
                var status = new MEMORYSTATUSEX();
                if (GlobalMemoryStatusEx(status))
                {
                    var total = (long)(status.ullTotalPhys / (1024 * 1024));
                    var free = (long)(status.ullAvailPhys / (1024 * 1024));
                    return (total, Math.Max(0, total - free), free);
                }
            }
        }
        catch { }

        try
        {
            var info = GC.GetGCMemoryInfo();
            var total = info.TotalAvailableMemoryBytes / (1024 * 1024);
            return (total, 0, 0);
        }
        catch
        {
            return (0, 0, 0);
        }
    }

    private LiveGpuStats SampleGpu(Models.HardwareTelemetry hw, HashSet<int> trackedPids)
    {
        var cpuOnly = _hw.ForceCpuOnly;
        var probeAllowed = !string.Equals(_config["Hardware:ProbeCuda"], "false", StringComparison.OrdinalIgnoreCase);

        if (!probeAllowed || (!hw.GpuAvailable && !cpuOnly))
        {
            return new LiveGpuStats(false, cpuOnly, cpuOnly ? "Solo CPU" : string.Empty, 0, 0, 0, 0, 0);
        }

        lock (_gpuLock)
        {
            if (_gpuCache != null && DateTime.UtcNow - _gpuCachedAt < GpuCacheTtl)
                return _gpuCache with { CpuOnlyMode = cpuOnly };
        }

        int util = 0;
        long total = hw.VramTotalMb;
        long free = hw.VramFreeMb;
        long used = Math.Max(0, total - free);
        long appVram = 0;
        string name = hw.GpuName ?? string.Empty;
        bool available = hw.GpuAvailable;

        if (available && !cpuOnly)
        {
            var gpuId = int.TryParse(_config["Hardware:CudaDeviceId"], out var id) ? Math.Max(0, id) : 0;
            var gpuLine = RunNvidiaSmi($"-i {gpuId} --query-gpu=name,utilization.gpu,memory.total,memory.used,memory.free --format=csv,noheader,nounits");
            if (!string.IsNullOrWhiteSpace(gpuLine))
            {
                var first = gpuLine.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault();
                if (!string.IsNullOrWhiteSpace(first))
                {
                    var parts = first.Split(',', StringSplitOptions.TrimEntries);
                    if (parts.Length >= 5)
                    {
                        if (!string.IsNullOrEmpty(parts[0])) name = parts[0];
                        if (int.TryParse(parts[1], out var u)) util = u;
                        if (long.TryParse(parts[2], out var t)) total = t;
                        if (long.TryParse(parts[3], out var us)) used = us;
                        if (long.TryParse(parts[4], out var f)) free = f;
                    }
                }
            }

            var procLines = RunNvidiaSmi($"-i {gpuId} --query-compute-apps=pid,used_memory --format=csv,noheader,nounits");
            if (!string.IsNullOrWhiteSpace(procLines))
            {
                foreach (var line in procLines.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                    var parts = line.Split(',', StringSplitOptions.TrimEntries);
                    if (parts.Length >= 2 && int.TryParse(parts[0], out var pid) && trackedPids.Contains(pid))
                    {
                        if (long.TryParse(parts[1], out var mb)) appVram += mb;
                    }
                }
            }
        }

        var snapshot = new LiveGpuStats(available, cpuOnly, name, util, total, used, free, appVram);
        lock (_gpuLock)
        {
            _gpuCache = snapshot;
            _gpuCachedAt = DateTime.UtcNow;
        }
        return snapshot;
    }

    private static string? RunNvidiaSmi(string args)
    {
        try
        {
            var psi = new ProcessStartInfo("nvidia-smi", args)
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            using var p = Process.Start(psi);
            if (p == null) return null;
            var output = p.StandardOutput.ReadToEnd();
            if (!p.WaitForExit(1500))
            {
                try { p.Kill(entireProcessTree: true); } catch { }
                return null;
            }
            return p.ExitCode == 0 ? output : null;
        }
        catch { return null; }
    }
}
