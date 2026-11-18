namespace AiLocalVoiceServer.Models;

/// <summary>
/// The user-editable part of the application configuration. The values are persisted in a
/// local JSON file and are copied into the live configuration after every change.
/// The properties are nullable on purpose: a value that is not sent by the client means
/// "keep the current one" (a partial update never resets the other settings).
/// </summary>
public sealed class AppSettingsSnapshot
{
    public ServerDefaults? Defaults { get; set; }
    public AppHardwareSettings? Hardware { get; set; }
    public AppServiceSettings? Services { get; set; }
    public AppEngineSettings? Engines { get; set; }
}

public sealed class AppHardwareSettings
{
    /// <summary>auto, cuda or cpu.</summary>
    public string? Device { get; set; }
    public int? CudaDeviceId { get; set; }
    public int? VramHeadroomMb { get; set; }
    public bool? ProbeCuda { get; set; }
}

public sealed class AppServiceSettings
{
    /// <summary>auto, manual or disabled.</summary>
    public string? Llm { get; set; }
    public string? Stt { get; set; }
    public string? Tts { get; set; }
}

public sealed class AppEngineSettings
{
    public string? BasePath { get; set; }
    public LlmEngineSettings? Llm { get; set; }
    public string? SttProvider { get; set; }
    public int? SttThreads { get; set; }
    public string? TtsProvider { get; set; }
    public int? TtsThreads { get; set; }

    /// <summary>The Qwen3-TTS engine (used when TtsProvider is "qwen").</summary>
    public QwenTtsSettings? Qwen { get; set; }
}

/// <summary>The Qwen3-TTS engine: ONNX, no Python, Italian included.</summary>
public sealed class QwenTtsSettings
{
    /// <summary>presets (9 built-in voices), clone (reference audio) or both.</summary>
    public string? Mode { get; set; }
    /// <summary>0.6b (about 5.5 GB) or 1.7b (about 10 GB).</summary>
    public string? Variant { get; set; }
    /// <summary>cuda or cpu.</summary>
    public string? Device { get; set; }
    /// <summary>The preset voice used when the client does not choose one.</summary>
    public string? Speaker { get; set; }
    /// <summary>Where the model files are (empty: the shared LocalAppData folder).</summary>
    public string? ModelDir { get; set; }
    /// <summary>auto (chain of the VoiceBox profile, else Deep Voice), none, deep, radio, robotic, echo.</summary>
    public string? Effects { get; set; }
    /// <summary>The reference audio of the cloned voices (empty: models/tts/qwen/references, then VoiceBox).</summary>
    public string? ReferencesDir { get; set; }

    /// <summary>The VoiceBox data folder: profiles, reference audio, texts and effects. Empty: %APPDATA%\sh.voicebox.app.</summary>
    public string? VoiceBoxDir { get; set; }
}

public sealed class LlmEngineSettings
{
    public string? FileName { get; set; }
    public int? ContextSize { get; set; }
    public int? BatchSize { get; set; }
    public int? GpuLayerCount { get; set; }
    public int? Threads { get; set; }
    public string? NativeLibDir { get; set; }
}
