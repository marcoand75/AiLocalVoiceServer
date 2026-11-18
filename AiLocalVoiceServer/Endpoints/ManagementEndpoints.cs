using AiLocalVoiceServer.Models;
using AiLocalVoiceServer.Services;

namespace AiLocalVoiceServer;

public static class ManagementEndpoints
{
    public static void MapManagementEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/api").WithTags("Management");

        // ---- the settings (the web page reads and writes them) -----------------------
        group.MapGet("/settings", (IAppSettingsStore settings) =>
            Results.Ok(new { settings = settings.Current, filePath = settings.FilePath }));

        group.MapPut("/settings", async (AppSettingsSnapshot request, IAppSettingsStore settings,
            IChatInferenceService llm, ISpeechToTextService stt, ITextToSpeechService tts,
            CancellationToken ct) =>
        {
            var before = settings.Current;
            AppSettingsSnapshot after;
            try
            {
                after = settings.Update(request);
            }
            catch (ArgumentException ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
            catch (Exception ex)
            {
                return Results.Problem(ex.Message, statusCode: 500);
            }

            var beforeHardware = before.Hardware ?? new AppHardwareSettings();
            var afterHardware = after.Hardware ?? new AppHardwareSettings();
            var beforeServices = before.Services ?? new AppServiceSettings();
            var afterServices = after.Services ?? new AppServiceSettings();
            var beforeEngines = before.Engines ?? new AppEngineSettings();
            var afterEngines = after.Engines ?? new AppEngineSettings();
            var beforeLlm = beforeEngines.Llm ?? new LlmEngineSettings();
            var afterLlm = afterEngines.Llm ?? new LlmEngineSettings();

            var deviceChanged = !string.Equals(beforeHardware.Device, afterHardware.Device, StringComparison.OrdinalIgnoreCase);
            var llmChanged = deviceChanged
                || beforeLlm.FileName != afterLlm.FileName
                || beforeLlm.ContextSize != afterLlm.ContextSize
                || beforeLlm.BatchSize != afterLlm.BatchSize
                || beforeLlm.GpuLayerCount != afterLlm.GpuLayerCount
                || beforeLlm.Threads != afterLlm.Threads
                || beforeLlm.NativeLibDir != afterLlm.NativeLibDir;
            var sttChanged = deviceChanged
                || beforeEngines.SttProvider != afterEngines.SttProvider
                || beforeEngines.SttThreads != afterEngines.SttThreads;
            var ttsChanged = deviceChanged
                || beforeEngines.TtsProvider != afterEngines.TtsProvider
                || beforeEngines.TtsThreads != afterEngines.TtsThreads
                || beforeEngines.Qwen?.Mode != afterEngines.Qwen?.Mode
                || beforeEngines.Qwen?.Variant != afterEngines.Qwen?.Variant
                || beforeEngines.Qwen?.Device != afterEngines.Qwen?.Device
                || beforeEngines.Qwen?.ModelDir != afterEngines.Qwen?.ModelDir;

            var reloaded = new List<string>();
            try
            {
                if (llmChanged || beforeServices.Llm != afterServices.Llm)
                {
                    if (afterServices.Llm == "auto") await llm.ReloadAsync(ct);
                    else await llm.StopAsync(ct);
                    reloaded.Add("llm");
                }
                if (sttChanged || beforeServices.Stt != afterServices.Stt)
                {
                    if (afterServices.Stt == "auto") await stt.ReloadAsync(ct);
                    else await stt.StopAsync(ct);
                    reloaded.Add("stt");
                }
                if (ttsChanged || beforeServices.Tts != afterServices.Tts)
                {
                    if (afterServices.Tts == "auto") await tts.ReloadAsync(ct);
                    else await tts.StopAsync(ct);
                    reloaded.Add("tts");
                }
            }
            catch (Exception ex)
            {
                return Results.Problem("The settings were saved but a service could not be reloaded: " + ex.Message,
                    statusCode: 500);
            }

            return Results.Ok(new { settings = after, filePath = settings.FilePath, reloaded });
        });

        // ---- the services ------------------------------------------------------------
        group.MapGet("/services", async (IChatInferenceService llm, ISpeechToTextService stt,
            ITextToSpeechService tts, IHardwareCapabilityService hw, IAppSettingsStore settings, CancellationToken ct) =>
        {
            var h = await hw.ProbeAsync(ct);
            var s = settings.Current;
            var services = s.Services ?? new AppServiceSettings();
            var engines = s.Engines ?? new AppEngineSettings();
            var llmSettings = engines.Llm ?? new LlmEngineSettings();
            var ttsInfo = tts.GetInfo();
            return Results.Ok(new[]
            {
                new
                {
                    name = "llm",
                    displayName = "LLM (GGUF)",
                    engine = "llama.cpp",
                    loaded = await llm.IsLoaded,
                    provider = (llmSettings.FileName ?? "").Contains("qwen", StringComparison.OrdinalIgnoreCase) ? "Qwen" : "GGUF",
                    runtime = h.LlmMode.ToUpperInvariant(),
                    threads = llmSettings.Threads ?? 4,
                    startup = services.Llm ?? "auto",
                    disabled = services.Llm == "disabled",
                },
                new
                {
                    name = "stt",
                    displayName = "Parakeet (STT)",
                    engine = "sherpa-onnx",
                    loaded = await stt.IsLoaded,
                    provider = (engines.SttProvider ?? "cpu").ToUpperInvariant(),
                    runtime = h.SttMode.ToUpperInvariant(),
                    threads = engines.SttThreads ?? 2,
                    startup = services.Stt ?? "auto",
                    disabled = services.Stt == "disabled",
                },
                new
                {
                    name = "tts",
                    displayName = string.IsNullOrWhiteSpace(ttsInfo.Engine) || ttsInfo.Engine == "none"
                        ? "Text to Speech"
                        : $"{ttsInfo.Engine} (TTS)",
                    engine = ttsInfo.Engine,
                    loaded = await tts.IsLoaded,
                    provider = (engines.TtsProvider ?? "cpu").ToUpperInvariant(),
                    runtime = !ttsInfo.Loaded
                        ? "non caricato"
                        : (string.IsNullOrWhiteSpace(ttsInfo.Provider) ? h.TtsMode.ToUpperInvariant() : ttsInfo.Provider.ToUpperInvariant()),
                    threads = engines.TtsThreads ?? 6,
                    startup = services.Tts ?? "auto",
                    disabled = services.Tts == "disabled",
                },
            });
        });

        group.MapPost("/services/{name}/start", async (string name, IChatInferenceService llm,
            ISpeechToTextService stt, ITextToSpeechService tts, IAppSettingsStore settings, CancellationToken ct) =>
        {
            var key = name.ToLowerInvariant();
            if (key is not ("llm" or "stt" or "tts"))
                return Results.NotFound(new { error = $"unknown service '{name}'" });
            if (StartupOf(settings.Current, key) == "disabled")
                return Results.Conflict(new { error = $"the service '{key}' is disabled" });

            switch (key)
            {
                case "llm": await llm.ReloadAsync(ct); break;
                case "stt": await stt.ReloadAsync(ct); break;
                case "tts": await tts.ReloadAsync(ct); break;
            }
            return Results.Ok(new { name = key, started = true });
        });

        group.MapPost("/services/{name}/stop", async (string name, IChatInferenceService llm,
            ISpeechToTextService stt, ITextToSpeechService tts, CancellationToken ct) =>
        {
            switch (name.ToLowerInvariant())
            {
                case "llm": await llm.StopAsync(ct); break;
                case "stt": await stt.StopAsync(ct); break;
                case "tts": await tts.StopAsync(ct); break;
                default: return Results.NotFound(new { error = $"unknown service '{name}'" });
            }
            return Results.Ok(new { name, stopped = true });
        });

        group.MapPost("/services/{name}/reload", async (string name, IChatInferenceService llm,
            ISpeechToTextService stt, ITextToSpeechService tts, IAppSettingsStore settings, CancellationToken ct) =>
        {
            var key = name.ToLowerInvariant();
            if (key is not ("llm" or "stt" or "tts"))
                return Results.NotFound(new { error = $"unknown service '{name}'" });
            if (StartupOf(settings.Current, key) == "disabled")
                return Results.Conflict(new { error = $"the service '{key}' is disabled" });

            switch (key)
            {
                case "llm": await llm.ReloadAsync(ct); break;
                case "stt": await stt.ReloadAsync(ct); break;
                case "tts": await tts.ReloadAsync(ct); break;
            }
            return Results.Ok(new { name = key, reloaded = true });
        });

        group.MapPut("/services/{name}/startup", (string name, StartupTypeRequest req, IAppSettingsStore settings) =>
        {
            var key = name.ToLowerInvariant();
            if (key is not ("llm" or "stt" or "tts"))
                return Results.NotFound(new { error = $"unknown service '{name}'" });
            var type = (req.Type ?? "auto").Trim().ToLowerInvariant();
            if (type is not ("auto" or "manual" or "disabled"))
                return Results.BadRequest(new { error = "type must be auto|manual|disabled" });

            try
            {
                settings.SetStartup(key, type);
            }
            catch (ArgumentException ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
            return Results.Ok(new { name = key, startup = type, filePath = settings.FilePath });
        });

        // ---- the LLM models ----------------------------------------------------------
        group.MapGet("/llm/models", (IConfiguration cfg, IWebHostEnvironment env) =>
        {
            var basePath = ModelPaths.ResolveBasePath(cfg, env);
            var dir = Path.Combine(basePath, "llm");
            var files = Directory.Exists(dir)
                ? Directory.GetFiles(dir, "*.gguf").Select(Path.GetFileName).Where(f => f != null).Select(f => f!).ToList()
                : new List<string>();
            var current = cfg["Models:Llm:FileName"];
            return Results.Ok(new { current, models = files, basePath });
        });

        group.MapPost("/llm/select", async (LlmSelectRequest req, IChatInferenceService llm,
            IAppSettingsStore settings, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(req.FileName))
                return Results.BadRequest(new { error = "fileName is required" });
            try
            {
                await llm.SwitchModelAsync(req.FileName, ct);
            }
            catch (ArgumentException ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
            var current = settings.Current.Engines?.Llm?.FileName;
            return Results.Ok(new { selected = current, loaded = await llm.IsLoaded });
        });

        group.MapGet("/activity", (IOperationTracker tracker, int? take) =>
        {
            return Results.Ok(tracker.Recent(take ?? 50));
        });

        // ---- the defaults (the web page writes them, the API uses them) --------------
        group.MapGet("/defaults", (IDefaultsService defaults) => Results.Ok(defaults.Current));

        group.MapPut("/defaults", (ServerDefaults req, IDefaultsService defaults) =>
        {
            try
            {
                return Results.Ok(defaults.Update(req));
            }
            catch (Exception ex)
            {
                return Results.Problem(ex.Message, statusCode: 500);
            }
        });

        // What the TTS engine can do: the web page builds the voice list from it.
        group.MapGet("/tts/info", (ITextToSpeechService tts) => Results.Ok(tts.GetInfo()));

        // The Qwen3-TTS voices: the nine presets plus the cloned ones (reference WAV).
        // Independent of the loaded engine, so the settings always show the custom voices.
        group.MapGet("/tts/qwen/voices", (ITextToSpeechService tts) => Results.Ok(tts.GetQwenVoices()));

        // Downloads the Qwen3-TTS Base model (voice cloning, ~5.5 GB) in the background:
        // the answer is immediate, the progress is in the server console.
        group.MapPost("/tts/qwen/download-base", (ITextToSpeechService tts) =>
        {
            _ = Task.Run(async () =>
            {
                try { await tts.DownloadQwenBaseAsync(CancellationToken.None); }
                catch (Exception ex)
                {
                    // DownloadQwenBaseAsync logs the reason; nothing else to do here.
                    _ = ex;
                }
            });

            return Results.Accepted("/api/tts/info", new { started = true, message = "Download avviato: i progressi sono nella console del server" });
        });

        group.MapGet("/config", (IConfiguration cfg, IAppSettingsStore settings) =>
        {
            return Results.Ok(new
            {
                settings = settings.Current,
                filePath = settings.FilePath,
                models = Flatten(cfg.GetSection("Models"), "Models"),
                defaults = Flatten(cfg.GetSection("Defaults"), "Defaults"),
                hardware = Flatten(cfg.GetSection("Hardware"), "Hardware"),
                services = Flatten(cfg.GetSection("Services"), "Services"),
                server = new { host = cfg["Server:Host"], port = cfg["Server:Port"] },
            });
        });
    }

    private static string StartupOf(AppSettingsSnapshot settings, string name)
    {
        var services = settings.Services ?? new AppServiceSettings();
        return name switch
        {
            "llm" => services.Llm ?? "auto",
            "stt" => services.Stt ?? "auto",
            "tts" => services.Tts ?? "auto",
            _ => "auto",
        };
    }

    private static Dictionary<string, string> Flatten(IConfigurationSection section, string prefix)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var child in section.GetChildren())
        {
            if (child.GetChildren().Any())
            {
                foreach (var pair in Flatten(child, prefix + ":" + child.Key))
                    result[pair.Key] = pair.Value;
            }
            else
            {
                result[prefix + ":" + child.Key] = child.Value ?? string.Empty;
            }
        }
        return result;
    }
}

public record StartupTypeRequest(string? Type);
public record LlmSelectRequest(string? FileName);
