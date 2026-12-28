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
    private int _probedCudaDeviceId;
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
        var cudaDeviceId = int.TryParse(_config["Hardware:CudaDeviceId"], out var cid) ? cid : 0;
        if (_cudaChecked && (_probedDeviceMode != deviceMode || _probedForceCpuOnly != forceCpuOnly || _probedCudaDeviceId != cudaDeviceId))
        {
            _logger.LogInformation("The device mode changed to {Device} (GPU #{Id}); hardware is probed again", deviceMode, cudaDeviceId);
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
                ProbeCuda(cudaDeviceId);
            }
            else if (ForceCpuOnly)
            {
                _cudaAvailable = false;
                _logger.LogInformation("CPU-only mode forced by configuration");
            }
            _probedDeviceMode = deviceMode;
            _probedForceCpuOnly = forceCpuOnly;
            _probedCudaDeviceId = cudaDeviceId;
        }

        var effectiveCuda = UseGpu && _cudaAvailable;
        var isOmni = string.Equals(_config["Models:Llm:Provider"], "omni", StringComparison.OrdinalIgnoreCase);

        string sttMode;
        if (isOmni)
        {
            var omniNgl = int.TryParse(_config["Models:Omni:NGpuLayers"], out var ongl) ? ongl : 99;
            sttMode = effectiveCuda && omniNgl > 0 ? "CUDA" : "CPU";
        }
        else if (string.Equals(_config["Models:Stt:Provider"], "lfm3", StringComparison.OrdinalIgnoreCase))
        {
            var lfmSttNgl = int.TryParse(_config["Models:Stt:Lfm3:NGpuLayers"] ?? _config["Models:Stt:Lfm3:GpuLayers"], out var sngl) ? sngl : 0;
            sttMode = effectiveCuda && lfmSttNgl > 0 ? "CUDA" : "CPU";
        }
        else
        {
            var parakeetProvider = _config["Models:Stt:Parakeet:Provider"];
            var sttProvider = _config["Models:Stt:Provider"];
            var wantsCuda = string.Equals(parakeetProvider, "cuda", StringComparison.OrdinalIgnoreCase)
                || (string.IsNullOrWhiteSpace(parakeetProvider) && string.Equals(sttProvider, "cuda", StringComparison.OrdinalIgnoreCase));
            sttMode = effectiveCuda && wantsCuda ? "CUDA" : "CPU";
        }

        string ttsMode;
        if (isOmni)
        {
            var omniNgl = int.TryParse(_config["Models:Omni:NGpuLayers"], out var ongl) ? ongl : 99;
            ttsMode = effectiveCuda && omniNgl > 0 ? "CUDA" : "CPU";
        }
        else
        {
            var ttsProvider = _config["Models:Tts:Provider"];
            if (string.Equals(ttsProvider, "qwen", StringComparison.OrdinalIgnoreCase))
                ttsMode = effectiveCuda && !string.Equals(_config["Models:Tts:Qwen:Device"], "cpu", StringComparison.OrdinalIgnoreCase) ? "CUDA" : "CPU";
            else if (string.Equals(ttsProvider, "lfm3", StringComparison.OrdinalIgnoreCase))
                ttsMode = effectiveCuda && (!int.TryParse(_config["Models:Tts:Lfm3:NGpuLayers"], out var tngl) || tngl > 0) ? "CUDA" : "CPU";
            else
                ttsMode = effectiveCuda && !string.Equals(ttsProvider, "cpu", StringComparison.OrdinalIgnoreCase) ? "CUDA" : "CPU";
        }

        var telemetry = new HardwareTelemetry
        {
            LlmMode = effectiveCuda ? "CUDA" : "CPU",
            SttMode = sttMode,
            TtsMode = ttsMode,
            GpuAvailable = _cudaAvailable,
            GpuName = _gpuName,
            VramTotalMb = _vramTotalMb,
            VramFreeMb = _vramFreeMb,
            CpuThreads = _cpuThreads
        };
        return Task.FromResult(telemetry);
    }

    private void ProbeCuda(int cudaDeviceId)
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
                QueryNvidiaSmi(cudaDeviceId);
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

    private void QueryNvidiaSmi(int cudaDeviceId)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "nvidia-smi",
                Arguments = $"-i {Math.Max(0, cudaDeviceId)} --query-gpu=name,memory.total,memory.free --format=csv,noheader,nounits",
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            using var p = Process.Start(psi);
            if (p == null) return;
            var output = p.StandardOutput.ReadToEnd().Trim();
            if (!p.WaitForExit(3000))
            {
                try { p.Kill(entireProcessTree: true); } catch { }
                return;
            }
            var firstLine = output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault();
            if (string.IsNullOrWhiteSpace(firstLine)) return;
            var parts = firstLine.Split(',', StringSplitOptions.TrimEntries);
            if (parts.Length >= 1 && !string.IsNullOrEmpty(parts[0])) _gpuName = parts[0];
            if (parts.Length >= 2 && long.TryParse(parts[1], out var total)) _vramTotalMb = total;
            if (parts.Length >= 3 && long.TryParse(parts[2], out var free)) _vramFreeMb = free;
        }
        catch { }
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