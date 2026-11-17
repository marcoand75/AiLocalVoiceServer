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
