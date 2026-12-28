using AiLocalVoiceServer.Models;

namespace AiLocalVoiceServer.Services;

public interface IHardwareCapabilityService
{
    Task<HardwareTelemetry> ProbeAsync(CancellationToken ct = default);
    bool CudaAvailable { get; }
    bool ForceCpuOnly { get; }
    string DeviceMode { get; }
    bool UseGpu { get; }
    long VramFreeMb { get; }
    long VramTotalMb { get; }
    string GpuName { get; }
    int RecommendedGpuLayers(long modelSizeMb, int headroomMb = 512);
    int CpuThreads { get; }
}

public interface IChatInferenceService : IAsyncDisposable
{
    Task<bool> IsLoaded { get; }

    /// <summary>
    /// The base URL of the llama-server process (null when it is not running). The other
    /// engines use it to share the same model: in omni mode the recognition and the
    /// synthesis are served by the same server that answers the chat.
    /// </summary>
    string? BaseUrl { get; }

    /// <summary>True when the loaded model is the omni one (LFM3-Omni: audio in and out).</summary>
    bool IsOmni { get; }

    Task LoadAsync(CancellationToken ct = default);
    Task ReloadAsync(CancellationToken ct = default);
    Task StopAsync(CancellationToken ct = default);
    Task SwitchModelAsync(string fileName, CancellationToken ct = default);
    IAsyncEnumerable<string> StreamAsync(ChatCompletionRequest req, CancellationToken ct = default);
    Task<string> CompleteAsync(ChatCompletionRequest req, CancellationToken ct = default);
}

public interface ISpeechToTextService : IAsyncDisposable
{
    Task<bool> IsLoaded { get; }
    Task LoadAsync(CancellationToken ct = default);
    Task ReloadAsync(CancellationToken ct = default);
    Task StopAsync(CancellationToken ct = default);
    Task<TranscriptionResponse> TranscribeAsync(byte[] pcm16kMono, string? language = null, CancellationToken ct = default);
    Task<TranscriptionResponse> TranscribeFileAsync(string filePath, string? language = null, CancellationToken ct = default);
}

public interface ITextToSpeechService : IAsyncDisposable
{
    Task<bool> IsLoaded { get; }
    Task LoadAsync(CancellationToken ct = default);
    Task ReloadAsync(CancellationToken ct = default);
    Task StopAsync(CancellationToken ct = default);
    Task<byte[]> SynthesizeAsync(string text, string? voice = null, string? language = null, float speed = 1.0f, CancellationToken ct = default);
    Task<byte[]> SynthesizeToWavAsync(string text, string? voice = null, string? language = null, float speed = 1.0f, CancellationToken ct = default);
    /// <summary>The engine, its native rate and its voices (the web page reads them).</summary>
    TtsInfo GetInfo();

    /// <summary>
    /// The Qwen3-TTS voices: the nine presets and the cloned ones found in the reference
    /// folder. Independent of the loaded engine, so the settings can list the custom voices
    /// even when Qwen is not the active engine or its model is not downloaded.
    /// </summary>
    QwenVoicesInfo GetQwenVoices();

    /// <summary>
    /// Downloads the Qwen3-TTS Base model (voice cloning, about 5.5 GB) when missing, then
    /// reloads the engine. Returns true when the model is available afterwards.
    /// </summary>
    Task<bool> DownloadQwenBaseAsync(CancellationToken ct = default);

    /// <summary>
    /// Pre-encodes the speaker embedding (embedding.f32) of a single local Qwen3-TTS cloned voice.
    /// Works both when Qwen3-TTS Base is loaded and offline (using speaker_encoder.onnx on CPU).
    /// </summary>
    Task<QwenCustomVoice?> EncodeQwenVoiceAsync(string id, CancellationToken ct = default);

    /// <summary>
    /// Pre-encodes speaker embeddings for all local Qwen3-TTS cloned voices missing embedding.f32.
    /// Returns the number of voices encoded.
    /// </summary>
    Task<int> EncodeAllQwenVoicesAsync(CancellationToken ct = default);
}

public interface IAudioConverterService
{
    Task<byte[]> ToPcm16kMonoAsync(Stream input, string? inputFileName = null, CancellationToken ct = default);
    Task<byte[]> ToPcm16kMonoAsync(string filePath, CancellationToken ct = default);
    Task<byte[]> WavFromPcmAsync(byte[] pcm, int sampleRate = 22050, int bitsPerSample = 16, int channels = 1);
    Task<byte[]> ResampleAsync(byte[] input, int fromRate, int toRate, int channels);
    Task<List<byte[]>> VadSplitAsync(byte[] pcm16kMono, int sampleRate = 16000);
}

public interface IVoiceboxStore
{
    Task InitializeAsync(CancellationToken ct = default);
    Task<VoiceboxProfile?> GetProfileAsync(string id, CancellationToken ct = default);
    Task<List<VoiceboxProfile>> ListProfilesAsync(CancellationToken ct = default);
    Task<VoiceboxProfile> SaveProfileAsync(VoiceboxProfile profile, CancellationToken ct = default);
    Task<GenerateResponse> SaveGenerationAsync(GenerateResponse resp, string text, string profileId, CancellationToken ct = default);
    Task<List<GenerationRecord>> GetHistoryAsync(int limit = 50, CancellationToken ct = default);
}

public class GenerationRecord
{
    public int Id { get; set; }
    public string Text { get; set; } = string.Empty;
    public string ProfileId { get; set; } = string.Empty;
    public string AudioBase64 { get; set; } = string.Empty;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public int DurationMs { get; set; }
}