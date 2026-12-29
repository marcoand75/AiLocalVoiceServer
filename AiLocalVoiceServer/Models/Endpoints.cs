using System.Text.Json.Serialization;
using AiLocalVoiceServer.Services;

namespace AiLocalVoiceServer.Models;

public class ModelInfo
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = string.Empty;

    [JsonPropertyName("object")]
    public string Object { get; set; } = "model";

    [JsonPropertyName("created")]
    public long Created { get; set; } = DateTimeOffset.UtcNow.ToUnixTimeSeconds();

    [JsonPropertyName("owned_by")]
    public string OwnedBy { get; set; } = "local-ai-server";
}

public class ModelsListResponse
{
    [JsonPropertyName("object")]
    public string Object { get; set; } = "list";

    [JsonPropertyName("data")]
    public List<ModelInfo> Data { get; set; } = new();
}

public class TranscriptionResponse
{
    [JsonPropertyName("text")]
    public string Text { get; set; } = string.Empty;

    [JsonPropertyName("success")]
    public bool Success { get; set; } = true;

    [JsonPropertyName("language")]
    public string Language { get; set; } = "auto";

    [JsonPropertyName("duration")]
    public double DurationMs { get; set; }
}

public class SpeechRequest
{
    [JsonPropertyName("model")]
    public string Model { get; set; } = string.Empty;

    [JsonPropertyName("input")]
    public string Input { get; set; } = string.Empty;

    [JsonPropertyName("voice")]
    public string Voice { get; set; } = string.Empty;

    [JsonPropertyName("language")]
    public string? Language { get; set; }

    [JsonPropertyName("response_format")]
    public string ResponseFormat { get; set; } = "wav";

    /// <summary>Null when the client does not ask for a speed: the server default is used.</summary>
    [JsonPropertyName("speed")]
    public float? Speed { get; set; }

    /// <summary>Optional voice post-effect: none, deep, radio, robotic or echo.</summary>
    [JsonPropertyName("effect")]
    public string? Effect { get; set; }

    /// <summary>Optional VoxCPM2 flow-matching Euler steps (2..32).</summary>
    [JsonPropertyName("flow_steps")]
    public int? FlowSteps { get; set; }

    /// <summary>Optional VoxCPM2 CFG scale (default 2.0).</summary>
    [JsonPropertyName("cfg_scale")]
    public float? CfgScale { get; set; }
}

/// <summary>
/// The server-wide defaults: the voice, the language and the speed used when the client
/// does not ask for anything (the device, the web page, the playground). The web page
/// writes them (PUT /api/defaults) and they survive a restart (appsettings.json).
/// </summary>
public class ServerDefaults
{
    /// <summary>The TTS voice: "default" or the speaker id of the engine (0..N-1).</summary>
    [JsonPropertyName("ttsVoice")]
    public string TtsVoice { get; set; } = "default";

    /// <summary>The language of the spoken answer: en, it, fr, es, de.</summary>
    [JsonPropertyName("ttsLanguage")]
    public string TtsLanguage { get; set; } = "it";

    /// <summary>The speed of the spoken answer: 0.1 .. 5.0.</summary>
    [JsonPropertyName("ttsSpeed")]
    public float TtsSpeed { get; set; } = 1.0f;

    /// <summary>The language of the transcription: auto (detect) or a code.</summary>
    [JsonPropertyName("sttLanguage")]
    public string SttLanguage { get; set; } = "auto";

    /// <summary>The maximum number of tokens of the chat answer.</summary>
    [JsonPropertyName("chatMaxTokens")]
    public int ChatMaxTokens { get; set; } = 256;

    /// <summary>
    /// The system prompt of the assistant: its character, name and rules. When the value
    /// is null (not sent by the client) the current one is kept: a partial update must
    /// not wipe the character of the assistant.
    /// </summary>
    [JsonPropertyName("systemPrompt")]
    public string? SystemPrompt { get; set; }
}

public class VoiceboxProfile
{
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string VoiceFile { get; set; } = string.Empty;
    public string Language { get; set; } = "en";
    public string Provider { get; set; } = "kokoro";
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

public class GenerateRequest
{
    public string Text { get; set; } = string.Empty;
    public string? ProfileId { get; set; }
    public string? Language { get; set; }
    public string Format { get; set; } = "wav";
}

public class GenerateResponse
{
    public bool Success { get; set; }
    public string AudioBase64 { get; set; } = string.Empty;
    public string MimeType { get; set; } = "audio/wav";
    public int SampleRate { get; set; } = 24000;
    public int DurationMs { get; set; }
    public string? Transcript { get; set; }
}

public class TranscribeResponse
{
    public bool Success { get; set; }
    public string Text { get; set; } = string.Empty;
    public string Language { get; set; } = string.Empty;
    public double DurationMs { get; set; }
}

public class HealthResponse
{
    public string Status { get; set; } = "ok";
    public string Version { get; set; } = AppVersion.Value;
    public DateTime Uptime { get; set; }
    public HardwareTelemetry Hardware { get; set; } = new();
    public List<ModelTelemetry> Models { get; set; } = new();
}

public class HardwareTelemetry
{
    public string LlmMode { get; set; } = "CPU";
    public string SttMode { get; set; } = "CPU";
    public string TtsMode { get; set; } = "CPU";
    public bool GpuAvailable { get; set; }
    public string GpuName { get; set; } = string.Empty;
    public long VramTotalMb { get; set; }
    public long VramFreeMb { get; set; }
    public int CpuThreads { get; set; }
}

public class ModelTelemetry
{
    public string Name { get; set; } = string.Empty;
    public string Type { get; set; } = string.Empty;
    public string Provider { get; set; } = string.Empty;
    public bool Loaded { get; set; }
    public string Status { get; set; } = "ready";
}

/// <summary>What the text-to-speech engine can do: the web page builds the voice list from it.</summary>
public class TtsInfo
{
    /// <summary>The engine: supertonic, kokoro or none.</summary>
    [JsonPropertyName("engine")]
    public string Engine { get; set; } = "none";

    /// <summary>The native rate of the engine (the output is always resampled to 24 kHz).</summary>
    [JsonPropertyName("sampleRate")]
    public int SampleRate { get; set; } = 24000;

    /// <summary>The rate of the audio returned by the API: always 24 kHz, 16 bit, mono.</summary>
    [JsonPropertyName("outputSampleRate")]
    public int OutputSampleRate { get; set; } = 24000;

    /// <summary>The number of voices (speakers) of the engine.</summary>
    [JsonPropertyName("speakers")]
    public int Speakers { get; set; } = 1;

    /// <summary>The voices by name (Qwen3-TTS: nine presets plus the cloned ones).</summary>
    [JsonPropertyName("voices")]
    public List<TtsVoiceInfo> Voices { get; set; } = new();

    /// <summary>The languages the engine can speak.</summary>
    [JsonPropertyName("languages")]
    public List<string> Languages { get; set; } = new();

    /// <summary>Where the synthesis really runs: cpu or cuda (after the probe at load).</summary>
    [JsonPropertyName("provider")]
    public string Provider { get; set; } = "cpu";

    [JsonPropertyName("loaded")]
    public bool Loaded { get; set; }
}

/// <summary>One voice of the engine: a preset of the model or a cloned one.</summary>
public class TtsVoiceInfo
{
    /// <summary>What the API and the dashboard send back: the speaker name or "clone:file.wav".</summary>
    [JsonPropertyName("id")]
    public string Id { get; set; } = string.Empty;

    /// <summary>The name to show.</summary>
    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    /// <summary>preset (built in the model) or cloned (reference audio).</summary>
    [JsonPropertyName("kind")]
    public string Kind { get; set; } = "preset";
}

/// <summary>
/// The voices of Qwen3-TTS: the nine presets and the cloned ones found in the reference
/// folder. It is independent of the loaded engine, so the settings page can list the custom
/// voices even before the model is downloaded or when another TTS engine is active.
/// </summary>
public class QwenVoicesInfo
{
    /// <summary>The folder the cloned voices are read from.</summary>
    [JsonPropertyName("referencesDir")]
    public string ReferencesDir { get; set; } = string.Empty;

    /// <summary>The folder the Base model was loaded from.</summary>
    [JsonPropertyName("modelDir")]
    public string ModelDir { get; set; } = string.Empty;

    /// <summary>The preset voices of the model.</summary>
    [JsonPropertyName("presets")]
    public List<string> Presets { get; set; } = new();

    /// <summary>The cloned voices (one per custom voice in the local store).</summary>
    [JsonPropertyName("cloned")]
    public List<TtsVoiceInfo> Cloned { get; set; } = new();

    /// <summary>Detailed metadata of all custom cloned voices managed locally by Qwen3-TTS.</summary>
    [JsonPropertyName("customVoices")]
    public List<QwenCustomVoice> CustomVoices { get; set; } = new();

    /// <summary>True when the Base model is loaded and the cloned voices can be used.</summary>
    [JsonPropertyName("cloneLoaded")]
    public bool CloneLoaded { get; set; }

    /// <summary>True when the Base model files are present on disk (even if not loaded).</summary>
    [JsonPropertyName("baseAvailable")]
    public bool BaseAvailable { get; set; }
}