using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Net.Http.Json;
using System.Text;
using AiLocalVoiceServer.Models;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace AiLocalVoiceServer.Services;

/// <summary>
/// Built-in VoxCPM2 Voice Design presets, Italian text chunking (140-220 chars),
/// 15 ms crossfade WAV stitching, anti-loop duration guard, optional Opus transcoding,
/// and managed llama-server sidecar (attached to ProcessGuard Job Object).
///
/// Voice cloning reuses the exact same local voice profiles managed by QwenVoiceStore
/// (tts/qwen/voices/&lt;id&gt;/reference.wav) so both engines share one unified voice library.
/// </summary>
public sealed class VoxCpm2Engine : IDisposable
{
    public sealed record DesignPreset(string Id, string Name, string PromptPrefix);

    public static readonly IReadOnlyList<DesignPreset> DesignPresets = new[]
    {
        new DesignPreset("design:radio_m", "Speaker radiofonico (M)", "(Voce maschile italiana calda, dizione pulita da speaker radiofonico, ritmo naturale)"),
        new DesignPreset("design:calda_f", "Voce calda (F)", "(Voce femminile italiana giovane, dolce e naturale, ritmo calmo e chiaro)"),
        new DesignPreset("design:narratore", "Narratore (M)", "(A calm, deep male narrator with clear articulation and warm tone)"),
        new DesignPreset("design:brillante_f", "Narratrice vivace (F)", "(An expressive, warm female narrator speaking clearly with natural cadence)"),
        new DesignPreset("design:neutro_m", "Assistente neutro (M)", "(A clear, friendly male assistant voice with steady pace)"),
    };

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMinutes(20) };
    private const int SpeakerRefSampleRate = 16000;
    private const int SpeakerRefMaxSeconds = 30;
    private const int SidecarContextSize = 4096;

    private readonly ConcurrentDictionary<string, (long Length, long LastWriteTicks, string Base64)> _speakerRefCache =
        new(StringComparer.OrdinalIgnoreCase);

    private readonly ILogger _logger;
    private readonly object _lock = new();
    private readonly SemaphoreSlim _inferLock = new(1, 1);
    private Process? _serverProc;
    private string _baseUrl = string.Empty;
    private string _loadedModel = string.Empty;
    private string _loadedMmproj = string.Empty;
    private int _loadedGpuLayers = 0;
    private int _loadedThreads = 6;
    private int _loadedPort = 18085;
    private string _llamaDir = string.Empty;
    private readonly List<DateTime> _restarts = new();

    public bool IsRunning
    {
        get
        {
            lock (_lock)
                return _serverProc != null && !_serverProc.HasExited && _baseUrl.Length > 0;
        }
    }

    public string BaseUrl { get { lock (_lock) return _baseUrl; } }
    public int? ProcessId { get { lock (_lock) return _serverProc is { HasExited: false } p ? p.Id : null; } }

    public VoxCpm2Engine(ILogger logger)
    {
        _logger = logger;
    }

    public static string? ResolvePresetPrefix(string? voice)
    {
        var v = (voice ?? string.Empty).Trim();
        if (v.Length == 0) return null;
        if (v.StartsWith('(') && v.Contains(')')) return v[..(v.IndexOf(')') + 1)];
        var hit = DesignPresets.FirstOrDefault(p => p.Id.Equals(v, StringComparison.OrdinalIgnoreCase));
        return hit?.PromptPrefix;
    }

    public static (string? ModelPath, string? MmprojPath) ResolveModelFiles(
        string basePath, string? configuredModel, string? configuredMmproj)
    {
        var dir = Path.Combine(basePath, "tts", "voxcpm2");
        string? model = ResolveOne(basePath, dir, configuredModel,
            new[] { "VoxCPM2-Q8_0.gguf", "VoxCPM2-Q4_K_M.gguf", "VoxCPM2-BF16.gguf", "VoxCPM2-F16.gguf" });
        string? mmproj = ResolveOne(basePath, dir, configuredMmproj,
            new[] { "mmproj-VoxCPM2-BF16.gguf", "mmproj-VoxCPM2-F16.gguf", "mmproj-VoxCPM2-Q8_0.gguf" });
        return (model, mmproj);
    }

    private static string? ResolveOne(string basePath, string defaultDir, string? configured, string[] candidates)
    {
        if (!string.IsNullOrWhiteSpace(configured))
        {
            var raw = configured.Trim();
            if (Path.IsPathRooted(raw) && File.Exists(raw)) return raw;
            var rel = Path.Combine(basePath, raw);
            if (File.Exists(rel)) return rel;
            if (File.Exists(raw)) return raw;
        }
        if (Directory.Exists(defaultDir))
        {
            foreach (var name in candidates)
            {
                var p = Path.Combine(defaultDir, name);
                if (File.Exists(p)) return p;
            }
        }
        return null;
    }

    public async Task StartAsync(string llamaDir, string modelPath, string mmprojPath, int port, int nGpuLayers, int threads, CancellationToken ct)
    {
        Stop();
        var exe = Path.Combine(llamaDir, "llama-server.exe");
        if (!File.Exists(exe))
            throw new ModelNotLoadedException($"VoxCPM2: llama-server.exe not found in {llamaDir}.");

        var actualPort = port > 0 ? port : 18085;
        var psi = new ProcessStartInfo(exe)
        {
            WorkingDirectory = llamaDir,
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        if (nGpuLayers == 0)
        {
            // Strict CPU-only mode: guarantee 0 MB VRAM even with CUDA-enabled llama-server.exe.
            psi.Environment["CUDA_VISIBLE_DEVICES"] = "-1";
            psi.ArgumentList.Add("--device");
            psi.ArgumentList.Add("none");
            psi.ArgumentList.Add("--no-mmproj-offload");
        }
        psi.ArgumentList.Add("-m"); psi.ArgumentList.Add(modelPath);
        psi.ArgumentList.Add("-mm"); psi.ArgumentList.Add(mmprojPath);
        psi.ArgumentList.Add("-ngl"); psi.ArgumentList.Add(nGpuLayers.ToString(CultureInfo.InvariantCulture));
        psi.ArgumentList.Add("-c"); psi.ArgumentList.Add(SidecarContextSize.ToString(CultureInfo.InvariantCulture));
        psi.ArgumentList.Add("-np"); psi.ArgumentList.Add("1");
        psi.ArgumentList.Add("-t"); psi.ArgumentList.Add(Math.Clamp(threads, 1, 64).ToString(CultureInfo.InvariantCulture));
        psi.ArgumentList.Add("--host"); psi.ArgumentList.Add("127.0.0.1");
        psi.ArgumentList.Add("--port"); psi.ArgumentList.Add(actualPort.ToString(CultureInfo.InvariantCulture));
        psi.ArgumentList.Add("--no-webui");

        var proc = Process.Start(psi) ?? throw new ModelNotLoadedException("VoxCPM2: failed to start llama-server.exe.");
        ProcessGuard.Assign(proc);
        proc.BeginOutputReadLine();
        proc.BeginErrorReadLine();
        proc.OutputDataReceived += (_, e) => { if (!string.IsNullOrWhiteSpace(e.Data)) _logger.LogDebug("[voxcpm2] {Line}", e.Data); };
        proc.ErrorDataReceived += (_, e) => { if (!string.IsNullOrWhiteSpace(e.Data)) _logger.LogDebug("[voxcpm2] {Line}", e.Data); };

        var url = $"http://127.0.0.1:{actualPort}";
        lock (_lock)
        {
            _serverProc = proc;
            _baseUrl = url;
            _loadedModel = modelPath;
            _loadedMmproj = mmprojPath;
            _loadedGpuLayers = nGpuLayers;
            _loadedThreads = threads;
            _loadedPort = actualPort;
            _llamaDir = llamaDir;
        }

        _logger.LogInformation("VoxCPM2 sidecar starting: {Model} + {Mmproj} (port={Port}, ngl={Ngl}, t={Threads})",
            Path.GetFileName(modelPath), Path.GetFileName(mmprojPath), actualPort, nGpuLayers, threads);

        // Wait up to 5 minutes for /health to report OK (cold GPU/CPU load can be slow).
        var deadline = DateTime.UtcNow.AddSeconds(300);
        while (DateTime.UtcNow < deadline && !ct.IsCancellationRequested)
        {
            if (proc.HasExited)
                throw new ModelNotLoadedException($"VoxCPM2 sidecar exited unexpectedly (code {proc.ExitCode}).");
            try
            {
                using var resp = await Http.GetAsync($"{url}/health", ct);
                if (resp.IsSuccessStatusCode)
                {
                    _logger.LogInformation("VoxCPM2 sidecar ready at {Url} (PID {Pid})", url, proc.Id);
                    return;
                }
            }
            catch { }
            await Task.Delay(400, ct);
        }
        Stop();
        throw new ModelNotLoadedException("VoxCPM2 sidecar did not become healthy within 300 s.");
    }

    public async Task<bool> EnsureHealthyAsync(CancellationToken ct)
    {
        string url;
        bool alive;
        lock (_lock)
        {
            url = _baseUrl;
            alive = _serverProc != null && !_serverProc.HasExited && url.Length > 0;
        }
        if (alive)
        {
            try
            {
                using var r = await Http.GetAsync($"{url}/health", ct);
                if (r.IsSuccessStatusCode) return true;
            }
            catch { }
        }

        string model, mmproj, dir;
        int port, ngl, threads;
        lock (_lock)
        {
            if (string.IsNullOrEmpty(_loadedModel) || string.IsNullOrEmpty(_loadedMmproj)) return false;
            var cutoff = DateTime.UtcNow.AddMinutes(-5);
            _restarts.RemoveAll(t => t < cutoff);
            if (_restarts.Count >= 3) return false;
            _restarts.Add(DateTime.UtcNow);
            model = _loadedModel; mmproj = _loadedMmproj; dir = _llamaDir;
            port = _loadedPort; ngl = _loadedGpuLayers; threads = _loadedThreads;
        }
        _logger.LogWarning("VoxCPM2 sidecar unhealthy: restarting automatically...");
        await StartAsync(dir, model, mmproj, port, ngl, threads, ct);
        return true;
    }

    public void Stop()
    {
        Process? proc;
        lock (_lock)
        {
            proc = _serverProc;
            _serverProc = null;
            _baseUrl = string.Empty;
        }
        if (proc == null) return;
        try
        {
            if (!proc.HasExited)
            {
                proc.Kill(entireProcessTree: true);
                proc.WaitForExit(3000);
            }
        }
        catch { }
        finally
        {
            proc.Dispose();
        }
    }

    /// <summary>
    /// Synthesizes one chunk via the running llama-server /tts endpoint.
    /// Supports both Voice Design (prompt prefix in parentheses) and zero-reload voice cloning
    /// via <c>speaker_ref_b64</c> (cached 16 kHz mono WAV, up to 30 s — matching llama.cpp's
    /// VoxCPM2 speaker encoder without spawning a second model process).
    /// </summary>
    public async Task<byte[]> SynthesizeViaServerAsync(
        string promptText,
        int flowSteps,
        float cfgScale,
        float temperature,
        int? seed,
        CancellationToken ct,
        string? speakerWavPath = null)
    {
        await _inferLock.WaitAsync(ct);
        try
        {
            await EnsureHealthyAsync(ct);
            var url = BaseUrl;
            if (string.IsNullOrEmpty(url))
                throw new ModelNotLoadedException("VoxCPM2 sidecar is not running.");

            var body = new Dictionary<string, object?>
            {
                ["input"] = promptText,
                ["flow_steps"] = Math.Clamp(flowSteps, 2, 32),
                ["cfg_scale"] = Math.Clamp(cfgScale, 0.5f, 10.0f),
                ["temperature"] = Math.Clamp(temperature, 0.0f, 2.0f),
            };
            if (seed.HasValue) body["seed"] = seed.Value;
            if (!string.IsNullOrWhiteSpace(speakerWavPath))
                body["speaker_ref_b64"] = GetOrBuildSpeakerRefB64(speakerWavPath);

            using var req = new HttpRequestMessage(HttpMethod.Post, $"{url}/tts") { Content = JsonContent.Create(body) };
            using var resp = await Http.SendAsync(req, ct);
            if (!resp.IsSuccessStatusCode)
            {
                var err = await resp.Content.ReadAsStringAsync(ct);
                throw new InvalidOperationException($"VoxCPM2 /tts error {(int)resp.StatusCode}: {err}");
            }
            return await resp.Content.ReadAsByteArrayAsync(ct);
        }
        finally
        {
            _inferLock.Release();
        }
    }

    /// <summary>
    /// Prepares a reference clip for VoxCPM2 (16 kHz mono 16-bit PCM WAV, max 30 s) and caches
    /// its base64 representation in memory keyed by file size and last write timestamp.
    /// Does NOT alter the shared 24 kHz reference.wav stored by QwenVoiceStore.
    /// </summary>
    public string GetOrBuildSpeakerRefB64(string wavPath)
    {
        var full = Path.GetFullPath(wavPath);
        var fi = new FileInfo(full);
        if (!fi.Exists)
            throw new FileNotFoundException("Reference audio not found for VoxCPM2 cloning.", full);

        if (_speakerRefCache.TryGetValue(full, out var cached)
            && cached.Length == fi.Length
            && cached.LastWriteTicks == fi.LastWriteTimeUtc.Ticks)
        {
            return cached.Base64;
        }

        byte[] preparedWav;
        try
        {
            preparedWav = ResampleTo16kMonoWav(full);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "VoxCPM2: could not resample {Path} to 16 kHz mono; sending raw WAV", full);
            preparedWav = File.ReadAllBytes(full);
        }

        var b64 = Convert.ToBase64String(preparedWav);
        if (_speakerRefCache.Count > 64) _speakerRefCache.Clear();
        _speakerRefCache[full] = (fi.Length, fi.LastWriteTimeUtc.Ticks, b64);
        _logger.LogInformation("VoxCPM2 speaker ref cached: {File} ({Bytes} B -> 16kHz b64 {B64Len} chars)",
            Path.GetFileName(full), fi.Length, b64.Length);
        return b64;
    }

    private static byte[] ResampleTo16kMonoWav(string inputWavPath)
    {
        const int maxSamples = SpeakerRefSampleRate * SpeakerRefMaxSeconds;
        using var reader = new AudioFileReader(inputWavPath);
        ISampleProvider src = reader.WaveFormat.Channels > 1
            ? reader.ToSampleProvider().ToMono()
            : reader.ToSampleProvider();
        if (reader.WaveFormat.SampleRate != SpeakerRefSampleRate)
            src = new WdlResamplingSampleProvider(src, SpeakerRefSampleRate);

        var samples = new List<float>(Math.Min(maxSamples, SpeakerRefSampleRate * 12));
        var buf = new float[4096];
        int read;
        while ((read = src.Read(buf.AsSpan())) > 0 && samples.Count < maxSamples)
        {
            var take = Math.Min(read, maxSamples - samples.Count);
            for (int i = 0; i < take; i++)
                samples.Add(Math.Clamp(buf[i], -1f, 1f));
        }

        var pcm = new byte[samples.Count * 2];
        for (int i = 0; i < samples.Count; i++)
        {
            var s = (short)(samples[i] * 32767f);
            pcm[i * 2] = (byte)(s & 0xFF);
            pcm[i * 2 + 1] = (byte)((s >> 8) & 0xFF);
        }
        return WrapPcm16Wav(pcm, SpeakerRefSampleRate, 1);
    }

    /// <summary>
    /// Voice cloning via llama-tts.exe --tts-speaker-file (reuses the exact same reference.wav
    /// from QwenVoiceStore; no transcript required by VoxCPM2).
    /// </summary>
    public async Task<byte[]> SynthesizeCloneViaCliAsync(
        string llamaDir,
        string modelPath,
        string mmprojPath,
        string speakerWavPath,
        string text,
        int nGpuLayers,
        int threads,
        float temperature,
        CancellationToken ct)
    {
        var exe = Path.Combine(llamaDir, "llama-tts.exe");
        if (!File.Exists(exe))
            throw new ModelNotLoadedException($"VoxCPM2 cloning requires llama-tts.exe in {llamaDir}.");

        var output = Path.Combine(Path.GetTempPath(), $"ailocal-voxcpm2-{Guid.NewGuid():N}.wav");
        var psi = new ProcessStartInfo(exe)
        {
            WorkingDirectory = llamaDir,
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        if (nGpuLayers == 0)
        {
            psi.Environment["CUDA_VISIBLE_DEVICES"] = "-1";
            psi.ArgumentList.Add("--device");
            psi.ArgumentList.Add("none");
            psi.ArgumentList.Add("--no-mmproj-offload");
        }
        psi.ArgumentList.Add("-m"); psi.ArgumentList.Add(modelPath);
        psi.ArgumentList.Add("-mm"); psi.ArgumentList.Add(mmprojPath);
        psi.ArgumentList.Add("-ngl"); psi.ArgumentList.Add(nGpuLayers.ToString(CultureInfo.InvariantCulture));
        psi.ArgumentList.Add("-c"); psi.ArgumentList.Add(SidecarContextSize.ToString(CultureInfo.InvariantCulture));
        psi.ArgumentList.Add("-t"); psi.ArgumentList.Add(Math.Clamp(threads, 1, 64).ToString(CultureInfo.InvariantCulture));
        psi.ArgumentList.Add("--temp"); psi.ArgumentList.Add(temperature.ToString("0.##", CultureInfo.InvariantCulture));
        psi.ArgumentList.Add("--tts-speaker-file"); psi.ArgumentList.Add(speakerWavPath);
        psi.ArgumentList.Add("-p"); psi.ArgumentList.Add(text);
        psi.ArgumentList.Add("-o"); psi.ArgumentList.Add(output);

        using var proc = Process.Start(psi) ?? throw new ModelNotLoadedException("VoxCPM2: llama-tts.exe failed to start.");
        ProcessGuard.Assign(proc);
        var errTask = proc.StandardError.ReadToEndAsync(ct);
        if (!proc.WaitForExit(1_200_000))
        {
            try { proc.Kill(entireProcessTree: true); } catch { }
            throw new ModelNotLoadedException("VoxCPM2 voice cloning timed out.");
        }
        var err = await errTask;
        if (proc.ExitCode != 0 || !File.Exists(output))
            throw new InvalidOperationException($"VoxCPM2 cloning failed ({proc.ExitCode}): {err.Trim()}");

        try { return await File.ReadAllBytesAsync(output, ct); }
        finally { try { File.Delete(output); } catch { } }
    }

    /// <summary>Splits Italian/multilingual prose into natural chunks (target 140..220 chars).</summary>
    public static List<string> ChunkText(string text, int maxChars = 180)
    {
        var clean = (text ?? string.Empty).Trim();
        var limit = Math.Clamp(maxChars, 60, 1000);
        if (clean.Length <= limit) return new List<string> { clean };

        var result = new List<string>();
        var current = new StringBuilder();
        var parts = System.Text.RegularExpressions.Regex.Split(clean, @"(?<=[.!?;:])\s+");
        foreach (var part in parts)
        {
            if (part.Length == 0) continue;
            if (current.Length == 0)
            {
                if (part.Length <= limit) { current.Append(part); continue; }
                foreach (var sub in SplitLongClause(part, limit)) result.Add(sub);
                continue;
            }
            if (current.Length + 1 + part.Length <= limit)
            {
                current.Append(' ').Append(part);
            }
            else
            {
                result.Add(current.ToString());
                current.Clear();
                if (part.Length <= limit) current.Append(part);
                else foreach (var sub in SplitLongClause(part, limit)) result.Add(sub);
            }
        }
        if (current.Length > 0) result.Add(current.ToString());
        return result.Where(s => s.Length > 0).ToList();
    }

    private static IEnumerable<string> SplitLongClause(string clause, int limit)
    {
        var words = clause.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var buf = new StringBuilder();
        foreach (var w in words)
        {
            if (buf.Length > 0 && buf.Length + 1 + w.Length > limit)
            {
                yield return buf.ToString();
                buf.Clear();
            }
            if (buf.Length > 0) buf.Append(' ');
            buf.Append(w);
        }
        if (buf.Length > 0) yield return buf.ToString();
    }

    /// <summary>Anti-loop guard: flags utterances exceeding max(4.0s, text.Length * 0.22s).</summary>
    public static bool IsLoopSuspected(byte[] wav, string text)
    {
        var dur = GetWavDurationSec(wav);
        var maxExpected = Math.Max(4.0, text.Length * 0.22);
        return dur > maxExpected;
    }

    public static double GetWavDurationSec(byte[] wav)
    {
        if (wav.Length <= 44) return 0;
        var sr = BitConverter.ToInt32(wav, 24);
        var ch = BitConverter.ToInt16(wav, 22);
        var bits = BitConverter.ToInt16(wav, 34);
        var bytesPerSec = sr * Math.Max(1, (int)ch) * Math.Max(1, bits / 8);
        return bytesPerSec > 0 ? (wav.Length - 44.0) / bytesPerSec : 0;
    }

    /// <summary>Stitches multiple 16-bit mono PCM WAV chunks with a smooth linear crossfade (default 15 ms).</summary>
    public static byte[] StitchWithCrossfade(List<byte[]> wavs, int crossfadeMs = 15)
    {
        if (wavs.Count == 0) return Array.Empty<byte>();
        if (wavs.Count == 1) return wavs[0];

        var sampleRate = BitConverter.ToInt32(wavs[0], 24);
        if (sampleRate <= 0) sampleRate = 48000;
        var fadeSamples = Math.Max(0, (int)(sampleRate * (crossfadeMs / 1000.0)));

        var merged = new List<short>();
        foreach (var wav in wavs)
        {
            if (wav.Length <= 44) continue;
            var count = (wav.Length - 44) / 2;
            var chunk = new short[count];
            Buffer.BlockCopy(wav, 44, chunk, 0, count * 2);

            if (merged.Count == 0 || fadeSamples == 0)
            {
                merged.AddRange(chunk);
                continue;
            }
            var overlap = Math.Min(fadeSamples, Math.Min(merged.Count, chunk.Length));
            var start = merged.Count - overlap;
            for (var i = 0; i < overlap; i++)
            {
                var t = (float)i / Math.Max(1, overlap);
                var mixed = merged[start + i] * (1f - t) + chunk[i] * t;
                merged[start + i] = (short)Math.Clamp(mixed, short.MinValue, short.MaxValue);
            }
            for (var i = overlap; i < chunk.Length; i++)
                merged.Add(chunk[i]);
        }

        var pcm = new byte[merged.Count * 2];
        Buffer.BlockCopy(merged.ToArray(), 0, pcm, 0, pcm.Length);
        return WrapPcm16Wav(pcm, sampleRate, 1);
    }

    public static byte[] WrapPcm16Wav(byte[] pcm, int sampleRate, short channels)
    {
        using var ms = new MemoryStream(44 + pcm.Length);
        using var bw = new BinaryWriter(ms);
        bw.Write(Encoding.ASCII.GetBytes("RIFF"));
        bw.Write(36 + pcm.Length);
        bw.Write(Encoding.ASCII.GetBytes("WAVE"));
        bw.Write(Encoding.ASCII.GetBytes("fmt "));
        bw.Write(16);
        bw.Write((short)1);
        bw.Write(channels);
        bw.Write(sampleRate);
        bw.Write(sampleRate * channels * 2);
        bw.Write((short)(channels * 2));
        bw.Write((short)16);
        bw.Write(Encoding.ASCII.GetBytes("data"));
        bw.Write(pcm.Length);
        bw.Write(pcm);
        return ms.ToArray();
    }

    /// <summary>Transcodes WAV bytes to Opus (audio/ogg; codecs=opus, 64 kbps @ 48 kHz) via ffmpeg when available.</summary>
    public static byte[]? TryTranscodeToOpus(ILogger logger, byte[] wavBytes, int bitrateKbps = 64)
    {
        var ffmpeg = FindFfmpeg();
        if (ffmpeg == null)
        {
            logger.LogWarning("ffmpeg not found: cannot transcode WAV to Opus");
            return null;
        }
        var inPath = Path.Combine(Path.GetTempPath(), $"ailocal-in-{Guid.NewGuid():N}.wav");
        var outPath = Path.Combine(Path.GetTempPath(), $"ailocal-out-{Guid.NewGuid():N}.ogg");
        try
        {
            File.WriteAllBytes(inPath, wavBytes);
            var psi = new ProcessStartInfo(ffmpeg)
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardError = true,
                RedirectStandardOutput = true,
            };
            psi.ArgumentList.Add("-y");
            psi.ArgumentList.Add("-loglevel"); psi.ArgumentList.Add("error");
            psi.ArgumentList.Add("-i"); psi.ArgumentList.Add(inPath);
            psi.ArgumentList.Add("-c:a"); psi.ArgumentList.Add("libopus");
            psi.ArgumentList.Add("-b:a"); psi.ArgumentList.Add($"{Math.Clamp(bitrateKbps, 24, 160)}k");
            psi.ArgumentList.Add("-ar"); psi.ArgumentList.Add("48000");
            psi.ArgumentList.Add("-ac"); psi.ArgumentList.Add("1");
            psi.ArgumentList.Add(outPath);
            using var p = Process.Start(psi);
            if (p == null || !p.WaitForExit(120_000) || p.ExitCode != 0 || !File.Exists(outPath)) return null;
            return File.ReadAllBytes(outPath);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Opus transcoding failed");
            return null;
        }
        finally
        {
            try { if (File.Exists(inPath)) File.Delete(inPath); } catch { }
            try { if (File.Exists(outPath)) File.Delete(outPath); } catch { }
        }
    }

    private static string? FindFfmpeg()
    {
        var path = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        foreach (var dir in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                var c = Path.Combine(dir, "ffmpeg.exe");
                if (File.Exists(c)) return c;
            }
            catch { }
        }
        foreach (var c in new[]
                 {
                     Path.Combine(AppContext.BaseDirectory, "ffmpeg.exe"),
                     Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "ffmpeg.exe"),
                 })
        {
            try { if (File.Exists(c)) return c; } catch { }
        }
        return null;
    }

    public void Dispose()
    {
        Stop();
        _inferLock.Dispose();
    }
}
