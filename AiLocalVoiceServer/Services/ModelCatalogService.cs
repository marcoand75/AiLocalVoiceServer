using System.Collections.Concurrent;
using System.Diagnostics;

namespace AiLocalVoiceServer.Services;

public sealed record ModelCatalogEntry(
    string Id,
    string Category,
    string Name,
    string Description,
    string SizeLabel,
    string Languages,
    string RelativeTarget,
    string CheckRelativePath,
    string? DownloadUrl,
    string InfoUrl,
    bool IsArchive,
    bool Recommended);

public sealed record ModelCatalogStatusItem(
    string Id,
    string Category,
    string Name,
    string Description,
    string SizeLabel,
    string Languages,
    string RelativeTarget,
    string TargetPath,
    bool Installed,
    bool Downloadable,
    bool IsArchive,
    bool Recommended,
    string InfoUrl,
    CatalogDownloadProgress? ActiveDownload);

public sealed class CatalogDownloadProgress
{
    public string Id { get; set; } = string.Empty;
    public string Status { get; set; } = "pending"; // pending | downloading | extracting | completed | cancelled | error
    public long BytesDownloaded { get; set; }
    public long? TotalBytes { get; set; }
    public int Percent { get; set; }
    public string Message { get; set; } = string.Empty;
    public string? Error { get; set; }
    public DateTime StartedAt { get; set; } = DateTime.UtcNow;
    public DateTime? CompletedAt { get; set; }
}

/// <summary>
/// Curated catalog of supported models with background HTTP downloader that writes directly
/// into the user's configured Models:BasePath (including automatic .tar.bz2 extraction via
/// Windows/system tar).
/// </summary>
public sealed class ModelCatalogService
{
    private static readonly HttpClient Http = new() { Timeout = Timeout.InfiniteTimeSpan };

    private static readonly IReadOnlyList<ModelCatalogEntry> Catalog = new List<ModelCatalogEntry>
    {
        new(
            Id: "qwen2.5-0.5b",
            Category: "llm",
            Name: "Qwen2.5 0.5B Instruct (Q4_K_M)",
            Description: "LLM leggero e veloce (modello predefinito). Ottimo su CPU o GPU con poca VRAM.",
            SizeLabel: "~380 MB",
            Languages: "IT / EN / multilingua",
            RelativeTarget: "llm/qwen2.5-0.5b-instruct-q4_k_m.gguf",
            CheckRelativePath: "llm/qwen2.5-0.5b-instruct-q4_k_m.gguf",
            DownloadUrl: "https://huggingface.co/Qwen/Qwen2.5-0.5B-Instruct-GGUF/resolve/main/qwen2.5-0.5b-instruct-q4_k_m.gguf",
            InfoUrl: "https://huggingface.co/Qwen/Qwen2.5-0.5B-Instruct-GGUF",
            IsArchive: false,
            Recommended: true),
        new(
            Id: "qwen2.5-1.5b",
            Category: "llm",
            Name: "Qwen2.5 1.5B Instruct (Q4_K_M)",
            Description: "Qualità dialogica superiore restando compatto (~1 GB). Consigliato con GPU.",
            SizeLabel: "~1.1 GB",
            Languages: "IT / EN / multilingua",
            RelativeTarget: "llm/qwen2.5-1.5b-instruct-q4_k_m.gguf",
            CheckRelativePath: "llm/qwen2.5-1.5b-instruct-q4_k_m.gguf",
            DownloadUrl: "https://huggingface.co/Qwen/Qwen2.5-1.5B-Instruct-GGUF/resolve/main/qwen2.5-1.5b-instruct-q4_k_m.gguf",
            InfoUrl: "https://huggingface.co/Qwen/Qwen2.5-1.5B-Instruct-GGUF",
            IsArchive: false,
            Recommended: false),
        new(
            Id: "qwen2.5-3b",
            Category: "llm",
            Name: "Qwen2.5 3B Instruct (Q4_K_M)",
            Description: "Ottimo equilibrio tra qualità in italiano e velocità su GPU da 4+ GB VRAM.",
            SizeLabel: "~2.0 GB",
            Languages: "IT / EN / multilingua",
            RelativeTarget: "llm/qwen2.5-3b-instruct-q4_k_m.gguf",
            CheckRelativePath: "llm/qwen2.5-3b-instruct-q4_k_m.gguf",
            DownloadUrl: "https://huggingface.co/Qwen/Qwen2.5-3B-Instruct-GGUF/resolve/main/qwen2.5-3b-instruct-q4_k_m.gguf",
            InfoUrl: "https://huggingface.co/Qwen/Qwen2.5-3B-Instruct-GGUF",
            IsArchive: false,
            Recommended: false),
        new(
            Id: "lfm3-omni-2b",
            Category: "llm",
            Name: "LFM3-Omni 2B (Q4_0 + mmproj)",
            Description: "Modello unificato audio↔audio (sostituisce LLM + STT + TTS in un solo processo).",
            SizeLabel: "~1.3 GB",
            Languages: "18+ lingue (IT incl.)",
            RelativeTarget: "llm/LFM3-Omni-2B-Q4_0.gguf",
            CheckRelativePath: "llm/LFM3-Omni-2B-Q4_0.gguf",
            DownloadUrl: null,
            InfoUrl: "https://huggingface.co/LiquidAI",
            IsArchive: false,
            Recommended: false),
        new(
            Id: "silero-vad",
            Category: "stt",
            Name: "Silero VAD (ONNX)",
            Description: "Rilevamento attività vocale (Voice Activity Detection) molto leggero.",
            SizeLabel: "~2.3 MB",
            Languages: "Universale",
            RelativeTarget: "stt/silero_vad.onnx",
            CheckRelativePath: "stt/silero_vad.onnx",
            DownloadUrl: "https://github.com/k2-fsa/sherpa-onnx/releases/download/asr-models/silero_vad.onnx",
            InfoUrl: "https://github.com/k2-fsa/sherpa-onnx/releases/tag/asr-models",
            IsArchive: false,
            Recommended: true),
        new(
            Id: "parakeet-tdt-0.6b-v3",
            Category: "stt",
            Name: "Parakeet TDT 0.6B v3 (INT8)",
            Description: "Riconoscimento vocale veloce e preciso (25 lingue europee incl. italiano).",
            SizeLabel: "~465 MB",
            Languages: "25 lingue (IT incl.)",
            RelativeTarget: "stt",
            CheckRelativePath: "stt/sherpa-onnx-nemo-parakeet-tdt-0.6b-v3-int8/encoder.int8.onnx",
            DownloadUrl: "https://github.com/k2-fsa/sherpa-onnx/releases/download/asr-models/sherpa-onnx-nemo-parakeet-tdt-0.6b-v3-int8.tar.bz2",
            InfoUrl: "https://huggingface.co/nvidia/parakeet-tdt-0.6b-v3",
            IsArchive: true,
            Recommended: true),
        new(
            Id: "kokoro-en-v0_19",
            Category: "tts",
            Name: "Kokoro-82M v0.19 (ONNX)",
            Description: "Sintesi vocale naturale (inglese, include espeak-ng-data).",
            SizeLabel: "~305 MB",
            Languages: "EN",
            RelativeTarget: "tts",
            CheckRelativePath: "tts/kokoro-en-v0_19/model.onnx",
            DownloadUrl: "https://github.com/k2-fsa/sherpa-onnx/releases/download/tts-models/kokoro-en-v0_19.tar.bz2",
            InfoUrl: "https://github.com/k2-fsa/sherpa-onnx/releases/tag/tts-models",
            IsArchive: true,
            Recommended: false),
        new(
            Id: "supertonic-3",
            Category: "tts",
            Name: "Supertonic 3 (INT8)",
            Description: "TTS multilingua veloce (31 lingue incl. italiano, 10 voci).",
            SizeLabel: "~150 MB",
            Languages: "31 lingue (IT incl.)",
            RelativeTarget: "tts/sherpa-onnx-supertonic-3-tts-int8-2026-05-11",
            CheckRelativePath: "tts/sherpa-onnx-supertonic-3-tts-int8-2026-05-11/duration_predictor.int8.onnx",
            DownloadUrl: null,
            InfoUrl: "https://github.com/k2-fsa/sherpa-onnx/releases/tag/tts-models",
            IsArchive: true,
            Recommended: true),
        new(
            Id: "lfm3-audio-2b",
            Category: "tts",
            Name: "LFM3-Audio 2B (Q8_0 + mmproj)",
            Description: "Motore STT/TTS locale basato su llama.cpp (18+ lingue, senza Python).",
            SizeLabel: "~2.0 GB",
            Languages: "18+ lingue (IT incl.)",
            RelativeTarget: "llm/lfm3",
            CheckRelativePath: "llm/lfm3/LFM3-Audio-2B-Q8_0.gguf",
            DownloadUrl: null,
            InfoUrl: "https://huggingface.co/LiquidAI",
            IsArchive: false,
            Recommended: false),
        new(
            Id: "voxcpm2-q8",
            Category: "tts",
            Name: "VoxCPM2 2B (Q8_0 · 48 kHz)",
            Description: "TTS 48 kHz nativo con Voice Design e clonazione vocale condivisa (richiede mmproj BF16).",
            SizeLabel: "~1.5 GB (+1.9 GB mmproj)",
            Languages: "30+ lingue (IT incl.)",
            RelativeTarget: "tts/voxcpm2/VoxCPM2-Q8_0.gguf",
            CheckRelativePath: "tts/voxcpm2/VoxCPM2-Q8_0.gguf",
            DownloadUrl: "https://huggingface.co/ggml-org/VoxCPM2-GGUF/resolve/main/VoxCPM2-Q8_0.gguf",
            InfoUrl: "https://huggingface.co/ggml-org/VoxCPM2-GGUF",
            IsArchive: false,
            Recommended: true),
        new(
            Id: "voxcpm2-mmproj-bf16",
            Category: "tts",
            Name: "VoxCPM2 Acoustic mmproj (BF16)",
            Description: "Encoder/decoder AudioVAE BF16 obbligatorio per VoxCPM2 48 kHz.",
            SizeLabel: "~1.9 GB",
            Languages: "Universale",
            RelativeTarget: "tts/voxcpm2/mmproj-VoxCPM2-BF16.gguf",
            CheckRelativePath: "tts/voxcpm2/mmproj-VoxCPM2-BF16.gguf",
            DownloadUrl: "https://huggingface.co/ggml-org/VoxCPM2-GGUF/resolve/main/mmproj-VoxCPM2-BF16.gguf",
            InfoUrl: "https://huggingface.co/ggml-org/VoxCPM2-GGUF",
            IsArchive: false,
            Recommended: true),
    };

    private readonly IConfiguration _config;
    private readonly IWebHostEnvironment _env;
    private readonly ILogger<ModelCatalogService> _logger;
    private readonly ConcurrentDictionary<string, CatalogDownloadProgress> _progress = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, CancellationTokenSource> _cts = new(StringComparer.OrdinalIgnoreCase);

    public ModelCatalogService(IConfiguration config, IWebHostEnvironment env, ILogger<ModelCatalogService> logger)
    {
        _config = config;
        _env = env;
        _logger = logger;
    }

    public (string BasePath, List<ModelCatalogStatusItem> Items) GetCatalog()
    {
        var basePath = ModelPaths.ResolveBasePath(_config, _env);
        var items = Catalog.Select(entry =>
        {
            var checkPath = Path.Combine(basePath, entry.CheckRelativePath.Replace('/', Path.DirectorySeparatorChar));
            var targetPath = Path.Combine(basePath, entry.RelativeTarget.Replace('/', Path.DirectorySeparatorChar));
            _progress.TryGetValue(entry.Id, out var active);
            return new ModelCatalogStatusItem(
                entry.Id,
                entry.Category,
                entry.Name,
                entry.Description,
                entry.SizeLabel,
                entry.Languages,
                entry.RelativeTarget,
                targetPath,
                File.Exists(checkPath),
                !string.IsNullOrWhiteSpace(entry.DownloadUrl),
                entry.IsArchive,
                entry.Recommended,
                entry.InfoUrl,
                active);
        }).ToList();

        return (basePath, items);
    }

    public IReadOnlyList<CatalogDownloadProgress> GetDownloads()
        => _progress.Values.OrderByDescending(p => p.StartedAt).ToList();

    public CatalogDownloadProgress StartDownload(string id)
    {
        var entry = Catalog.FirstOrDefault(e => string.Equals(e.Id, id, StringComparison.OrdinalIgnoreCase))
            ?? throw new KeyNotFoundException($"Model '{id}' not found in catalog.");
        if (string.IsNullOrWhiteSpace(entry.DownloadUrl))
            throw new InvalidOperationException($"Model '{entry.Name}' requires manual download from {entry.InfoUrl}.");

        if (_progress.TryGetValue(entry.Id, out var existing)
            && existing.Status is "pending" or "downloading" or "extracting")
        {
            return existing;
        }

        var basePath = ModelPaths.ResolveBasePath(_config, _env);
        var state = new CatalogDownloadProgress
        {
            Id = entry.Id,
            Status = "pending",
            Message = "Avvio download…",
            StartedAt = DateTime.UtcNow,
        };
        _progress[entry.Id] = state;

        var cts = new CancellationTokenSource();
        _cts[entry.Id] = cts;

        _ = Task.Run(() => DownloadWorkerAsync(entry, basePath, state, cts.Token));
        return state;
    }

    public bool CancelDownload(string id)
    {
        if (!_cts.TryGetValue(id, out var cts)) return false;
        try { cts.Cancel(); return true; }
        catch { return false; }
    }

    public string InitializeFolders()
    {
        var basePath = ModelPaths.ResolveBasePath(_config, _env);
        Directory.CreateDirectory(basePath);
        Directory.CreateDirectory(Path.Combine(basePath, "llm"));
        Directory.CreateDirectory(Path.Combine(basePath, "stt"));
        Directory.CreateDirectory(Path.Combine(basePath, "tts"));
        _logger.LogInformation("Initialized model folders under {BasePath}", basePath);
        return basePath;
    }

    private async Task DownloadWorkerAsync(ModelCatalogEntry entry, string basePath, CatalogDownloadProgress state, CancellationToken ct)
    {
        string? tempPath = null;
        try
        {
            Directory.CreateDirectory(basePath);
            var targetFull = Path.Combine(basePath, entry.RelativeTarget.Replace('/', Path.DirectorySeparatorChar));
            var targetDir = entry.IsArchive ? targetFull : Path.GetDirectoryName(targetFull)!;
            Directory.CreateDirectory(targetDir);

            tempPath = entry.IsArchive
                ? Path.Combine(targetDir, $".{entry.Id}.download.tar.bz2.part")
                : targetFull + ".part";

            state.Status = "downloading";
            state.Message = "Connessione…";
            _logger.LogInformation("Model download started: {Id} -> {Target}", entry.Id, targetFull);

            using var resp = await Http.GetAsync(entry.DownloadUrl!, HttpCompletionOption.ResponseHeadersRead, ct);
            resp.EnsureSuccessStatusCode();
            state.TotalBytes = resp.Content.Headers.ContentLength;

            await using (var remote = await resp.Content.ReadAsStreamAsync(ct))
            await using (var local = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, true))
            {
                var buffer = new byte[81920];
                long readTotal = 0;
                int read;
                while ((read = await remote.ReadAsync(buffer, ct)) > 0)
                {
                    await local.WriteAsync(buffer.AsMemory(0, read), ct);
                    readTotal += read;
                    state.BytesDownloaded = readTotal;
                    if (state.TotalBytes is > 0)
                        state.Percent = (int)Math.Clamp(readTotal * 100L / state.TotalBytes.Value, 0, 99);
                    state.Message = state.TotalBytes is > 0
                        ? $"{FormatMb(readTotal)} / {FormatMb(state.TotalBytes.Value)} MB ({state.Percent}%)"
                        : $"{FormatMb(readTotal)} MB scaricati";
                }
            }

            if (entry.IsArchive)
            {
                state.Status = "extracting";
                state.Message = "Estrazione archivio…";
                await ExtractTarBz2Async(tempPath, targetDir, ct);
                TryDelete(tempPath);
            }
            else
            {
                File.Move(tempPath, targetFull, overwrite: true);
            }

            state.Percent = 100;
            state.Status = "completed";
            state.CompletedAt = DateTime.UtcNow;
            state.Message = "Completato";
            _logger.LogInformation("Model download completed: {Id}", entry.Id);
        }
        catch (OperationCanceledException)
        {
            if (tempPath != null) TryDelete(tempPath);
            state.Status = "cancelled";
            state.CompletedAt = DateTime.UtcNow;
            state.Message = "Annullato";
            _logger.LogInformation("Model download cancelled: {Id}", entry.Id);
        }
        catch (Exception ex)
        {
            if (tempPath != null) TryDelete(tempPath);
            state.Status = "error";
            state.CompletedAt = DateTime.UtcNow;
            state.Error = ex.Message;
            state.Message = "Errore: " + ex.Message;
            _logger.LogError(ex, "Model download failed: {Id}", entry.Id);
        }
        finally
        {
            if (_cts.TryRemove(entry.Id, out var cts)) cts.Dispose();
        }
    }

    private static async Task ExtractTarBz2Async(string archivePath, string destDir, CancellationToken ct)
    {
        var psi = new ProcessStartInfo("tar")
        {
            UseShellExecute = false,
            RedirectStandardError = true,
            RedirectStandardOutput = true,
            CreateNoWindow = true,
        };
        psi.ArgumentList.Add("-xjf");
        psi.ArgumentList.Add(archivePath);
        psi.ArgumentList.Add("-C");
        psi.ArgumentList.Add(destDir);

        using var p = Process.Start(psi)
            ?? throw new InvalidOperationException("Comando 'tar' non disponibile per estrarre l'archivio.");
        var stderr = await p.StandardError.ReadToEndAsync(ct);
        await p.WaitForExitAsync(ct);
        if (p.ExitCode != 0)
            throw new InvalidOperationException($"Estrazione fallita (tar exit {p.ExitCode}): {stderr.Trim()}");
    }

    private static string FormatMb(long bytes) => (bytes / (1024.0 * 1024.0)).ToString("F1");

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }
}
