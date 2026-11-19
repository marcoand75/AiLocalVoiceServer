using System.Diagnostics;
using AiLocalVoiceServer.Models;
using SherpaOnnx;

namespace AiLocalVoiceServer.Services;

/// <summary>
/// Speech-to-text backed by sherpa-onnx OfflineRecognizer (NeMo Parakeet transducer).
/// Requires the Parakeet model files (encoder/decoder/joiner/tokens) to be present;
/// otherwise the service stays unloaded and calls fail with ModelNotLoadedException.
/// </summary>
public partial class SpeechToTextService : ISpeechToTextService
{
    private readonly ILogger<SpeechToTextService> _logger;
    private readonly IConfiguration _config;
    private readonly IAudioConverterService _audio;
    private readonly IHardwareCapabilityService _hw;
    private readonly IWebHostEnvironment? _env;
    private readonly object _lock = new();

    // ---- LFM3-Audio STT: llama-server with the audio projector, no Python.
    private bool _isLfm3;
    private string _lfm3Model = "";
    private string _lfm3Mmproj = "";
    private int _lfm3Port;
    private string _lfm3BaseUrl = "";
    private Process? _lfm3Process;
    private static readonly HttpClient Http = new() { Timeout = Timeout.InfiniteTimeSpan };
    private OfflineRecognizer? _recognizer;
    private string _provider = "CPU";
    private bool _disposed;

    public Task<bool> IsLoaded => Task.FromResult(_recognizer != null || _isLfm3);

    public SpeechToTextService(ILogger<SpeechToTextService> logger, IConfiguration config, IAudioConverterService audio, IHardwareCapabilityService hw, IWebHostEnvironment? env = null)
    {
        _logger = logger;
        _config = config;
        _audio = audio;
        _hw = hw;
        _env = env;
    }

    public Task LoadAsync(CancellationToken ct = default)
    {
        if (_recognizer != null) return Task.CompletedTask;

        var stt = _config.GetSection("Models:Stt");

        // 0. LFM3-Audio (LiquidAI): llama-server with the audio projector.
        if (string.Equals(stt["Provider"], "lfm3", StringComparison.OrdinalIgnoreCase))
            return LoadLfm3SttAsync(ct);

        _isLfm3 = false;
        var parakeet = stt.GetSection("Parakeet");
        var basePath = ModelPaths.ResolveBasePath(_config, _env);
        var encoder = Path.Combine(basePath, parakeet["Encoder"] ?? "");
        var decoder = Path.Combine(basePath, parakeet["Decoder"] ?? "");
        var joiner = Path.Combine(basePath, parakeet["Joiner"] ?? "");
        var tokens = Path.Combine(basePath, parakeet["Tokens"] ?? "");

        var missing = new[] { encoder, decoder, joiner, tokens }.Where(p => !File.Exists(p)).ToList();
        if (missing.Count > 0)
        {
            _logger.LogInformation(
                "Parakeet STT model files not found ({Missing}); speech recognition disabled until models are placed under {BasePath}",
                string.Join(", ", missing.Select(Path.GetFileName)), basePath);
            return Task.CompletedTask;
        }

        try
        {
            var threads = parakeet["NumThreads"] is { } nt && int.TryParse(nt, out var n) ? n : 2;
            _provider = parakeet["Provider"] ?? (_hw.UseGpu && _hw.CudaAvailable ? "cuda" : "cpu");

            var config = new OfflineRecognizerConfig();
            config.ModelConfig.Transducer.Encoder = encoder;
            config.ModelConfig.Transducer.Decoder = decoder;
            config.ModelConfig.Transducer.Joiner = joiner;
            config.ModelConfig.Tokens = tokens;
            config.ModelConfig.NumThreads = threads;
            config.ModelConfig.Provider = _provider;
            config.ModelConfig.ModelType = "nemo_transducer";
            config.ModelConfig.Debug = 0;

            _recognizer = new OfflineRecognizer(config);
            _logger.LogInformation("Parakeet STT loaded: encoder={Encoder} provider={Provider} threads={Threads}",
                encoder, _provider, threads);
        }
        catch (Exception ex)
        {
            _recognizer = null;
            _logger.LogError(ex, "Failed to initialize Parakeet OfflineRecognizer; speech recognition disabled");
        }

        return Task.CompletedTask;
    }

    public Task ReloadAsync(CancellationToken ct = default)
    {
        lock (_lock)
        {
            _recognizer?.Dispose();
            _recognizer = null;
        }
        return LoadAsync(ct);
    }

    public Task StopAsync(CancellationToken ct = default)
    {
        lock (_lock)
        {
            _recognizer?.Dispose();
            _recognizer = null;
        }
        return Task.CompletedTask;
    }

    public async Task<TranscriptionResponse> TranscribeAsync(byte[] pcm16kMono, string? language = null, CancellationToken ct = default)
    {
        if (_isLfm3) return await TranscribeLfm3Async(pcm16kMono, language, ct);
        return await Task.Run(() => TranscribePcm(pcm16kMono, language), ct);
    }

    public async Task<TranscriptionResponse> TranscribeFileAsync(string filePath, string? language = null, CancellationToken ct = default)
    {
        var pcm = await _audio.ToPcm16kMonoAsync(filePath, ct);
        return await TranscribeAsync(pcm, language, ct);
    }

    private TranscriptionResponse TranscribePcm(byte[] pcm16kMono, string? language)
    {
        var sw = Stopwatch.StartNew();

        var recognizer = _recognizer;
        if (recognizer == null)
        {
            throw new ModelNotLoadedException("Speech recognition model (Parakeet) is not loaded. Place the Parakeet ONNX files under the configured Models:BasePath.");
        }

        if (pcm16kMono.Length < 2)
        {
            return new TranscriptionResponse
            {
                Success = true,
                Text = string.Empty,
                Language = language ?? "auto",
                DurationMs = 0
            };
        }

        var samples = PcmToFloat(pcm16kMono);

        string text;
        lock (_lock)
        {
            using var stream = recognizer.CreateStream();
            stream.AcceptWaveform(16000, samples);
            recognizer.Decode(stream);
            text = stream.Result.Text?.Trim() ?? string.Empty;
        }

        sw.Stop();
        return new TranscriptionResponse
        {
            Success = true,
            Text = text,
            Language = language ?? "auto",
            DurationMs = sw.Elapsed.TotalMilliseconds
        };
    }

    private static float[] PcmToFloat(byte[] pcm)
    {
        var count = pcm.Length / 2;
        var samples = new float[count];
        for (int i = 0; i < count; i++)
        {
            short s = BitConverter.ToInt16(pcm, i * 2);
            samples[i] = s / 32768f;
        }
        return samples;
    }

    public ValueTask DisposeAsync()
    {
        if (_disposed) return ValueTask.CompletedTask;
        _disposed = true;
        lock (_lock)
        {
            _recognizer?.Dispose();
            _recognizer = null;
            _isLfm3 = false;
            StopLfm3Process();
        }
        return ValueTask.CompletedTask;
    }
}
