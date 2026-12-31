using System.Diagnostics;
using System.Speech.Synthesis;
using System.Globalization;
using System.Text;
using AiLocalVoiceServer.Models;
using ElBruno.QwenTTS.Models;
using ElBruno.QwenTTS.Pipeline;
using ElBruno.QwenTTS.VoiceCloning.Models;
using ElBruno.QwenTTS.VoiceCloning.Pipeline;
using Microsoft.ML.OnnxRuntime;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;
using SherpaOnnx;

namespace AiLocalVoiceServer.Services;

/// <summary>
/// Text-to-speech. Primary engine: Supertonic (sherpa-onnx, 31 languages incl. Italian,
/// 10 speakers, CPU). Fallback: Kokoro (English only) + Windows SAPI for other
/// languages when Supertonic model files are not present.
/// The audio returned by the API is ALWAYS a WAV 24 kHz / 16 bit / mono: the engines
/// work at their own rate (Supertonic at 44.1 kHz) and the answer is resampled here, so
/// the contract of the API does not depend on the engine that is loaded.
/// </summary>
public class TextToSpeechService : ITextToSpeechService
{
    /// <summary>The rate of the audio returned by the API (the contract of v1.0.0).</summary>
    public const int OutputSampleRate = 24000;

    private readonly ILogger<TextToSpeechService> _logger;
    private readonly IConfiguration _config;
    private readonly IHardwareCapabilityService _hw;
    private readonly IAudioConverterService _audio;
    private readonly IWebHostEnvironment? _env;
    private readonly IQwenVoiceStore _voiceStore;
    private readonly object _lock = new();
    private OfflineTts? _tts;          // Kokoro or Supertonic (both use OfflineTts)
    private bool _isSupertonic;
    private int _sampleRate = 24000;
    private int _numSpeakers = 1;
    private string _provider = "cpu";
    private int TtsSteps = 8;  // the flow-matching steps of Supertonic (Models:Tts:Supertonic:NumSteps)
    private bool _disposed;

    // ---- Qwen3-TTS (ONNX, no Python): TtsPipeline for the 9 preset voices,
    // ---- VoiceClonePipeline for the cloned ones (reference audio).
    private TtsPipeline? _qwenTts;
    private VoiceClonePipeline? _qwenClone;
    private bool _isQwen;
    private bool _qwenSelected;
    private string _qwenVariant = "0.6b";
    private string _qwenMode = "presets";
    private string _qwenDevice = "cuda";
    private string _qwenSpeaker = "ryan";
    private string _qwenReferencesDir = "";
    private string _qwenVocoderDevice = "cpu";
    private string _qwenEffects = "none";

    // ---- LFM3-Audio (LiquidAI): GGUF + mmproj, executed with llama-tts (no Python).
    private bool _isLfm3;
    private string _lfm3Model = "";
    private string _lfm3Mmproj = "";
    private string _lfm3Voice = "female";
    private string _lfm3SpeakerFile = "";
    private string? _lfm3TtsExe;
    private int _lfm3NGpu = 99;
    private int _lfm3Threads = 4;
    private int _qwenCudaDeviceId;
    private List<TtsVoiceInfo> _qwenVoices = new();

    // ---- VoxCPM2 (48 kHz native, GGUF + BF16 mmproj via llama-server sidecar + llama-tts cloning) ----
    private VoxCpm2Engine? _voxCpm2;
    private bool _isVoxCpm2;
    private string _voxModel = "";
    private string _voxMmproj = "";
    private string _voxLlamaDir = "";
    private int _voxPort = 18085;
    private int _voxNGpu = 99;
    private int _voxThreads = 6;
    private int _voxFlowSteps = 10;
    private float _voxCfgScale = 2.0f;
    private float _voxTemp = 1.0f;
    private string _voxVoice = "design:radio_m";
    private int _voxMaxChars = 180;
    private int _voxCrossfadeMs = 15;
    private string _voxEffects = "none";

    // ---- Omni (LiquidAI LFM3-Omni): the synthesis is served by the same llama-server as
    // ---- the chat and the recognition (POST /tts). No local model is loaded.
    private bool _isOmni;
    private readonly IChatInferenceService? _llm;
    private static readonly HttpClient Http = new() { Timeout = Timeout.InfiniteTimeSpan };

    public Task<bool> IsLoaded =>
        _isVoxCpm2 ? Task.FromResult(_voxCpm2?.IsRunning == true || (!string.IsNullOrEmpty(_voxModel) && File.Exists(_voxModel)))
        : _isOmni ? (_llm?.IsLoaded ?? Task.FromResult(false))
                  : Task.FromResult(_tts != null || _qwenTts != null || _qwenClone != null || _isLfm3);

    /// <summary>
    /// The Qwen3-TTS voices, for the settings page: the nine presets of the model and the
    /// custom cloned voices managed locally by the app. Independent of the loaded engine.
    /// </summary>
    public QwenVoicesInfo GetQwenVoices()
    {
        var referencesDir = _voiceStore.GetVoicesDir();

        // Always expose all built-in presets (even if Qwen is currently in clone mode or
        // stopped) so the Settings selector can switch cleanly between presets / clone / both.
        var presets = _qwenTts?.Speakers is { Count: > 0 } loaded
            ? loaded.ToList()
            : Enum.GetValues<QwenVoicePreset>().Select(preset => preset.ToSpeakerName()).ToList();

        var (activeVariant, activeInt4) = ResolveQwenModel(_qwenVariant);
        var (_, baseDir) = ResolveQwenDirs(activeVariant, activeInt4, _config["Models:Tts:Qwen:ModelDir"]);
        var customVoices = _voiceStore.List().ToList();

        return new QwenVoicesInfo
        {
            ReferencesDir = referencesDir,
            ModelDir = baseDir,
            Presets = presets,
            Cloned = customVoices.Select(v => new TtsVoiceInfo
            {
                Id = "clone:" + v.Id,
                Name = v.Name,
                Kind = "cloned",
            }).ToList(),
            CustomVoices = customVoices,
            CloneLoaded = _qwenClone != null,
            BaseAvailable = VoiceCloningDownloader.IsModelDownloaded(baseDir),
        };
    }

    /// <summary>
    /// Pre-encodes both the ECAPA-TDNN speaker embedding (embedding.f32) and, when the
    /// speech tokenizer ONNX model (tokenizer12hz_encode.onnx) is available, the quantized
    /// ICL codec codes (codes.bin) for zero-overhead full In-Context Learning cloning.
    /// Works both when the Base pipeline is loaded and offline on CPU.
    /// </summary>
    public async Task<QwenCustomVoice?> EncodeQwenVoiceAsync(string id, CancellationToken ct = default)
    {
        var voice = _voiceStore.Get(id);
        if (voice == null) return null;

        var refPath = _voiceStore.GetReferenceAudioPath(voice.Id);
        if (string.IsNullOrEmpty(refPath) || !File.Exists(refPath))
            throw new FileNotFoundException($"Audio di riferimento non trovato per la voce '{voice.Name}'.", refPath);

        return await Task.Run(() =>
        {
            ct.ThrowIfCancellationRequested();
            var (variant, int4) = ResolveQwenModel(_qwenVariant);
            var (_, baseDir) = ResolveQwenDirs(variant, int4, _config["Models:Tts:Qwen:ModelDir"]);

            float[] embedding;
            if (_qwenClone != null)
            {
                embedding = _qwenClone.ExtractSpeakerEmbedding(refPath);
            }
            else
            {
                var encoderPath = Path.Combine(baseDir, "speaker_encoder.onnx");
                if (!File.Exists(encoderPath))
                    throw new ModelNotLoadedException(
                        $"Modello speaker_encoder.onnx non trovato in {baseDir}. Scarica Qwen3-TTS Base per pre-codificare le voci.");

                using var encoder = new SpeakerEncoder(encoderPath, () => new Microsoft.ML.OnnxRuntime.SessionOptions());
                embedding = encoder.EncodeFromWav(refPath);
            }

            if (embedding == null || embedding.Length == 0)
                throw new InvalidOperationException($"Speaker embedding vuoto per la voce '{voice.Name}'.");

            _voiceStore.SaveEmbedding(voice.Id, embedding);

            // Also pre-encode quantized ICL codec codes [1, T, 16] when tokenizer12hz_encode.onnx exists.
            int iclFrames = 0;
            try
            {
                var tokenizerPath = Path.Combine(baseDir, "tokenizer12hz_encode.onnx");
                if (File.Exists(tokenizerPath))
                {
                    var codes = QwenVoiceStore.EncodeIclAudioCodes(tokenizerPath, refPath);
                    if (codes is { Length: > 0 })
                    {
                        _voiceStore.SaveAudioCodes(voice.Id, codes);
                        iclFrames = codes.GetLength(1);
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Qwen3-TTS ICL codec pre-encoding skipped for '{Id}'", voice.Id);
            }

            lock (_lock)
            {
                if (_isQwen) BuildQwenVoices();
            }
            _logger.LogInformation("Qwen3-TTS voice pre-encoded: {Id} ({Name}, dim={Dim}, iclFrames={Frames})",
                voice.Id, voice.Name, embedding.Length, iclFrames);
            return _voiceStore.Get(voice.Id);
        }, ct);
    }

    /// <summary>Pre-encodes all local cloned voices missing embedding.f32 or ICL codes.bin.</summary>
    public async Task<int> EncodeAllQwenVoicesAsync(CancellationToken ct = default)
    {
        var (variant, int4) = ResolveQwenModel(_qwenVariant);
        var (_, baseDir) = ResolveQwenDirs(variant, int4, _config["Models:Tts:Qwen:ModelDir"]);
        var hasTokenizer = File.Exists(Path.Combine(baseDir, "tokenizer12hz_encode.onnx"));

        var missing = _voiceStore.List()
            .Where(v => v.AudioAvailable && (!v.Encoded || (hasTokenizer && !v.IclEncoded)))
            .ToList();
        var count = 0;
        foreach (var v in missing)
        {
            ct.ThrowIfCancellationRequested();
            await EncodeQwenVoiceAsync(v.Id, ct);
            count++;
        }
        return count;
    }

    /// <summary>
    /// Downloads the Qwen3-TTS Base model (voice cloning, about 5.5 GB) when it is missing,
    /// then reloads the TTS engine so the cloned voices become usable.
    /// </summary>
    public async Task<bool> DownloadQwenBaseAsync(CancellationToken ct = default)
    {
        var section = _config.GetSection("Models:Tts:Qwen");
        var (variant, int4) = ResolveQwenModel(_qwenVariant);
        var (_, dir) = ResolveQwenDirs(variant, int4, section["ModelDir"]);

        if (VoiceCloningDownloader.IsModelDownloaded(dir))
        {
            _logger.LogInformation("Qwen3-TTS Base: the model is already present in {Dir}", dir);
            await ReloadAsync(ct);
            return true;
        }

        _logger.LogInformation("Qwen3-TTS Base: download started in {Dir} (~5.5 GB)", dir);
        await VoiceCloningDownloader.DownloadModelAsync(dir, VoiceCloningDownloader.DefaultRepoId,
            new Progress<ModelDownloadProgress>(p => _logger.LogInformation("Qwen TTS base: {Message}", p.Message)), ct);

        var ok = VoiceCloningDownloader.IsModelDownloaded(dir);
        if (ok)
        {
            _logger.LogInformation("Qwen3-TTS Base: download complete");
            await ReloadAsync(CancellationToken.None);
        }
        else
        {
            _logger.LogError("Qwen3-TTS Base: the model is still missing in {Dir} after the download", dir);
        }

        return ok;
    }

    public TtsInfo GetInfo()
    {
        lock (_lock)
        {
            if (_isVoxCpm2)
            {
                var voices = VoxCpm2Engine.DesignPresets
                    .Select(p => new TtsVoiceInfo { Id = p.Id, Name = p.Name, Kind = "preset" })
                    .ToList();
                foreach (var v in _voiceStore.List())
                {
                    if (v.AudioAvailable)
                        voices.Add(new TtsVoiceInfo { Id = $"clone:{v.Id}", Name = v.Name, Kind = "cloned" });
                }
                return new TtsInfo
                {
                    Engine = "voxcpm2",
                    SampleRate = 48000,
                    OutputSampleRate = 48000,
                    Speakers = voices.Count,
                    Voices = voices,
                    Languages = new List<string> { "it", "en", "fr", "es", "de", "pt", "ja", "ko", "ru", "zh" },
                    Provider = _provider,
                    Loaded = _voxCpm2?.IsRunning == true || (!string.IsNullOrEmpty(_voxModel) && File.Exists(_voxModel)),
                };
            }

            if (_isOmni)
            {
                return new TtsInfo
                {
                    Engine = "lfm3-omni",
                    SampleRate = 24000,
                    OutputSampleRate = OutputSampleRate,
                    Speakers = 2,
                    Voices = new List<TtsVoiceInfo>
                    {
                        new() { Id = "female", Name = "LFM3-Omni · Female", Kind = "preset" },
                        new() { Id = "male", Name = "LFM3-Omni · Male", Kind = "preset" },
                    },
                    Languages = new List<string>
                    {
                        "it", "en", "fr", "es", "de", "pt", "ja", "ko", "ru", "zh",
                        "ar", "da", "el", "fi", "he", "nl", "pl", "sv", "tr",
                        "hi", "id", "th", "vi",
                    },
                    Provider = "llama.cpp",
                    Loaded = _llm != null && _llm.IsLoaded.GetAwaiter().GetResult(),
                };
            }

            if (_qwenSelected)
            {
                return new TtsInfo
                {
                    Engine = "qwen3-tts",
                    SampleRate = 24000,
                    OutputSampleRate = OutputSampleRate,
                    Speakers = _qwenVoices.Count,
                    Voices = _qwenVoices,
                    Languages = new List<string> { "it", "en", "fr", "es", "de", "pt", "ja", "ko", "ru", "zh" },
                    Provider = _provider,
                    Loaded = _qwenTts != null || _qwenClone != null,
                };
            }

            if (_isLfm3)
            {
                return new TtsInfo
                {
                    Engine = "lfm3-audio",
                    SampleRate = _sampleRate,
                    OutputSampleRate = OutputSampleRate,
                    Speakers = 2,
                    Voices = new List<TtsVoiceInfo>
                    {
                        new() { Id = "female", Name = "LFM3 · Female", Kind = "preset" },
                        new() { Id = "male", Name = "LFM3 · Male", Kind = "preset" },
                    },
                    Languages = new List<string>
                    {
                        "it", "en", "fr", "es", "de", "pt", "ja", "ko", "ru", "zh",
                        "ar", "da", "el", "fi", "he", "nl", "pl", "sv", "tr",
                    },
                    Provider = _provider,
                    Loaded = _isLfm3,
                };
            }

            return new TtsInfo
            {
                Engine = _tts == null ? "none" : (_isSupertonic ? "supertonic" : "kokoro"),
                SampleRate = _sampleRate,
                OutputSampleRate = OutputSampleRate,
                Speakers = _numSpeakers,
                Voices = new List<TtsVoiceInfo>(),
                Languages = _isSupertonic
                    ? new List<string> { "en", "it", "fr", "es", "de" }
                    : new List<string> { "en" },
                Provider = _provider,
                Loaded = _tts != null,
            };
        }
    }

    public TextToSpeechService(ILogger<TextToSpeechService> logger, IConfiguration config, IAudioConverterService audio, IHardwareCapabilityService hw, IWebHostEnvironment? env = null, IChatInferenceService? llm = null, IQwenVoiceStore? voiceStore = null)
    {
        _logger = logger;
        _config = config;
        _hw = hw;
        _audio = audio;
        _env = env;
        _llm = llm;
        _voiceStore = voiceStore ?? new QwenVoiceStore(config, Microsoft.Extensions.Logging.Abstractions.NullLogger<QwenVoiceStore>.Instance, env);
    }

    public Task LoadAsync(CancellationToken ct = default)
    {
        if (_tts != null || _isQwen || _isLfm3 || _isOmni) return Task.CompletedTask;

        var basePath = ModelPaths.ResolveBasePath(_config, _env);
        var tts = _config.GetSection("Models:Tts");

        // 0. VoxCPM2 (48 kHz native): explicitly requested even if LLM provider is "omni".
        var requestedProvider = _config["Models:Tts:Provider"]?.Trim().ToLowerInvariant() ?? "";
        if (requestedProvider == "voxcpm2")
            return LoadVoxCpm2Async(ct);

        // 0. Omni (LFM3-Omni): the chat server already listens and speaks, so the synthesis
        // is a request to it. No local engine is loaded: one process for everything.
        if (string.Equals(_config["Models:Llm:Provider"], "omni", StringComparison.OrdinalIgnoreCase))
        {
            _isOmni = true;
            _isLfm3 = false;
            _isQwen = false;
            _isVoxCpm2 = false;
            _qwenSelected = false;
            _tts = null;
            _logger.LogInformation("TTS: served by the omni engine (llama-server /tts)");
            return Task.CompletedTask;
        }
        _isOmni = false;

        // 0. Qwen3-TTS (ONNX, no Python): chosen with Models:Tts:Provider = "qwen".
        if (requestedProvider == "qwen")
            return LoadQwenAsync(ct);
        if (requestedProvider == "lfm3")
            return LoadLfm3Async(ct);

        _isQwen = false;
        _qwenSelected = false;

        // 1. Try Supertonic (multilingual, incl. Italian)
        var sup = tts.GetSection("Supertonic");
        var dp = sup["DurationPredictor"];
        if (!string.IsNullOrEmpty(dp))
        {
            var dur = Path.Combine(basePath, dp);
            var te = Path.Combine(basePath, sup["TextEncoder"] ?? "");
            var ve = Path.Combine(basePath, sup["VectorEstimator"] ?? "");
            var vo = Path.Combine(basePath, sup["Vocoder"] ?? "");
            var tj = Path.Combine(basePath, sup["TtsJson"] ?? "");
            var ui = Path.Combine(basePath, sup["UnicodeIndexer"] ?? "");
            var vs = Path.Combine(basePath, sup["VoiceStyle"] ?? "");
            if (File.Exists(dur) && File.Exists(te) && File.Exists(ve) && File.Exists(vo) && File.Exists(tj) && File.Exists(ui) && File.Exists(vs))
            {
                try
                {
                    var threads = sup["NumThreads"] is { } nt && int.TryParse(nt, out var n) ? n : 2;
                    // The flow-matching steps: 8 is the quality of the model, fewer steps
                // are faster (the encoder runs once per step). 6 is a good compromise.
                var steps = sup["NumSteps"] is { } ns && int.TryParse(ns, out var nsteps) ? nsteps : 8;
                    // The provider comes from the configuration (Models:Tts:Provider): with
                    // "cuda" the synthesis runs on the GPU with ONNX Runtime. If the CUDA
                    // provider cannot be loaded (missing cudart/cudnn), sherpa-onnx falls
                    // back to the processor by itself.
                    var configuredProvider = _config["Models:Tts:Provider"]?.Trim().ToLowerInvariant();
                    _provider = (_hw.UseGpu && _hw.CudaAvailable)
                        ? (string.IsNullOrWhiteSpace(configuredProvider) || configuredProvider == "auto" ? "cuda" : configuredProvider)
                        : "cpu";
                    var config = new OfflineTtsConfig();
                    config.Model.Supertonic.DurationPredictor = dur;
                    config.Model.Supertonic.TextEncoder = te;
                    config.Model.Supertonic.VectorEstimator = ve;
                    config.Model.Supertonic.Vocoder = vo;
                    config.Model.Supertonic.TtsJson = tj;
                    config.Model.Supertonic.UnicodeIndexer = ui;
                    config.Model.Supertonic.VoiceStyle = vs;
                    config.Model.NumThreads = threads;
                    config.Model.Provider = _provider;
                    config.Model.Debug = 0;
                    var ttsEng = new OfflineTts(config);
                    TtsSteps = steps;
                    // The provider is not enough: the CUDA one can be missing a piece and
                    // fail at the first inference. Supertonic needs cuDNN (cudnn64_9.dll),
                    // and without it the native code throws an SEHException that would kill
                    // every answer. A short probe here says it before the first user.
                    if (_provider == "cuda" && !TtsProbeWorks(ttsEng, out var why))
                    {
                        _logger.LogWarning(
                            "The TTS on the GPU does not work ({Why}): the processor is used. " +
                            "To have it on the GPU, install cuDNN 9 for CUDA 12 (cudnn64_9.dll and the cudnn_*64_9.dll) " +
                            "next to onnxruntime_providers_cuda.dll.", why);
                        ttsEng.Dispose();
                        _provider = "cpu";
                        config.Model.Provider = "cpu";
                        ttsEng = new OfflineTts(config);
                    }
                    _tts = ttsEng;
                    _isSupertonic = true;
                    _sampleRate = ttsEng.SampleRate;
                    _numSpeakers = ttsEng.NumSpeakers;
                    _logger.LogInformation("Supertonic TTS loaded: sampleRate={Rate} speakers={Speakers} provider={Provider}", _sampleRate, _numSpeakers, _provider);
                    return Task.CompletedTask;
                }
                catch (Exception ex)
                {
                    _tts = null;
                    _logger.LogError(ex, "Failed to initialize Supertonic OfflineTts");
                }
            }
        }

        // 2. Fallback: Kokoro (English only)
        var kokoro = tts.GetSection("Kokoro");
        var model = Path.Combine(basePath, kokoro["Model"] ?? "");
        var voices = Path.Combine(basePath, kokoro["Voices"] ?? "");
        var tokens = Path.Combine(basePath, kokoro["Tokens"] ?? "");
        if (File.Exists(model) && File.Exists(voices) && File.Exists(tokens))
        {
            try
            {
                var threads = kokoro["NumThreads"] is { } kt && int.TryParse(kt, out var kn) ? kn : 2;
                var configuredProvider = _config["Models:Tts:Provider"]?.Trim().ToLowerInvariant();
                _provider = (_hw.UseGpu && _hw.CudaAvailable)
                    ? (string.IsNullOrWhiteSpace(configuredProvider) || configuredProvider == "auto" ? "cuda" : configuredProvider)
                    : "cpu";
                var config = new OfflineTtsConfig();
                config.Model.Kokoro.Model = model;
                config.Model.Kokoro.Voices = voices;
                config.Model.Kokoro.Tokens = tokens;
                var lexicon = kokoro["Lexicon"];
                if (!string.IsNullOrEmpty(lexicon))
                    config.Model.Kokoro.Lexicon = string.Join(',', lexicon.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(p => Path.GetFullPath(Path.Combine(basePath, p))));
                var dataDir = kokoro["DataDir"];
                if (!string.IsNullOrEmpty(dataDir)) config.Model.Kokoro.DataDir = Path.GetFullPath(Path.Combine(basePath, dataDir));
                var dictDir = kokoro["DictDir"];
                if (!string.IsNullOrEmpty(dictDir)) config.Model.Kokoro.DictDir = Path.GetFullPath(Path.Combine(basePath, dictDir));
                config.Model.NumThreads = threads;
                config.Model.Provider = _provider;
                config.Model.Debug = 0;
                var ttsEng = new OfflineTts(config);
                // Same probe as Supertonic: the CUDA provider can fail at the first inference.
                if (_provider == "cuda" && !TtsProbeWorks(ttsEng, out var why))
                {
                    _logger.LogWarning("The TTS on the GPU does not work ({Why}): the processor is used.", why);
                    ttsEng.Dispose();
                    _provider = "cpu";
                    config.Model.Provider = "cpu";
                    ttsEng = new OfflineTts(config);
                }
                _tts = ttsEng;
                _isSupertonic = false;
                _sampleRate = ttsEng.SampleRate;
                _numSpeakers = ttsEng.NumSpeakers;
                _logger.LogInformation("Kokoro TTS loaded: sampleRate={Rate} speakers={Speakers} provider={Provider}", _sampleRate, _numSpeakers, _provider);
                return Task.CompletedTask;
            }
            catch (Exception ex)
            {
                _tts = null;
                _logger.LogError(ex, "Failed to initialize Kokoro OfflineTts");
            }
        }

        _logger.LogInformation("No TTS model found under {BasePath}; speech synthesis disabled", basePath);
        return Task.CompletedTask;
    }

    // ------------------------------------------------------------------ Qwen3-TTS

    /// <summary>
    /// Qwen3-TTS runs on ONNX Runtime (no Python): the 9 preset voices use the CustomVoice
    /// model, the cloned ones the Base model with a reference audio. The models are the same
    /// ones published by the Qwen team, exported to ONNX (about 5.5 GB per variant).
    /// </summary>
    private async Task LoadQwenAsync(CancellationToken ct)
    {
        _qwenSelected = true;
        var section = _config.GetSection("Models:Tts:Qwen");
        _qwenVariant = NormalizeVariant(section["Variant"]);
        var (variant, int4) = ResolveQwenModel(_qwenVariant);
        var forceCpu = _hw.ForceCpuOnly || !_hw.UseGpu;
        _qwenDevice = (forceCpu || !_hw.CudaAvailable || string.Equals(section["Device"], "cpu", StringComparison.OrdinalIgnoreCase)) ? "cpu" : "cuda";
        _qwenSpeaker = string.IsNullOrWhiteSpace(section["Speaker"]) ? "ryan" : section["Speaker"]!.Trim();
        _qwenCudaDeviceId = int.TryParse(_config["Hardware:CudaDeviceId"], out var cudaId) ? cudaId : 0;
        _qwenReferencesDir = _voiceStore.GetVoicesDir();
        _qwenVocoderDevice = (!forceCpu && _hw.CudaAvailable && string.Equals(section["VocoderDevice"], "cuda", StringComparison.OrdinalIgnoreCase)) ? "cuda" : "cpu";
        _qwenEffects = VoiceEffects.Normalize(section["Effects"]);
        if (forceCpu)
            _logger.LogInformation("Qwen3-TTS: strict CPU mode active (GPU/VRAM untouched)");

        var mode = (section["Mode"] ?? "presets").Trim().ToLowerInvariant();
        if (mode is not ("presets" or "clone" or "both")) mode = "presets";
        _qwenMode = mode;
        var autoDownload = string.Equals(section["AutoDownload"], "true", StringComparison.OrdinalIgnoreCase);

        var configuredDir = section["ModelDir"];
        var (presetDir, baseDir) = ResolveQwenDirs(variant, int4, configuredDir);
        if (int4 && mode is "clone" or "both" && !baseDir.Contains("int4", StringComparison.OrdinalIgnoreCase))
        {
            _logger.LogWarning(
                "Qwen3-TTS: variant '0.6b_int4' requested, but QwenTTS-Base-int4 is incomplete (missing embeddings/ or tokenizer/). Falling back to {Dir}.",
                baseDir);
        }
        var presetRepo = ModelDownloader.ResolveForVariant(variant, presetDir, null).RepoId;

        try
        {
            if (mode is "presets" or "both")
            {
                var dir = presetDir;
                if (!ModelDownloader.IsModelDownloaded(dir, variant))
                {
                    if (autoDownload)
                    {
                        _logger.LogInformation("Qwen3-TTS: models not found, download started in {Dir} (~5.5 GB)", dir);
                        await ModelDownloader.DownloadModelAsync(dir, presetRepo,
                            new Progress<ModelDownloadProgress>(p => _logger.LogInformation("Qwen TTS: {Message}", p.Message)), ct, variant);
                    }
                    else
                    {
                        _logger.LogError(
                            "Qwen3-TTS: models not found in {Dir}. Set Models:Tts:Qwen:AutoDownload=true to download them (~5.5 GB), or copy them there manually.",
                            dir);
                    }
                }

                if (ModelDownloader.IsModelDownloaded(dir, variant))
                {
                    _qwenTts = CreateQwenTts(dir, variant);
                    if (_qwenTts != null)
                        _logger.LogInformation("Qwen3-TTS ({Variant}) loaded from {Dir}: {Count} preset voices", _qwenVariant, dir, _qwenTts.Speakers.Count);
                }
            }

            if (mode is "clone" or "both")
            {
                var dir = baseDir;
                if (!VoiceCloningDownloader.IsModelDownloaded(dir))
                {
                    if (autoDownload)
                    {
                        _logger.LogInformation("Qwen3-TTS Base: models not found, download started in {Dir} (~5.5 GB)", dir);
                        await VoiceCloningDownloader.DownloadModelAsync(dir, VoiceCloningDownloader.DefaultRepoId,
                            new Progress<ModelDownloadProgress>(p => _logger.LogInformation("Qwen TTS base: {Message}", p.Message)), ct);
                    }
                    else
                    {
                        _logger.LogError(
                            "Qwen3-TTS Base (voice cloning): models not found in {Dir}. Set Models:Tts:Qwen:AutoDownload=true or copy them there manually.",
                            dir);
                    }
                }

                if (VoiceCloningDownloader.IsModelDownloaded(dir))
                {
                    _qwenClone = CreateQwenClone(dir);
                    if (_qwenClone != null)
                    {
                        _logger.LogInformation("Qwen3-TTS voice cloning ready: {Dir} (voices store: {Refs})", dir, _qwenReferencesDir);
                        // Best-effort pre-encoding of any local voice missing embedding.f32.
                        try
                        {
                            var encoded = 0;
                            foreach (var v in _voiceStore.List().Where(v => v.AudioAvailable && !v.Encoded))
                            {
                                var refPath = _voiceStore.GetReferenceAudioPath(v.Id);
                                if (string.IsNullOrEmpty(refPath)) continue;
                                var emb = _qwenClone.ExtractSpeakerEmbedding(refPath);
                                if (emb is { Length: > 0 })
                                {
                                    _voiceStore.SaveEmbedding(v.Id, emb);
                                    encoded++;
                                }
                            }
                            if (encoded > 0)
                                _logger.LogInformation("Qwen3-TTS: pre-encoded {Count} cloned voice(s)", encoded);
                        }
                        catch (Exception ex)
                        {
                            _logger.LogWarning(ex, "Qwen3-TTS: automatic voice pre-encoding skipped");
                        }
                    }
                }
            }

            // A clone-only setup needs the Base model. If it is missing but the preset
            // model is there, load the presets: better a working TTS with a warning than
            // a dead engine (and the UI shows "non caricato" only when nothing works).
            if (_qwenTts == null && _qwenClone == null)
            {
                if (ModelDownloader.IsModelDownloaded(presetDir, variant))
                {
                    _logger.LogWarning(
                        "Qwen3-TTS: mode {Mode} requires the Base model, which is not downloaded; the preset voices are loaded instead (the cloned voices will not be available)",
                        mode);
                    _qwenTts = CreateQwenTts(presetDir, variant);
                    if (_qwenTts != null)
                        _logger.LogInformation("Qwen3-TTS ({Variant}) loaded: {Count} preset voices", _qwenVariant, _qwenTts.Speakers.Count);
                }
            }

            _isQwen = _qwenTts != null || _qwenClone != null;
            if (_isQwen)
            {
                _provider = _qwenDevice;
                BuildQwenVoices();
            }
            else
            {
                _logger.LogError(
                    "Qwen3-TTS was selected but no model could be loaded (ModelDir={Dir}, mode={Mode}); set Models:Tts:Qwen:AutoDownload=true to download the models, or switch the TTS engine to Supertonic or VoxCPM2",
                    presetDir, mode);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Qwen3-TTS initialization failed: {Message}", ex.Message);
            _qwenTts = null;
            _qwenClone = null;
            _isQwen = false;
        }
    }

    /// <summary>VoxCPM2 (OpenBMB, 48 kHz native): GGUF + BF16 mmproj via llama-server sidecar + llama-tts cloning.</summary>
    private async Task LoadVoxCpm2Async(CancellationToken ct)
    {
        var section = _config.GetSection("Models:Tts:VoxCpm2");
        var basePath = ModelPaths.ResolveBasePath(_config, _env);
        var (model, mmproj) = VoxCpm2Engine.ResolveModelFiles(basePath, section["Model"], section["Mmproj"]);
        var nativeDir = LlamaNative.FindNativeDir(_config["Models:Llm:NativeLibDir"] ?? "llamacpp");
        var exe = FindLfm3TtsExe(section["LlamaDir"], nativeDir);
        var llamaDir = exe != null ? Path.GetDirectoryName(exe) : nativeDir;

        if (string.IsNullOrEmpty(model) || string.IsNullOrEmpty(mmproj) || string.IsNullOrEmpty(llamaDir) ||
            !File.Exists(Path.Combine(llamaDir, "llama-server.exe")))
        {
            _logger.LogError(
                "VoxCPM2 TTS not available: model={Model} mmproj={Mmproj} llamaDir={Dir}. " +
                "Download VoxCPM2-Q8_0.gguf + mmproj-VoxCPM2-BF16.gguf from ggml-org/VoxCPM2-GGUF into {Target}.",
                model ?? "(missing)", mmproj ?? "(missing)", llamaDir ?? "(missing)",
                Path.Combine(basePath, "tts", "voxcpm2"));
            _isVoxCpm2 = false;
            return;
        }

        _voxModel = model;
        _voxMmproj = mmproj;
        _voxLlamaDir = llamaDir;
        _voxPort = ReadInt(section["Port"], 18085);
        _voxNGpu = (!_hw.UseGpu || !_hw.CudaAvailable)
            ? 0
            : (int.TryParse(section["NGpuLayers"], out var ngpu) && ngpu >= 0 ? ngpu : 99);
        _voxThreads = ReadInt(section["Threads"], 6);
        _voxFlowSteps = Math.Clamp(ReadInt(section["FlowSteps"], _voxNGpu > 0 ? 10 : 5), 2, 32);
        _voxCfgScale = float.TryParse(section["CfgScale"], NumberStyles.Float, CultureInfo.InvariantCulture, out var cfg)
            ? Math.Clamp(cfg, 0.5f, 10f) : 2.0f;
        _voxTemp = float.TryParse(section["Temperature"], NumberStyles.Float, CultureInfo.InvariantCulture, out var tmp)
            ? Math.Clamp(tmp, 0f, 2f) : 1.0f;
        _voxVoice = string.IsNullOrWhiteSpace(section["Voice"]) ? "design:radio_m" : section["Voice"]!.Trim();
        _voxMaxChars = Math.Clamp(ReadInt(section["MaxChars"], 180), 60, 1000);
        _voxCrossfadeMs = Math.Clamp(ReadInt(section["CrossfadeMs"], 15), 0, 200);
        _voxEffects = VoiceEffects.Normalize(section["Effects"]);
        _sampleRate = 48000;
        _provider = _voxNGpu > 0 ? "cuda" : "cpu";

        _voxCpm2?.Dispose();
        _voxCpm2 = new VoxCpm2Engine(_logger);
        try
        {
            await _voxCpm2.StartAsync(_voxLlamaDir, _voxModel, _voxMmproj, _voxPort, _voxNGpu, _voxThreads, ct);
            _isVoxCpm2 = true;
            _logger.LogInformation("VoxCPM2 TTS ready (48 kHz, {Provider}, steps={Steps}, cfg={Cfg}, voice={Voice})",
                _provider, _voxFlowSteps, _voxCfgScale, _voxVoice);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "VoxCPM2 sidecar failed to start eagerly ({Message}); will retry on demand.", ex.Message);
            _isVoxCpm2 = true; // models exist; cloning CLI or retry can still succeed
        }
    }

    private async Task<byte[]> SynthesizeVoxCpm2(string text, string? voice, string? language, float speed, CancellationToken ct, int? flowStepsOverride = null, float? cfgScaleOverride = null)
    {
        if (string.IsNullOrEmpty(_voxModel) || string.IsNullOrEmpty(_voxMmproj) || string.IsNullOrEmpty(_voxLlamaDir))
            throw new ModelNotLoadedException("VoxCPM2 is not configured (missing model files under tts/voxcpm2).");

        var effSteps = flowStepsOverride.HasValue ? Math.Clamp(flowStepsOverride.Value, 2, 32) : _voxFlowSteps;
        var effCfg = cfgScaleOverride.HasValue ? Math.Clamp(cfgScaleOverride.Value, 0.5f, 10.0f) : _voxCfgScale;

        var requested = string.IsNullOrWhiteSpace(voice) || voice.Equals("default", StringComparison.OrdinalIgnoreCase)
            ? _voxVoice : voice!.Trim();

        // Check shared cloned voice library (reuses exact same QwenVoiceStore profiles & reference.wav!).
        QwenCustomVoice? cloneProfile = null;
        string? cloneWavPath = null;
        if (requested.StartsWith("clone:", StringComparison.OrdinalIgnoreCase))
        {
            var id = requested[6..].Trim();
            cloneProfile = _voiceStore.Get(id);
            cloneWavPath = cloneProfile != null ? _voiceStore.GetReferenceAudioPath(cloneProfile.Id) : null;
            if (cloneWavPath == null || !File.Exists(cloneWavPath))
                throw new InvalidOperationException($"Cloned voice '{id}' not found or missing reference.wav in shared voice store.");
        }
        else if (!requested.StartsWith("design:", StringComparison.OrdinalIgnoreCase) && !requested.StartsWith('('))
        {
            // Allow matching a cloned voice by raw name/id too.
            var maybe = _voiceStore.Get(requested);
            if (maybe != null)
            {
                var p = _voiceStore.GetReferenceAudioPath(maybe.Id);
                if (p != null && File.Exists(p)) { cloneProfile = maybe; cloneWavPath = p; }
            }
        }

        var prefix = cloneWavPath == null ? (VoxCpm2Engine.ResolvePresetPrefix(requested) ?? VoxCpm2Engine.ResolvePresetPrefix(_voxVoice) ?? "") : "";
        var chunks = VoxCpm2Engine.ChunkText(text, _voxMaxChars);
        var wavs = new List<byte[]>(chunks.Count);
        var rng = Random.Shared;

        _voxCpm2 ??= new VoxCpm2Engine(_logger);

        var sw = Stopwatch.StartNew();
        foreach (var chunk in chunks)
        {
            var prompt = prefix.Length > 0 ? $"{prefix}{chunk}" : chunk;
            byte[]? best = null;
            for (var attempt = 0; attempt < 3; attempt++)
            {
                var seed = rng.Next(1, int.MaxValue);
                byte[] wav;
                if (cloneWavPath != null)
                {
                    try
                    {
                        // Fast path: reuse running llama-server via speaker_ref_b64 (cached 16 kHz mono WAV).
                        // Avoids spawning a second ~5 GB llama-tts.exe process and reloading 3.4 GB per chunk.
                        wav = await _voxCpm2.SynthesizeViaServerAsync(
                            chunk, effSteps, effCfg, _voxTemp, seed, ct, cloneWavPath);
                    }
                    catch (InvalidOperationException ex) when (
                        ex.Message.Contains("speaker_ref", StringComparison.OrdinalIgnoreCase)
                        || ex.Message.Contains("no voice encoder", StringComparison.OrdinalIgnoreCase))
                    {
                        _logger.LogWarning("VoxCPM2 sidecar rejected speaker_ref_b64 ({Msg}); falling back to llama-tts.exe CLI.", ex.Message);
                        wav = await _voxCpm2.SynthesizeCloneViaCliAsync(
                            _voxLlamaDir, _voxModel, _voxMmproj, cloneWavPath,
                            chunk, _voxNGpu, _voxThreads, _voxTemp, ct);
                    }
                }
                else
                {
                    wav = await _voxCpm2.SynthesizeViaServerAsync(
                        prompt, effSteps, effCfg, _voxTemp, seed, ct);
                }
                best = wav;
                if (!VoxCpm2Engine.IsLoopSuspected(wav, chunk)) break;
                _logger.LogWarning("VoxCPM2 anti-loop guard triggered (dur={Dur:F1}s, chars={Chars}, attempt={Attempt}/3): retrying...",
                    VoxCpm2Engine.GetWavDurationSec(wav), chunk.Length, attempt + 1);
            }
            if (best != null) wavs.Add(best);
        }
        sw.Stop();
        _logger.LogInformation("VoxCPM2 synthesized {Chunks} chunk(s) (voice={Voice}, clone={Clone}) in {Ms:F0} ms",
            chunks.Count, requested, cloneWavPath != null, sw.Elapsed.TotalMilliseconds);

        var stitched = VoxCpm2Engine.StitchWithCrossfade(wavs, _voxCrossfadeMs);
        var fx = cloneProfile != null && VoiceEffects.Normalize(cloneProfile.Effect) != "none"
            ? cloneProfile.Effect : _voxEffects;
        if (VoiceEffects.Normalize(fx) != "none")
        {
            var tmpIn = Path.Combine(Path.GetTempPath(), $"ailocal-voxfx-{Guid.NewGuid():N}.wav");
            try
            {
                await File.WriteAllBytesAsync(tmpIn, stitched, ct);
                var sr = stitched.Length > 28 ? BitConverter.ToInt32(stitched, 24) : 48000;
                var fxPath = VoiceEffects.Apply(_logger, tmpIn, fx, sr > 0 ? sr : 48000);
                if (fxPath != tmpIn && File.Exists(fxPath))
                {
                    stitched = await File.ReadAllBytesAsync(fxPath, ct);
                    try { File.Delete(fxPath); } catch { }
                }
            }
            finally { try { File.Delete(tmpIn); } catch { } }
        }
        return stitched;
    }

    /// <summary>LFM3-Audio (LiquidAI): GGUF + mmproj run by llama-tts, no Python.</summary>
    private Task LoadLfm3Async(CancellationToken ct)
    {
        var section = _config.GetSection("Models:Tts:Lfm3");
        var basePath = ModelPaths.ResolveBasePath(_config, _env);

        _lfm3Model = ResolveModelFile(section["Model"], basePath, "llm/lfm3/LFM3-Audio-2B-Q8_0.gguf");
        _lfm3Mmproj = ResolveModelFile(section["Mmproj"], basePath, "llm/lfm3/mmproj-LFM3-Audio-2B-Q8_0.gguf");
        _lfm3Voice = string.Equals(section["Voice"], "male", StringComparison.OrdinalIgnoreCase) ? "male" : "female";
        _lfm3SpeakerFile = section["SpeakerFile"] ?? string.Empty;
        _lfm3NGpu = (!_hw.UseGpu || !_hw.CudaAvailable)
            ? 0
            : (int.TryParse(section["NGpuLayers"], out var ngpu) && ngpu >= 0 ? ngpu : 99);
        _lfm3Threads = int.TryParse(section["Threads"], out var threads) && threads > 0 ? threads : 4;

        var nativeDir = LlamaNative.FindNativeDir(_config["Models:Llm:NativeLibDir"] ?? "llamacpp");
        _lfm3TtsExe = FindLfm3TtsExe(section["LlamaDir"], nativeDir);

        if (!File.Exists(_lfm3Model) || !File.Exists(_lfm3Mmproj) || _lfm3TtsExe == null || !File.Exists(_lfm3TtsExe))
        {
            _logger.LogError(
                "LFM3-Audio TTS not available: model={Model} mmproj={Mmproj} exe={Exe}",
                _lfm3Model, _lfm3Mmproj, _lfm3TtsExe ?? "(llama-tts.exe not found)");
            _isLfm3 = false;
            return Task.CompletedTask;
        }

        _isLfm3 = true;
        _provider = _lfm3NGpu > 0 ? "cuda" : "cpu";
        // llama-tts writes 22 kHz; the answer is resampled to OutputSampleRate.
        _sampleRate = 22050;
        _logger.LogInformation("LFM3-Audio TTS ready: {Model} (voice {Voice})", Path.GetFileName(_lfm3Model), _lfm3Voice);
        return Task.CompletedTask;
    }

    /// <summary>Finds llama-tts: the configured folder, the newer bundled build (LFM3), or llamacpp.</summary>
    private string? FindLfm3TtsExe(string? configuredDir, string? fallbackDir)
    {
        var projectRoot = _env?.ContentRootPath ?? AppContext.BaseDirectory;
        var candidates = new List<string>();
        if (!string.IsNullOrWhiteSpace(configuredDir))
        {
            var dir = configuredDir.Trim();
            if (!Path.IsPathRooted(dir)) dir = Path.GetFullPath(Path.Combine(projectRoot, dir));
            candidates.Add(Path.Combine(dir, "llama-tts.exe"));
        }
        candidates.Add(Path.Combine(projectRoot, "native", "llama-b12547", "llama-tts.exe"));
        if (!string.IsNullOrWhiteSpace(fallbackDir)) candidates.Insert(candidates.Count - 1, Path.Combine(fallbackDir, "llama-tts.exe"));
        return candidates.FirstOrDefault(File.Exists);
    }

    private static string ResolveModelFile(string? configured, string basePath, string fallbackRelative)
    {
        if (!string.IsNullOrWhiteSpace(configured))
        {
            var path = configured.Trim();
            return Path.IsPathRooted(path) ? path : Path.GetFullPath(Path.Combine(basePath, path));
        }
        return Path.GetFullPath(Path.Combine(basePath, fallbackRelative));
    }

    /// <summary>
    /// Synthesizes with the omni model: the same llama-server that answers the chat speaks
    /// (POST /tts). The audio sampling options come from Models:Omni, so the voice of the
    /// model card is kept (temperature 0.4, repetition penalty 1.2).
    /// </summary>
    private async Task<byte[]> SynthesizeOmni(string text, string? voice, string? language, float speed, CancellationToken ct)
    {
        var baseUrl = _llm?.BaseUrl;
        if (string.IsNullOrEmpty(baseUrl))
            throw new ModelNotLoadedException("The omni engine is not running: start it with POST /api/services/llm/start.");

        var omni = _config.GetSection("Models:Omni");
        // A long text makes LFM3 drift (it starts in one language and ends in another):
        // it is spoken one chunk at a time and the pieces are joined.
        var maxChars = ReadInt(omni["TtsMaxChars"], 200);
        var gapMs = ReadInt(omni["TtsGapMs"], 120);
        var chunks = SplitForSpeech(text, maxChars);
        if (chunks.Count <= 1)
            return await SynthesizeOmniChunk(baseUrl, omni, text, voice, language, speed, ct);

        _logger.LogInformation("Omni speech: {Chunks} chunks (max {MaxChars} chars)", chunks.Count, maxChars);
        var wavs = new List<byte[]>(chunks.Count);
        foreach (var chunk in chunks)
            wavs.Add(await SynthesizeOmniChunk(baseUrl, omni, chunk, voice, language, speed, ct));
        return ConcatenateWav(wavs, gapMs);
    }

    /// <summary>One /tts call: a single chunk of text.</summary>
    private async Task<byte[]> SynthesizeOmniChunk(string baseUrl, IConfigurationSection omni, string text,
        string? voice, string? language, float speed, CancellationToken ct)
    {
        var forceLang = ReadFlag(omni["ForceLanguage"]);
        var forceVoice = ReadFlag(omni["ForceVoice"]);
        var omniLang = (omni["Language"] ?? string.Empty).Trim().ToLowerInvariant();

        // The language can be forced in Models:Omni:Language: the request (and the global
        // default) is then ignored. Without a value the request wins, as before.
        var lang = forceLang && omniLang.Length > 0 ? omniLang : (language ?? string.Empty).Trim().ToLowerInvariant();
        if (lang.Length == 0) lang = omniLang.Length > 0 ? omniLang : "it";

        var defaultVoice = omni["Voice"] ?? "female";
        // LFM3-Omni has two voices (female, male): a voice of another engine is not known
        // here, so the configured one is used instead of failing with a 400.
        var requested = (forceVoice || string.IsNullOrWhiteSpace(voice)) ? defaultVoice : voice!.Trim();
        var chosenVoice = requested.Equals("male", StringComparison.OrdinalIgnoreCase) ? "male"
            : requested.Equals("female", StringComparison.OrdinalIgnoreCase) ? "female"
            : defaultVoice;

        _logger.LogInformation("Omni speech: lang={Lang} voice={Voice} chars={Chars}", lang, chosenVoice, text.Length);

        var body = new Dictionary<string, object?>
        {
            ["input"] = text,
            ["voice"] = chosenVoice,
        };
        if (lang.Length > 0) body["lang"] = lang;
        // LFM3-Omni in llama-server rejects "speed" with HTTP 400 ("the model may not support speed"):
        // ignore non-1.0 speed gracefully instead of breaking synthesis.
        if (speed > 0 && Math.Abs(speed - 1.0f) > 0.01f)
            _logger.LogDebug("Omni speech: ignoring unsupported speed={Speed} for LFM3-Omni", speed);
        if (float.TryParse(omni["AudioTemperature"], NumberStyles.Float, CultureInfo.InvariantCulture, out var at))
            body["temperature"] = at;
        if (float.TryParse(omni["AudioRepeatPenalty"], NumberStyles.Float, CultureInfo.InvariantCulture, out var arp))
            body["repeat_penalty"] = arp;

        using var request = new HttpRequestMessage(HttpMethod.Post, $"{baseUrl}/tts")
        {
            Content = JsonContent.Create(body)
        };

        HttpResponseMessage resp;
        try
        {
            resp = await Http.SendAsync(request, ct);
        }
        catch (HttpRequestException ex)
        {
            _logger.LogError(ex, "The omni engine is not reachable at {Url}", baseUrl);
            throw new ModelNotLoadedException(
                "The omni engine is not reachable (llama-server stopped): start it with POST /api/services/llm/start.");
        }

        using (resp)
        {
            if (!resp.IsSuccessStatusCode)
            {
                var err = await resp.Content.ReadAsStringAsync(ct);
                _logger.LogWarning("Omni speech answered {Code}: {Body}", (int)resp.StatusCode, err);
                if (resp.StatusCode == System.Net.HttpStatusCode.BadRequest)
                    throw new InvalidOperationException($"Omni speech rejected the request (HTTP 400): {err}");
                throw new ModelNotLoadedException($"Omni speech error {(int)resp.StatusCode}: {err}");
            }

            return await resp.Content.ReadAsByteArrayAsync(ct);
        }
    }

    /// <summary>Synthesizes with llama-tts (LFM3-Audio) and returns the WAV bytes.</summary>
    private async Task<byte[]> SynthesizeLfm3(string text, string? voice, string? language, CancellationToken ct)
    {
        // Same drift as the omni engine on long texts: one call per chunk, then join.
        var maxChars = ReadInt(_config["Models:Tts:Lfm3:MaxChars"], 200);
        var gapMs = ReadInt(_config["Models:Tts:Lfm3:GapMs"], 120);
        var chunks = SplitForSpeech(text, maxChars);
        if (chunks.Count <= 1)
            return await SynthesizeLfm3Chunk(text, voice, language, ct);

        _logger.LogInformation("LFM3 TTS: {Chunks} chunks (max {MaxChars} chars)", chunks.Count, maxChars);
        var wavs = new List<byte[]>(chunks.Count);
        foreach (var chunk in chunks)
            wavs.Add(await SynthesizeLfm3Chunk(chunk, voice, language, ct));
        return ConcatenateWav(wavs, gapMs);
    }

    /// <summary>One llama-tts call: a single chunk of text.</summary>
    private async Task<byte[]> SynthesizeLfm3Chunk(string text, string? voice, string? language, CancellationToken ct)
    {
        var output = Path.Combine(Path.GetTempPath(), $"ailocal-lfm3-{Guid.NewGuid():N}.wav");
        var psi = new ProcessStartInfo(_lfm3TtsExe!)
        {
            CreateNoWindow = true,
            RedirectStandardError = true,
            RedirectStandardOutput = true,
            UseShellExecute = false,
            WorkingDirectory = Path.GetDirectoryName(_lfm3TtsExe),
        };
        if (_lfm3NGpu == 0)
        {
            // Guarantee 0 VRAM / 0% GPU usage even with CUDA-enabled llama-tts builds.
            psi.Environment["CUDA_VISIBLE_DEVICES"] = "-1";
        }
        psi.ArgumentList.Add("-m");
        psi.ArgumentList.Add(_lfm3Model);
        psi.ArgumentList.Add("-mm");
        psi.ArgumentList.Add(_lfm3Mmproj);
        psi.ArgumentList.Add("-ngl");
        psi.ArgumentList.Add(_lfm3NGpu.ToString());
        psi.ArgumentList.Add("-t");
        psi.ArgumentList.Add(_lfm3Threads.ToString());
        psi.ArgumentList.Add("-p");
        psi.ArgumentList.Add(text);
        var speakerFile = _lfm3SpeakerFile;
        if (!string.IsNullOrWhiteSpace(speakerFile) && File.Exists(speakerFile))
        {
            psi.ArgumentList.Add("--tts-speaker-file");
            psi.ArgumentList.Add(speakerFile);
        }
        psi.ArgumentList.Add("--tts-lang");
        psi.ArgumentList.Add(MapLfm3Language(language));
        psi.ArgumentList.Add("-o");
        psi.ArgumentList.Add(output);

        using var process = Process.Start(psi);
        if (process == null) throw new ModelNotLoadedException("LFM3-Audio: llama-tts did not start.");

        var error = process.StandardError.ReadToEnd();
        if (!process.WaitForExit(1_200_000))
        {
            try { process.Kill(entireProcessTree: true); } catch { }
            throw new ModelNotLoadedException("LFM3-Audio: the synthesis timed out.");
        }

        if (process.ExitCode != 0 || !File.Exists(output))
            throw new ModelNotLoadedException($"LFM3-Audio: the synthesis failed: {error.Trim()}");

        try
        {
            var wav = await File.ReadAllBytesAsync(output, ct);
            return NormalizeToOutputRate(wav, ReadWavSampleRate(wav));
        }
        finally { try { File.Delete(output); } catch { } }
    }

    /// <summary>Reads a boolean written as true/false (or 1) in the configuration.</summary>
    private static bool ReadFlag(string? value) =>
        bool.TryParse(value, out var parsed) ? parsed : string.Equals(value, "1", StringComparison.Ordinal);

    private static int ReadInt(string? value, int fallback) =>
        int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) ? parsed : fallback;

    /// <summary>
    /// Splits a text into chunks of at most <paramref name="maxChars"/>, at sentence boundaries
    /// (".", "!", "?", newline), then at commas and finally at spaces. LFM3 drifts on long
    /// texts (it starts in one language and ends in another): a fresh call per chunk keeps it.
    /// </summary>
    private static List<string> SplitForSpeech(string text, int maxChars)
    {
        var result = new List<string>();
        if (string.IsNullOrWhiteSpace(text)) return result;
        text = text.Trim();
        if (maxChars <= 0 || text.Length <= maxChars)
        {
            AddChunk(result, text);
            return result;
        }

        var start = 0;
        while (start < text.Length)
        {
            if (text.Length - start <= maxChars)
            {
                AddChunk(result, text[start..]);
                break;
            }

            var window = text.Substring(start, maxChars);
            var cut = window.LastIndexOfAny(new[] { '.', '!', '?', '\n', ';', ':' });
            if (cut < maxChars / 3) cut = window.LastIndexOf(',');
            if (cut < maxChars / 3) cut = window.LastIndexOfAny(new[] { ' ', '\t' });
            if (cut <= 0) cut = maxChars - 1;   // one very long word: hard cut

            AddChunk(result, text.Substring(start, cut + 1));
            start += cut + 1;
            while (start < text.Length && char.IsWhiteSpace(text[start])) start++;
        }
        return result;
    }

    private static void AddChunk(List<string> list, string chunk)
    {
        var trimmed = chunk.Trim();
        if (trimmed.Length > 0) list.Add(trimmed);
    }

    /// <summary>
    /// Joins WAV chunks of the same format (PCM 16 bit mono) with a short silence between
    /// them. The data subchunk of every input is copied into a new WAV.
    /// </summary>
    private static byte[] ConcatenateWav(IReadOnlyList<byte[]> wavs, int gapMs)
    {
        if (wavs.Count == 0) return Array.Empty<byte>();
        if (wavs.Count == 1) return wavs[0];

        // A chunk that came back empty would corrupt the join: it is dropped.
        var valid = wavs.Where(w => w.Length > 44).ToList();
        if (valid.Count == 0) return wavs[0];
        if (valid.Count == 1) return valid[0];
        wavs = valid;

        var sampleRate = ReadWavSampleRate(wavs[0]);
        var parts = new List<byte[]>(wavs.Count * 2);
        var gap = gapMs > 0 ? new byte[(int)(sampleRate * gapMs / 1000) * 2] : Array.Empty<byte>();

        for (var i = 0; i < wavs.Count; i++)
        {
            parts.Add(ExtractWavData(wavs[i]));
            if (i < wavs.Count - 1 && gap.Length > 0) parts.Add(gap);
        }

        var dataLength = parts.Sum(p => p.Length);
        var buffer = new byte[44 + dataLength];
        WriteWavHeader(buffer, sampleRate, dataLength);
        var offset = 44;
        foreach (var part in parts)
        {
            part.CopyTo(buffer, offset);
            offset += part.Length;
        }
        return buffer;
    }

    /// <summary>The PCM payload of a WAV (walks the subchunks, so extra headers are fine).</summary>
    private static byte[] ExtractWavData(byte[] wav)
    {
        if (wav.Length < 44) return Array.Empty<byte>();
        var pos = 12;
        while (pos + 8 <= wav.Length)
        {
            var id = Encoding.ASCII.GetString(wav, pos, 4);
            var size = BitConverter.ToInt32(wav, pos + 4);
            if (id == "data")
            {
                var length = Math.Max(0, Math.Min(size, wav.Length - (pos + 8)));
                var data = new byte[length];
                Array.Copy(wav, pos + 8, data, 0, length);
                return data;
            }
            pos += 8 + size + (size % 2);   // chunks are word-aligned
        }

        // Not a standard WAV: assume a 44-byte header.
        var fallback = new byte[Math.Max(0, wav.Length - 44)];
        Array.Copy(wav, 44, fallback, 0, fallback.Length);
        return fallback;
    }

    /// <summary>A 44-byte PCM WAV header for the given payload (mono, 16 bit).</summary>
    private static void WriteWavHeader(byte[] buffer, int sampleRate, int dataLength)
    {
        const short channels = 1;
        const short bits = 16;
        var byteRate = sampleRate * channels * (bits / 8);

        Encoding.ASCII.GetBytes("RIFF").CopyTo(buffer, 0);
        BitConverter.GetBytes(36 + dataLength).CopyTo(buffer, 4);
        Encoding.ASCII.GetBytes("WAVE").CopyTo(buffer, 8);
        Encoding.ASCII.GetBytes("fmt ").CopyTo(buffer, 12);
        BitConverter.GetBytes(16).CopyTo(buffer, 16);
        BitConverter.GetBytes((short)1).CopyTo(buffer, 20);              // PCM
        BitConverter.GetBytes(channels).CopyTo(buffer, 22);
        BitConverter.GetBytes(sampleRate).CopyTo(buffer, 24);
        BitConverter.GetBytes(byteRate).CopyTo(buffer, 28);
        BitConverter.GetBytes((short)(channels * (bits / 8))).CopyTo(buffer, 32);
        BitConverter.GetBytes(bits).CopyTo(buffer, 34);
        Encoding.ASCII.GetBytes("data").CopyTo(buffer, 36);
        BitConverter.GetBytes(dataLength).CopyTo(buffer, 40);
    }

    /// <summary>Sample rate of a PCM WAV (bytes 24-27 of the header); 22050 if it is not a WAV.</summary>
    private static int ReadWavSampleRate(byte[] wav)
        => wav.Length >= 28 && wav[0] == 'R' && wav[1] == 'I' && wav[2] == 'F' && wav[3] == 'F'
            ? BitConverter.ToInt32(wav, 24)
            : 22050;

    private static string MapLfm3Language(string? language)
    {
        var lang = (language ?? string.Empty).Trim().ToLowerInvariant();
        return lang.Length >= 2 ? lang[..2] : "en";
    }

    private TtsPipeline? CreateQwenTts(string modelDir, QwenModelVariant variant)
    {
        if (_qwenDevice == "cuda" && _hw.UseGpu && !_hw.ForceCpuOnly)
        {
            try
            {
                var pipeline = new TtsPipeline(modelDir, CreateQwenCudaOptions, CreateQwenVocoderOptions, variant, 1);
                _logger.LogInformation("Qwen3-TTS on CUDA (device {Device}, vocoder {Vocoder})", _qwenCudaDeviceId, _qwenVocoderDevice);
                return pipeline;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Qwen3-TTS on CUDA does not work ({Message}): the processor is used", ex.Message);
                _qwenDevice = "cpu";
            }
        }

        try
        {
            var pipeline = new TtsPipeline(modelDir, null, null, variant, 1);
            _logger.LogInformation("Qwen3-TTS on CPU");
            return pipeline;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Qwen3-TTS on CPU failed: {Message}", ex.Message);
            return null;
        }
    }

    private VoiceClonePipeline? CreateQwenClone(string modelDir)
    {
        if (_qwenDevice == "cuda" && _hw.UseGpu && !_hw.ForceCpuOnly)
        {
            try
            {
                var pipeline = new VoiceClonePipeline(modelDir, CreateQwenCudaOptions);
                _logger.LogInformation("Qwen3-TTS voice cloning on CUDA (device {Device})", _qwenCudaDeviceId);
                return pipeline;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Qwen3-TTS voice cloning on CUDA does not work ({Message}): the processor is used", ex.Message);
                _qwenDevice = "cpu";
            }
        }

        try
        {
            var pipeline = new VoiceClonePipeline(modelDir, null);
            _logger.LogInformation("Qwen3-TTS voice cloning on CPU");
            return pipeline;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Qwen3-TTS voice cloning on CPU failed: {Message}", ex.Message);
            return null;
        }
    }

    private Microsoft.ML.OnnxRuntime.SessionOptions CreateQwenCudaOptions()
    {
        var options = new Microsoft.ML.OnnxRuntime.SessionOptions();
        options.AppendExecutionProvider_CUDA(_qwenCudaDeviceId);
        // The Qwen3-TTS graphs contain Conv nodes with dynamic shapes: the default
        // EXHAUSTIVE search re-plans cuDNN on every run and makes the synthesis up to
        // 15x slower. Heuristic keeps it fast without a per-shape benchmark.
        options.AddSessionConfigEntry("session.cudnn_conv_algo_search", "heuristic");
        return options;
    }

    /// <summary>
    /// Where the Qwen3-TTS models are, searched in this order:
    /// 1) the configured root (Models:Tts:Qwen:ModelDir), if set;
    /// 2) the project models folder: &lt;basePath&gt;/tts/ElBruno (QwenTTS/models and QwenTTS-Base);
    /// 3) the shared LocalAppData folder of the first downloads.
    /// When nothing is installed the project folder is returned, so both the download and the
    /// engine work from the project models folder.
    /// </summary>
    private (string PresetDir, string BaseDir) ResolveQwenDirs(QwenModelVariant variant, bool int4, string? configured)
    {
        var projectRoot = Path.Combine(ModelPaths.ResolveBasePath(_config, _env), "tts", "ElBruno");

        string root;
        if (string.IsNullOrWhiteSpace(configured))
        {
            root = projectRoot;
        }
        else
        {
            var trimmed = configured.Trim();
            var contentRoot = _env?.ContentRootPath ?? AppContext.BaseDirectory;
            root = Path.IsPathRooted(trimmed)
                ? trimmed
                : Path.GetFullPath(Path.Combine(contentRoot, trimmed));
        }

        if (LooksLikeModelFolder(root))
        {
            // A path that already contains the ONNX files is a model folder: use it as is.
            var parent = Directory.GetParent(root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            var sharedRoot = parent?.FullName ?? root;
            if (File.Exists(Path.Combine(root, "speaker_encoder.onnx")))
                return (ResolvePresetDir(variant, sharedRoot), root);
            return (root, ResolveBaseDir(variant, int4, sharedRoot));
        }

        return (ResolvePresetDir(variant, root), ResolveBaseDir(variant, int4, root));
    }

    /// <summary>True when the folder contains the ONNX files of a model (not a container).</summary>
    private static bool LooksLikeModelFolder(string dir)
    {
        try
        {
            return Directory.Exists(dir)
                   && Directory.GetFiles(dir, "*.onnx", SearchOption.TopDirectoryOnly).Length > 0;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Normalises the configured variant: 0.6b, 1.7b or 0.6b_int4.</summary>
    private static string NormalizeVariant(string? value)
    {
        var v = (value ?? "0.6b").Trim().ToLowerInvariant().Replace('-', '_');
        return v switch
        {
            "1.7b" or "17b" => "1.7b",
            "0.6b_int4" or "06b_int4" or "int4" => "0.6b_int4",
            _ => "0.6b",
        };
    }

    /// <summary>Maps the configured variant to the package enum and to the INT4 flag.</summary>
    private static (QwenModelVariant Variant, bool Int4) ResolveQwenModel(string variant)
    {
        var v = NormalizeVariant(variant);
        if (v == "0.6b_int4") return (QwenModelVariant.Qwen06B, true);
        if (v == "1.7b") return (QwenModelVariant.Qwen17B, false);
        return (QwenModelVariant.Qwen06B, false);
    }

    private static string ResolvePresetDir(QwenModelVariant variant, string root)
    {
        var sub = variant == QwenModelVariant.Qwen17B ? "QwenTTS-1.7B" : "QwenTTS";

        var nested = Path.Combine(root, sub, "models");
        if (ModelDownloader.IsModelDownloaded(nested, variant)) return nested;

        nested = Path.Combine(root, sub);
        if (ModelDownloader.IsModelDownloaded(nested, variant)) return nested;

        if (ModelDownloader.IsModelDownloaded(root, variant)) return root;

        var legacy = ModelDownloader.ResolveForVariant(variant, null, null).ModelDir;
        if (ModelDownloader.IsModelDownloaded(legacy, variant)) return legacy;

        return Path.Combine(root, sub, "models"); // nothing installed: download target
    }

    /// <summary>The Base folder of a variant (voice cloning).</summary>
    private static string ResolveBaseDir(QwenModelVariant variant, bool int4, string root)
    {
        if (int4)
        {
            var int4Dir = Path.Combine(root, "QwenTTS-Base-int4");
            if (VoiceCloningDownloader.IsModelDownloaded(int4Dir)) return int4Dir;
        }

        var order = variant == QwenModelVariant.Qwen17B
            ? new[] { "QwenTTS-Base-1.7B", "QwenTTS-Base" }
            : new[] { "QwenTTS-Base", "QwenTTS-Base-1.7B" };

        foreach (var name in order)
        {
            var dir = Path.Combine(root, name);
            if (VoiceCloningDownloader.IsModelDownloaded(dir)) return dir;
        }

        if (VoiceCloningDownloader.IsModelDownloaded(root)) return root;
        if (VoiceCloningDownloader.IsModelDownloaded(VoiceCloningDownloader.DefaultModelDir)) return VoiceCloningDownloader.DefaultModelDir;

        return Path.Combine(root, order[0]); // nothing installed: download target
    }

    /// <summary>The local autonomous Qwen3-TTS cloned voices folder.</summary>
    private string ResolveQwenReferencesDir(string? configured)
        => _voiceStore.GetVoicesDir();

    /// <summary>
    /// A private copy of a reference audio, opened with FileShare.ReadWrite so synthesis
    /// never contends with simultaneous reads or updates.
    /// </summary>
    private static string CopyReferenceToTemp(string path)
    {
        var temp = Path.Combine(Path.GetTempPath(), $"ailocal-ref-{Guid.NewGuid():N}.wav");
        using var source = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var target = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None);
        source.CopyTo(target);
        return temp;
    }

    /// <summary>
    /// Prepares a reference audio for the speaker encoder: mono 24 kHz, without leading
    /// silence, at most 12 seconds.
    /// Returns a temporary WAV path, or the original path when the file cannot be processed.
    /// </summary>
    private string PrepareReferenceAudio(string path)
    {
        try
        {
            const int sampleRate = 24000;
            const int maxSamples = sampleRate * 12;
            const float threshold = 0.012f;

            using var reader = new AudioFileReader(path);
            var source = reader.WaveFormat.Channels > 1 ? reader.ToSampleProvider().ToMono() : reader.ToSampleProvider();
            ISampleProvider resampled = new WdlResamplingSampleProvider(source, sampleRate);

            var samples = new List<float>(maxSamples);
            var buffer = new float[4096];
            var started = false;
            int read;

            // NAudio 3.x: ISampleProvider.Read takes a Span.
            var target = new Span<float>(buffer);
            while ((read = resampled.Read(target)) > 0 && samples.Count < maxSamples)
            {
                var available = Math.Min(read, maxSamples - samples.Count);
                for (var i = 0; i < available; i++)
                {
                    var value = buffer[i];
                    if (!started)
                    {
                        if (Math.Abs(value) < threshold) continue;
                        started = true;
                    }
                    samples.Add(value);
                }
            }

            while (samples.Count > 0 && Math.Abs(samples[^1]) < threshold) samples.RemoveAt(samples.Count - 1);
            if (samples.Count < sampleRate) return path; // too short: keep the original

            var temporary = Path.Combine(Path.GetTempPath(), $"ailocal-ref-{Guid.NewGuid():N}.wav");
            using (var writer = new WaveFileWriter(temporary, new WaveFormat(sampleRate, 16, 1)))
            {
                var pcm = new byte[samples.Count * 2];
                for (var i = 0; i < samples.Count; i++)
                {
                    var value = (short)(Math.Clamp(samples[i], -1f, 1f) * 32767f);
                    pcm[i * 2] = (byte)(value & 0xFF);
                    pcm[i * 2 + 1] = (byte)((value >> 8) & 0xFF);
                }
                writer.Write(pcm, 0, pcm.Length);
            }

            _logger.LogInformation("Reference audio prepared: {Seconds:F1}s, mono 24 kHz (from {Path})",
                samples.Count / (float)sampleRate, Path.GetFileName(path));
            return temporary;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Reference audio cannot be prepared ({Message}): the original file is used", ex.Message);
            return path;
        }
    }

    private Microsoft.ML.OnnxRuntime.SessionOptions CreateQwenVocoderOptions()
    {
        // The vocoder is a 2.7 MB model: on the processor it is fast enough and it does
        // NOT need cuDNN (its Conv nodes would otherwise fail on the CUDA provider when
        // cudnn64_9.dll is missing). Users who install cuDNN can set
        // Models:Tts:Qwen:VocoderDevice = "cuda" to keep it on the GPU.
        // A real (default) SessionOptions is returned even for the CPU: the pipeline
        // dereferences it, so null would crash the session creation.
        return _qwenVocoderDevice == "cuda" ? CreateQwenCudaOptions() : new Microsoft.ML.OnnxRuntime.SessionOptions();
    }

    private void BuildQwenVoices()
    {
        var voices = new List<TtsVoiceInfo>();

        if (_qwenTts != null)
        {
            foreach (var speaker in _qwenTts.Speakers)
                voices.Add(new TtsVoiceInfo { Id = speaker, Name = speaker, Kind = "preset" });
        }

        // Only expose cloned voices in /api/tts/info when the Base model is actually loaded,
        // so the Playground selector matches the active mode (presets / clone / both).
        // Settings always sees all custom voices via /api/tts/qwen/voices.
        if (_qwenClone != null)
        {
            voices.AddRange(ListQwenCloned());
        }

        _qwenVoices = voices;
    }

    /// <summary>The local cloned voices stored in QwenVoiceStore.</summary>
    private List<TtsVoiceInfo> ListQwenCloned()
    {
        return _voiceStore.List()
            .Select(v => new TtsVoiceInfo
            {
                Id = "clone:" + v.Id,
                Name = v.Name,
                Kind = "cloned",
            })
            .ToList();
    }

    /// <summary>The reference audio path of a local cloned voice.</summary>
    private string ResolveQwenReferencePath(string voiceId)
    {
        var voice = _voiceStore.Get(voiceId);
        if (voice == null) return string.Empty;
        return _voiceStore.GetReferenceAudioPath(voice.Id) ?? string.Empty;
    }

    private (bool Cloned, string Speaker, string ReferencePath) ResolveQwenVoice(string? voice)
    {
        var requested = (voice ?? string.Empty).Trim();

        // The shared default voice ("default", or a numeric Supertonic speaker id) means
        // "use the default voice of this engine": for Qwen that is Models:Tts:Qwen:Speaker.
        // Without this, a numeric Defaults:TtsVoice would be read as an index into the
        // Qwen voice list and the wrong voice would speak.
        if (requested.Length == 0
            || string.Equals(requested, "default", StringComparison.OrdinalIgnoreCase)
            || int.TryParse(requested, out _))
        {
            var configured = _qwenVoices.FirstOrDefault(v =>
                v.Kind == "preset" && string.Equals(v.Name, _qwenSpeaker, StringComparison.OrdinalIgnoreCase));
            if (configured != null) return (false, configured.Id, "");

            // The configured default is a cloned voice. If the cloned voices are loaded, that
            // is the one to use; otherwise (mode "presets") fall back to a preset.
            if (_qwenSpeaker.StartsWith("clone:", StringComparison.OrdinalIgnoreCase))
            {
                var configuredClone = _qwenVoices.FirstOrDefault(v =>
                    v.Kind == "cloned"
                    && string.Equals(v.Id, _qwenSpeaker, StringComparison.OrdinalIgnoreCase));
                if (configuredClone != null)
                    return (true, configuredClone.Id, ResolveQwenReferencePath(configuredClone.Id));

                var fallback = _qwenVoices.FirstOrDefault(v => v.Kind == "preset")?.Id;
                if (fallback != null)
                {
                    _logger.LogWarning(
                        "The default Qwen3-TTS voice is cloned but the Base model is not loaded (set Models:Tts:Qwen:Mode to clone or both): the preset '{Fallback}' is used",
                        fallback);
                    return (false, fallback, "");
                }

                var anyVoice = _qwenVoices.FirstOrDefault();
                if (anyVoice != null)
                    return anyVoice.Kind == "cloned"
                        ? (true, anyVoice.Id, ResolveQwenReferencePath(anyVoice.Id))
                        : (false, anyVoice.Id, "");

                return (false, _qwenSpeaker, "");
            }

            var first = _qwenVoices.FirstOrDefault();
            if (first == null) return (false, _qwenSpeaker, "");
            return first.Kind == "cloned" ? ResolveCloned(first.Id, first.Name) : (false, first.Id, "");
        }

        if (requested.StartsWith("clone:", StringComparison.OrdinalIgnoreCase))
            return ResolveCloned(requested, requested);

        var match = _qwenVoices.FirstOrDefault(v =>
            string.Equals(v.Name, requested, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(v.Id, requested, StringComparison.OrdinalIgnoreCase));
        if (match != null)
            return match.Kind == "cloned"
                ? ResolveCloned(match.Id, match.Name)
                : (false, match.Id, "");

        if (int.TryParse(requested, out var index) && index >= 0 && index < _qwenVoices.Count)
        {
            var voiceInfo = _qwenVoices[index];
            return voiceInfo.Kind == "cloned"
                ? ResolveCloned(voiceInfo.Id, voiceInfo.Name)
                : (false, voiceInfo.Id, "");
        }

        // The requested voice does not exist (for example the preset "ryan" while the engine
        // is in clone mode): use what is actually available instead of failing.
        var anyCloned = _qwenVoices.FirstOrDefault(v => v.Kind == "cloned");
        if (anyCloned != null)
            return (true, anyCloned.Id, ResolveQwenReferencePath(anyCloned.Id));

        var anyPreset = _qwenVoices.FirstOrDefault(v => v.Kind == "preset");
        if (anyPreset != null)
            return (false, anyPreset.Id, "");

        return (false, _qwenSpeaker, "");
    }

    /// <summary>
    /// A cloned voice explicitly requested: it needs the Base model. If it is not loaded the
    /// caller gets a clear 503 instead of audio spoken by a different voice.
    /// </summary>
    private (bool Cloned, string Speaker, string ReferencePath) ResolveCloned(string voiceId, string voiceName)
    {
        if (_qwenClone == null)
        {
            var hint = _qwenMode is "clone" or "both"
                ? $"Il modello Qwen3-TTS Base non e ancora scaricato (~5,5 GB): aprilo in Impostazioni e premi «Scarica il modello Base»."
                : $"Imposta Models:Tts:Qwen:Mode a clone o both e scarica il modello Base (~5,5 GB).";
            throw new ModelNotLoadedException($"La voce clonata '{voiceName}' richiede il modello Qwen3-TTS Base. {hint}");
        }

        return (true, voiceId, ResolveQwenReferencePath(voiceId));
    }

    /// <summary>The language of the API (it, en, …) becomes the name Qwen3-TTS expects.</summary>
    private static string MapQwenLanguage(string? language)
    {
        var lang = (language ?? string.Empty).Trim().ToLowerInvariant();
        if (lang.Length == 0) return "auto";
        if (lang.StartsWith("it", StringComparison.Ordinal)) return "italian";
        if (lang.StartsWith("en", StringComparison.Ordinal)) return "english";
        if (lang.StartsWith("fr", StringComparison.Ordinal)) return "french";
        if (lang.StartsWith("es", StringComparison.Ordinal)) return "spanish";
        if (lang.StartsWith("de", StringComparison.Ordinal) || lang.StartsWith("ger", StringComparison.Ordinal)) return "german";
        if (lang.StartsWith("pt", StringComparison.Ordinal)) return "portuguese";
        if (lang.StartsWith("ja", StringComparison.Ordinal)) return "japanese";
        if (lang.StartsWith("ko", StringComparison.Ordinal)) return "korean";
        if (lang.StartsWith("ru", StringComparison.Ordinal)) return "russian";
        if (lang.StartsWith("zh", StringComparison.Ordinal) || lang.StartsWith("cmn", StringComparison.Ordinal)) return "chinese";
        return "auto";
    }

    private async Task<byte[]> SynthesizeQwen(string text, string? voice, string? language, CancellationToken ct)
    {
        var lang = MapQwenLanguage(language);
        var selected = ResolveQwenVoice(voice);
        var sw = Stopwatch.StartNew();

        // Per-stage timings: the package reports "Generating speech", "Prefill", "Decode" and
        // the vocoder, so the console shows where the time goes.
        var progress = new Progress<string>(m =>
            _logger.LogInformation("Qwen3-TTS: {Message} (+{Ms:F0} ms)", m, sw.Elapsed.TotalMilliseconds));

        if (selected.Cloned)
        {
            if (_qwenClone == null)
                throw new ModelNotLoadedException("Qwen3-TTS voice cloning is not loaded (the Base model is missing).");

            var profile = _voiceStore.Get(selected.Speaker);
            var refPath = !string.IsNullOrEmpty(selected.ReferencePath) && File.Exists(selected.ReferencePath)
                ? selected.ReferencePath
                : (profile != null ? _voiceStore.GetReferenceAudioPath(profile.Id) : null);

            var cachedEmbedding = profile != null ? _voiceStore.LoadEmbedding(profile.Id) : null;
            var refText = profile?.ReferenceText;
            var cachedCodes = (profile != null && !string.IsNullOrWhiteSpace(refText))
                ? _voiceStore.LoadAudioCodes(profile.Id)
                : null;
            if ((string.IsNullOrEmpty(refPath) || !File.Exists(refPath)) && cachedEmbedding == null)
                throw new ModelNotLoadedException($"Audio di riferimento e embedding mancanti per la voce clonata '{selected.Speaker}'.");

            string? safeReference = null;
            string? reference = null;
            var temporary = Path.Combine(Path.GetTempPath(), $"ailocal-qwen-{Guid.NewGuid():N}.wav");
            try
            {
                var usedIcl = false;

                // Best & fastest path (official ElBruno.QwenTTS.VoiceCloning API):
                // pre-encoded speaker embedding + pre-encoded ICL codec codes [1, T, 16] + refText.
                // Skips copying and resampling reference.wav on every synthesis request.
                if (!string.IsNullOrWhiteSpace(refText) && cachedEmbedding is { Length: > 0 } && cachedCodes is { Length: > 0 })
                {
                    await _qwenClone.SynthesizeWithEmbeddingAsync(text, cachedEmbedding, temporary, refText, cachedCodes, lang, progress, ct);
                    usedIcl = true;
                    _logger.LogInformation("Qwen3-TTS: cloned '{Voice}' with pre-encoded ICL (embedding + {Frames} frames + refText)",
                        profile?.Name ?? selected.Speaker, cachedCodes.GetLength(1));
                }
                else if (!string.IsNullOrWhiteSpace(refText) && !string.IsNullOrEmpty(refPath) && File.Exists(refPath))
                {
                    safeReference ??= CopyReferenceToTemp(refPath);
                    try
                    {
                        await _qwenClone.SynthesizeAsync(text, safeReference, temporary, refText, lang, progress, ct);
                        usedIcl = true;
                        _logger.LogInformation("Qwen3-TTS: cloned '{Voice}' with on-the-fly ICL (reference text + audio)",
                            profile?.Name ?? selected.Speaker);
                    }
                    catch (Exception ex) when (ex is ModelNotLoadedException or FileNotFoundException)
                    {
                        _logger.LogWarning("Qwen3-TTS: ICL not available ({Message}), falling back to pre-encoded embedding", ex.Message);
                    }
                }

                if (!usedIcl)
                {
                    var embedding = cachedEmbedding;
                    if (embedding == null || embedding.Length == 0)
                    {
                        if (string.IsNullOrEmpty(refPath) || !File.Exists(refPath))
                            throw new ModelNotLoadedException($"Impossibile calcolare l'embedding per '{selected.Speaker}'.");
                        safeReference ??= CopyReferenceToTemp(refPath);
                        reference ??= PrepareReferenceAudio(safeReference);
                        embedding = _qwenClone.ExtractSpeakerEmbedding(reference);
                        if (profile != null && embedding is { Length: > 0 })
                        {
                            try { _voiceStore.SaveEmbedding(profile.Id, embedding); } catch { }
                        }
                    }
                    await _qwenClone.SynthesizeWithEmbeddingAsync(text, embedding, temporary, lang, null, ct);
                    _logger.LogInformation("Qwen3-TTS: cloned '{Voice}' with speaker embedding (cached={Cached})",
                        profile?.Name ?? selected.Speaker, cachedEmbedding != null);
                }

                var effectiveEffect = !string.IsNullOrWhiteSpace(profile?.Effect)
                    && !string.Equals(profile.Effect, "none", StringComparison.OrdinalIgnoreCase)
                    ? profile.Effect
                    : _qwenEffects;
                var finalPath = VoiceEffects.Apply(_logger, temporary, effectiveEffect);
                try
                {
                    var clonedWav = await File.ReadAllBytesAsync(finalPath, ct);
                    sw.Stop();
                    _logger.LogInformation("Qwen3-TTS cloned {Voice} synthesized {Bytes} bytes in {Ms:F0}ms",
                        profile?.Name ?? selected.Speaker, clonedWav.Length, sw.Elapsed.TotalMilliseconds);
                    return clonedWav;
                }
                finally
                {
                    if (!string.Equals(finalPath, temporary, StringComparison.OrdinalIgnoreCase))
                    {
                        try { File.Delete(finalPath); } catch { /* temp file */ }
                    }
                }
            }
            finally
            {
                if (reference != null && !string.Equals(reference, safeReference, StringComparison.OrdinalIgnoreCase))
                {
                    try { File.Delete(reference); } catch { /* temp file */ }
                }
                if (safeReference != null)
                {
                    try { File.Delete(safeReference); } catch { /* temp file */ }
                }
                try { File.Delete(temporary); } catch { /* the temp file is not important */ }
            }
        }

        if (_qwenTts == null)
            throw new ModelNotLoadedException("Qwen3-TTS is not loaded (the CustomVoice model is missing).");

        var result = await _qwenTts.SynthesizeToPcmAsync(text, selected.Speaker, lang, null, progress, ct);
        if (result.Samples.Length == 0)
            throw new InvalidOperationException("Qwen3-TTS produced no audio.");

        var pcm = FloatToPcm16(result.Samples.ToArray());
        var rate = result.SampleRate > 0 ? result.SampleRate : 24000;
        var wav = _audio.WavFromPcmAsync(pcm, rate, 16, 1).GetAwaiter().GetResult();
        wav = NormalizeToOutputRate(wav, rate);
        sw.Stop();
        _logger.LogInformation("Qwen3-TTS {Voice} synthesized {Bytes} bytes in {Ms:F0}ms",
            selected.Speaker, wav.Length, sw.Elapsed.TotalMilliseconds);
        return wav;
    }

    public async Task ReloadAsync(CancellationToken ct = default)
    {
        await StopAsync(ct);
        await LoadAsync(ct);
    }

    public async Task StopAsync(CancellationToken ct = default)
    {
        lock (_lock)
        {
            _tts?.Dispose(); _tts = null;
            _qwenTts?.Dispose(); _qwenTts = null;
            _qwenClone?.Dispose(); _qwenClone = null;
            _voxCpm2?.Dispose(); _voxCpm2 = null;
            _qwenVoices = new List<TtsVoiceInfo>();
            _qwenReferencesDir = string.Empty;
            _isSupertonic = false;
            _isQwen = false;
            _qwenSelected = false;
            _isLfm3 = false;
            _isVoxCpm2 = false;
            _isOmni = false;
            _provider = "cpu";
        }
        await Task.CompletedTask;
    }

    public async Task<byte[]> SynthesizeAsync(string text, string? voice = null, string? language = null, float speed = 1.0f, CancellationToken ct = default)
        => await SynthesizeToWavAsync(text, voice, language, speed, ct);

    public Task<byte[]> SynthesizeToWavAsync(string text, string? voice = null, string? language = null, float speed = 1.0f, CancellationToken ct = default)
        => SynthesizeToWavAsync(text, voice, language, speed, null, null, ct);

    public async Task<byte[]> SynthesizeToWavAsync(string text, string? voice, string? language, float speed, int? flowSteps, float? cfgScale, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(text))
            throw new InvalidOperationException("TTS input text must not be empty.");

        // The text of the answer is JSON (UTF-8) end to end: .NET keeps it as UTF-16 and the
        // sherpa-onnx binding marshals it to UTF-8 for the model, so an accent arrives as one
        // character. NFC is the safe form: with a decomposed sequence ("e" + U+0301) the
        // unicode indexer of Supertonic could see two characters and skip the accent, while
        // the punctuation is left untouched (the model handles it natively, no pre-processing
        // is needed and none must be added: "perché" stays "perché").
        text = text.Normalize(NormalizationForm.FormC);

        // Text normalization for the TTS (regole-tts-generiche.md + regole-tts-italiano.md):
        // numbers, dates, currencies, units, abbreviations, accents and acronyms are expanded
        // before the text reaches the engine. Single point, before any engine (G-005).
        var ttsLanguage = (language ?? string.Empty).Trim();
        text = TextNormalization.TextNormalizer.Normalize(text, ttsLanguage);

        // VoxCPM2 speaks natively at 48 kHz (Voice Design + shared cloned voices via QwenVoiceStore).
        if (_isVoxCpm2)
            return await SynthesizeVoxCpm2(text, voice, language, speed, ct, flowSteps, cfgScale);

        // LFM3-Omni speaks with the chat server (POST /tts): one model for chat, recognition
        // and synthesis. The voice and the language are the ones of the request.
        if (_isOmni)
            return await SynthesizeOmni(text, voice, language, speed, ct);

        // Qwen3-TTS speaks the language of the API (Italian included) with its own voices.
        if (_isQwen)
            return await SynthesizeQwen(text, voice, language, ct);

        // LFM3-Audio speaks the language of the API with its own voice (llama-tts, GGUF).
        // The speaker is the one configured in Models:Tts:Lfm3 (Voice / SpeakerFile): the CLI
        // has no "--tts-voice", so a per-request voice id cannot be honoured here.
        if (_isLfm3)
            return await SynthesizeLfm3(text, voice, language, ct);

        // Supertonic handles all 31 languages natively.
        if (_tts != null && _isSupertonic)
        {
            return await Task.Run(() => SynthesizeSupertonic(text, voice, language, speed), ct);
        }

        if (_tts == null)
            throw new ModelNotLoadedException("Speech synthesis model is not loaded. Place Supertonic or Kokoro model files under the configured Models:BasePath.");

        // Kokoro is English-only: a language it cannot speak goes to Windows SAPI.
        var lang = (language ?? string.Empty).Trim().ToLowerInvariant();
        if (lang.Length >= 2 && !lang.StartsWith("en") && lang != "auto" && !_isSupertonic)
        {
            try { return await Task.Run(() => SynthesizeSapiToWav(text, lang, speed), ct); }
            catch (Exception ex) { _logger.LogWarning(ex, "Windows SAPI TTS failed for {Lang}", lang); }
        }

        return await Task.Run(() => SynthesizeKokoro(text, voice, speed), ct);
    }

    /// <summary>
    /// A short synthesis to know whether the engine really works with the chosen provider:
    /// the CUDA one can be missing a piece (Supertonic needs cuDNN) and then it throws at
    /// the first inference, not at load — and the exception is an SEHException, which would
    /// kill every answer. Better to find out here and rebuild on the processor.
    /// </summary>
    private static bool TtsProbeWorks(OfflineTts engine, out string? error)
    {
        try
        {
            var genConfig = new OfflineTtsGenerationConfig();
            genConfig.Sid = 0;
            genConfig.NumSteps = 2;
            genConfig.Speed = 1.0f;
            genConfig.SilenceScale = 0.2f;
            genConfig.Extra["lang"] = "en";
            var audio = engine.GenerateWithConfig("test", genConfig, null);
            error = audio.NumSamples > 0 ? null : "the synthesis produced no audio";
            return error == null;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    private byte[] SynthesizeSupertonic(string text, string? voice, string? language, float speed)
    {
        var sw = Stopwatch.StartNew();
        OfflineTtsGeneratedAudio audio;
        lock (_lock)
        {
            var genConfig = new OfflineTtsGenerationConfig();
            genConfig.Sid = ResolveSpeakerId(voice, _numSpeakers);
            genConfig.NumSteps = TtsSteps;
            genConfig.Speed = Math.Clamp(speed, 0.1f, 5.0f);
            genConfig.SilenceScale = 0.2f;
            var lang = string.IsNullOrWhiteSpace(language) ? "en" : language!.Trim().ToLowerInvariant();
            if (lang == "auto") lang = "en";
            genConfig.Extra["lang"] = lang;
            audio = _tts!.GenerateWithConfig(text, genConfig, null);
        }
        try
        {
            if (audio.NumSamples <= 0 || audio.Samples.Length == 0)
                throw new InvalidOperationException("Supertonic synthesis produced no audio.");
            var rate = audio.SampleRate > 0 ? audio.SampleRate : _sampleRate;
            var pcm = FloatToPcm16(audio.Samples);
            var wav = _audio.WavFromPcmAsync(pcm, rate, 16, 1).GetAwaiter().GetResult();
            wav = NormalizeToOutputRate(wav, rate);
            sw.Stop();
            _logger.LogInformation("Supertonic synthesized {Samples} samples @ {Rate}Hz in {Ms:F0}ms", audio.NumSamples, rate, sw.Elapsed.TotalMilliseconds);
            return wav;
        }
        finally { audio.Dispose(); }
    }

    private byte[] SynthesizeKokoro(string text, string? voice, float speed)
    {
        var sw = Stopwatch.StartNew();
        OfflineTtsGeneratedAudio audio;
        lock (_lock)
        {
            var genConfig = new OfflineTtsGenerationConfig();
            genConfig.Sid = ResolveSpeakerId(voice, _numSpeakers);
            genConfig.Speed = Math.Clamp(speed, 0.1f, 5.0f);
            genConfig.SilenceScale = 0.2f;
            audio = _tts!.GenerateWithConfig(text, genConfig, null);
        }
        try
        {
            if (audio.NumSamples <= 0 || audio.Samples.Length == 0)
                throw new InvalidOperationException("Kokoro synthesis produced no audio.");
            var rate = audio.SampleRate > 0 ? audio.SampleRate : _sampleRate;
            var pcm = FloatToPcm16(audio.Samples);
            var wav = _audio.WavFromPcmAsync(pcm, rate, 16, 1).GetAwaiter().GetResult();
            wav = NormalizeToOutputRate(wav, rate);
            sw.Stop();
            return wav;
        }
        finally { audio.Dispose(); }
    }

    /// <summary>
    /// The audio of the API is always a WAV 24 kHz / 16 bit / mono: an engine that works at
    /// another rate (Supertonic at 44.1 kHz) is resampled here, so the client (the device,
    /// the browser) always gets the same thing and the contract does not depend on the engine.
    /// </summary>
    private byte[] NormalizeToOutputRate(byte[] wav, int sourceRate)
    {
        if (sourceRate <= 0 || sourceRate == OutputSampleRate) return wav;
        try
        {
            var outWav = _audio.ResampleAsync(wav, sourceRate, OutputSampleRate, 1).GetAwaiter().GetResult();
            _logger.LogInformation("TTS resampled {From}Hz -> {To}Hz ({Bytes} bytes)", sourceRate, OutputSampleRate, outWav.Length);
            return outWav;
        }
        catch (Exception ex)
        {
            // The answer is still usable at the native rate: the client reads the WAV header.
            _logger.LogWarning(ex, "TTS resample {From}Hz -> {To}Hz failed: the native rate is returned", sourceRate, OutputSampleRate);
            return wav;
        }
    }

    private byte[] SynthesizeSapiToWav(string text, string language, float speed)
    {
        using var synth = new SpeechSynthesizer();
        InstalledVoice? chosen = null;
        foreach (var v in synth.GetInstalledVoices())
        {
            if (v.Enabled && v.VoiceInfo.Culture.TwoLetterISOLanguageName.Equals(language, StringComparison.OrdinalIgnoreCase))
            { chosen = v; break; }
        }
        if (chosen == null)
            throw new ModelNotLoadedException($"No Windows TTS voice installed for language '{language}'. Install one via Windows Settings → Time & Language → Speech.");
        synth.SelectVoice(chosen.VoiceInfo.Name);
        try { synth.Rate = (int)Math.Clamp((speed - 1.0f) * 10, -10, 10); } catch { }
        using var ms = new MemoryStream();
        synth.SetOutputToWaveStream(ms);
        synth.Speak(text);
        synth.SetOutputToNull();
        var wav = ms.ToArray();
        // SAPI writes at its own rate (16 or 22.05 kHz): the API always answers at 24 kHz.
        try
        {
            using var reader = new WaveFileReader(new MemoryStream(wav));
            var rate = reader.WaveFormat.SampleRate;
            return NormalizeToOutputRate(wav, rate);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "The rate of the SAPI WAV cannot be read: it is returned as it is");
            return wav;
        }
    }

    private int ResolveSpeakerId(string? voice, int maxSpeakers)
    {
        if (string.IsNullOrEmpty(voice) || voice == "default") return 0;
        if (int.TryParse(voice, out var id) && id >= 0)
            return maxSpeakers > 0 ? Math.Min(id, maxSpeakers - 1) : id;
        return 0;
    }

    private static byte[] FloatToPcm16(float[] samples)
    {
        var pcm = new byte[samples.Length * 2];
        for (int i = 0; i < samples.Length; i++)
        {
            var v = Math.Clamp(samples[i], -1f, 1f);
            short s = (short)(v * short.MaxValue);
            pcm[i * 2] = (byte)(s & 0xFF);
            pcm[i * 2 + 1] = (byte)((s >> 8) & 0xFF);
        }
        return pcm;
    }

    public ValueTask DisposeAsync()
    {
        if (_disposed) return ValueTask.CompletedTask;
        _disposed = true;
        lock (_lock)
        {
            _tts?.Dispose(); _tts = null;
            _qwenTts?.Dispose(); _qwenTts = null;
            _qwenClone?.Dispose(); _qwenClone = null;
            _voxCpm2?.Dispose(); _voxCpm2 = null;
            _isSupertonic = false;
            _isQwen = false;
            _qwenSelected = false;
            _isLfm3 = false;
            _isVoxCpm2 = false;
            _isOmni = false;
            _provider = "cpu";
        }
        return ValueTask.CompletedTask;
    }
}