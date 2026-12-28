using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace AiLocalVoiceServer.Services;

public sealed class QwenCustomVoice
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Language { get; set; } = "it";
    public string ReferenceText { get; set; } = string.Empty;
    public string Effect { get; set; } = "none";
    public double DurationSec { get; set; }
    public bool AudioAvailable { get; set; }
    public bool Encoded { get; set; }
    public int EmbeddingDim { get; set; }
    public bool IclEncoded { get; set; }
    public int IclFrames { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? EncodedAt { get; set; }
}

public interface IQwenVoiceStore
{
    string GetVoicesDir();
    IReadOnlyList<QwenCustomVoice> List();
    QwenCustomVoice? Get(string? idOrName);
    string? GetReferenceAudioPath(string id);
    string? GetEmbeddingPath(string id);
    string? GetCodesPath(string id);
    float[]? LoadEmbedding(string id);
    void SaveEmbedding(string id, float[] embedding);
    long[,,]? LoadAudioCodes(string id);
    void SaveAudioCodes(string id, long[,,] codes);
    Task<QwenCustomVoice> CreateAsync(string name, string? language, string? referenceText, string? effect,
        Stream audioStream, string? originalFileName, string? preferredId = null, CancellationToken ct = default);
    QwenCustomVoice Update(string id, string? name, string? language, string? referenceText, string? effect);
    bool Delete(string id);
}

/// <summary>
/// Autonomous local storage for Qwen3-TTS cloned voices.
/// Each voice lives in &lt;VoicesDir&gt;/&lt;id&gt;/ with:
///   - profile.json   (metadata + reference transcript + effect preset)
///   - reference.wav  (normalized mono 24 kHz 16-bit PCM WAV, trimmed silence)
///   - embedding.f32  (pre-encoded 1024-dim ECAPA-TDNN speaker embedding, float32 LE)
///   - codes.bin      (optional pre-encoded [1, T, 16] ICL codec codes, 12-byte header + int64 LE)
/// </summary>
public sealed class QwenVoiceStore : IQwenVoiceStore
{
    public const int TargetSampleRate = 24000;
    private const int MaxSeconds = 20;

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    private readonly IConfiguration _config;
    private readonly IWebHostEnvironment? _env;
    private readonly ILogger<QwenVoiceStore> _logger;
    private readonly object _lock = new();

    public QwenVoiceStore(IConfiguration config, ILogger<QwenVoiceStore> logger, IWebHostEnvironment? env = null)
    {
        _config = config;
        _logger = logger;
        _env = env;
    }

    public string GetVoicesDir()
    {
        var configured = _config["Models:Tts:Qwen:ReferencesDir"];
        var basePath = ModelPaths.ResolveBasePath(_config, _env);
        if (!string.IsNullOrWhiteSpace(configured))
        {
            var trimmed = configured.Trim();
            return Path.IsPathRooted(trimmed)
                ? Path.GetFullPath(trimmed)
                : Path.GetFullPath(Path.Combine(basePath, trimmed));
        }
        return Path.Combine(basePath, "tts", "qwen", "voices");
    }

    public IReadOnlyList<QwenCustomVoice> List()
    {
        lock (_lock)
        {
            var root = GetVoicesDir();
            if (!Directory.Exists(root)) return Array.Empty<QwenCustomVoice>();

            var list = new List<QwenCustomVoice>();
            foreach (var dir in Directory.GetDirectories(root))
            {
                var voice = ReadVoiceFromDir(dir);
                if (voice != null) list.Add(voice);
            }
            return list.OrderBy(v => v.Name, StringComparer.OrdinalIgnoreCase).ToList();
        }
    }

    public QwenCustomVoice? Get(string? idOrName)
    {
        if (string.IsNullOrWhiteSpace(idOrName)) return null;
        var key = idOrName.Trim();
        if (key.StartsWith("clone:", StringComparison.OrdinalIgnoreCase))
            key = key["clone:".Length..].Trim();

        lock (_lock)
        {
            var root = GetVoicesDir();
            if (!Directory.Exists(root)) return null;

            var targetFolder = SanitizeFolderName(key);
            foreach (var dir in Directory.GetDirectories(root))
            {
                var v = ReadVoiceFromDir(dir);
                if (v == null) continue;
                if (string.Equals(v.Id, targetFolder, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(v.Id, key, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(v.Name, key, StringComparison.OrdinalIgnoreCase))
                    return v;
            }
            return null;
        }
    }

    public string? GetReferenceAudioPath(string id)
    {
        var voice = Get(id);
        if (voice == null) return null;
        var p = Path.Combine(GetVoicesDir(), voice.Id, "reference.wav");
        return File.Exists(p) ? p : null;
    }

    public string? GetEmbeddingPath(string id)
    {
        var voice = Get(id);
        if (voice == null) return null;
        var p = Path.Combine(GetVoicesDir(), voice.Id, "embedding.f32");
        return File.Exists(p) ? p : null;
    }

    public string? GetCodesPath(string id)
    {
        var voice = Get(id);
        if (voice == null) return null;
        var p = Path.Combine(GetVoicesDir(), voice.Id, "codes.bin");
        return File.Exists(p) ? p : null;
    }

    public float[]? LoadEmbedding(string id)
    {
        var path = GetEmbeddingPath(id);
        if (path == null) return null;
        try
        {
            var bytes = File.ReadAllBytes(path);
            if (bytes.Length == 0 || bytes.Length % sizeof(float) != 0) return null;
            var floats = new float[bytes.Length / sizeof(float)];
            Buffer.BlockCopy(bytes, 0, floats, 0, bytes.Length);
            return floats;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not read cached embedding for voice '{Id}'", id);
            return null;
        }
    }

    public void SaveEmbedding(string id, float[] embedding)
    {
        if (embedding == null || embedding.Length == 0)
            throw new ArgumentException("Speaker embedding cannot be empty.", nameof(embedding));

        lock (_lock)
        {
            var dir = Path.Combine(GetVoicesDir(), SanitizeFolderName(id));
            if (!Directory.Exists(dir)) throw new KeyNotFoundException($"Voice '{id}' not found.");

            var embPath = Path.Combine(dir, "embedding.f32");
            var bytes = new byte[embedding.Length * sizeof(float)];
            Buffer.BlockCopy(embedding, 0, bytes, 0, bytes.Length);
            var tmp = embPath + ".tmp";
            File.WriteAllBytes(tmp, bytes);
            File.Move(tmp, embPath, overwrite: true);

            var voice = ReadVoiceFromDir(dir);
            if (voice != null)
            {
                voice.Encoded = true;
                voice.EmbeddingDim = embedding.Length;
                voice.EncodedAt = DateTime.UtcNow;
                WriteProfile(dir, voice);
            }
        }
    }

    public long[,,]? LoadAudioCodes(string id)
    {
        var path = GetCodesPath(id);
        if (path == null) return null;
        try
        {
            var bytes = File.ReadAllBytes(path);
            if (bytes.Length < 12) return null;
            var d0 = BitConverter.ToInt32(bytes, 0);
            var d1 = BitConverter.ToInt32(bytes, 4);
            var d2 = BitConverter.ToInt32(bytes, 8);
            if (d0 <= 0 || d1 <= 0 || d2 <= 0) return null;
            var expectedBytes = 12L + (long)d0 * d1 * d2 * sizeof(long);
            if (bytes.Length != expectedBytes) return null;
            var codes = new long[d0, d1, d2];
            Buffer.BlockCopy(bytes, 12, codes, 0, bytes.Length - 12);
            return codes;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not read cached ICL audio codes for voice '{Id}'", id);
            return null;
        }
    }

    public void SaveAudioCodes(string id, long[,,] codes)
    {
        if (codes == null || codes.Length == 0)
            throw new ArgumentException("ICL audio codes cannot be empty.", nameof(codes));

        lock (_lock)
        {
            var dir = Path.Combine(GetVoicesDir(), SanitizeFolderName(id));
            if (!Directory.Exists(dir)) throw new KeyNotFoundException($"Voice '{id}' not found.");

            var d0 = codes.GetLength(0);
            var d1 = codes.GetLength(1);
            var d2 = codes.GetLength(2);
            var dataBytes = codes.Length * sizeof(long);
            var bytes = new byte[12 + dataBytes];
            Buffer.BlockCopy(BitConverter.GetBytes(d0), 0, bytes, 0, 4);
            Buffer.BlockCopy(BitConverter.GetBytes(d1), 0, bytes, 4, 4);
            Buffer.BlockCopy(BitConverter.GetBytes(d2), 0, bytes, 8, 4);
            Buffer.BlockCopy(codes, 0, bytes, 12, dataBytes);

            var codesPath = Path.Combine(dir, "codes.bin");
            var tmp = codesPath + ".tmp";
            File.WriteAllBytes(tmp, bytes);
            File.Move(tmp, codesPath, overwrite: true);

            var voice = ReadVoiceFromDir(dir);
            if (voice != null)
            {
                voice.IclEncoded = true;
                voice.IclFrames = d1;
                voice.EncodedAt = DateTime.UtcNow;
                WriteProfile(dir, voice);
            }
        }
    }

    public async Task<QwenCustomVoice> CreateAsync(string name, string? language, string? referenceText,
        string? effect, Stream audioStream, string? originalFileName, string? preferredId = null,
        CancellationToken ct = default)
    {
        var cleanName = (name ?? string.Empty).Trim();
        if (cleanName.Length == 0) throw new ArgumentException("Voice name is required.");

        var root = GetVoicesDir();
        Directory.CreateDirectory(root);

        var ext = Path.GetExtension(originalFileName ?? ".wav").ToLowerInvariant();
        if (string.IsNullOrEmpty(ext)) ext = ".wav";
        var tempIn = Path.Combine(Path.GetTempPath(), $"ailocal-qwen-upload-{Guid.NewGuid():N}{ext}");
        try
        {
            await using (var fs = File.Create(tempIn))
            {
                await audioStream.CopyToAsync(fs, ct);
            }

            string id;
            string dir;
            lock (_lock)
            {
                var baseSlug = Slugify(string.IsNullOrWhiteSpace(preferredId) ? cleanName : preferredId);
                id = EnsureUniqueId(root, baseSlug);
                dir = Path.Combine(root, id);
                Directory.CreateDirectory(dir);
            }

            var refPath = Path.Combine(dir, "reference.wav");
            var duration = NormalizeAudioToWav24kMono(tempIn, refPath);

            var profile = new QwenCustomVoice
            {
                Id = id,
                Name = cleanName.Length > 80 ? cleanName[..80] : cleanName,
                Language = NormalizeLanguage(language),
                ReferenceText = (referenceText ?? string.Empty).Replace("\r\n", " ").Replace("\n", " ").Trim(),
                Effect = VoiceEffects.Normalize(effect),
                DurationSec = Math.Round(duration, 2),
                AudioAvailable = true,
                Encoded = false,
                EmbeddingDim = 0,
                CreatedAt = DateTime.UtcNow,
            };

            lock (_lock) { WriteProfile(dir, profile); }
            _logger.LogInformation("Qwen voice created: {Id} ({Name}, {Dur:F1}s, lang={Lang})",
                profile.Id, profile.Name, profile.DurationSec, profile.Language);
            return profile;
        }
        finally
        {
            try { if (File.Exists(tempIn)) File.Delete(tempIn); } catch { }
        }
    }

    public QwenCustomVoice Update(string id, string? name, string? language, string? referenceText, string? effect)
    {
        lock (_lock)
        {
            var voice = Get(id) ?? throw new KeyNotFoundException($"Voice '{id}' not found.");
            var dir = Path.Combine(GetVoicesDir(), voice.Id);
            if (!string.IsNullOrWhiteSpace(name))
                voice.Name = name.Trim().Length > 80 ? name.Trim()[..80] : name.Trim();
            if (language != null)
                voice.Language = NormalizeLanguage(language);
            if (referenceText != null)
                voice.ReferenceText = referenceText.Replace("\r\n", " ").Replace("\n", " ").Trim();
            if (effect != null)
                voice.Effect = VoiceEffects.Normalize(effect);

            WriteProfile(dir, voice);
            return voice;
        }
    }

    public bool Delete(string id)
    {
        lock (_lock)
        {
            var voice = Get(id);
            if (voice == null) return false;
            var dir = Path.Combine(GetVoicesDir(), voice.Id);
            if (!Directory.Exists(dir)) return false;
            Directory.Delete(dir, recursive: true);
            _logger.LogInformation("Qwen voice deleted: {Id}", voice.Id);
            return true;
        }
    }

    /// <summary>
    /// Encodes a 24 kHz mono WAV file into quantized ICL codec codes [1, T, 16] using
    /// Qwen3-TTS's tokenizer12hz_encode.onnx directly via ONNX Runtime.
    /// </summary>
    public static long[,,] EncodeIclAudioCodes(string tokenizerOnnxPath, string wavPath)
    {
        float[] samples;
        using (var reader = new AudioFileReader(wavPath))
        {
            ISampleProvider src = reader.WaveFormat.Channels > 1
                ? reader.ToSampleProvider().ToMono()
                : reader.ToSampleProvider();
            if (reader.WaveFormat.SampleRate != TargetSampleRate)
                src = new WdlResamplingSampleProvider(src, TargetSampleRate);

            var list = new List<float>(TargetSampleRate * 12);
            var buf = new float[4096];
            int read;
            while ((read = src.Read(buf.AsSpan())) > 0)
            {
                for (int i = 0; i < read; i++)
                    list.Add(Math.Clamp(buf[i], -1f, 1f));
            }
            samples = list.ToArray();
        }

        if (samples.Length == 0)
            throw new ArgumentException("WAV file contains no audio samples.", nameof(wavPath));

        var tensor = new DenseTensor<float>(samples, new[] { 1, 1, samples.Length });
        using var options = new Microsoft.ML.OnnxRuntime.SessionOptions();
        using var session = new InferenceSession(tokenizerOnnxPath, options);
        var inputName = session.InputMetadata.Keys.First();
        var inputs = new[] { NamedOnnxValue.CreateFromTensor(inputName, tensor) };
        using var results = session.Run(inputs);
        var raw = results.First().AsTensor<long>();

        var dims = raw.Dimensions; // [1, 16, T]
        if (dims.Length != 3)
            throw new InvalidOperationException($"Unexpected audio_codes rank: {dims.Length} (expected 3).");

        var batch = dims[0];
        var numCodebooks = dims[1];
        var numFrames = dims[2];
        var codes = new long[batch, numFrames, numCodebooks];
        for (int b = 0; b < batch; b++)
            for (int c = 0; c < numCodebooks; c++)
                for (int t = 0; t < numFrames; t++)
                    codes[b, t, c] = raw[b, c, t];

        return codes;
    }

    private static double NormalizeAudioToWav24kMono(string inputPath, string outputWavPath)
    {
        const int maxSamples = TargetSampleRate * MaxSeconds;
        const float threshold = 0.008f;

        using var reader = new AudioFileReader(inputPath);
        ISampleProvider source = reader.WaveFormat.Channels > 1
            ? reader.ToSampleProvider().ToMono()
            : reader.ToSampleProvider();
        ISampleProvider resampled = reader.WaveFormat.SampleRate == TargetSampleRate
            ? source
            : new WdlResamplingSampleProvider(source, TargetSampleRate);

        var samples = new List<float>(Math.Min(maxSamples, TargetSampleRate * 12));
        var buffer = new float[4096];
        var span = new Span<float>(buffer);
        var started = false;
        int read;

        while ((read = resampled.Read(span)) > 0 && samples.Count < maxSamples)
        {
            var take = Math.Min(read, maxSamples - samples.Count);
            for (int i = 0; i < take; i++)
            {
                var v = buffer[i];
                if (!started)
                {
                    if (Math.Abs(v) < threshold) continue;
                    started = true;
                }
                samples.Add(v);
            }
        }

        while (samples.Count > 0 && Math.Abs(samples[^1]) < threshold)
            samples.RemoveAt(samples.Count - 1);

        if (samples.Count < TargetSampleRate / 2)
            throw new ArgumentException("L'audio di riferimento è troppo corto (serve almeno ~1 secondo di voce).");

        // Peak-normalize gently if quiet so speaker encoder gets consistent signal.
        float peak = 0f;
        for (int i = 0; i < samples.Count; i++)
        {
            var a = Math.Abs(samples[i]);
            if (a > peak) peak = a;
        }
        var gain = peak > 0.001f && peak < 0.7f ? Math.Min(4f, 0.89f / peak) : 1f;

        using (var writer = new WaveFileWriter(outputWavPath, new WaveFormat(TargetSampleRate, 16, 1)))
        {
            var pcm = new byte[samples.Count * 2];
            for (int i = 0; i < samples.Count; i++)
            {
                var s = (short)(Math.Clamp(samples[i] * gain, -1f, 1f) * 32767f);
                pcm[i * 2] = (byte)(s & 0xFF);
                pcm[i * 2 + 1] = (byte)((s >> 8) & 0xFF);
            }
            writer.Write(pcm, 0, pcm.Length);
        }

        return samples.Count / (double)TargetSampleRate;
    }

    private static QwenCustomVoice? ReadVoiceFromDir(string dir)
    {
        try
        {
            var profilePath = Path.Combine(dir, "profile.json");
            var refPath = Path.Combine(dir, "reference.wav");
            var embPath = Path.Combine(dir, "embedding.f32");
            var codesPath = Path.Combine(dir, "codes.bin");

            if (!File.Exists(profilePath)) return null;
            var voice = JsonSerializer.Deserialize<QwenCustomVoice>(File.ReadAllText(profilePath), JsonOpts);
            if (voice == null) return null;

            voice.Id = Path.GetFileName(dir);
            voice.AudioAvailable = File.Exists(refPath);
            if (File.Exists(embPath))
            {
                var len = new FileInfo(embPath).Length;
                voice.Encoded = len > 0 && len % sizeof(float) == 0;
                voice.EmbeddingDim = voice.Encoded ? (int)(len / sizeof(float)) : 0;
            }
            else
            {
                voice.Encoded = false;
                voice.EmbeddingDim = 0;
            }

            if (File.Exists(codesPath))
            {
                using var fs = new FileStream(codesPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                if (fs.Length >= 12)
                {
                    var hdr = new byte[12];
                    if (fs.Read(hdr, 0, 12) == 12)
                    {
                        var d0 = BitConverter.ToInt32(hdr, 0);
                        var d1 = BitConverter.ToInt32(hdr, 4);
                        var d2 = BitConverter.ToInt32(hdr, 8);
                        voice.IclEncoded = d0 > 0 && d1 > 0 && d2 > 0
                            && fs.Length == 12L + (long)d0 * d1 * d2 * sizeof(long);
                        voice.IclFrames = voice.IclEncoded ? d1 : 0;
                    }
                }
            }
            else
            {
                voice.IclEncoded = false;
                voice.IclFrames = 0;
            }
            return voice;
        }
        catch
        {
            return null;
        }
    }

    private static void WriteProfile(string dir, QwenCustomVoice profile)
    {
        var path = Path.Combine(dir, "profile.json");
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(profile, JsonOpts));
        File.Move(tmp, path, overwrite: true);
    }

    private static string EnsureUniqueId(string root, string baseSlug)
    {
        if (!Directory.Exists(Path.Combine(root, baseSlug))) return baseSlug;
        for (int i = 2; i < 1000; i++)
        {
            var candidate = $"{baseSlug}-{i}";
            if (!Directory.Exists(Path.Combine(root, candidate))) return candidate;
        }
        return $"{baseSlug}-{Guid.NewGuid():N}"[..Math.Min(baseSlug.Length + 7, 48)];
    }

    private static string Slugify(string raw)
    {
        var lower = (raw ?? string.Empty).Trim().ToLowerInvariant();
        var cleaned = Regex.Replace(lower, @"[^a-z0-9]+", "-").Trim('-');
        if (cleaned.Length == 0) cleaned = "voice";
        return cleaned.Length > 40 ? cleaned[..40].Trim('-') : cleaned;
    }

    private static string SanitizeFolderName(string id)
        => Path.GetFileName(id.Trim().Replace('\\', '/'));

    private static string NormalizeLanguage(string? language)
    {
        var l = (language ?? "it").Trim().ToLowerInvariant();
        return l.Length >= 2 ? l[..2] : "it";
    }
}
