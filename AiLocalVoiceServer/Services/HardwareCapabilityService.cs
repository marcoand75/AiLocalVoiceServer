using System.Diagnostics;
using System.Runtime.InteropServices;
using AiLocalVoiceServer.Models;

namespace AiLocalVoiceServer.Services;

public class HardwareCapabilityService : IHardwareCapabilityService
{
    private readonly ILogger<HardwareCapabilityService> _logger;
    private readonly IConfiguration _config;
    private bool _cudaChecked;
    private string? _probedDeviceMode;
    private bool _probedForceCpuOnly;
    private bool _cudaAvailable;
    private string _gpuName = "NVIDIA GPU";
    private long _vramTotalMb;
    private long _vramFreeMb;
    private readonly int _cpuThreads = Environment.ProcessorCount;

    public bool CudaAvailable => _cudaAvailable;
    public bool ForceCpuOnly => _config["Hardware:ForceCpuOnly"]?.ToLower() == "true"
        || string.Equals(DeviceMode, "cpu", StringComparison.OrdinalIgnoreCase);

    public string DeviceMode => _config["Hardware:Device"] ?? "auto";

    public bool UseGpu => !ForceCpuOnly
        && (string.Equals(DeviceMode, "gpu", StringComparison.OrdinalIgnoreCase)
            || string.Equals(DeviceMode, "cuda", StringComparison.OrdinalIgnoreCase)
            || string.Equals(DeviceMode, "auto", StringComparison.OrdinalIgnoreCase));
    public long VramFreeMb => _vramFreeMb;
    public long VramTotalMb => _vramTotalMb;
    public string GpuName => _gpuName;
    public int CpuThreads => _cpuThreads;

    public HardwareCapabilityService(ILogger<HardwareCapabilityService> logger, IConfiguration config)
    {
        _logger = logger;
        _config = config;
    }

    public Task<HardwareTelemetry> ProbeAsync(CancellationToken ct = default)
    {
        var deviceMode = DeviceMode;
        var forceCpuOnly = ForceCpuOnly;
        if (_cudaChecked && (_probedDeviceMode != deviceMode || _probedForceCpuOnly != forceCpuOnly))
        {
            _logger.LogInformation("The device mode changed to {Device}; hardware is probed again", deviceMode);
            _cudaChecked = false;
            _cudaAvailable = false;
            _vramTotalMb = 0;
            _vramFreeMb = 0;
        }

        if (!_cudaChecked)
        {
            _cudaChecked = true;
            if (UseGpu && _config["Hardware:ProbeCuda"]?.ToLower() != "false")
            {
                ProbeCuda();
            }
            else if (ForceCpuOnly)
            {
                _cudaAvailable = false;
                _logger.LogInformation("CPU-only mode forced by configuration");
            }
            _probedDeviceMode = deviceMode;
            _probedForceCpuOnly = forceCpuOnly;
        }

        var telemetry = new HardwareTelemetry
        {
        LlmMode = _cudaAvailable ? "CUDA" : "CPU",
        // The STT is pinned to the processor in appsettings (Models:Stt:Provider = cpu):
        // the telemetry must say what is really used, not what the GPU could do.
        SttMode = (_config["Models:Stt:Provider"] ?? "").Equals("cpu", StringComparison.OrdinalIgnoreCase)
                      ? "CPU"
                      : (_cudaAvailable ? "CUDA" : "CPU"),
        TtsMode = "CPU",
            GpuAvailable = _cudaAvailable,
            GpuName = _gpuName,
            VramTotalMb = _vramTotalMb,
            VramFreeMb = _vramFreeMb,
            CpuThreads = _cpuThreads
        };
        return Task.FromResult(telemetry);
    }

    private void ProbeCuda()
    {
        try
        {
            if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            {
                var libPath = "/usr/local/cuda/lib64/libcuda.so";
                if (!File.Exists(libPath)) libPath = "libcuda.so.1";
                _cudaAvailable = File.Exists(libPath) || File.Exists("libcuda.so.1");
            }
            else
            {
                var sysDir = Environment.GetFolderPath(Environment.SpecialFolder.System);
                _cudaAvailable = File.Exists(Path.Combine(sysDir, "nvcuda.dll"));
            }

            if (_cudaAvailable)
            {
                _vramTotalMb = QueryVramTotal();
                _vramFreeMb = QueryVramFree();
                _gpuName = QueryGpuName();
                _logger.LogInformation("CUDA GPU detected: {Name}, VRAM: {Total}MB total, {Free}MB free",
                    _gpuName, _vramTotalMb, _vramFreeMb);
            }
            else
            {
                _logger.LogInformation("No CUDA GPU detected; falling back to CPU");
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "CUDA probe failed; falling back to CPU");
            _cudaAvailable = false;
        }
    }

    private long QueryVramTotal()
    {
        try
        {
            if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            {
                var psi = new ProcessStartInfo
                {
                    FileName = "nvidia-smi",
                    Arguments = "--query-gpu=memory.total --format=csv,noheader,nounits",
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    CreateNoWindow = true
                };
                using var p = Process.Start(psi);
                if (p != null)
                {
                    var output = p.StandardOutput.ReadToEnd().Trim();
                    p.WaitForExit();
                    if (long.TryParse(output, out var mb)) return mb;
                }
            }
        }
        catch { }
        return 0;
    }

    private long QueryVramFree()
    {
        try
        {
            if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            {
                var psi = new ProcessStartInfo
                {
                    FileName = "nvidia-smi",
                    Arguments = "--query-gpu=memory.free --format=csv,noheader,nounits",
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    CreateNoWindow = true
                };
                using var p = Process.Start(psi);
                if (p != null)
                {
                    var output = p.StandardOutput.ReadToEnd().Trim();
                    p.WaitForExit();
                    if (long.TryParse(output, out var mb)) return mb;
                }
            }
        }
        catch { }
        return 0;
    }

    private string QueryGpuName()
    {
        try
        {
            if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            {
                var psi = new ProcessStartInfo
                {
                    FileName = "nvidia-smi",
                    Arguments = "--query-gpu=name --format=csv,noheader",
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    CreateNoWindow = true
                };
                using var p = Process.Start(psi);
                if (p != null)
                {
                    var output = p.StandardOutput.ReadToEnd().Trim();
                    p.WaitForExit();
                    if (!string.IsNullOrEmpty(output)) return output;
                }
            }
        }
        catch { }
        return "NVIDIA GPU";
    }

    public int RecommendedGpuLayers(long modelSizeMb, int headroomMb = 512)
    {
        if (!_cudaAvailable || _vramFreeMb <= 0) return 0;
        var usable = _vramFreeMb - headroomMb;
        if (usable <= 0) return 0;
        var layers = (int)(usable * 1024.0 * 1024.0 / (modelSizeMb * 1024.0 * 1024.0 / 35.0));
        return Math.Max(0, Math.Min(layers, 35));
    }
}