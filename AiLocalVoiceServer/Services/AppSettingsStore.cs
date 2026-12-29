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
    /// <summary>Names used before the rebrand: still read, then migrated to the new ones.</summary>
    private const string LegacyFolderName = "AiLocalServer";
    private const string LegacyLowerFolderName = "ailocalserver";
    private const string LegacySettingsPathVariable = "AILOCALSERVER_SETTINGS_PATH";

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
        // The old variable is still honoured: an installation configured before the
        // rebrand keeps working without touching the environment.
        var configured = Environment.GetEnvironmentVariable("AILOCALVOICESERVER_SETTINGS_PATH")
            ?? Environment.GetEnvironmentVariable(LegacySettingsPathVariable)
            ?? config["Settings:Path"];
        string path;
        string? legacyPath = null;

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
                legacyPath = Path.Combine(localAppData, LegacyFolderName, "settings.json");
            }
            else
            {
                var configHome = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
                if (string.IsNullOrWhiteSpace(configHome))
                    configHome = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config");
                path = Path.Combine(configHome, "ailocalvoiceserver", "settings.json");
                legacyPath = Path.Combine(configHome, LegacyLowerFolderName, "settings.json");
            }
        }

        var baseSettings = Path.GetFullPath(Path.Combine(env.ContentRootPath, "appsettings.json"));
        var fullPath = Path.GetFullPath(path);
        if (string.Equals(fullPath, baseSettings, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("The local settings file cannot be the shipped appsettings.json file.");

        if (legacyPath is not null)
        {
            var fullLegacy = Path.GetFullPath(legacyPath);
            if (!string.Equals(fullLegacy, fullPath, StringComparison.OrdinalIgnoreCase))
                TryMigrateLegacySettings(fullPath, fullLegacy);
        }

        return fullPath;
    }

    /// <summary>
    /// Copies the settings file written before the rebrand to the new location, so the
    /// models, the selected device and the startup modes survive the rename. The legacy
    /// file is left untouched: it is only read once.
    /// </summary>
    private static void TryMigrateLegacySettings(string path, string legacyPath)
    {
        try
        {
            if (File.Exists(path) || !File.Exists(legacyPath)) return;
            var directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrWhiteSpace(directory)) Directory.CreateDirectory(directory);
            File.Copy(legacyPath, path, overwrite: false);
        }
        catch
        {
            // A migration failure is not fatal: the defaults are used instead.
        }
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
        SetString(root, "Models:Llm:Provider", "Models", "Llm", "Provider");
        SetString(root, "Models:Omni:Model", "Models", "Omni", "Model");
        SetString(root, "Models:Omni:Mmproj", "Models", "Omni", "Mmproj");
        SetString(root, "Models:Omni:ContextSize", "Models", "Omni", "ContextSize");
        SetString(root, "Models:Omni:NGpuLayers", "Models", "Omni", "NGpuLayers");
        SetString(root, "Models:Omni:Threads", "Models", "Omni", "Threads");
        SetString(root, "Models:Omni:Voice", "Models", "Omni", "Voice");
        SetString(root, "Models:Omni:Language", "Models", "Omni", "Language");
        SetString(root, "Models:Omni:ForceLanguage", "Models", "Omni", "ForceLanguage");
        SetString(root, "Models:Omni:ForceVoice", "Models", "Omni", "ForceVoice");
        SetString(root, "Models:Omni:Temperature", "Models", "Omni", "Temperature");
        SetString(root, "Models:Omni:AudioTemperature", "Models", "Omni", "AudioTemperature");
        SetString(root, "Models:Omni:AudioRepeatPenalty", "Models", "Omni", "AudioRepeatPenalty");
        SetString(root, "Models:Omni:SystemPrompt", "Models", "Omni", "SystemPrompt");
        SetString(root, "Models:Omni:LlamaDir", "Models", "Omni", "LlamaDir");
        SetString(root, "Models:Omni:TtsMaxChars", "Models", "Omni", "TtsMaxChars");
        SetString(root, "Models:Omni:TtsGapMs", "Models", "Omni", "TtsGapMs");
        SetString(root, "Models:Tts:Lfm3:MaxChars", "Models", "Tts", "Lfm3", "MaxChars");
        SetString(root, "Models:Tts:Lfm3:GapMs", "Models", "Tts", "Lfm3", "GapMs");
        SetString(root, "Ui:Language", "Ui", "Language");
        SetString(root, "Ui:TrayEnabled", "Ui", "TrayEnabled");
        SetString(root, "Ui:MinimizeToTray", "Ui", "MinimizeToTray");
        SetString(root, "Ui:CloseToTray", "Ui", "CloseToTray");
        SetString(root, "Ui:ConfirmClose", "Ui", "ConfirmClose");
        SetString(root, "Models:Stt:Provider", "Models", "Stt", "Provider");
        SetString(root, "Models:Stt:Parakeet:Provider", "Models", "Stt", "Parakeet", "Provider");
        SetString(root, "Models:Stt:Parakeet:NumThreads", "Models", "Stt", "Parakeet", "NumThreads");
        SetString(root, "Models:Stt:Lfm3:Model", "Models", "Stt", "Lfm3", "Model");
        SetString(root, "Models:Stt:Lfm3:Mmproj", "Models", "Stt", "Lfm3", "Mmproj");
        SetString(root, "Models:Stt:Lfm3:Port", "Models", "Stt", "Lfm3", "Port");
        SetString(root, "Models:Stt:Lfm3:NGpuLayers", "Models", "Stt", "Lfm3", "NGpuLayers");
        SetString(root, "Models:Stt:Lfm3:Threads", "Models", "Stt", "Lfm3", "Threads");
        SetString(root, "Models:Stt:Lfm3:LlamaDir", "Models", "Stt", "Lfm3", "LlamaDir");
        SetString(root, "Models:Tts:Provider", "Models", "Tts", "Provider");
        SetString(root, "Models:Tts:Supertonic:NumThreads", "Models", "Tts", "Supertonic", "NumThreads");
        SetString(root, "Models:Tts:Kokoro:NumThreads", "Models", "Tts", "Kokoro", "NumThreads");
        SetString(root, "Models:Tts:Lfm3:Model", "Models", "Tts", "Lfm3", "Model");
        SetString(root, "Models:Tts:Lfm3:Mmproj", "Models", "Tts", "Lfm3", "Mmproj");
        SetString(root, "Models:Tts:Lfm3:Voice", "Models", "Tts", "Lfm3", "Voice");
        SetString(root, "Models:Tts:Lfm3:SpeakerFile", "Models", "Tts", "Lfm3", "SpeakerFile");
        SetString(root, "Models:Tts:Lfm3:NGpuLayers", "Models", "Tts", "Lfm3", "NGpuLayers");
        SetString(root, "Models:Tts:Lfm3:Threads", "Models", "Tts", "Lfm3", "Threads");
        SetString(root, "Models:Tts:Lfm3:LlamaDir", "Models", "Tts", "Lfm3", "LlamaDir");
        SetString(root, "Models:Tts:VoxCpm2:Model", "Models", "Tts", "VoxCpm2", "Model");
        SetString(root, "Models:Tts:VoxCpm2:Mmproj", "Models", "Tts", "VoxCpm2", "Mmproj");
        SetString(root, "Models:Tts:VoxCpm2:Port", "Models", "Tts", "VoxCpm2", "Port");
        SetString(root, "Models:Tts:VoxCpm2:NGpuLayers", "Models", "Tts", "VoxCpm2", "NGpuLayers");
        SetString(root, "Models:Tts:VoxCpm2:Threads", "Models", "Tts", "VoxCpm2", "Threads");
        SetString(root, "Models:Tts:VoxCpm2:FlowSteps", "Models", "Tts", "VoxCpm2", "FlowSteps");
        SetString(root, "Models:Tts:VoxCpm2:CfgScale", "Models", "Tts", "VoxCpm2", "CfgScale");
        SetString(root, "Models:Tts:VoxCpm2:Temperature", "Models", "Tts", "VoxCpm2", "Temperature");
        SetString(root, "Models:Tts:VoxCpm2:Voice", "Models", "Tts", "VoxCpm2", "Voice");
        SetString(root, "Models:Tts:VoxCpm2:MaxChars", "Models", "Tts", "VoxCpm2", "MaxChars");
        SetString(root, "Models:Tts:VoxCpm2:CrossfadeMs", "Models", "Tts", "VoxCpm2", "CrossfadeMs");
        SetString(root, "Models:Tts:VoxCpm2:Effects", "Models", "Tts", "VoxCpm2", "Effects");
        SetString(root, "Models:Tts:VoxCpm2:LlamaDir", "Models", "Tts", "VoxCpm2", "LlamaDir");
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
                    Provider = _config["Models:Llm:Provider"] ?? "text",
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
                Lfm3 = new Lfm3TtsSettings
                {
                    Voice = _config["Models:Tts:Lfm3:Voice"] ?? "female",
                    Model = _config["Models:Tts:Lfm3:Model"] ?? string.Empty,
                    Mmproj = _config["Models:Tts:Lfm3:Mmproj"] ?? string.Empty,
                    SpeakerFile = _config["Models:Tts:Lfm3:SpeakerFile"] ?? string.Empty,
                    NGpuLayers = ReadInt(_config["Models:Tts:Lfm3:NGpuLayers"], 99),
                    Threads = ReadInt(_config["Models:Tts:Lfm3:Threads"], 4),
                    LlamaDir = _config["Models:Tts:Lfm3:LlamaDir"] ?? string.Empty,
                    MaxChars = ReadInt(_config["Models:Tts:Lfm3:MaxChars"], 200),
                    GapMs = ReadInt(_config["Models:Tts:Lfm3:GapMs"], 120),
                },
                VoxCpm2 = new VoxCpm2TtsSettings
                {
                    Model = _config["Models:Tts:VoxCpm2:Model"] ?? string.Empty,
                    Mmproj = _config["Models:Tts:VoxCpm2:Mmproj"] ?? string.Empty,
                    Port = ReadInt(_config["Models:Tts:VoxCpm2:Port"], 18085),
                    NGpuLayers = ReadInt(_config["Models:Tts:VoxCpm2:NGpuLayers"], 99),
                    Threads = ReadInt(_config["Models:Tts:VoxCpm2:Threads"], 6),
                    FlowSteps = ReadInt(_config["Models:Tts:VoxCpm2:FlowSteps"], 10),
                    CfgScale = ReadFloat(_config["Models:Tts:VoxCpm2:CfgScale"], 2.0f),
                    Temperature = ReadFloat(_config["Models:Tts:VoxCpm2:Temperature"], 1.0f),
                    Voice = _config["Models:Tts:VoxCpm2:Voice"] ?? "design:radio_m",
                    MaxChars = ReadInt(_config["Models:Tts:VoxCpm2:MaxChars"], 180),
                    CrossfadeMs = ReadInt(_config["Models:Tts:VoxCpm2:CrossfadeMs"], 15),
                    Effects = _config["Models:Tts:VoxCpm2:Effects"] ?? "none",
                    LlamaDir = _config["Models:Tts:VoxCpm2:LlamaDir"] ?? string.Empty,
                },
                SttLfm3 = new Lfm3SttSettings
                {
                    Model = _config["Models:Stt:Lfm3:Model"] ?? string.Empty,
                    Mmproj = _config["Models:Stt:Lfm3:Mmproj"] ?? string.Empty,
                    Port = ReadInt(_config["Models:Stt:Lfm3:Port"], 17610),
                    NGpuLayers = ReadInt(_config["Models:Stt:Lfm3:NGpuLayers"] ?? _config["Models:Stt:Lfm3:GpuLayers"], 0),
                    Threads = ReadInt(_config["Models:Stt:Lfm3:Threads"], 4),
                    LlamaDir = _config["Models:Stt:Lfm3:LlamaDir"] ?? string.Empty,
                },
                Omni = new OmniEngineSettings
                {
                    Model = _config["Models:Omni:Model"] ?? "llm/LFM3-Omni-2B-Q4_0.gguf",
                    Mmproj = _config["Models:Omni:Mmproj"] ?? "llm/mmproj-LFM3-Omni-2B-Q4_0.gguf",
                    ContextSize = ReadInt(_config["Models:Omni:ContextSize"], 16384),
                    NGpuLayers = ReadInt(_config["Models:Omni:NGpuLayers"], 99),
                    Threads = ReadInt(_config["Models:Omni:Threads"], 4),
                    Voice = _config["Models:Omni:Voice"] ?? "female",
                    Language = _config["Models:Omni:Language"] ?? "it",
                    ForceLanguage = ReadBool(_config["Models:Omni:ForceLanguage"], false),
                    ForceVoice = ReadBool(_config["Models:Omni:ForceVoice"], true),
                    Temperature = ReadFloat(_config["Models:Omni:Temperature"], 0f),
                    AudioTemperature = ReadFloat(_config["Models:Omni:AudioTemperature"], 0.4f),
                    AudioRepeatPenalty = ReadFloat(_config["Models:Omni:AudioRepeatPenalty"], 1.2f),
                    SystemPrompt = _config["Models:Omni:SystemPrompt"] ?? string.Empty,
                    LlamaDir = _config["Models:Omni:LlamaDir"] ?? string.Empty,
                    TtsMaxChars = ReadInt(_config["Models:Omni:TtsMaxChars"], 200),
                    TtsGapMs = ReadInt(_config["Models:Omni:TtsGapMs"], 120),
                },
            },
            Ui = new UiSettings
            {
                Language = _config["Ui:Language"] ?? "it",
                TrayEnabled = ReadBool(_config["Ui:TrayEnabled"], true),
                MinimizeToTray = ReadBool(_config["Ui:MinimizeToTray"], true),
                CloseToTray = ReadBool(_config["Ui:CloseToTray"], true),
                ConfirmClose = ReadBool(_config["Ui:ConfirmClose"], true),
            },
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
        llm["Provider"] = llmSettings.Provider ?? "text";

        var omniSettings = engines.Omni ?? new OmniEngineSettings();
        var omni = GetOrAddObject(models, "Omni");
        omni["Model"] = omniSettings.Model ?? "llm/LFM3-Omni-2B-Q4_0.gguf";
        omni["Mmproj"] = omniSettings.Mmproj ?? "llm/mmproj-LFM3-Omni-2B-Q4_0.gguf";
        omni["ContextSize"] = omniSettings.ContextSize ?? 16384;
        omni["NGpuLayers"] = omniSettings.NGpuLayers ?? 99;
        omni["Threads"] = omniSettings.Threads ?? 4;
        omni["Voice"] = omniSettings.Voice ?? "female";
        omni["Language"] = omniSettings.Language ?? "it";
        omni["ForceLanguage"] = omniSettings.ForceLanguage ?? false;
        omni["ForceVoice"] = omniSettings.ForceVoice ?? true;
        omni["Temperature"] = omniSettings.Temperature ?? 0f;
        omni["AudioTemperature"] = omniSettings.AudioTemperature ?? 0.4f;
        omni["AudioRepeatPenalty"] = omniSettings.AudioRepeatPenalty ?? 1.2f;
        omni["SystemPrompt"] = omniSettings.SystemPrompt ?? string.Empty;
        omni["LlamaDir"] = omniSettings.LlamaDir ?? string.Empty;
        omni["TtsMaxChars"] = omniSettings.TtsMaxChars ?? 200;
        omni["TtsGapMs"] = omniSettings.TtsGapMs ?? 120;

        var stt = GetOrAddObject(models, "Stt");
        var sttProvider = engines.SttProvider ?? "cpu";
        stt["Provider"] = sttProvider;
        var parakeet = GetOrAddObject(stt, "Parakeet");
        // Parakeet only understands cpu/cuda: lfm3 is a different engine (Models:Stt:Provider).
        parakeet["Provider"] = sttProvider is "cuda" ? "cuda" : "cpu";
        parakeet["NumThreads"] = engines.SttThreads ?? 2;

        var sttLfm3Settings = engines.SttLfm3 ?? new Lfm3SttSettings();
        var sttLfm3 = GetOrAddObject(stt, "Lfm3");
        sttLfm3["Model"] = sttLfm3Settings.Model ?? string.Empty;
        sttLfm3["Mmproj"] = sttLfm3Settings.Mmproj ?? string.Empty;
        sttLfm3["Port"] = sttLfm3Settings.Port ?? 17610;
        sttLfm3["NGpuLayers"] = sttLfm3Settings.NGpuLayers ?? 0;
        sttLfm3["Threads"] = sttLfm3Settings.Threads ?? 4;
        sttLfm3["LlamaDir"] = sttLfm3Settings.LlamaDir ?? string.Empty;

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

        var lfm3Settings = engines.Lfm3 ?? new Lfm3TtsSettings();
        var lfm3 = GetOrAddObject(tts, "Lfm3");
        lfm3["Model"] = lfm3Settings.Model ?? string.Empty;
        lfm3["Mmproj"] = lfm3Settings.Mmproj ?? string.Empty;
        lfm3["Voice"] = lfm3Settings.Voice ?? "female";
        lfm3["SpeakerFile"] = lfm3Settings.SpeakerFile ?? string.Empty;
        lfm3["NGpuLayers"] = lfm3Settings.NGpuLayers ?? 99;
        lfm3["Threads"] = lfm3Settings.Threads ?? 4;
        lfm3["LlamaDir"] = lfm3Settings.LlamaDir ?? string.Empty;
        lfm3["MaxChars"] = lfm3Settings.MaxChars ?? 200;
        lfm3["GapMs"] = lfm3Settings.GapMs ?? 120;

        var voxSettings = engines.VoxCpm2 ?? new VoxCpm2TtsSettings();
        var vox = GetOrAddObject(tts, "VoxCpm2");
        vox["Model"] = voxSettings.Model ?? string.Empty;
        vox["Mmproj"] = voxSettings.Mmproj ?? string.Empty;
        vox["Port"] = voxSettings.Port ?? 18085;
        vox["NGpuLayers"] = voxSettings.NGpuLayers ?? 99;
        vox["Threads"] = voxSettings.Threads ?? 6;
        vox["FlowSteps"] = voxSettings.FlowSteps ?? 10;
        vox["CfgScale"] = voxSettings.CfgScale ?? 2.0f;
        vox["Temperature"] = voxSettings.Temperature ?? 1.0f;
        vox["Voice"] = voxSettings.Voice ?? "design:radio_m";
        vox["MaxChars"] = voxSettings.MaxChars ?? 180;
        vox["CrossfadeMs"] = voxSettings.CrossfadeMs ?? 15;
        vox["Effects"] = voxSettings.Effects ?? "none";
        vox["LlamaDir"] = voxSettings.LlamaDir ?? string.Empty;

        var ui = GetOrAddObject(root, "Ui");
        ui["Language"] = settings.Ui?.Language ?? "it";
        ui["TrayEnabled"] = settings.Ui?.TrayEnabled ?? true;
        ui["MinimizeToTray"] = settings.Ui?.MinimizeToTray ?? true;
        ui["CloseToTray"] = settings.Ui?.CloseToTray ?? true;
        ui["ConfirmClose"] = settings.Ui?.ConfirmClose ?? true;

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
        var requestUi = request.Ui;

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
                    ModelDir = PickAllowEmpty(requestEngines?.Qwen?.ModelDir, currentEngines.Qwen?.ModelDir) ?? string.Empty,
                    Effects = Pick(requestEngines?.Qwen?.Effects, currentEngines.Qwen?.Effects) ?? "auto",
                    ReferencesDir = PickAllowEmpty(requestEngines?.Qwen?.ReferencesDir, currentEngines.Qwen?.ReferencesDir) ?? string.Empty,
                    VoiceBoxDir = PickAllowEmpty(requestEngines?.Qwen?.VoiceBoxDir, currentEngines.Qwen?.VoiceBoxDir) ?? string.Empty,
                },
                Lfm3 = new Lfm3TtsSettings
                {
                    Voice = Pick(requestEngines?.Lfm3?.Voice, currentEngines.Lfm3?.Voice),
                    Model = Pick(requestEngines?.Lfm3?.Model, currentEngines.Lfm3?.Model) ?? string.Empty,
                    Mmproj = Pick(requestEngines?.Lfm3?.Mmproj, currentEngines.Lfm3?.Mmproj) ?? string.Empty,
                    SpeakerFile = PickAllowEmpty(requestEngines?.Lfm3?.SpeakerFile, currentEngines.Lfm3?.SpeakerFile) ??
                        string.Empty,
                    NGpuLayers = requestEngines?.Lfm3?.NGpuLayers ?? currentEngines.Lfm3?.NGpuLayers,
                    Threads = requestEngines?.Lfm3?.Threads ?? currentEngines.Lfm3?.Threads,
                    LlamaDir = PickAllowEmpty(requestEngines?.Lfm3?.LlamaDir, currentEngines.Lfm3?.LlamaDir) ?? string.Empty,
                    MaxChars = requestEngines?.Lfm3?.MaxChars ?? currentEngines.Lfm3?.MaxChars,
                    GapMs = requestEngines?.Lfm3?.GapMs ?? currentEngines.Lfm3?.GapMs,
                },
                VoxCpm2 = new VoxCpm2TtsSettings
                {
                    Model = PickAllowEmpty(requestEngines?.VoxCpm2?.Model, currentEngines.VoxCpm2?.Model) ?? string.Empty,
                    Mmproj = PickAllowEmpty(requestEngines?.VoxCpm2?.Mmproj, currentEngines.VoxCpm2?.Mmproj) ?? string.Empty,
                    Port = requestEngines?.VoxCpm2?.Port ?? currentEngines.VoxCpm2?.Port,
                    NGpuLayers = requestEngines?.VoxCpm2?.NGpuLayers ?? currentEngines.VoxCpm2?.NGpuLayers,
                    Threads = requestEngines?.VoxCpm2?.Threads ?? currentEngines.VoxCpm2?.Threads,
                    FlowSteps = requestEngines?.VoxCpm2?.FlowSteps ?? currentEngines.VoxCpm2?.FlowSteps,
                    CfgScale = requestEngines?.VoxCpm2?.CfgScale ?? currentEngines.VoxCpm2?.CfgScale,
                    Temperature = requestEngines?.VoxCpm2?.Temperature ?? currentEngines.VoxCpm2?.Temperature,
                    Voice = Pick(requestEngines?.VoxCpm2?.Voice, currentEngines.VoxCpm2?.Voice) ?? "design:radio_m",
                    MaxChars = requestEngines?.VoxCpm2?.MaxChars ?? currentEngines.VoxCpm2?.MaxChars,
                    CrossfadeMs = requestEngines?.VoxCpm2?.CrossfadeMs ?? currentEngines.VoxCpm2?.CrossfadeMs,
                    Effects = Pick(requestEngines?.VoxCpm2?.Effects, currentEngines.VoxCpm2?.Effects) ?? "none",
                    LlamaDir = PickAllowEmpty(requestEngines?.VoxCpm2?.LlamaDir, currentEngines.VoxCpm2?.LlamaDir) ?? string.Empty,
                },
                SttLfm3 = new Lfm3SttSettings
                {
                    Model = Pick(requestEngines?.SttLfm3?.Model, currentEngines.SttLfm3?.Model) ?? string.Empty,
                    Mmproj = Pick(requestEngines?.SttLfm3?.Mmproj, currentEngines.SttLfm3?.Mmproj) ?? string.Empty,
                    Port = requestEngines?.SttLfm3?.Port ?? currentEngines.SttLfm3?.Port,
                    NGpuLayers = requestEngines?.SttLfm3?.NGpuLayers ?? currentEngines.SttLfm3?.NGpuLayers,
                    Threads = requestEngines?.SttLfm3?.Threads ?? currentEngines.SttLfm3?.Threads,
                    LlamaDir = PickAllowEmpty(requestEngines?.SttLfm3?.LlamaDir, currentEngines.SttLfm3?.LlamaDir) ?? string.Empty,
                },
                Llm = new LlmEngineSettings
                {
                    FileName = Pick(requestLlm?.FileName, currentLlm.FileName),
                    ContextSize = requestLlm?.ContextSize ?? currentLlm.ContextSize,
                    BatchSize = requestLlm?.BatchSize ?? currentLlm.BatchSize,
                    GpuLayerCount = requestLlm?.GpuLayerCount ?? currentLlm.GpuLayerCount,
                    Threads = requestLlm?.Threads ?? currentLlm.Threads,
                    NativeLibDir = PickAllowEmpty(requestLlm?.NativeLibDir, currentLlm.NativeLibDir),
                    Provider = Pick(requestLlm?.Provider, currentLlm.Provider),
                },
                Omni = new OmniEngineSettings
                {
                    Model = Pick(requestEngines?.Omni?.Model, currentEngines.Omni?.Model) ?? string.Empty,
                    Mmproj = Pick(requestEngines?.Omni?.Mmproj, currentEngines.Omni?.Mmproj) ?? string.Empty,
                    ContextSize = requestEngines?.Omni?.ContextSize ?? currentEngines.Omni?.ContextSize,
                    NGpuLayers = requestEngines?.Omni?.NGpuLayers ?? currentEngines.Omni?.NGpuLayers,
                    Threads = requestEngines?.Omni?.Threads ?? currentEngines.Omni?.Threads,
                    Voice = Pick(requestEngines?.Omni?.Voice, currentEngines.Omni?.Voice),
                    Language = Pick(requestEngines?.Omni?.Language, currentEngines.Omni?.Language),
                    ForceLanguage = requestEngines?.Omni?.ForceLanguage ?? currentEngines.Omni?.ForceLanguage,
                    ForceVoice = requestEngines?.Omni?.ForceVoice ?? currentEngines.Omni?.ForceVoice,
                    Temperature = requestEngines?.Omni?.Temperature ?? currentEngines.Omni?.Temperature,
                    AudioTemperature = requestEngines?.Omni?.AudioTemperature ?? currentEngines.Omni?.AudioTemperature,
                    AudioRepeatPenalty = requestEngines?.Omni?.AudioRepeatPenalty ?? currentEngines.Omni?.AudioRepeatPenalty,
                    SystemPrompt = PickAllowEmpty(requestEngines?.Omni?.SystemPrompt, currentEngines.Omni?.SystemPrompt) ?? string.Empty,
                    LlamaDir = PickAllowEmpty(requestEngines?.Omni?.LlamaDir, currentEngines.Omni?.LlamaDir) ?? string.Empty,
                    TtsMaxChars = requestEngines?.Omni?.TtsMaxChars ?? currentEngines.Omni?.TtsMaxChars,
                    TtsGapMs = requestEngines?.Omni?.TtsGapMs ?? currentEngines.Omni?.TtsGapMs,
                },
            },
            Ui = new UiSettings
            {
                Language = Pick(requestUi?.Language, current.Ui?.Language),
                TrayEnabled = requestUi?.TrayEnabled ?? current.Ui?.TrayEnabled,
                MinimizeToTray = requestUi?.MinimizeToTray ?? current.Ui?.MinimizeToTray,
                CloseToTray = requestUi?.CloseToTray ?? current.Ui?.CloseToTray,
                ConfirmClose = requestUi?.ConfirmClose ?? current.Ui?.ConfirmClose,
            },
        };
    }

    private static string? Pick(string? requested, string? current) =>
        string.IsNullOrWhiteSpace(requested) ? current : requested;

    private static string? PickAllowEmpty(string? requested, string? current) =>
        requested is null ? current : requested;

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
        if (ttsProvider is not ("cpu" or "cuda" or "qwen" or "lfm3" or "voxcpm2"))
            throw new ArgumentException("The TTS provider must be cpu, cuda, qwen, lfm3 or voxcpm2.");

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
        if (basePath.Length >= 2 && basePath[0] == '"' && basePath[^1] == '"')
            basePath = basePath[1..^1].Trim();
        if (basePath.Length == 0) throw new ArgumentException("The models folder cannot be empty.");

        var llm = engines.Llm ?? new LlmEngineSettings();

        // LFM3-Audio: the two engines share the model files, so the paths are trimmed once.
        var lfm3 = engines.Lfm3 ?? new Lfm3TtsSettings();
        var lfm3Voice = string.Equals(lfm3.Voice, "male", StringComparison.OrdinalIgnoreCase) ? "male" : "female";
        var sttLfm3 = engines.SttLfm3 ?? new Lfm3SttSettings();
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
                Lfm3 = new Lfm3TtsSettings
                {
                    Voice = lfm3Voice,
                    Model = (lfm3.Model ?? string.Empty).Trim(),
                    Mmproj = (lfm3.Mmproj ?? string.Empty).Trim(),
                    SpeakerFile = (lfm3.SpeakerFile ?? string.Empty).Trim(),
                    NGpuLayers = Math.Clamp(lfm3.NGpuLayers ?? 99, 0, 999),
                    Threads = Math.Clamp(lfm3.Threads ?? 4, 1, 512),
                    LlamaDir = (lfm3.LlamaDir ?? string.Empty).Trim(),
                    MaxChars = Math.Clamp(lfm3.MaxChars ?? 200, 40, 2000),
                    GapMs = Math.Clamp(lfm3.GapMs ?? 120, 0, 2000),
                },
                VoxCpm2 = new VoxCpm2TtsSettings
                {
                    Model = (engines.VoxCpm2?.Model ?? string.Empty).Trim(),
                    Mmproj = (engines.VoxCpm2?.Mmproj ?? string.Empty).Trim(),
                    Port = Math.Clamp(engines.VoxCpm2?.Port ?? 18085, 1, 65535),
                    NGpuLayers = Math.Clamp(engines.VoxCpm2?.NGpuLayers ?? 99, 0, 999),
                    Threads = Math.Clamp(engines.VoxCpm2?.Threads ?? 6, 1, 512),
                    FlowSteps = Math.Clamp(engines.VoxCpm2?.FlowSteps ?? 10, 2, 32),
                    CfgScale = Math.Clamp(engines.VoxCpm2?.CfgScale ?? 2.0f, 0.5f, 10.0f),
                    Temperature = Math.Clamp(engines.VoxCpm2?.Temperature ?? 1.0f, 0.0f, 2.0f),
                    Voice = string.IsNullOrWhiteSpace(engines.VoxCpm2?.Voice) ? "design:radio_m" : engines.VoxCpm2!.Voice!.Trim(),
                    MaxChars = Math.Clamp(engines.VoxCpm2?.MaxChars ?? 180, 60, 1000),
                    CrossfadeMs = Math.Clamp(engines.VoxCpm2?.CrossfadeMs ?? 15, 0, 200),
                    Effects = VoiceEffects.Normalize(engines.VoxCpm2?.Effects),
                    LlamaDir = (engines.VoxCpm2?.LlamaDir ?? string.Empty).Trim(),
                },
                SttLfm3 = new Lfm3SttSettings
                {
                    Model = (sttLfm3.Model ?? string.Empty).Trim(),
                    Mmproj = (sttLfm3.Mmproj ?? string.Empty).Trim(),
                    Port = Math.Clamp(sttLfm3.Port ?? 17610, 1, 65535),
                    NGpuLayers = Math.Clamp(sttLfm3.NGpuLayers ?? 0, 0, 999),
                    Threads = Math.Clamp(sttLfm3.Threads ?? 4, 1, 512),
                    LlamaDir = (sttLfm3.LlamaDir ?? string.Empty).Trim(),
                },
                Llm = new LlmEngineSettings
                {
                    FileName = NormalizeLlmFileName(llm.FileName),
                    ContextSize = Math.Clamp(llm.ContextSize ?? 4096, 512, 131072),
                    BatchSize = Math.Clamp(llm.BatchSize ?? 512, 1, 8192),
                    GpuLayerCount = Math.Clamp(llm.GpuLayerCount ?? 99, 0, 999),
                    Threads = Math.Clamp(llm.Threads ?? 4, 1, 512),
                    NativeLibDir = string.IsNullOrWhiteSpace(llm.NativeLibDir) ? "llamacpp" : llm.NativeLibDir.Trim(),
                    Provider = string.Equals(llm.Provider, "omni", StringComparison.OrdinalIgnoreCase) ? "omni" : "text",
                },
                Omni = new OmniEngineSettings
                {
                    Model = string.IsNullOrWhiteSpace(engines.Omni?.Model)
                        ? "llm/LFM3-Omni-2B-Q4_0.gguf"
                        : engines.Omni!.Model!.Trim(),
                    Mmproj = string.IsNullOrWhiteSpace(engines.Omni?.Mmproj)
                        ? "llm/mmproj-LFM3-Omni-2B-Q4_0.gguf"
                        : engines.Omni!.Mmproj!.Trim(),
                    ContextSize = Math.Clamp(engines.Omni?.ContextSize ?? 16384, 2048, 262144),
                    NGpuLayers = Math.Clamp(engines.Omni?.NGpuLayers ?? 99, 0, 999),
                    Threads = Math.Clamp(engines.Omni?.Threads ?? 4, 1, 512),
                    Voice = string.Equals(engines.Omni?.Voice, "male", StringComparison.OrdinalIgnoreCase) ? "male" : "female",
                    Language = (engines.Omni?.Language ?? "it").Trim().ToLowerInvariant(),
                    ForceLanguage = engines.Omni?.ForceLanguage ?? false,
                    ForceVoice = engines.Omni?.ForceVoice ?? true,
                    Temperature = Math.Clamp(engines.Omni?.Temperature ?? 0f, 0f, 2f),
                    AudioTemperature = Math.Clamp(engines.Omni?.AudioTemperature ?? 0.4f, 0f, 2f),
                    AudioRepeatPenalty = Math.Clamp(engines.Omni?.AudioRepeatPenalty ?? 1.2f, 1f, 2f),
                    SystemPrompt = (engines.Omni?.SystemPrompt ?? string.Empty).Trim(),
                    LlamaDir = (engines.Omni?.LlamaDir ?? string.Empty).Trim(),
                    TtsMaxChars = Math.Clamp(engines.Omni?.TtsMaxChars ?? 200, 40, 2000),
                    TtsGapMs = Math.Clamp(engines.Omni?.TtsGapMs ?? 120, 0, 2000),
                },
            },
            Ui = new UiSettings
            {
                Language = string.Equals(source.Ui?.Language, "en", StringComparison.OrdinalIgnoreCase) ? "en" : "it",
                TrayEnabled = source.Ui?.TrayEnabled ?? true,
                MinimizeToTray = source.Ui?.MinimizeToTray ?? true,
                CloseToTray = source.Ui?.CloseToTray ?? true,
                ConfirmClose = source.Ui?.ConfirmClose ?? true,
            },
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
        // Allow subfolders under llm/ (e.g. llm/lfm3/model.gguf), while rejecting traversal.
        if (!fileName.StartsWith("llm/", StringComparison.OrdinalIgnoreCase)) fileName = "llm/" + fileName;
        var relative = fileName[(fileName.IndexOf('/') + 1)..];
        if (relative.Length == 0 || relative.Contains("//", StringComparison.Ordinal) || relative.EndsWith('/'))
            throw new ArgumentException("The LLM model path is not valid.");
        return fileName;
    }

    private static int ReadInt(string? value, int fallback) =>
        int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) ? parsed : fallback;

    private static float ReadFloat(string? value, float fallback) =>
        float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) ? parsed : fallback;

    private static bool ReadBool(string? value, bool fallback) =>
        bool.TryParse(value, out var parsed) ? parsed
            : string.Equals(value, "1", StringComparison.Ordinal) ? true
            : string.Equals(value, "0", StringComparison.Ordinal) ? false
            : fallback;
}
