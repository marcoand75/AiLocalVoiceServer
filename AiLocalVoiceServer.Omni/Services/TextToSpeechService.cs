using System.Diagnostics;
using System.Speech.Synthesis;
using System.Globalization;
using SherpaOnnx;

namespace AiLocalVoiceServer.Services;

/// <summary>
/// Text-to-speech backed by sherpa-onnx OfflineTts with the Kokoro model.
/// Requires the Kokoro model files (model.onnx, voices.bin, tokens.txt, lexicon);
/// otherwise the service stays unloaded and calls fail with ModelNotLoadedException.
/// Runs on CPU by design (Kokoro on CUDA is not supported).
/// </summary>
public class TextToSpeechService : ITextToSpeechService
{
    private readonly ILogger<TextToSpeechService> _logger;
    private readonly IConfiguration _config;
    private readonly IAudioConverterService _audio;
    private readonly IWebHostEnvironment? _env;
    private readonly object _lock = new();
    private OfflineTts? _tts;
    private string _provider = "cpu";
    private int _numSpeakers;
    private bool _disposed;

    public Task<bool> IsLoaded => Task.FromResult(_tts != null);

    public TextToSpeechService(ILogger<TextToSpeechService> logger, IConfiguration config, IAudioConverterService audio, IWebHostEnvironment? env = null)
    {
        _logger = logger;
        _config = config;
        _audio = audio;
        _env = env;
    }

    public Task LoadAsync(CancellationToken ct = default)
    {
        if (_tts != null) return Task.CompletedTask;

        var tts = _config.GetSection("Models:Tts");
        var kokoro = tts.GetSection("Kokoro");
        var basePath = ModelPaths.ResolveBasePath(_config, _env);
        var model = Path.Combine(basePath, kokoro["Model"] ?? "");
        var voices = Path.Combine(basePath, kokoro["Voices"] ?? "");
        var tokens = Path.Combine(basePath, kokoro["Tokens"] ?? "");
        var lexicon = kokoro["Lexicon"];
        var dataDir = kokoro["DataDir"];
        var dictDir = kokoro["DictDir"];

        var required = new List<string> { model, voices, tokens };
        if (!string.IsNullOrEmpty(lexicon))
        {
            required.AddRange(lexicon.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(p => Path.Combine(basePath, p)));
        }

        var missing = required.Where(p => !File.Exists(p)).ToList();
        if (missing.Count > 0)
        {
            _logger.LogInformation(
                "Kokoro TTS model files not found ({Missing}); speech synthesis disabled until models are placed under {BasePath}",
                string.Join(", ", missing.Select(Path.GetFileName)), basePath);
            return Task.CompletedTask;
        }

        if (!string.IsNullOrEmpty(dataDir) && !Directory.Exists(Path.Combine(basePath, dataDir)))
        {
            _logger.LogInformation("Kokoro espeak-ng data dir not found at {DataDir}; synthesis disabled", dataDir);
            return Task.CompletedTask;
        }

        try
        {
            var threads = kokoro["NumThreads"] is { } nt && int.TryParse(nt, out var n) ? n : 2;
            _provider = "cpu"; // Kokoro runs on CPU by design

            var config = new OfflineTtsConfig();
            config.Model.Kokoro.Model = model;
            config.Model.Kokoro.Voices = voices;
            config.Model.Kokoro.Tokens = tokens;
            if (!string.IsNullOrEmpty(lexicon))
            {
                config.Model.Kokoro.Lexicon = string.Join(',', lexicon
                    .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .Select(p => Path.GetFullPath(Path.Combine(basePath, p))));
            }
            if (!string.IsNullOrEmpty(dataDir)) config.Model.Kokoro.DataDir = Path.GetFullPath(Path.Combine(basePath, dataDir));
            if (!string.IsNullOrEmpty(dictDir)) config.Model.Kokoro.DictDir = Path.GetFullPath(Path.Combine(basePath, dictDir));
            config.Model.NumThreads = threads;
            config.Model.Provider = _provider;
            config.Model.Debug = 0;

            _tts = new OfflineTts(config);
            _numSpeakers = _tts.NumSpeakers;
            _logger.LogInformation("Kokoro TTS loaded: model={Model} provider={Provider} threads={Threads} sampleRate={SampleRate} speakers={Speakers}",
                model, _provider, threads, _tts.SampleRate, _tts.NumSpeakers);
        }
        catch (Exception ex)
        {
            _tts = null;
            _logger.LogError(ex, "Failed to initialize Kokoro OfflineTts; speech synthesis disabled");
        }

        return Task.CompletedTask;
    }

    public Task ReloadAsync(CancellationToken ct = default)
    {
        lock (_lock)
        {
            _tts?.Dispose();
            _tts = null;
        }
        return LoadAsync(ct);
    }

    public Task StopAsync(CancellationToken ct = default)
    {
        lock (_lock)
        {
            _tts?.Dispose();
            _tts = null;
        }
        return Task.CompletedTask;
    }

    public async Task<byte[]> SynthesizeAsync(string text, string? voice = null, string? language = null, float speed = 1.0f, CancellationToken ct = default)
    {
        return await SynthesizeToWavAsync(text, voice, language, speed, ct);
    }

    public async Task<byte[]> SynthesizeToWavAsync(string text, string? voice = null, string? language = null, float speed = 1.0f, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            throw new InvalidOperationException("TTS input text must not be empty.");
        }

        // Non-English languages (e.g. Italian) are handled by Windows SAPI when a
        // matching voice is installed, since Kokoro is English-only.
        var lang = (language ?? string.Empty).Trim().ToLowerInvariant();
        if (lang.Length >= 2 && !lang.StartsWith("en") && lang != "auto")
        {
            try
            {
                return await Task.Run(() => SynthesizeSapiToWav(text, lang, speed), ct);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Windows SAPI TTS failed for language {Lang}; falling back to Kokoro", lang);
            }
        }

        if (_tts == null)
        {
            throw new ModelNotLoadedException("Speech synthesis model (Kokoro) is not loaded. Place the Kokoro ONNX files under the configured Models:BasePath.");
        }

        return await Task.Run(() => SynthesizeInternal(text, voice, speed), ct);
    }

    private byte[] SynthesizeSapiToWav(string text, string language, float speed)
    {
        using var synth = new SpeechSynthesizer();
        // Pick an installed voice matching the requested language.
        InstalledVoice? chosen = null;
        foreach (var v in synth.GetInstalledVoices())
        {
            if (v.Enabled && v.VoiceInfo.Culture.TwoLetterISOLanguageName.Equals(language, StringComparison.OrdinalIgnoreCase))
            {
                chosen = v;
                break;
            }
        }
        if (chosen == null)
        {
            throw new ModelNotLoadedException(
                $"No Windows TTS voice installed for language '{language}'. Install an Italian voice via Windows Settings → Time & Language → Speech, or use Kokoro (English).");
        }
        synth.SelectVoice(chosen.VoiceInfo.Name);
        try { synth.Rate = (int)Math.Clamp((speed - 1.0f) * 10, -10, 10); } catch { }

        using var ms = new MemoryStream();
        synth.SetOutputToWaveStream(ms);
        synth.Speak(text);
        synth.SetOutputToNull();
        return ms.ToArray();
    }

    private byte[] SynthesizeInternal(string text, string? voice, float speed)
    {
        var sw = Stopwatch.StartNew();

        OfflineTtsGeneratedAudio audio;
        lock (_lock)
        {
            var genConfig = new OfflineTtsGenerationConfig();
            genConfig.Sid = ResolveSpeakerId(voice);
            genConfig.Speed = Math.Clamp(speed, 0.1f, 5.0f);
            genConfig.SilenceScale = 0.2f;
            audio = _tts!.GenerateWithConfig(text, genConfig, null);
        }

        try
        {
            if (audio.NumSamples <= 0 || audio.Samples.Length == 0)
            {
                throw new InvalidOperationException("Kokoro synthesis produced no audio.");
            }

            var sampleRate = audio.SampleRate > 0 ? audio.SampleRate : 24000;
            var pcm = FloatToPcm16(audio.Samples);
            var wav = _audio.WavFromPcmAsync(pcm, sampleRate, 16, 1).GetAwaiter().GetResult();

            sw.Stop();
            _logger.LogInformation("Kokoro synthesized {Samples} samples @ {Rate}Hz in {Ms:F0}ms",
                audio.NumSamples, sampleRate, sw.Elapsed.TotalMilliseconds);

            return wav;
        }
        finally
        {
            audio.Dispose();
        }
    }

    private int ResolveSpeakerId(string? voice)
    {
        if (string.IsNullOrEmpty(voice) || voice == "default" || voice == "af")
        {
            return 0;
        }

        if (int.TryParse(voice, out var id) && id >= 0)
        {
            return _numSpeakers > 0 ? Math.Min(id, _numSpeakers - 1) : id;
        }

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
            _tts?.Dispose();
            _tts = null;
        }
        return ValueTask.CompletedTask;
    }
}
