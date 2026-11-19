using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using AiLocalVoiceServer.Models;

namespace AiLocalVoiceServer.Services;

public interface IAppSettingsStore
{
    AppSettingsSnapshot Current { get; }
    string FilePath { get; }
    AppSettingsSnapshot Update(AppSettingsSnapshot settings);
    AppSettingsSnapshot UpdateDefaults(ServerDefaults defaults);
    AppSettingsSnapshot SetStartup(string service, string startupType);
    AppSettingsSnapshot SetLlmModel(string fileName);
}

/// <summary>
/// Stores the user-editable settings in a local JSON file. The shipped appsettings.json is
/// only the default template: it is never modified at runtime. On startup the local file is
/// read and applied to the live configuration; every save updates both the file and the
/// running configuration so the new values are used immediately.
/// </summary>
public sealed class AppSettingsStore : IAppSettingsStore
{
    private readonly ILogger<AppSettingsStore> _logger;
    private readonly IConfiguration _config;
    private readonly IWebHostEnvironment _env;
    private readonly object _lock = new();
    private readonly bool _baseForceCpuOnly;
    private JsonObject _root;

    public string FilePath { get; }

    public AppSettingsSnapshot Current
    {
        get { lock (_lock) { return ReadSnapshotFromConfig(); } }
    }

    public AppSettingsStore(ILogger<AppSettingsStore> logger, IConfiguration config, IWebHostEnvironment env)
    {
        _logger = logger;
        _config = config;
        _env = env;
        // The value the shipped configuration asks for: it is restored when the device
        // selection goes back to "auto", so an explicit appsettings override is not lost.
        _baseForceCpuOnly = string.Equals(config["Hardware:ForceCpuOnly"]?.Trim(), "true", StringComparison.OrdinalIgnoreCase);
        FilePath = ResolveFilePath(config, env);
        _root = ReadOrSeedRoot();
        ApplyToConfiguration(_root);
        _logger.LogInformation("Local settings: {Path}", FilePath);
    }

    public AppSettingsSnapshot Update(AppSettingsSnapshot settings)
    {
        lock (_lock)
        {
            // A partial update must never reset the settings it does not mention.
            var merged = Merge(ReadSnapshotFromConfig(), settings ?? new AppSettingsSnapshot());
            var normalized = Normalize(merged);
            PatchRoot(_root, normalized);
            Persist(_root);
            ApplyToConfiguration(_root);
            return ReadSnapshotFromConfig();
        }
    }

    public AppSettingsSnapshot UpdateDefaults(ServerDefaults defaults)
    {
        var normalized = NormalizeDefaults(defaults);
        lock (_lock)
        {
            var defaultsNode = GetOrAddObject(_root, "Defaults");
            defaultsNode["TtsVoice"] = normalized.TtsVoice;
            defaultsNode["TtsLanguage"] = normalized.TtsLanguage;
            defaultsNode["TtsSpeed"] = normalized.TtsSpeed;
            defaultsNode["SttLanguage"] = normalized.SttLanguage;
            defaultsNode["ChatMaxTokens"] = normalized.ChatMaxTokens;
            defaultsNode["SystemPrompt"] = normalized.SystemPrompt;
            Persist(_root);
            ApplyToConfiguration(_root);
            return ReadSnapshotFromConfig();
        }
    }

    public AppSettingsSnapshot SetStartup(string service, string startupType)
    {
        var name = (service ?? "").Trim().ToLowerInvariant();
        if (name is not ("llm" or "stt" or "tts"))
            throw new ArgumentException($"Unknown service '{service}'.", nameof(service));

        var type = NormalizeStartup(startupType);
        lock (_lock)
        {
            var services = GetOrAddObject(_root, "Services");
            var entry = GetOrAddObject(services, name);
            entry["Startup"] = type;
            Persist(_root);
            ApplyToConfiguration(_root);
            return ReadSnapshotFromConfig();
        }
    }

    public AppSettingsSnapshot SetLlmModel(string fileName)
    {
        var normalized = NormalizeLlmFileName(fileName);
        lock (_lock)
        {
            var models = GetOrAddObject(_root, "Models");
            var llm = GetOrAddObject(models, "Llm");
            llm["FileName"] = normalized;
            Persist(_root);
            ApplyToConfiguration(_root);
            return ReadSnapshotFromConfig();
        }
    }

    public static string ResolveFilePath(IConfiguration config, IWebHostEnvironment env)
    {
        var configured = Environment.GetEnvironmentVariable("AILOCALSERVER_SETTINGS_PATH")
            ?? config["Settings:Path"];
        string path;

        if (!string.IsNullOrWhiteSpace(configured))
        {
            path = configured.Trim();
            if (!Path.IsPathRooted(path)) path = Path.GetFullPath(Path.Combine(env.ContentRootPath, path));
        }
        else
        {
            var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (!string.IsNullOrWhiteSpace(localAppData))
            {
                path = Path.Combine(localAppData, "AiLocalVoiceServer", "settings.json");
            }
            else
            {
                var configHome = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
                if (string.IsNullOrWhiteSpace(configHome))
                    configHome = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config");
                path = Path.Combine(configHome, "ailocalserver", "settings.json");
            }
        }

        var baseSettings = Path.GetFullPath(Path.Combine(env.ContentRootPath, "appsettings.json"));
        if (string.Equals(Path.GetFullPath(path), baseSettings, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("The local settings file cannot be the shipped appsettings.json file.");

        return Path.GetFullPath(path);
    }

    private JsonObject ReadOrSeedRoot()
    {
        if (!File.Exists(FilePath))
        {
            var seed = BuildRoot(ReadSnapshotFromConfig());
            Persist(seed);
            return seed;
        }

        try
        {
            if (JsonNode.Parse(File.ReadAllText(FilePath)) is JsonObject parsed)
                return parsed;

            _logger.LogWarning("The local settings file {Path} is not a JSON object; the defaults are used", FilePath);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "The local settings file {Path} cannot be read; the defaults are used", FilePath);
        }

        return BuildRoot(ReadSnapshotFromConfig());
    }

    private void Persist(JsonObject root)
    {
        try
        {
            var directory = Path.GetDirectoryName(FilePath);
            if (!string.IsNullOrWhiteSpace(directory)) Directory.CreateDirectory(directory);

            var temporary = FilePath + ".tmp";
            var json = root.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(temporary, json);
            File.Move(temporary, FilePath, overwrite: true);
            _logger.LogInformation("Settings saved in {Path}", FilePath);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "The settings cannot be saved in {Path}", FilePath);
            throw;
        }
    }

    private void ApplyToConfiguration(JsonObject root)
    {
        SetString(root, "Hardware:Device", "Hardware", "Device");
        SetString(root, "Hardware:CudaDeviceId", "Hardware", "CudaDeviceId");
        SetString(root, "Hardware:VramHeadroomMb", "Hardware", "VramHeadroomMb");
        SetString(root, "Hardware:ProbeCuda", "Hardware", "ProbeCuda");

        // CPU-only is derived from the selected device so the two controls cannot disagree.
        // "auto" means "follow the shipped configuration", so the original ForceCpuOnly
        // (appsettings.json or a test override) is restored instead of being forced to false.
        var device = root["Hardware"]?["Device"]?.GetValue<string>();
        if (!string.IsNullOrWhiteSpace(device))
        {
            _config["Hardware:ForceCpuOnly"] = device.Trim().ToLowerInvariant() switch
            {
                "cpu" => "true",
                "cuda" => "false",
                _ => _baseForceCpuOnly ? "true" : "false",
            };
        }

        SetString(root, "Models:BasePath", "Models", "BasePath");
        SetString(root, "Models:Llm:FileName", "Models", "Llm", "FileName");
        SetString(root, "Models:Llm:ContextSize", "Models", "Llm", "ContextSize");
        SetString(root, "Models:Llm:BatchSize", "Models", "Llm", "BatchSize");
        SetString(root, "Models:Llm:GpuLayerCount", "Models", "Llm", "GpuLayerCount");
        SetString(root, "Models:Llm:Threads", "Models", "Llm", "Threads");
        SetString(root, "Models:Llm:NativeLibDir", "Models", "Llm", "NativeLibDir");
        SetString(root, "Models:Stt:Provider", "Models", "Stt", "Provider");
        SetString(root, "Models:Stt:Parakeet:Provider", "Models", "Stt", "Parakeet", "Provider");
        SetString(root, "Models:Stt:Parakeet:NumThreads", "Models", "Stt", "Parakeet", "NumThreads");
        SetString(root, "Models:Tts:Provider", "Models", "Tts", "Provider");
        SetString(root, "Models:Tts:Supertonic:NumThreads", "Models", "Tts", "Supertonic", "NumThreads");
        SetString(root, "Models:Tts:Kokoro:NumThreads", "Models", "Tts", "Kokoro", "NumThreads");
        SetString(root, "Models:Tts:Qwen:Mode", "Models", "Tts", "Qwen", "Mode");
        SetString(root, "Models:Tts:Qwen:Variant", "Models", "Tts", "Qwen", "Variant");
        SetString(root, "Models:Tts:Qwen:Device", "Models", "Tts", "Qwen", "Device");
        SetString(root, "Models:Tts:Qwen:Speaker", "Models", "Tts", "Qwen", "Speaker");
        SetString(root, "Models:Tts:Qwen:ModelDir", "Models", "Tts", "Qwen", "ModelDir");
        SetString(root, "Models:Tts:Qwen:Effects", "Models", "Tts", "Qwen", "Effects");
        SetString(root, "Models:Tts:Qwen:ReferencesDir", "Models", "Tts", "Qwen", "ReferencesDir");
        SetString(root, "Models:Tts:Qwen:VoiceBoxDir", "Models", "Tts", "Qwen", "VoiceBoxDir");

        foreach (var service in new[] { "llm", "stt", "tts" })
            SetString(root, $"Services:{service}:Startup", "Services", service, "Startup");

        SetString(root, "Defaults:TtsVoice", "Defaults", "TtsVoice");
        SetString(root, "Defaults:TtsLanguage", "Defaults", "TtsLanguage");
        SetString(root, "Defaults:TtsSpeed", "Defaults", "TtsSpeed");
        SetString(root, "Defaults:SttLanguage", "Defaults", "SttLanguage");
        SetString(root, "Defaults:ChatMaxTokens", "Defaults", "ChatMaxTokens");
        SetString(root, "Defaults:SystemPrompt", "Defaults", "SystemPrompt");
    }

    private AppSettingsSnapshot ReadSnapshotFromConfig()
    {
        return new AppSettingsSnapshot
        {
            Defaults = new ServerDefaults
            {
                TtsVoice = _config["Defaults:TtsVoice"] ?? "default",
                TtsLanguage = _config["Defaults:TtsLanguage"] ?? "it",
                TtsSpeed = ReadFloat(_config["Defaults:TtsSpeed"], 1.0f),
                SttLanguage = _config["Defaults:SttLanguage"] ?? "auto",
                ChatMaxTokens = ReadInt(_config["Defaults:ChatMaxTokens"], 256),
                SystemPrompt = _config["Defaults:SystemPrompt"] ?? string.Empty,
            },
            Hardware = new AppHardwareSettings
            {
                Device = _config["Hardware:Device"] ?? "auto",
                CudaDeviceId = ReadInt(_config["Hardware:CudaDeviceId"], 0),
                VramHeadroomMb = ReadInt(_config["Hardware:VramHeadroomMb"], 512),
                ProbeCuda = !string.Equals(_config["Hardware:ProbeCuda"], "false", StringComparison.OrdinalIgnoreCase),
            },
            Services = new AppServiceSettings
            {
                Llm = _config["Services:llm:Startup"] ?? "auto",
                Stt = _config["Services:stt:Startup"] ?? "auto",
                Tts = _config["Services:tts:Startup"] ?? "auto",
            },
            Engines = new AppEngineSettings
            {
                BasePath = _config["Models:BasePath"] ?? "../models",
                Llm = new LlmEngineSettings
                {
                    FileName = _config["Models:Llm:FileName"] ?? "llm/qwen2.5-0.5b-instruct-q4_k_m.gguf",
                    ContextSize = ReadInt(_config["Models:Llm:ContextSize"], 4096),
                    BatchSize = ReadInt(_config["Models:Llm:BatchSize"], 512),
                    GpuLayerCount = ReadInt(_config["Models:Llm:GpuLayerCount"], 99),
                    Threads = ReadInt(_config["Models:Llm:Threads"], 4),
                    NativeLibDir = _config["Models:Llm:NativeLibDir"] ?? "llamacpp",
                },
                SttProvider = _config["Models:Stt:Provider"] ?? _config["Models:Stt:Parakeet:Provider"] ?? "cpu",
                SttThreads = ReadInt(_config["Models:Stt:Parakeet:NumThreads"], 2),
                TtsProvider = _config["Models:Tts:Provider"] ?? "cpu",
                Qwen = new QwenTtsSettings
                {
                    Mode = _config["Models:Tts:Qwen:Mode"] ?? "presets",
                    Variant = _config["Models:Tts:Qwen:Variant"] ?? "0.6b",
                    Device = _config["Models:Tts:Qwen:Device"] ?? "cuda",
                    Speaker = _config["Models:Tts:Qwen:Speaker"] ?? "ryan",
                    ModelDir = _config["Models:Tts:Qwen:ModelDir"] ?? string.Empty,
                    Effects = _config["Models:Tts:Qwen:Effects"] ?? "auto",
                    ReferencesDir = _config["Models:Tts:Qwen:ReferencesDir"] ?? string.Empty,
                    VoiceBoxDir = _config["Models:Tts:Qwen:VoiceBoxDir"] ?? string.Empty,
                },
                TtsThreads = ReadInt(_config["Models:Tts:Supertonic:NumThreads"] ?? _config["Models:Tts:Kokoro:NumThreads"], 6),
            }
        };
    }

    private static JsonObject BuildRoot(AppSettingsSnapshot settings)
    {
        var root = new JsonObject();
        PatchRoot(root, settings);
        return root;
    }

    private static void PatchRoot(JsonObject root, AppSettingsSnapshot settings)
    {
        var engines = settings.Engines ?? new AppEngineSettings();
        var llmSettings = engines.Llm ?? new LlmEngineSettings();
        var hardwareSettings = settings.Hardware ?? new AppHardwareSettings();
        var serviceSettings = settings.Services ?? new AppServiceSettings();
        var defaultsSettings = settings.Defaults ?? new ServerDefaults();

        var models = GetOrAddObject(root, "Models");
        models["BasePath"] = engines.BasePath ?? "../models";
        var llm = GetOrAddObject(models, "Llm");
        llm["FileName"] = llmSettings.FileName ?? string.Empty;
        llm["ContextSize"] = llmSettings.ContextSize ?? 4096;
        llm["BatchSize"] = llmSettings.BatchSize ?? 512;
        llm["GpuLayerCount"] = llmSettings.GpuLayerCount ?? 99;
        llm["Threads"] = llmSettings.Threads ?? 4;
        llm["NativeLibDir"] = llmSettings.NativeLibDir ?? "llamacpp";

        var stt = GetOrAddObject(models, "Stt");
        stt["Provider"] = engines.SttProvider ?? "cpu";
        var parakeet = GetOrAddObject(stt, "Parakeet");
        parakeet["Provider"] = engines.SttProvider ?? "cpu";
        parakeet["NumThreads"] = engines.SttThreads ?? 2;

        var tts = GetOrAddObject(models, "Tts");
        tts["Provider"] = engines.TtsProvider ?? "cpu";

        var qwenSettings = engines.Qwen ?? new QwenTtsSettings();
        var qwen = GetOrAddObject(tts, "Qwen");
        qwen["Mode"] = qwenSettings.Mode ?? "presets";
        qwen["Variant"] = qwenSettings.Variant ?? "0.6b";
        qwen["Device"] = qwenSettings.Device ?? "cuda";
        qwen["Speaker"] = qwenSettings.Speaker ?? "ryan";
        qwen["ModelDir"] = qwenSettings.ModelDir ?? string.Empty;
        qwen["Effects"] = qwenSettings.Effects ?? "auto";
        qwen["ReferencesDir"] = qwenSettings.ReferencesDir ?? string.Empty;
        qwen["VoiceBoxDir"] = qwenSettings.VoiceBoxDir ?? string.Empty;
        var supertonic = GetOrAddObject(tts, "Supertonic");
        supertonic["NumThreads"] = engines.TtsThreads ?? 6;
        var kokoro = GetOrAddObject(tts, "Kokoro");
        kokoro["NumThreads"] = engines.TtsThreads ?? 6;

        var hardware = GetOrAddObject(root, "Hardware");
        hardware["Device"] = hardwareSettings.Device ?? "auto";
        hardware["CudaDeviceId"] = hardwareSettings.CudaDeviceId ?? 0;
        hardware["VramHeadroomMb"] = hardwareSettings.VramHeadroomMb ?? 512;
        hardware["ProbeCuda"] = hardwareSettings.ProbeCuda ?? true;
        // ForceCpuOnly is not stored: it is derived from Device (cpu => true, cuda => false,
        // auto => the value of the shipped configuration) so it can never go out of sync.

        var services = GetOrAddObject(root, "Services");
        services["llm"] = ServiceNode(serviceSettings.Llm);
        services["stt"] = ServiceNode(serviceSettings.Stt);
        services["tts"] = ServiceNode(serviceSettings.Tts);

        var defaults = GetOrAddObject(root, "Defaults");
        defaults["TtsVoice"] = defaultsSettings.TtsVoice;
        defaults["TtsLanguage"] = defaultsSettings.TtsLanguage;
        defaults["TtsSpeed"] = defaultsSettings.TtsSpeed;
        defaults["SttLanguage"] = defaultsSettings.SttLanguage;
        defaults["ChatMaxTokens"] = defaultsSettings.ChatMaxTokens;
        defaults["SystemPrompt"] = defaultsSettings.SystemPrompt;
    }

    private static JsonObject ServiceNode(string? startup) => new() { ["Startup"] = startup ?? "auto" };

    private static JsonObject GetOrAddObject(JsonObject root, params string[] path)
    {
        var current = root;
        foreach (var part in path)
        {
            if (current[part] is not JsonObject child)
            {
                child = new JsonObject();
                current[part] = child;
            }
            current = child;
        }
        return current;
    }

    private void SetString(JsonObject root, string configurationKey, params string[] path)
    {
        var value = GetNode(root, path);
        if (value == null) return;
        _config[configurationKey] = value is JsonValue jsonValue && jsonValue.TryGetValue<string>(out var text)
            ? text
            : value.ToJsonString();
    }

    private static JsonNode? GetNode(JsonObject root, params string[] path)
    {
        JsonNode? current = root;
        foreach (var part in path)
        {
            if (current is not JsonObject obj || obj[part] is not JsonNode child) return null;
            current = child;
        }
        return current;
    }

    private static AppSettingsSnapshot Merge(AppSettingsSnapshot current, AppSettingsSnapshot request)
    {
        var currentHardware = current.Hardware ?? new AppHardwareSettings();
        var currentServices = current.Services ?? new AppServiceSettings();
        var currentEngines = current.Engines ?? new AppEngineSettings();
        var currentLlm = currentEngines.Llm ?? new LlmEngineSettings();
        var requestHardware = request.Hardware;
        var requestServices = request.Services;
        var requestEngines = request.Engines;
        var requestLlm = requestEngines?.Llm;

        return new AppSettingsSnapshot
        {
            Defaults = MergeDefaults(current.Defaults, request.Defaults),
            Hardware = new AppHardwareSettings
            {
                Device = Pick(requestHardware?.Device, currentHardware.Device),
                CudaDeviceId = requestHardware?.CudaDeviceId ?? currentHardware.CudaDeviceId,
                VramHeadroomMb = requestHardware?.VramHeadroomMb ?? currentHardware.VramHeadroomMb,
                ProbeCuda = requestHardware?.ProbeCuda ?? currentHardware.ProbeCuda,
            },
            Services = new AppServiceSettings
            {
                Llm = Pick(requestServices?.Llm, currentServices.Llm),
                Stt = Pick(requestServices?.Stt, currentServices.Stt),
                Tts = Pick(requestServices?.Tts, currentServices.Tts),
            },
            Engines = new AppEngineSettings
            {
                BasePath = Pick(requestEngines?.BasePath, currentEngines.BasePath),
                SttProvider = Pick(requestEngines?.SttProvider, currentEngines.SttProvider),
                SttThreads = requestEngines?.SttThreads ?? currentEngines.SttThreads,
                TtsProvider = Pick(requestEngines?.TtsProvider, currentEngines.TtsProvider),
                TtsThreads = requestEngines?.TtsThreads ?? currentEngines.TtsThreads,
                Qwen = new QwenTtsSettings
                {
                    Mode = Pick(requestEngines?.Qwen?.Mode, currentEngines.Qwen?.Mode),
                    Variant = Pick(requestEngines?.Qwen?.Variant, currentEngines.Qwen?.Variant),
                    Device = Pick(requestEngines?.Qwen?.Device, currentEngines.Qwen?.Device),
                    Speaker = Pick(requestEngines?.Qwen?.Speaker, currentEngines.Qwen?.Speaker),
                    ModelDir = Pick(requestEngines?.Qwen?.ModelDir, currentEngines.Qwen?.ModelDir) ?? string.Empty,
                    Effects = Pick(requestEngines?.Qwen?.Effects, currentEngines.Qwen?.Effects) ?? "auto",
                    ReferencesDir = Pick(requestEngines?.Qwen?.ReferencesDir, currentEngines.Qwen?.ReferencesDir) ?? string.Empty,
                    VoiceBoxDir = Pick(requestEngines?.Qwen?.VoiceBoxDir, currentEngines.Qwen?.VoiceBoxDir) ?? string.Empty,
                },
                Llm = new LlmEngineSettings
                {
                    FileName = Pick(requestLlm?.FileName, currentLlm.FileName),
                    ContextSize = requestLlm?.ContextSize ?? currentLlm.ContextSize,
                    BatchSize = requestLlm?.BatchSize ?? currentLlm.BatchSize,
                    GpuLayerCount = requestLlm?.GpuLayerCount ?? currentLlm.GpuLayerCount,
                    Threads = requestLlm?.Threads ?? currentLlm.Threads,
                    NativeLibDir = Pick(requestLlm?.NativeLibDir, currentLlm.NativeLibDir),
                },
            },
        };
    }

    private static string? Pick(string? requested, string? current) =>
        string.IsNullOrWhiteSpace(requested) ? current : requested;

    /// <summary>
    /// Merges the defaults field by field: an empty string, a zero or a null means
    /// "not sent", so a partial update keeps the current value instead of resetting it.
    /// </summary>
    private static ServerDefaults MergeDefaults(ServerDefaults? current, ServerDefaults? request)
    {
        var c = current ?? new ServerDefaults();
        var r = request ?? new ServerDefaults();
        return new ServerDefaults
        {
            TtsVoice = string.IsNullOrWhiteSpace(r.TtsVoice) ? c.TtsVoice : r.TtsVoice,
            TtsLanguage = string.IsNullOrWhiteSpace(r.TtsLanguage) ? c.TtsLanguage : r.TtsLanguage,
            TtsSpeed = r.TtsSpeed <= 0 ? c.TtsSpeed : r.TtsSpeed,
            SttLanguage = string.IsNullOrWhiteSpace(r.SttLanguage) ? c.SttLanguage : r.SttLanguage,
            ChatMaxTokens = r.ChatMaxTokens <= 0 ? c.ChatMaxTokens : r.ChatMaxTokens,
            SystemPrompt = r.SystemPrompt ?? c.SystemPrompt,
        };
    }

    private static AppSettingsSnapshot Normalize(AppSettingsSnapshot source)
    {
        source ??= new AppSettingsSnapshot();
        var hardware = source.Hardware ?? new AppHardwareSettings();
        var engines = source.Engines ?? new AppEngineSettings();

        var device = (hardware.Device ?? "auto").Trim().ToLowerInvariant();
        if (device is not ("auto" or "cpu" or "cuda"))
            throw new ArgumentException("The device must be auto, cpu or cuda.");

        var sttProvider = (engines.SttProvider ?? "cpu").Trim().ToLowerInvariant();
        if (sttProvider is not ("cpu" or "cuda" or "lfm3"))
            throw new ArgumentException("The STT provider must be cpu, cuda or lfm3.");

        var ttsProvider = (engines.TtsProvider ?? "cpu").Trim().ToLowerInvariant();
        if (ttsProvider is not ("cpu" or "cuda" or "qwen" or "lfm3"))
            throw new ArgumentException("The TTS provider must be cpu, cuda, qwen or lfm3.");

        var qwenMode = (engines.Qwen?.Mode ?? "presets").Trim().ToLowerInvariant();
        if (qwenMode is not ("presets" or "clone" or "both")) qwenMode = "presets";
        var qwenVariant = (engines.Qwen?.Variant ?? "0.6b").Trim().ToLowerInvariant().Replace('-', '_') switch
        {
            "1.7b" or "17b" => "1.7b",
            "0.6b_int4" or "06b_int4" or "int4" => "0.6b_int4",
            _ => "0.6b",
        };
        var qwenDevice = string.Equals(engines.Qwen?.Device, "cpu", StringComparison.OrdinalIgnoreCase) ? "cpu" : "cuda";
        var qwenSpeaker = string.IsNullOrWhiteSpace(engines.Qwen?.Speaker) ? "ryan" : engines.Qwen!.Speaker!.Trim();
        var qwenEffects = (engines.Qwen?.Effects ?? "auto").Trim().ToLowerInvariant();
        if (qwenEffects is not ("auto" or "none" or "deep" or "radio" or "robotic" or "echo")) qwenEffects = "auto";

        var basePath = (engines.BasePath ?? "../models").Trim();
        if (basePath.Length == 0) throw new ArgumentException("The models folder cannot be empty.");

        var llm = engines.Llm ?? new LlmEngineSettings();
        return new AppSettingsSnapshot
        {
            Defaults = NormalizeDefaults(source.Defaults ?? new ServerDefaults()),
            Hardware = new AppHardwareSettings
            {
                Device = device,
                CudaDeviceId = Math.Clamp(hardware.CudaDeviceId ?? 0, 0, 15),
                VramHeadroomMb = Math.Clamp(hardware.VramHeadroomMb ?? 512, 0, 32768),
                ProbeCuda = hardware.ProbeCuda ?? true,
            },
            Services = new AppServiceSettings
            {
                Llm = NormalizeStartup(source.Services?.Llm),
                Stt = NormalizeStartup(source.Services?.Stt),
                Tts = NormalizeStartup(source.Services?.Tts),
            },
            Engines = new AppEngineSettings
            {
                BasePath = basePath,
                SttProvider = sttProvider,
                SttThreads = Math.Clamp(engines.SttThreads ?? 2, 1, 512),
                TtsProvider = ttsProvider,
                Qwen = new QwenTtsSettings
                {
                    Mode = qwenMode,
                    Variant = qwenVariant,
                    Device = qwenDevice,
                    Speaker = qwenSpeaker,
                    Effects = qwenEffects,
                    ModelDir = (engines.Qwen?.ModelDir ?? string.Empty).Trim(),
                    ReferencesDir = (engines.Qwen?.ReferencesDir ?? string.Empty).Trim(),
                    VoiceBoxDir = (engines.Qwen?.VoiceBoxDir ?? string.Empty).Trim(),
                },
                TtsThreads = Math.Clamp(engines.TtsThreads ?? 6, 1, 512),
                Llm = new LlmEngineSettings
                {
                    FileName = NormalizeLlmFileName(llm.FileName),
                    ContextSize = Math.Clamp(llm.ContextSize ?? 4096, 512, 131072),
                    BatchSize = Math.Clamp(llm.BatchSize ?? 512, 1, 8192),
                    GpuLayerCount = Math.Clamp(llm.GpuLayerCount ?? 99, 0, 999),
                    Threads = Math.Clamp(llm.Threads ?? 4, 1, 512),
                    NativeLibDir = string.IsNullOrWhiteSpace(llm.NativeLibDir) ? "llamacpp" : llm.NativeLibDir.Trim(),
                }
            }
        };
    }

    private static ServerDefaults NormalizeDefaults(ServerDefaults source)
    {
        return new ServerDefaults
        {
            TtsVoice = DefaultsService.NormalizeVoice(source.TtsVoice),
            TtsLanguage = DefaultsService.NormalizeLanguage(source.TtsLanguage, DefaultsService.TtsLanguages, "it"),
            TtsSpeed = Math.Clamp(source.TtsSpeed <= 0 ? 1.0f : source.TtsSpeed, 0.1f, 5.0f),
            SttLanguage = DefaultsService.NormalizeLanguage(source.SttLanguage, DefaultsService.SttLanguages, "auto"),
            ChatMaxTokens = Math.Clamp(source.ChatMaxTokens <= 0 ? 256 : source.ChatMaxTokens, 16, 4096),
            SystemPrompt = DefaultsService.NormalizeSystemPrompt(source.SystemPrompt),
        };
    }

    private static string NormalizeStartup(string? value)
    {
        var startup = (value ?? "auto").Trim().ToLowerInvariant();
        if (startup is not ("auto" or "manual" or "disabled"))
            throw new ArgumentException("The startup type must be auto, manual or disabled.");
        return startup;
    }

    private static string NormalizeLlmFileName(string? value)
    {
        var fileName = (value ?? "").Trim().Replace('\\', '/');
        if (fileName.Length == 0) throw new ArgumentException("The LLM model file is required.");
        if (!fileName.EndsWith(".gguf", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("The LLM model must be a GGUF file.");
        if (fileName.StartsWith('/') || fileName.Contains("..", StringComparison.Ordinal))
            throw new ArgumentException("The LLM model path is not valid.");
        if (!fileName.StartsWith("llm/", StringComparison.OrdinalIgnoreCase)) fileName = "llm/" + fileName;
        if (!string.Equals(Path.GetFileName(fileName), fileName[(fileName.IndexOf('/') + 1)..], StringComparison.Ordinal))
            throw new ArgumentException("The LLM model must be inside the llm folder.");
        return fileName;
    }

    private static int ReadInt(string? value, int fallback) =>
        int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) ? parsed : fallback;

    private static float ReadFloat(string? value, float fallback) =>
        float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) ? parsed : fallback;
}
