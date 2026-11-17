using System.Text.Json;
using System.Text.Json.Nodes;
using AiLocalVoiceServer.Models;

namespace AiLocalVoiceServer.Services;

/// <summary>
/// The server-wide defaults (voice, language, speed, tokens). The web page writes them,
/// the API uses them when the client does not say otherwise, and they are saved in
/// appsettings.json so they survive a restart of the server.
/// </summary>
public interface IDefaultsService
{
    ServerDefaults Current { get; }
    /// <summary>Validates, saves and applies the new defaults. Throws on an invalid value.</summary>
    ServerDefaults Update(ServerDefaults request);
}

public class DefaultsService : IDefaultsService
{
    public static readonly string[] TtsLanguages = { "en", "it", "fr", "es", "de" };
    public static readonly string[] SttLanguages = { "auto", "en", "it", "de", "fr", "es" };

    private readonly ILogger<DefaultsService> _logger;
    private readonly IConfiguration _config;
    private readonly IWebHostEnvironment? _env;
    private readonly object _lock = new();
    private ServerDefaults _current = new();

    public ServerDefaults Current
    {
        get { lock (_lock) { return Clone(_current); } }
    }

    public DefaultsService(ILogger<DefaultsService> logger, IConfiguration config, IWebHostEnvironment? env = null)
    {
        _logger = logger;
        _config = config;
        _env = env;
        _current = ReadFromConfig();
        ApplyToConfig(_current);
        _logger.LogInformation("Defaults: voice={Voice} lang={Lang} speed={Speed} stt={Stt} tokens={Tokens}",
            _current.TtsVoice, _current.TtsLanguage, _current.TtsSpeed, _current.SttLanguage, _current.ChatMaxTokens);
    }

    public ServerDefaults Update(ServerDefaults request)
    {
        var d = new ServerDefaults
        {
            TtsVoice = NormalizeVoice(request.TtsVoice),
            TtsLanguage = NormalizeLanguage(request.TtsLanguage, TtsLanguages, "it"),
            TtsSpeed = Math.Clamp(request.TtsSpeed <= 0 ? 1.0f : request.TtsSpeed, 0.1f, 5.0f),
            SttLanguage = NormalizeLanguage(request.SttLanguage, SttLanguages, "auto"),
            ChatMaxTokens = Math.Clamp(request.ChatMaxTokens <= 0 ? 256 : request.ChatMaxTokens, 16, 4096),
            SystemPrompt = NormalizeSystemPrompt(request.SystemPrompt),
        };

        Persist(d);

        lock (_lock)
        {
            _current = d;
        }
        ApplyToConfig(d);
        _logger.LogInformation("Defaults saved: voice={Voice} lang={Lang} speed={Speed} stt={Stt} tokens={Tokens} prompt={Chars} chars",
            d.TtsVoice, d.TtsLanguage, d.TtsSpeed, d.SttLanguage, d.ChatMaxTokens, d.SystemPrompt.Length);
        return Clone(d);
    }

    // ---- helpers -----------------------------------------------------------------------

    private ServerDefaults ReadFromConfig()
    {
        var d = new ServerDefaults();
        var voice = _config["Defaults:TtsVoice"];
        if (!string.IsNullOrWhiteSpace(voice)) d.TtsVoice = voice.Trim();
        var lang = _config["Defaults:TtsLanguage"];
        if (!string.IsNullOrWhiteSpace(lang)) d.TtsLanguage = lang.Trim().ToLowerInvariant();
        if (float.TryParse(_config["Defaults:TtsSpeed"], out var sp) && sp > 0) d.TtsSpeed = sp;
        var stt = _config["Defaults:SttLanguage"];
        if (!string.IsNullOrWhiteSpace(stt)) d.SttLanguage = stt.Trim().ToLowerInvariant();
        if (int.TryParse(_config["Defaults:ChatMaxTokens"], out var mt) && mt > 0) d.ChatMaxTokens = mt;
        var sys = _config["Defaults:SystemPrompt"];
        if (!string.IsNullOrWhiteSpace(sys)) d.SystemPrompt = sys.Trim();

        // The file wins over the in-memory configuration: it is what was saved.
        var path = SettingsFilePath();
        if (File.Exists(path))
        {
            try
            {
                if (JsonNode.Parse(File.ReadAllText(path)) is JsonObject root && root["Defaults"] is JsonObject def)
                {
                    var v = def["TtsVoice"]?.GetValue<string>();
                    if (!string.IsNullOrWhiteSpace(v)) d.TtsVoice = v.Trim();
                    var l = def["TtsLanguage"]?.GetValue<string>();
                    if (!string.IsNullOrWhiteSpace(l)) d.TtsLanguage = l.Trim().ToLowerInvariant();
                    var s = def["TtsSpeed"]?.GetValue<float>();
                    if (s.HasValue && s.Value > 0) d.TtsSpeed = s.Value;
                    var sl = def["SttLanguage"]?.GetValue<string>();
                    if (!string.IsNullOrWhiteSpace(sl)) d.SttLanguage = sl.Trim().ToLowerInvariant();
                    var mt2 = def["ChatMaxTokens"]?.GetValue<int>();
                    if (mt2.HasValue && mt2.Value > 0) d.ChatMaxTokens = mt2.Value;
                    var sp2 = def["SystemPrompt"]?.GetValue<string>();
                    if (!string.IsNullOrWhiteSpace(sp2)) d.SystemPrompt = sp2.Trim();
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "The Defaults section of {Path} cannot be read: the configuration is used", path);
            }
        }
        return d;
    }

    private void Persist(ServerDefaults d)
    {
        var path = SettingsFilePath();
        try
        {
            JsonObject root;
            if (File.Exists(path))
                root = JsonNode.Parse(File.ReadAllText(path)) as JsonObject ?? new JsonObject();
            else
                root = new JsonObject();

            var def = root["Defaults"] as JsonObject ?? new JsonObject();
            def["TtsVoice"] = d.TtsVoice;
            def["TtsLanguage"] = d.TtsLanguage;
            def["TtsSpeed"] = d.TtsSpeed;
            def["SttLanguage"] = d.SttLanguage;
            def["ChatMaxTokens"] = d.ChatMaxTokens;
            def["SystemPrompt"] = d.SystemPrompt;
            root["Defaults"] = def;

            var tmp = path + ".tmp";
            File.WriteAllText(tmp, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
            File.Copy(tmp, path, overwrite: true);
            File.Delete(tmp);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "The defaults cannot be saved in {Path}", path);
            throw;
        }
    }

    private void ApplyToConfig(ServerDefaults d)
    {
        _config["Defaults:TtsVoice"] = d.TtsVoice;
        _config["Defaults:TtsLanguage"] = d.TtsLanguage;
        _config["Defaults:TtsSpeed"] = d.TtsSpeed.ToString(System.Globalization.CultureInfo.InvariantCulture);
        _config["Defaults:SttLanguage"] = d.SttLanguage;
        _config["Defaults:ChatMaxTokens"] = d.ChatMaxTokens.ToString();
        // The LLM reads it at every request, so the new character is active immediately.
        _config["Defaults:SystemPrompt"] = d.SystemPrompt;
    }

    /// <summary>The appsettings.json of the running server (the content root, then the working directory).</summary>
    public string SettingsFilePath()
    {
        if (_env != null)
        {
            var p = Path.Combine(_env.ContentRootPath, "appsettings.json");
            if (File.Exists(p)) return p;
        }
        return Path.GetFullPath("appsettings.json");
    }

    public static string NormalizeVoice(string? voice)
    {
        var v = (voice ?? "").Trim();
        if (v.Length == 0) return "default";
        if (v.Equals("default", StringComparison.OrdinalIgnoreCase)) return "default";
        return v;
    }

    public static string NormalizeLanguage(string? language, string[] allowed, string fallback)
    {
        var l = (language ?? "").Trim().ToLowerInvariant();
        if (l.Length == 0) return fallback;
        if (Array.Exists(allowed, a => a == l)) return l;
        return fallback;
    }

    private static ServerDefaults Clone(ServerDefaults d) => new()
    {
        TtsVoice = d.TtsVoice,
        TtsLanguage = d.TtsLanguage,
        TtsSpeed = d.TtsSpeed,
        SttLanguage = d.SttLanguage,
        ChatMaxTokens = d.ChatMaxTokens,
        SystemPrompt = d.SystemPrompt,
    };

    /// <summary>
    /// The system prompt: at most 4000 characters (the prompt is prepended to every
    /// request, and a long one wastes tokens). An empty prompt means "no character": the
    /// model answers as it is, without a system message.
    /// </summary>
    public static string NormalizeSystemPrompt(string? prompt)
    {
        var p = (prompt ?? "").Replace("\r\n", "\n").Trim();
        if (p.Length > 4000) p = p[..4000];
        return p;
    }
}
