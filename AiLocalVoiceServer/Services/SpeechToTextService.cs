using System.Diagnostics;
using System.Net.Http.Headers;
using System.Text.Json;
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

    // ---- Omni: the recognition is served by the same llama-server that answers the chat.
    private bool _isOmni;
    private readonly IChatInferenceService? _llm;
    private string _lfm3Model = "";
    private string _lfm3Mmproj = "";
    private int _lfm3Port;
    private string _lfm3BaseUrl = "";
    private Process? _lfm3Process;
    private static readonly HttpClient Http = new() { Timeout = Timeout.InfiniteTimeSpan };
    private OfflineRecognizer? _recognizer;
    private string _provider = "CPU";
    private bool _disposed;

    public Task<bool> IsLoaded =>
        _isOmni ? (_llm?.IsLoaded ?? Task.FromResult(false))
                : Task.FromResult(_recognizer != null || _isLfm3);

    public SpeechToTextService(ILogger<SpeechToTextService> logger, IConfiguration config, IAudioConverterService audio,
        IHardwareCapabilityService hw, IWebHostEnvironment? env = null, IChatInferenceService? llm = null)
    {
        _logger = logger;
        _config = config;
        _audio = audio;
        _hw = hw;
        _env = env;
        _llm = llm;
    }

    public Task LoadAsync(CancellationToken ct = default)
    {
        if (_recognizer != null || _isLfm3 || _isOmni) return Task.CompletedTask;

        var stt = _config.GetSection("Models:Stt");

        // 0. Omni (LFM3-Omni): the chat server already listens, so the recognition is a
        // request to it. No model is loaded here: one process for everything.
        if (string.Equals(_config["Models:Llm:Provider"], "omni", StringComparison.OrdinalIgnoreCase))
        {
            _isOmni = true;
            _isLfm3 = false;
            _recognizer = null;
            _logger.LogInformation("STT: served by the omni engine (llama-server /v1/audio/transcriptions)");
            return Task.CompletedTask;
        }
        _isOmni = false;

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
            var requestedProvider = parakeet["Provider"]?.Trim().ToLowerInvariant();
            _provider = (_hw.UseGpu && _hw.CudaAvailable)
                ? (string.IsNullOrWhiteSpace(requestedProvider) ? "cuda" : requestedProvider)
                : "cpu";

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
            _isLfm3 = false;
            _isOmni = false;   // the mode is decided again by LoadAsync
            _provider = "cpu";
            StopLfm3Process();
        }
        return LoadAsync(ct);
    }

    public Task StopAsync(CancellationToken ct = default)
    {
        lock (_lock)
        {
            _recognizer?.Dispose();
            _recognizer = null;
            _isLfm3 = false;
            _isOmni = false;
            _provider = "cpu";
            StopLfm3Process();
        }
        return Task.CompletedTask;
    }

    public async Task<TranscriptionResponse> TranscribeAsync(byte[] pcm16kMono, string? language = null, CancellationToken ct = default)
    {
        if (_isOmni) return await TranscribeOmniAsync(pcm16kMono, language, ct);
        if (_isLfm3) return await TranscribeLfm3Async(pcm16kMono, language, ct);
        return await Task.Run(() => TranscribePcm(pcm16kMono, language), ct);
    }

    public async Task<TranscriptionResponse> TranscribeFileAsync(string filePath, string? language = null, CancellationToken ct = default)
    {
        var pcm = await _audio.ToPcm16kMonoAsync(filePath, ct);
        return await TranscribeAsync(pcm, language, ct);
    }

    /// <summary>
    /// Recognition with the omni model: the llama-server that answers the chat transcribes the
    /// audio (/v1/audio/transcriptions). The language is passed with the prompt of the command
    /// line, "Perform ASR in &lt;language&gt;.".
    /// </summary>
    private async Task<TranscriptionResponse> TranscribeOmniAsync(byte[] pcm16kMono, string? language, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var baseUrl = _llm?.BaseUrl;
        if (string.IsNullOrEmpty(baseUrl))
            throw new ModelNotLoadedException("The omni engine is not running: start it with POST /api/services/llm/start.");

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

        var lang = (language ?? string.Empty).Trim();
        var wav = await _audio.WavFromPcmAsync(pcm16kMono, 16000);

        using var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(wav);
        file.Headers.ContentType = new MediaTypeHeaderValue("audio/wav");
        form.Add(file, "file", "audio.wav");

        var hasLanguage = lang.Length > 0 && !string.Equals(lang, "auto", StringComparison.OrdinalIgnoreCase);
        if (hasLanguage)
        {
            form.Add(new StringContent(lang), "language");
            form.Add(new StringContent($"Perform ASR in {OmniLanguageName(lang)}."), "prompt");
        }

        HttpResponseMessage resp;
        try
        {
            resp = await Http.PostAsync($"{baseUrl}/v1/audio/transcriptions", form, ct);
        }
        catch (HttpRequestException ex)
        {
            _logger.LogError(ex, "The omni engine is not reachable at {Url}", baseUrl);
            throw new ModelNotLoadedException(
                "The omni engine is not reachable (llama-server stopped): start it with POST /api/services/llm/start.");
        }

        using (resp)
        {
            var body = await resp.Content.ReadAsStringAsync(ct);
            if (!resp.IsSuccessStatusCode)
            {
                _logger.LogWarning("Omni transcription answered {Code}: {Body}", (int)resp.StatusCode, body);
                throw new ModelNotLoadedException($"Omni transcription error {(int)resp.StatusCode}");
            }

            string text;
            try
            {
                using var doc = JsonDocument.Parse(body);
                text = doc.RootElement.TryGetProperty("text", out var t) ? t.GetString() ?? string.Empty : string.Empty;
            }
            catch (JsonException)
            {
                // A server that answered plain text: it is the transcript anyway.
                text = body.Trim();
            }

            sw.Stop();
            return new TranscriptionResponse
            {
                Success = true,
                Text = text.Trim(),
                Language = hasLanguage ? lang : "auto",
                DurationMs = sw.Elapsed.TotalMilliseconds
            };
        }
    }

    /// <summary>The language of the omni prompt: the model card uses the English name.</summary>
    private static string OmniLanguageName(string code) => code.ToLowerInvariant() switch
    {
        "it" => "Italian",
        "en" => "English",
        "fr" => "French",
        "es" => "Spanish",
        "de" => "German",
        "pt" => "Portuguese",
        "ja" => "Japanese",
        "ko" => "Korean",
        "ru" => "Russian",
        "zh" => "Chinese",
        "ar" => "Arabic",
        "da" => "Danish",
        "el" => "Greek",
        "fi" => "Finnish",
        "he" => "Hebrew",
        "nl" => "Dutch",
        "pl" => "Polish",
        "sv" => "Swedish",
        "tr" => "Turkish",
        "hi" => "Hindi",
        "id" => "Indonesian",
        "th" => "Thai",
        "vi" => "Vietnamese",
        _ => code,
    };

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
            _isOmni = false;
            StopLfm3Process();
        }
        return ValueTask.CompletedTask;
    }
}
