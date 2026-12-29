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
    public UiSettings? Ui { get; set; }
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

    /// <summary>The LFM3-Audio TTS engine (used when TtsProvider is "lfm3").</summary>
    public Lfm3TtsSettings? Lfm3 { get; set; }

    /// <summary>The VoxCPM2 48 kHz TTS engine (used when TtsProvider is "voxcpm2").</summary>
    public VoxCpm2TtsSettings? VoxCpm2 { get; set; }

    /// <summary>The LFM3-Audio STT engine (used when SttProvider is "lfm3").</summary>
    public Lfm3SttSettings? SttLfm3 { get; set; }

    /// <summary>The omni engine (used when Engines:Llm:Provider is "omni").</summary>
    public OmniEngineSettings? Omni { get; set; }
}

/// <summary>Preferences of the dashboard and Windows tray launcher.</summary>
public sealed class UiSettings
{
    /// <summary>Language code of the interface: it (default) or en.</summary>
    public string? Language { get; set; }
    /// <summary>Show the notification-area (tray) icon when launched with the desktop launcher.</summary>
    public bool? TrayEnabled { get; set; }
    /// <summary>Hide the app window into the tray when minimized.</summary>
    public bool? MinimizeToTray { get; set; }
    /// <summary>Keep the server running in the tray when the app window is closed.</summary>
    public bool? CloseToTray { get; set; }
    /// <summary>Ask confirmation before closing and stopping the server service.</summary>
    public bool? ConfirmClose { get; set; }
}

/// <summary>The LFM3-Audio TTS engine: a single GGUF + mmproj run by llama-tts, no Python.</summary>
public sealed class Lfm3TtsSettings : Lfm3SettingsBase
{
    /// <summary>female or male.</summary>
    public string? Voice { get; set; }
    /// <summary>A .bin speaker embedding (optional).</summary>
    public string? SpeakerFile { get; set; }
    /// <summary>Max characters per llama-tts call: a long text is spoken in chunks.</summary>
    public int? MaxChars { get; set; }
    /// <summary>Silence (ms) inserted between two chunks.</summary>
    public int? GapMs { get; set; }
}

/// <summary>The VoxCPM2 48 kHz TTS engine: GGUF + BF16 mmproj via llama-server sidecar or llama-tts (voice cloning).</summary>
public sealed class VoxCpm2TtsSettings
{
    /// <summary>Backbone GGUF (empty: auto-detect Models:BasePath/tts/voxcpm2/VoxCPM2-Q8_0.gguf).</summary>
    public string? Model { get; set; }
    /// <summary>Acoustic mmproj GGUF (empty: auto-detect Models:BasePath/tts/voxcpm2/mmproj-VoxCPM2-BF16.gguf).</summary>
    public string? Mmproj { get; set; }
    /// <summary>Local sidecar port for llama-server (default 18085).</summary>
    public int? Port { get; set; }
    /// <summary>Layers offloaded to GPU (0 = strict CPU only).</summary>
    public int? NGpuLayers { get; set; }
    /// <summary>CPU threads.</summary>
    public int? Threads { get; set; }
    /// <summary>Flow-matching Euler steps (2..32; default 10 GPU / 5 CPU).</summary>
    public int? FlowSteps { get; set; }
    /// <summary>Classifier-free guidance scale (default 2.0).</summary>
    public float? CfgScale { get; set; }
    /// <summary>Flow-matching noise temperature (default 1.0).</summary>
    public float? Temperature { get; set; }
    /// <summary>Default voice: design:radio_m, clone:&lt;id&gt;, or custom (description).</summary>
    public string? Voice { get; set; }
    /// <summary>Max characters per chunk (140..220 recommended for Italian).</summary>
    public int? MaxChars { get; set; }
    /// <summary>Crossfade duration (ms) between chunks (default 15 ms).</summary>
    public int? CrossfadeMs { get; set; }
    /// <summary>Optional audio post-effect: none, deep, radio, robotic or echo.</summary>
    public string? Effects { get; set; }
    /// <summary>Folder of llama-server.exe / llama-tts.exe (empty: bundled build).</summary>
    public string? LlamaDir { get; set; }
}

/// <summary>The LFM3-Audio STT engine: llama-server with the audio projector.</summary>
public sealed class Lfm3SttSettings : Lfm3SettingsBase
{
    /// <summary>Port of the local llama-server (0 or empty: 17610, or the first free port).</summary>
    public int? Port { get; set; }
}

/// <summary>The files and the compute options shared by the two LFM3-Audio engines.</summary>
public abstract class Lfm3SettingsBase
{
    /// <summary>The GGUF model (empty: models/llm/lfm3/LFM3-Audio-2B-Q8_0.gguf).</summary>
    public string? Model { get; set; }
    /// <summary>The multimodal projector (empty: models/llm/lfm3/mmproj-LFM3-Audio-2B-Q8_0.gguf).</summary>
    public string? Mmproj { get; set; }
    /// <summary>Layers offloaded to the GPU (0 = CPU only).</summary>
    public int? NGpuLayers { get; set; }
    /// <summary>CPU threads.</summary>
    public int? Threads { get; set; }
    /// <summary>Folder of the llama.cpp executable (empty: the bundled build).</summary>
    public string? LlamaDir { get; set; }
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
    /// <summary>none, deep, radio, robotic or echo (default effect for cloned voices when a voice has none set).</summary>
    public string? Effects { get; set; }
    /// <summary>Local folder containing autonomous Qwen3-TTS cloned voices (empty: Models:BasePath/tts/qwen/voices).</summary>
    public string? ReferencesDir { get; set; }

    /// <summary>Deprecated / ignored (retained only so legacy settings.json files remain readable).</summary>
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

    /// <summary>
    /// text (the chat only, the default) or omni: LFM3-Omni-2B serves the chat, the
    /// recognition and the synthesis with a single model (audio in / audio out).
    /// </summary>
    public string? Provider { get; set; }
}

/// <summary>
/// The omni engine: LFM3-Omni-2B run by llama-server with its audio projector. One process
/// serves /v1/chat/completions (text), /v1/audio/transcriptions (speech to text) and
/// /tts (text to speech), so the three services share the same model.
/// </summary>
public sealed class OmniEngineSettings
{
    /// <summary>The GGUF model (empty: models/llm/LFM3-Omni-2B-Q4_0.gguf).</summary>
    public string? Model { get; set; }
    /// <summary>The multimodal projector (empty: models/llm/mmproj-LFM3-Omni-2B-Q4_0.gguf).</summary>
    public string? Mmproj { get; set; }
    /// <summary>Context in tokens: the audio costs about 150 tokens per second of speech.</summary>
    public int? ContextSize { get; set; }
    /// <summary>Layers offloaded to the GPU (0 = CPU only).</summary>
    public int? NGpuLayers { get; set; }
    /// <summary>CPU threads.</summary>
    public int? Threads { get; set; }
    /// <summary>female or male. The female voice of LFM3-Omni has a Spanish accent in Italian.</summary>
    public string? Voice { get; set; }
    /// <summary>Language of the speech (it, en, ...); empty = the language of the request.</summary>
    public string? Language { get; set; }
    /// <summary>Ignore the language of the request: always speak the one above.</summary>
    public bool? ForceLanguage { get; set; }
    /// <summary>Ignore the voice of the request: always use the one above.</summary>
    public bool? ForceVoice { get; set; }
    /// <summary>Max characters per TTS call: a long text is spoken in chunks (LFM3 drifts).</summary>
    public int? TtsMaxChars { get; set; }
    /// <summary>Silence (ms) inserted between two TTS chunks.</summary>
    public int? TtsGapMs { get; set; }
    /// <summary>Temperature of the text (0 = greedy).</summary>
    public float? Temperature { get; set; }
    /// <summary>Temperature of the audio frames (the model card suggests 0.4).</summary>
    public float? AudioTemperature { get; set; }
    /// <summary>Repetition penalty of the audio frames (the model card suggests 1.2).</summary>
    public float? AudioRepeatPenalty { get; set; }
    /// <summary>The character of the assistant used when the client sends no system message.</summary>
    public string? SystemPrompt { get; set; }
    /// <summary>Folder of llama-server.exe (empty: the bundled build).</summary>
    public string? LlamaDir { get; set; }
}
