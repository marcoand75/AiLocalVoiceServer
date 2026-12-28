using System.Diagnostics;
using System.Runtime.InteropServices;

namespace AiLocalVoiceServer.Services;

public sealed record EnvironmentCheckItem(
    string Id,
    string Label,
    string Status,
    string Detail,
    string Hint);

public sealed record EnvironmentCheckSummary(
    int Ok,
    int Warnings,
    int Errors,
    bool Ready);

public sealed record EnvironmentCheckReport(
    DateTime CheckedAt,
    EnvironmentCheckSummary Summary,
    List<EnvironmentCheckItem> Checks);

public sealed class EnvironmentCheckService
{
    private readonly IConfiguration _config;
    private readonly IWebHostEnvironment _env;
    private readonly IHardwareCapabilityService _hw;
    private readonly IAppSettingsStore _settings;
    private readonly IChatInferenceService _llm;
    private readonly ISpeechToTextService _stt;
    private readonly ITextToSpeechService _tts;

    public EnvironmentCheckService(
        IConfiguration config,
        IWebHostEnvironment env,
        IHardwareCapabilityService hw,
        IAppSettingsStore settings,
        IChatInferenceService llm,
        ISpeechToTextService stt,
        ITextToSpeechService tts)
    {
        _config = config;
        _env = env;
        _hw = hw;
        _settings = settings;
        _llm = llm;
        _stt = stt;
        _tts = tts;
    }

    public async Task<EnvironmentCheckReport> RunAsync(CancellationToken ct = default)
    {
        var checks = new List<EnvironmentCheckItem>();
        var modelStatus = ModelPaths.InspectBasePath(_config, _env);
        var hw = await _hw.ProbeAsync(ct);

        // 1. Models directory
        if (modelStatus.Exists)
        {
            var subfolders = new[]
            {
                modelStatus.HasLlmDir ? $"llm ({modelStatus.LlmModelCount} GGUF)" : "llm mancante",
                modelStatus.HasSttDir ? "stt ok" : "stt mancante",
                modelStatus.HasTtsDir ? "tts ok" : "tts mancante",
            };
            var allDirs = modelStatus.HasLlmDir && modelStatus.HasSttDir && modelStatus.HasTtsDir;
            var status = allDirs ? "ok" : "warn";
            var detail = modelStatus.ResolvedPath + " · " + string.Join(", ", subfolders);
            var hint = modelStatus.AutoNestedModels
                ? "Rilevata automaticamente la sottocartella models/ dentro al percorso configurato."
                : allDirs
                    ? "Cartella modelli pronta."
                    : "Usa il pulsante 'Crea sottocartelle' o scarica un modello dal wizard qui sotto.";
            checks.Add(new EnvironmentCheckItem("models_dir", "Cartella modelli", status, detail, hint));
        }
        else
        {
            checks.Add(new EnvironmentCheckItem(
                "models_dir",
                "Cartella modelli",
                "error",
                modelStatus.ResolvedPath,
                "La cartella non esiste ancora. Creala con 'Crea sottocartelle' oppure imposta un altro percorso."));
        }

        // 2. Disk space on models drive
        try
        {
            var probeRoot = Path.GetPathRoot(modelStatus.ResolvedPath);
            if (!string.IsNullOrWhiteSpace(probeRoot) && Directory.Exists(probeRoot))
            {
                var drive = new DriveInfo(probeRoot);
                var freeGb = drive.AvailableFreeSpace / (1024.0 * 1024.0 * 1024.0);
                var totalGb = drive.TotalSize / (1024.0 * 1024.0 * 1024.0);
                var status = freeGb >= 5.0 ? "ok" : freeGb >= 1.0 ? "warn" : "error";
                var hint = status == "ok"
                    ? "Spazio sufficiente per i modelli standard."
                    : "Libera spazio su disco prima di scaricare modelli grandi (Qwen3-TTS ~5.5 GB, LFM3 ~2 GB).";
                checks.Add(new EnvironmentCheckItem(
                    "disk_space",
                    "Spazio disco (modelli)",
                    status,
                    $"{freeGb:F1} GB liberi su {totalGb:F0} GB ({drive.Name})",
                    hint));
            }
        }
        catch
        {
            checks.Add(new EnvironmentCheckItem("disk_space", "Spazio disco (modelli)", "warn", "non rilevabile",
                "Verifica manualmente lo spazio libero sul disco dei modelli."));
        }

        // 3. llama.cpp native runtime
        var nativeCfg = _config["Models:Llm:NativeLibDir"] ?? "llamacpp";
        var nativeDir = LlamaNative.FindNativeDir(nativeCfg);
        var hasServer = !string.IsNullOrEmpty(nativeDir) && File.Exists(Path.Combine(nativeDir, "llama-server.exe"));
        var hasTts = !string.IsNullOrEmpty(nativeDir) && File.Exists(Path.Combine(nativeDir, "llama-tts.exe"));
        checks.Add(new EnvironmentCheckItem(
            "llamacpp",
            "Runtime llama.cpp",
            hasServer ? "ok" : "error",
            hasServer ? $"{nativeDir} · llama-server ✓ · llama-tts {(hasTts ? "✓" : "—")}" : $"llama-server.exe non trovato ({nativeCfg})",
            hasServer
                ? "Pronto per modelli LLM GGUF e LFM3-Omni."
                : "Copia i binari CUDA/CPU di llama.cpp nella cartella 'llamacpp' oppure configura il percorso."));

        // 4. GPU / CUDA
        var deviceMode = (_config["Hardware:Device"] ?? "auto").Trim().ToLowerInvariant();
        if (deviceMode == "cpu")
        {
            checks.Add(new EnvironmentCheckItem("gpu_cuda", "GPU / CUDA", "ok", "Modalità solo CPU attiva",
                "Accelerazione GPU disabilitata volontariamente nelle impostazioni."));
        }
        else if (hw.GpuAvailable)
        {
            checks.Add(new EnvironmentCheckItem(
                "gpu_cuda",
                "GPU / CUDA",
                "ok",
                $"{hw.GpuName} · {hw.VramFreeMb} MB liberi / {hw.VramTotalMb} MB",
                "Accelerazione CUDA pronta per LLM, STT e TTS."));
        }
        else
        {
            checks.Add(new EnvironmentCheckItem(
                "gpu_cuda",
                "GPU / CUDA",
                "warn",
                $"Nessuna GPU CUDA rilevata · {hw.CpuThreads} thread CPU",
                "Il server funziona su CPU; per migliori prestazioni installa driver NVIDIA CUDA 12."));
        }

        // 5. cuDNN 9 (optional, speeds up Supertonic/Qwen CUDA TTS)
        var ortNative = Path.Combine(AppContext.BaseDirectory, "runtimes", "win-x64", "native");
        var cudnnCfg = _config["Models:Tts:CudnnPath"];
        if (string.IsNullOrWhiteSpace(cudnnCfg))
            cudnnCfg = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AiLocalVoiceServer", "cudnn");
        var hasCudnn = File.Exists(Path.Combine(ortNative, "cudnn64_9.dll"))
            || File.Exists(Path.Combine(cudnnCfg, "cudnn64_9.dll"));
        checks.Add(new EnvironmentCheckItem(
            "cudnn",
            "cuDNN 9 (TTS GPU)",
            hasCudnn ? "ok" : "warn",
            hasCudnn ? "cudnn64_9.dll trovata" : "non installata (opzionale)",
            hasCudnn
                ? "Accelerazione GPU completa per TTS ONNX (Supertonic/Qwen)."
                : "Senza cuDNN 9 il TTS Supertonic ripiega automaticamente sulla CPU."));

        // 6. ffmpeg (optional, used for Qwen cloned voice effects / extra audio formats)
        var ffmpegFound = CommandExists("ffmpeg");
        checks.Add(new EnvironmentCheckItem(
            "ffmpeg",
            "ffmpeg (effetti voce / audio)",
            ffmpegFound ? "ok" : "warn",
            ffmpegFound ? "disponibile nel PATH" : "non trovato nel PATH (opzionale)",
            ffmpegFound
                ? "Supporto completo per effetti audio sulle voci clonate Qwen3-TTS."
                : "Necessario solo per applicare effetti audio opzionali sulle voci clonate Qwen3-TTS."));

        // 7. Settings file
        var settingsOk = !string.IsNullOrWhiteSpace(_settings.FilePath);
        checks.Add(new EnvironmentCheckItem(
            "settings_file",
            "Impostazioni locali",
            settingsOk ? "ok" : "error",
            _settings.FilePath,
            "Le modifiche della dashboard vengono salvate qui (appsettings.json non viene toccato)."));

        // 8. Engines state
        var llmLoaded = await _llm.IsLoaded;
        var sttLoaded = await _stt.IsLoaded;
        var ttsLoaded = await _tts.IsLoaded;
        var loadedCount = (llmLoaded ? 1 : 0) + (sttLoaded ? 1 : 0) + (ttsLoaded ? 1 : 0);
        checks.Add(new EnvironmentCheckItem(
            "engines",
            "Stato motori",
            loadedCount == 3 ? "ok" : loadedCount > 0 ? "warn" : "warn",
            $"LLM {(llmLoaded ? "✓" : "fermo")} · STT {(sttLoaded ? "✓" : "fermo")} · TTS {(ttsLoaded ? "✓" : "fermo")}",
            loadedCount == 3
                ? "Tutti e tre i motori sono attivi."
                : "Scarica i modelli mancanti o avvia i motori dalla scheda Motori."));

        // 9. Network bind
        var bindHost = _config["Server:Host"] ?? "127.0.0.1";
        var port = _config["Server:Port"] ?? "17500";
        var lanOpen = bindHost == "0.0.0.0" || bindHost == "+";
        checks.Add(new EnvironmentCheckItem(
            "network",
            "Rete / binding API",
            "ok",
            $"{bindHost}:{port} ({(lanOpen ? "accessibile in LAN" : "solo locale")})",
            lanOpen
                ? "I dispositivi in LAN (es. ESP32) possono raggiungere il server."
                : "Solo questo PC può accedere. Per ESP32/LAN imposta Server:Host = \"0.0.0.0\"."));

        var ok = checks.Count(c => c.Status == "ok");
        var warn = checks.Count(c => c.Status == "warn");
        var err = checks.Count(c => c.Status == "error");
        return new EnvironmentCheckReport(
            DateTime.UtcNow,
            new EnvironmentCheckSummary(ok, warn, err, err == 0),
            checks);
    }

    private static bool CommandExists(string command)
    {
        try
        {
            var exe = RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? "where.exe" : "which";
            var psi = new ProcessStartInfo(exe)
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            psi.ArgumentList.Add(command);
            using var p = Process.Start(psi);
            if (p == null) return false;
            var exited = p.WaitForExit(2000);
            if (!exited) { try { p.Kill(); } catch { } return false; }
            return p.ExitCode == 0;
        }
        catch { return false; }
    }
}
