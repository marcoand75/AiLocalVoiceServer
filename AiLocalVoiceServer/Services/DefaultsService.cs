using AiLocalVoiceServer.Models;

namespace AiLocalVoiceServer.Services;

/// <summary>
/// The server-wide defaults (voice, language, speed, tokens). The web page writes them,
/// the API uses them when the client does not say otherwise, and they are saved in the
/// local settings file so they survive a restart of the server.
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
    private readonly IAppSettingsStore _settings;
    private readonly object _lock = new();
    private ServerDefaults _current = new();

    public ServerDefaults Current
    {
        get { lock (_lock) { return Clone(_current); } }
    }

    public DefaultsService(ILogger<DefaultsService> logger, IConfiguration config, IAppSettingsStore settings)
    {
        _logger = logger;
        _config = config;
        _settings = settings;
        _current = Clone(_settings.Current.Defaults ?? new ServerDefaults());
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

        _settings.UpdateDefaults(d);

        lock (_lock)
        {
            _current = d;
        }
        ApplyToConfig(d);
        _logger.LogInformation("Defaults saved: voice={Voice} lang={Lang} speed={Speed} stt={Stt} tokens={Tokens} prompt={Chars} chars",
            d.TtsVoice, d.TtsLanguage, d.TtsSpeed, d.SttLanguage, d.ChatMaxTokens, d.SystemPrompt?.Length ?? 0);
        return Clone(d);
    }

    private void ApplyToConfig(ServerDefaults d)
    {
        _config["Defaults:TtsVoice"] = d.TtsVoice;
        _config["Defaults:TtsLanguage"] = d.TtsLanguage;
        _config["Defaults:TtsSpeed"] = d.TtsSpeed.ToString(System.Globalization.CultureInfo.InvariantCulture);
        _config["Defaults:SttLanguage"] = d.SttLanguage;
        _config["Defaults:ChatMaxTokens"] = d.ChatMaxTokens.ToString();
        // The LLM reads it at every request, so the new character is active immediately.
        _config["Defaults:SystemPrompt"] = d.SystemPrompt ?? string.Empty;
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
