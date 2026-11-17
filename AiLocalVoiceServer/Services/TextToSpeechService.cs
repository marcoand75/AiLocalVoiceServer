using System.Diagnostics;
using System.Speech.Synthesis;
using System.Globalization;
using System.Text;
using AiLocalVoiceServer.Models;
using NAudio.Wave;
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
    private readonly object _lock = new();
    private OfflineTts? _tts;          // Kokoro or Supertonic (both use OfflineTts)
    private bool _isSupertonic;
    private int _sampleRate = 24000;
    private int _numSpeakers = 1;
    private string _provider = "cpu";
    private int TtsSteps = 8;  // the flow-matching steps of Supertonic (Models:Tts:Supertonic:NumSteps)
    private bool _disposed;

    public Task<bool> IsLoaded => Task.FromResult(_tts != null);

    public TtsInfo GetInfo()
    {
        lock (_lock)
        {
            return new TtsInfo
            {
                Engine = _tts == null ? "none" : (_isSupertonic ? "supertonic" : "kokoro"),
                SampleRate = _sampleRate,
                OutputSampleRate = OutputSampleRate,
                Speakers = _numSpeakers,
                Languages = _isSupertonic
                    ? new List<string> { "en", "it", "fr", "es", "de" }
                    : new List<string> { "en" },
                Provider = _provider,
                Loaded = _tts != null,
            };
        }
    }

    public TextToSpeechService(ILogger<TextToSpeechService> logger, IConfiguration config, IAudioConverterService audio, IHardwareCapabilityService hw, IWebHostEnvironment? env = null)
    {
        _logger = logger;
        _config = config;
        _hw = hw;
        _audio = audio;
        _env = env;
    }

    public Task LoadAsync(CancellationToken ct = default)
    {
        if (_tts != null) return Task.CompletedTask;

        var basePath = ModelPaths.ResolveBasePath(_config, _env);
        var tts = _config.GetSection("Models:Tts");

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
                    _provider = string.IsNullOrWhiteSpace(_config["Models:Tts:Provider"])
                        ? (_hw.UseGpu && _hw.CudaAvailable ? "cuda" : "cpu")
                        : _config["Models:Tts:Provider"]!.Trim().ToLowerInvariant();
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
                _provider = string.IsNullOrWhiteSpace(_config["Models:Tts:Provider"])
                    ? (_hw.UseGpu && _hw.CudaAvailable ? "cuda" : "cpu")
                    : _config["Models:Tts:Provider"]!.Trim().ToLowerInvariant();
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

    public async Task ReloadAsync(CancellationToken ct = default)
    {
        await StopAsync(ct);
        await LoadAsync(ct);
    }

    public async Task StopAsync(CancellationToken ct = default)
    {
        lock (_lock) { _tts?.Dispose(); _tts = null; }
        await Task.CompletedTask;
    }

    public async Task<byte[]> SynthesizeAsync(string text, string? voice = null, string? language = null, float speed = 1.0f, CancellationToken ct = default)
        => await SynthesizeToWavAsync(text, voice, language, speed, ct);

    public async Task<byte[]> SynthesizeToWavAsync(string text, string? voice = null, string? language = null, float speed = 1.0f, CancellationToken ct = default)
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

        // Supertonic handles all 31 languages natively.
        if (_tts != null && _isSupertonic)
        {
            return await Task.Run(() => SynthesizeSupertonic(text, voice, language, speed), ct);
        }

        // Kokoro is English-only: a language it cannot speak goes to Windows SAPI.
        var lang = (language ?? string.Empty).Trim().ToLowerInvariant();
        if (lang.Length >= 2 && !lang.StartsWith("en") && lang != "auto" && !_isSupertonic)
        {
            try { return await Task.Run(() => SynthesizeSapiToWav(text, lang, speed), ct); }
            catch (Exception ex) { _logger.LogWarning(ex, "Windows SAPI TTS failed for {Lang}", lang); }
        }

        if (_tts == null)
            throw new ModelNotLoadedException("Speech synthesis model is not loaded. Place Supertonic or Kokoro model files under the configured Models:BasePath.");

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
        lock (_lock) { _tts?.Dispose(); _tts = null; }
        return ValueTask.CompletedTask;
    }
}