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

            var hardwareChanged = !string.Equals(beforeHardware.Device, afterHardware.Device, StringComparison.OrdinalIgnoreCase)
                || beforeHardware.CudaDeviceId != afterHardware.CudaDeviceId
                || beforeHardware.VramHeadroomMb != afterHardware.VramHeadroomMb
                || beforeHardware.ProbeCuda != afterHardware.ProbeCuda;
            var basePathChanged = !string.Equals(beforeEngines.BasePath, afterEngines.BasePath, StringComparison.OrdinalIgnoreCase);
            // Switching between text and omni restarts every engine: the recognition and the
            // synthesis are served by the chat server, so they must reload with it.
            var providerChanged = !string.Equals(beforeLlm.Provider, afterLlm.Provider, StringComparison.OrdinalIgnoreCase);
            var omniChanged = !EngineSettingsComparer.SameOmni(beforeEngines.Omni, afterEngines.Omni);
            var llmChanged = hardwareChanged
                || basePathChanged
                || providerChanged
                || omniChanged
                || beforeLlm.FileName != afterLlm.FileName
                || beforeLlm.ContextSize != afterLlm.ContextSize
                || beforeLlm.BatchSize != afterLlm.BatchSize
                || beforeLlm.GpuLayerCount != afterLlm.GpuLayerCount
                || beforeLlm.Threads != afterLlm.Threads
                || beforeLlm.NativeLibDir != afterLlm.NativeLibDir;
            var sttChanged = hardwareChanged
                || basePathChanged
                || providerChanged
                || beforeEngines.SttProvider != afterEngines.SttProvider
                || beforeEngines.SttThreads != afterEngines.SttThreads
                || EngineSettingsComparer.SameSttLfm3(beforeEngines.SttLfm3, afterEngines.SttLfm3) == false;
            var ttsChanged = hardwareChanged
                || basePathChanged
                || providerChanged
                || beforeEngines.TtsProvider != afterEngines.TtsProvider
                || beforeEngines.TtsThreads != afterEngines.TtsThreads
                || beforeEngines.Qwen?.Mode != afterEngines.Qwen?.Mode
                || beforeEngines.Qwen?.Variant != afterEngines.Qwen?.Variant
                || beforeEngines.Qwen?.Device != afterEngines.Qwen?.Device
                || beforeEngines.Qwen?.ModelDir != afterEngines.Qwen?.ModelDir
                || beforeEngines.Qwen?.Speaker != afterEngines.Qwen?.Speaker
                || beforeEngines.Qwen?.Effects != afterEngines.Qwen?.Effects
                || beforeEngines.Qwen?.ReferencesDir != afterEngines.Qwen?.ReferencesDir
                || EngineSettingsComparer.SameTtsLfm3(beforeEngines.Lfm3, afterEngines.Lfm3) == false
                || EngineSettingsComparer.SameVoxCpm2(beforeEngines.VoxCpm2, afterEngines.VoxCpm2) == false;

            var reloaded = new List<string>();
            try
            {
                if (llmChanged || beforeServices.Llm != afterServices.Llm)
                {
                    if (afterServices.Llm == "disabled") { await llm.StopAsync(ct); reloaded.Add("llm"); }
                    else if (afterServices.Llm == "auto" || (afterServices.Llm == "manual" && await llm.IsLoaded)) { await llm.ReloadAsync(ct); reloaded.Add("llm"); }
                }
                if (sttChanged || beforeServices.Stt != afterServices.Stt)
                {
                    if (afterServices.Stt == "disabled") { await stt.StopAsync(ct); reloaded.Add("stt"); }
                    else if (afterServices.Stt == "auto" || (afterServices.Stt == "manual" && await stt.IsLoaded)) { await stt.ReloadAsync(ct); reloaded.Add("stt"); }
                }
                if (ttsChanged || beforeServices.Tts != afterServices.Tts)
                {
                    if (afterServices.Tts == "disabled") { await tts.StopAsync(ct); reloaded.Add("tts"); }
                    else if (afterServices.Tts == "auto" || (afterServices.Tts == "manual" && await tts.IsLoaded)) { await tts.ReloadAsync(ct); reloaded.Add("tts"); }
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

            // The label and the backend follow the selected engine, not the default one:
            // with LFM3-Audio the STT is llama-server and the TTS is llama-tts. In omni mode
            // a single LFM3-Omni server does all three.
            var llmIsOmni = llm.IsOmni;
            var sttIsLfm3 = string.Equals(engines.SttProvider, "lfm3", StringComparison.OrdinalIgnoreCase);
            var ttsEngine = (ttsInfo.Engine ?? string.Empty).Trim().ToLowerInvariant();
            var ttsIsLfm3 = ttsEngine == "lfm3-audio";
            var ttsIsOmni = ttsEngine == "lfm3-omni";
            var ttsIsQwen = ttsEngine.StartsWith("qwen", StringComparison.Ordinal);
            var ttsBackend = ttsIsOmni ? "llama.cpp (/tts)"
                : ttsIsLfm3 ? "llama.cpp (llama-tts)"
                : ttsIsQwen ? "ONNX (Qwen3-TTS)"
                : "sherpa-onnx";

            return Results.Ok(new[]
            {
                new
                {
                    name = "llm",
                    displayName = llmIsOmni ? "LFM3-Omni (chat)" : "LLM (GGUF)",
                    engine = "llama.cpp",
                    loaded = await llm.IsLoaded,
                    provider = llmIsOmni ? "Omni" : (llmSettings.FileName ?? "").Contains("qwen", StringComparison.OrdinalIgnoreCase) ? "Qwen" : "GGUF",
                    runtime = h.LlmMode.ToUpperInvariant(),
                    threads = (int?)(llmIsOmni ? (engines.Omni?.Threads ?? 4) : llmSettings.Threads ?? 4),
                    startup = services.Llm ?? "auto",
                    disabled = services.Llm == "disabled",
                },
                new
                {
                    name = "stt",
                    displayName = llmIsOmni ? "LFM3-Omni (STT)"
                        : sttIsLfm3 ? "LFM3-Audio (STT)" : "Parakeet (STT)",
                    engine = (llmIsOmni || sttIsLfm3) ? "llama.cpp" : "sherpa-onnx",
                    loaded = await stt.IsLoaded,
                    provider = llmIsOmni ? "OMNI" : (engines.SttProvider ?? "cpu").ToUpperInvariant(),
                    runtime = llmIsOmni ? "llama-server"
                        : sttIsLfm3 ? "llama-server" : h.SttMode.ToUpperInvariant(),
                    threads = (int?)(llmIsOmni ? (engines.Omni?.Threads ?? 4) : sttIsLfm3 ? (engines.SttLfm3?.Threads ?? 4) : (engines.SttThreads ?? 2)),
                    startup = services.Stt ?? "auto",
                    disabled = services.Stt == "disabled",
                },
                new
                {
                    name = "tts",
                    displayName = string.IsNullOrWhiteSpace(ttsInfo.Engine) || ttsInfo.Engine == "none"
                        ? "Text to Speech"
                        : $"{ttsInfo.Engine} (TTS)",
                    engine = ttsIsOmni || ttsIsLfm3 ? "llama.cpp" : ttsIsQwen ? "ONNX" : "sherpa-onnx",
                    loaded = await tts.IsLoaded,
                    provider = llmIsOmni ? "OMNI" : (engines.TtsProvider ?? "cpu").ToUpperInvariant(),
                    runtime = !ttsInfo.Loaded ? "non caricato" : ttsBackend,
                    threads = llmIsOmni ? (engines.Omni?.Threads ?? 4) : ttsIsLfm3 ? (engines.Lfm3?.Threads ?? 4) : ttsIsQwen ? (int?)null : (engines.TtsThreads ?? 6),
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

            bool loaded = false;
            switch (key)
            {
                case "llm":
                    await llm.ReloadAsync(ct);
                    loaded = await llm.IsLoaded;
                    break;
                case "stt":
                    if (string.Equals(settings.Current.Engines?.Llm?.Provider, "omni", StringComparison.OrdinalIgnoreCase) && !await llm.IsLoaded)
                        await llm.LoadAsync(ct);
                    await stt.ReloadAsync(ct);
                    loaded = await stt.IsLoaded;
                    break;
                case "tts":
                    if (string.Equals(settings.Current.Engines?.Llm?.Provider, "omni", StringComparison.OrdinalIgnoreCase) && !await llm.IsLoaded)
                        await llm.LoadAsync(ct);
                    await tts.ReloadAsync(ct);
                    loaded = await tts.IsLoaded;
                    break;
            }
            return Results.Ok(new { name = key, started = loaded, loaded });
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

        // ---- the LLM models & folder status ------------------------------------------
        group.MapGet("/llm/models", (IConfiguration cfg, IWebHostEnvironment env) =>
        {
            var status = ModelPaths.InspectBasePath(cfg, env);
            var files = status.HasLlmDir
                ? ModelPaths.ListLlmModelFiles(status.ResolvedPath)
                : new List<string>();
            var current = cfg["Models:Llm:FileName"];
            return Results.Ok(new
            {
                current,
                models = files,
                basePath = status.ResolvedPath,
                configuredBasePath = status.ConfiguredPath,
                exists = status.Exists,
                autoNestedModels = status.AutoNestedModels,
            });
        });

        group.MapGet("/models/status", (IConfiguration cfg, IWebHostEnvironment env) =>
        {
            var status = ModelPaths.InspectBasePath(cfg, env);
            var nativeCfg = cfg["Models:Llm:NativeLibDir"] ?? "llamacpp";
            var nativeDir = LlamaNative.FindNativeDir(nativeCfg);
            var nativeExists = !string.IsNullOrEmpty(nativeDir) && Directory.Exists(nativeDir);
            var hasLlamaServer = nativeExists && File.Exists(Path.Combine(nativeDir!, "llama-server.exe"));
            var hasLlamaTts = nativeExists && File.Exists(Path.Combine(nativeDir!, "llama-tts.exe"));
            return Results.Ok(new
            {
                configuredPath = status.ConfiguredPath,
                resolvedPath = status.ResolvedPath,
                exists = status.Exists,
                autoNestedModels = status.AutoNestedModels,
                hasLlmDir = status.HasLlmDir,
                hasSttDir = status.HasSttDir,
                hasTtsDir = status.HasTtsDir,
                llmModelCount = status.LlmModelCount,
                nativeConfigured = nativeCfg,
                nativeDir = nativeDir ?? string.Empty,
                nativeExists,
                hasLlamaServer,
                hasLlamaTts,
            });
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

        group.MapGet("/status/live", async (LiveTelemetryService telemetry, CancellationToken ct) =>
            Results.Ok(await telemetry.GetSnapshotAsync(ct)));

        group.MapGet("/logs", (IServerLogStore logs, int? take, string? level) =>
        {
            return Results.Ok(logs.Recent(take ?? 150, level));
        });

        group.MapDelete("/logs", (IServerLogStore logs) =>
        {
            logs.Clear();
            return Results.Ok(new { cleared = true });
        });

        // ---- system prompt profiles (selectable by API via system_prompt_id) ---------
        group.MapGet("/prompts", (IPromptStore prompts) =>
            Results.Ok(prompts.GetState()));

        group.MapPost("/prompts", (PromptUpsertRequest req, IPromptStore prompts) =>
        {
            try
            {
                var created = prompts.Create(new SystemPromptProfile
                {
                    Id = req.Id ?? string.Empty,
                    Name = req.Name ?? string.Empty,
                    Description = req.Description ?? string.Empty,
                    Prompt = req.Prompt ?? string.Empty,
                }, req.SetAsDefault == true);
                return Results.Ok(new { prompt = created, state = prompts.GetState() });
            }
            catch (ArgumentException ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        });

        group.MapPut("/prompts/{id}", (string id, PromptUpsertRequest req, IPromptStore prompts) =>
        {
            try
            {
                var updated = prompts.Update(id, new SystemPromptProfile
                {
                    Id = id,
                    Name = req.Name ?? string.Empty,
                    Description = req.Description ?? string.Empty,
                    Prompt = req.Prompt ?? string.Empty,
                });
                return Results.Ok(new { prompt = updated, state = prompts.GetState() });
            }
            catch (KeyNotFoundException ex) { return Results.NotFound(new { error = ex.Message }); }
            catch (ArgumentException ex) { return Results.BadRequest(new { error = ex.Message }); }
        });

        group.MapPut("/prompts/{id}/default", (string id, IPromptStore prompts) =>
        {
            try
            {
                var def = prompts.SetDefault(id);
                return Results.Ok(new { prompt = def, state = prompts.GetState() });
            }
            catch (KeyNotFoundException ex) { return Results.NotFound(new { error = ex.Message }); }
            catch (ArgumentException ex) { return Results.BadRequest(new { error = ex.Message }); }
        });

        group.MapDelete("/prompts/{id}", (string id, IPromptStore prompts) =>
        {
            try
            {
                var ok = prompts.Delete(id);
                return ok ? Results.Ok(new { deleted = true, state = prompts.GetState() })
                          : Results.NotFound(new { error = $"Prompt '{id}' not found." });
            }
            catch (InvalidOperationException ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        });

        // ---- setup wizards: environment check & model downloads ----------------------
        group.MapGet("/environment/check", async (EnvironmentCheckService checker, CancellationToken ct) =>
            Results.Ok(await checker.RunAsync(ct)));

        group.MapPost("/models/folder/init", (ModelCatalogService catalog) =>
        {
            try
            {
                var basePath = catalog.InitializeFolders();
                return Results.Ok(new { initialized = true, basePath });
            }
            catch (Exception ex)
            {
                return Results.Problem(ex.Message, statusCode: 500);
            }
        });

        group.MapGet("/models/catalog", (ModelCatalogService catalog) =>
        {
            var (basePath, items) = catalog.GetCatalog();
            return Results.Ok(new { basePath, items });
        });

        group.MapGet("/models/downloads", (ModelCatalogService catalog) =>
            Results.Ok(catalog.GetDownloads()));

        group.MapPost("/models/download/{id}", (string id, ModelCatalogService catalog) =>
        {
            try
            {
                var started = catalog.StartDownload(id);
                return Results.Accepted("/api/models/downloads", started);
            }
            catch (KeyNotFoundException ex) { return Results.NotFound(new { error = ex.Message }); }
            catch (InvalidOperationException ex) { return Results.BadRequest(new { error = ex.Message }); }
        });

        group.MapPost("/models/download/{id}/cancel", (string id, ModelCatalogService catalog) =>
            Results.Ok(new { cancelled = catalog.CancelDownload(id) }));

        // Graceful shutdown (used by the desktop tray launcher and the "Stop service" button).
        group.MapPost("/service/shutdown", (IHostApplicationLifetime lifetime, ILogger<Program> logger) =>
        {
            logger.LogInformation("Shutdown requested via /api/service/shutdown");
            _ = Task.Run(async () =>
            {
                await Task.Delay(250);
                lifetime.StopApplication();
            });
            return Results.Ok(new { stopping = true });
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

        // The Qwen3-TTS voices: the nine presets plus the custom cloned ones managed locally.
        // Independent of the loaded engine, so the settings always show the custom voices.
        group.MapGet("/tts/qwen/voices", (ITextToSpeechService tts) => Results.Ok(tts.GetQwenVoices()));

        // Create a new cloned voice (multipart/form-data: file, name, language, referenceText, effect).
        group.MapPost("/tts/qwen/voices", async (HttpRequest request, IQwenVoiceStore store,
            ITextToSpeechService tts, ILogger<Program> logger, CancellationToken ct) =>
        {
            if (!request.HasFormContentType)
                return Results.BadRequest(new { error = "Richiesta multipart/form-data richiesta." });

            var form = await request.ReadFormAsync(ct);
            var file = form.Files.GetFile("file") ?? form.Files.FirstOrDefault();
            if (file == null || file.Length == 0)
                return Results.BadRequest(new { error = "Seleziona un file audio di riferimento (.wav, .mp3, .ogg, .m4a, .flac)." });

            var name = form["name"].ToString();
            var language = form["language"].ToString();
            var referenceText = form["referenceText"].ToString();
            var effect = form["effect"].ToString();

            QwenCustomVoice created;
            try
            {
                await using var stream = file.OpenReadStream();
                created = await store.CreateAsync(name, language, referenceText, effect, stream, file.FileName, ct: ct);
            }
            catch (ArgumentException ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Qwen voice creation failed");
                return Results.BadRequest(new { error = "Impossibile elaborare l'audio di riferimento: " + ex.Message });
            }

            string? encodeWarning = null;
            try
            {
                var encoded = await tts.EncodeQwenVoiceAsync(created.Id, ct);
                if (encoded != null) created = encoded;
            }
            catch (Exception ex)
            {
                encodeWarning = ex.Message;
                logger.LogWarning(ex, "Qwen voice '{Id}' created, but pre-encoding failed", created.Id);
            }

            return Results.Ok(new { voice = created, voices = tts.GetQwenVoices(), encodeWarning });
        }).DisableAntiforgery();

        // Update metadata of a cloned voice (name, language, referenceText, effect).
        group.MapPut("/tts/qwen/voices/{id}", (string id, QwenVoiceUpdateRequest req,
            IQwenVoiceStore store, ITextToSpeechService tts) =>
        {
            try
            {
                var updated = store.Update(id, req.Name, req.Language, req.ReferenceText, req.Effect);
                return Results.Ok(new { voice = updated, voices = tts.GetQwenVoices() });
            }
            catch (KeyNotFoundException ex)
            {
                return Results.NotFound(new { error = ex.Message });
            }
            catch (ArgumentException ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        });

        // Delete a cloned voice and its local directory.
        group.MapDelete("/tts/qwen/voices/{id}", (string id, IQwenVoiceStore store, ITextToSpeechService tts) =>
        {
            var deleted = store.Delete(id);
            return deleted
                ? Results.Ok(new { deleted = true, voices = tts.GetQwenVoices() })
                : Results.NotFound(new { error = $"Voce '{id}' non trovata." });
        });

        // Stream the normalized reference WAV for preview in the dashboard.
        group.MapGet("/tts/qwen/voices/{id}/audio", (string id, IQwenVoiceStore store) =>
        {
            var path = store.GetReferenceAudioPath(id);
            if (string.IsNullOrEmpty(path) || !File.Exists(path))
                return Results.NotFound(new { error = "Audio di riferimento non trovato." });
            return Results.File(path, "audio/wav", enableRangeProcessing: true);
        });

        // Pre-encode (or re-encode) a single cloned voice's speaker embedding.
        group.MapPost("/tts/qwen/voices/{id}/encode", async (string id, ITextToSpeechService tts, CancellationToken ct) =>
        {
            try
            {
                var encoded = await tts.EncodeQwenVoiceAsync(id, ct);
                if (encoded == null)
                    return Results.NotFound(new { error = $"Voce '{id}' non trovata." });
                return Results.Ok(new { voice = encoded, voices = tts.GetQwenVoices() });
            }
            catch (ModelNotLoadedException ex)
            {
                return Results.Json(new { error = ex.Message }, statusCode: StatusCodes.Status503ServiceUnavailable);
            }
            catch (FileNotFoundException ex)
            {
                return Results.NotFound(new { error = ex.Message });
            }
            catch (Exception ex)
            {
                return Results.Problem(ex.Message, statusCode: 500);
            }
        });

        // Export a cloned voice as a portable .zip pack (profile.json, reference.wav,
        // reference.txt, embedding.f32, codes.bin) for backup or import into Android.
        group.MapGet("/tts/qwen/voices/{id}/export", (string id, IQwenVoiceStore store) =>
        {
            var voice = store.Get(id);
            if (voice == null)
                return Results.NotFound(new { error = $"Voce '{id}' non trovata." });

            var voiceDir = Path.Combine(store.GetVoicesDir(), voice.Id);
            if (!Directory.Exists(voiceDir))
                return Results.NotFound(new { error = $"Cartella voce '{voice.Id}' non trovata." });

            var ms = new MemoryStream();
            using (var zip = new System.IO.Compression.ZipArchive(ms, System.IO.Compression.ZipArchiveMode.Create, leaveOpen: true))
            {
                foreach (var name in new[] { "profile.json", "reference.wav", "embedding.f32", "codes.bin" })
                {
                    var full = Path.Combine(voiceDir, name);
                    if (!File.Exists(full)) continue;
                    var entry = zip.CreateEntry(name, System.IO.Compression.CompressionLevel.Optimal);
                    using var entryStream = entry.Open();
                    using var fs = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                    fs.CopyTo(entryStream);
                }

                // Always include reference.txt for easy inspection/cross-tool reuse.
                var txtEntry = zip.CreateEntry("reference.txt", System.IO.Compression.CompressionLevel.Optimal);
                using (var writer = new StreamWriter(txtEntry.Open(), System.Text.Encoding.UTF8))
                {
                    writer.Write(voice.ReferenceText ?? string.Empty);
                }
            }

            ms.Position = 0;
            return Results.File(ms, "application/zip", $"{voice.Id}-qwen-voice.zip");
        });

        // Import a portable cloned voice .zip pack (created by /export on PC or Android).
        group.MapPost("/tts/qwen/voices/import", async (HttpRequest request, IQwenVoiceStore store,
            ITextToSpeechService tts, CancellationToken ct) =>
        {
            if (!request.HasFormContentType)
                return Results.BadRequest(new { error = "Richiesta multipart/form-data richiesta." });

            var form = await request.ReadFormAsync(ct);
            var file = form.Files.GetFile("file") ?? form.Files.FirstOrDefault();
            if (file == null || file.Length == 0)
                return Results.BadRequest(new { error = "Seleziona un archivio .zip della voce." });

            string? profileJson = null;
            string? refTextFile = null;
            byte[]? wavBytes = null;
            byte[]? embBytes = null;
            byte[]? codesBytes = null;

            try
            {
                await using var stream = file.OpenReadStream();
                using var zip = new System.IO.Compression.ZipArchive(stream, System.IO.Compression.ZipArchiveMode.Read);
                foreach (var entry in zip.Entries)
                {
                    var name = Path.GetFileName(entry.FullName).ToLowerInvariant();
                    using var entryStream = entry.Open();
                    using var buf = new MemoryStream();
                    await entryStream.CopyToAsync(buf, ct);
                    switch (name)
                    {
                        case "profile.json": profileJson = System.Text.Encoding.UTF8.GetString(buf.ToArray()); break;
                        case "reference.txt": refTextFile = System.Text.Encoding.UTF8.GetString(buf.ToArray()); break;
                        case "reference.wav": wavBytes = buf.ToArray(); break;
                        case "embedding.f32": embBytes = buf.ToArray(); break;
                        case "codes.bin": codesBytes = buf.ToArray(); break;
                    }
                }
            }
            catch (Exception ex)
            {
                return Results.BadRequest(new { error = "Archivio ZIP non valido: " + ex.Message });
            }

            if (wavBytes == null || wavBytes.Length < 44)
                return Results.BadRequest(new { error = "Lo ZIP deve contenere reference.wav." });

            QwenCustomVoice? parsed = null;
            if (!string.IsNullOrWhiteSpace(profileJson))
            {
                try
                {
                    parsed = System.Text.Json.JsonSerializer.Deserialize<QwenCustomVoice>(profileJson,
                        new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true });
                }
                catch { }
            }

            var nameToUse = !string.IsNullOrWhiteSpace(parsed?.Name)
                ? parsed!.Name
                : Path.GetFileNameWithoutExtension(file.FileName).Replace("-qwen-voice", "");
            var refTextToUse = !string.IsNullOrWhiteSpace(parsed?.ReferenceText) ? parsed!.ReferenceText : refTextFile;

            QwenCustomVoice imported;
            await using (var wavStream = new MemoryStream(wavBytes))
            {
                imported = await store.CreateAsync(
                    name: nameToUse,
                    language: parsed?.Language ?? "it",
                    referenceText: refTextToUse,
                    effect: parsed?.Effect ?? "none",
                    audioStream: wavStream,
                    originalFileName: "reference.wav",
                    preferredId: parsed?.Id,
                    ct: ct);
            }

            var voiceDir = Path.Combine(store.GetVoicesDir(), imported.Id);
            if (embBytes is { Length: > 0 } && embBytes.Length % sizeof(float) == 0)
                await File.WriteAllBytesAsync(Path.Combine(voiceDir, "embedding.f32"), embBytes, ct);
            if (codesBytes is { Length: >= 12 })
                await File.WriteAllBytesAsync(Path.Combine(voiceDir, "codes.bin"), codesBytes, ct);

            imported = store.Get(imported.Id) ?? imported;
            return Results.Ok(new { voice = imported, voices = tts.GetQwenVoices() });
        }).DisableAntiforgery();

        // Pre-encode all cloned voices missing embedding.f32.
        group.MapPost("/tts/qwen/voices/encode-all", async (ITextToSpeechService tts, CancellationToken ct) =>
        {
            try
            {
                var count = await tts.EncodeAllQwenVoicesAsync(ct);
                return Results.Ok(new { encoded = count, voices = tts.GetQwenVoices() });
            }
            catch (ModelNotLoadedException ex)
            {
                return Results.Json(new { error = ex.Message }, statusCode: StatusCodes.Status503ServiceUnavailable);
            }
            catch (Exception ex)
            {
                return Results.Problem(ex.Message, statusCode: 500);
            }
        });

        // Downloads the Qwen3-TTS Base model (voice cloning, ~5.5 GB) in the background:
        // the answer is immediate, the progress is in the server console.
        group.MapPost("/tts/qwen/download-base", (ITextToSpeechService tts, ILogger<Program> logger) =>
        {
            _ = Task.Run(async () =>
            {
                try { await tts.DownloadQwenBaseAsync(CancellationToken.None); }
                catch (Exception ex)
                {
                    logger.LogError(ex, "Qwen3-TTS Base background download failed");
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
public record PromptUpsertRequest(string? Id, string? Name, string? Description, string? Prompt, bool? SetAsDefault);
public record QwenVoiceUpdateRequest(string? Name, string? Language, string? ReferenceText, string? Effect);

/// <summary>Compares the settings that make an engine reload (they are value objects).</summary>
internal static class EngineSettingsComparer
{
    public static bool Same(Lfm3SettingsBase? a, Lfm3SettingsBase? b) =>
        string.Equals(a?.Model, b?.Model, StringComparison.OrdinalIgnoreCase)
        && string.Equals(a?.Mmproj, b?.Mmproj, StringComparison.OrdinalIgnoreCase)
        && string.Equals(a?.LlamaDir, b?.LlamaDir, StringComparison.OrdinalIgnoreCase)
        && a?.NGpuLayers == b?.NGpuLayers
        && a?.Threads == b?.Threads;

    public static bool SameTtsLfm3(Lfm3TtsSettings? a, Lfm3TtsSettings? b) =>
        Same(a, b)
        && string.Equals(a?.Voice, b?.Voice, StringComparison.OrdinalIgnoreCase)
        && string.Equals(a?.SpeakerFile, b?.SpeakerFile, StringComparison.OrdinalIgnoreCase)
        && a?.MaxChars == b?.MaxChars
        && a?.GapMs == b?.GapMs;

    public static bool SameSttLfm3(Lfm3SttSettings? a, Lfm3SttSettings? b) =>
        Same(a, b)
        && a?.Port == b?.Port;

    public static bool SameOmni(OmniEngineSettings? a, OmniEngineSettings? b) =>
        string.Equals(a?.Model, b?.Model, StringComparison.OrdinalIgnoreCase)
        && string.Equals(a?.Mmproj, b?.Mmproj, StringComparison.OrdinalIgnoreCase)
        && string.Equals(a?.LlamaDir, b?.LlamaDir, StringComparison.OrdinalIgnoreCase)
        && string.Equals(a?.Voice, b?.Voice, StringComparison.OrdinalIgnoreCase)
        && string.Equals(a?.Language, b?.Language, StringComparison.OrdinalIgnoreCase)
        && a?.ForceLanguage == b?.ForceLanguage
        && a?.ForceVoice == b?.ForceVoice
        && string.Equals(a?.SystemPrompt, b?.SystemPrompt, StringComparison.Ordinal)
        && a?.ContextSize == b?.ContextSize
        && a?.NGpuLayers == b?.NGpuLayers
        && a?.Threads == b?.Threads
        && a?.Temperature == b?.Temperature
        && a?.AudioTemperature == b?.AudioTemperature
        && a?.AudioRepeatPenalty == b?.AudioRepeatPenalty
        && a?.TtsMaxChars == b?.TtsMaxChars
        && a?.TtsGapMs == b?.TtsGapMs;

    public static bool SameVoxCpm2(VoxCpm2TtsSettings? a, VoxCpm2TtsSettings? b) =>
        string.Equals(a?.Model, b?.Model, StringComparison.OrdinalIgnoreCase)
        && string.Equals(a?.Mmproj, b?.Mmproj, StringComparison.OrdinalIgnoreCase)
        && string.Equals(a?.LlamaDir, b?.LlamaDir, StringComparison.OrdinalIgnoreCase)
        && a?.Port == b?.Port
        && a?.NGpuLayers == b?.NGpuLayers
        && a?.Threads == b?.Threads
        && a?.FlowSteps == b?.FlowSteps
        && a?.CfgScale == b?.CfgScale
        && a?.Temperature == b?.Temperature
        && string.Equals(a?.Voice, b?.Voice, StringComparison.OrdinalIgnoreCase)
        && a?.MaxChars == b?.MaxChars
        && a?.CrossfadeMs == b?.CrossfadeMs
        && string.Equals(a?.Effects, b?.Effects, StringComparison.OrdinalIgnoreCase);
}
