using System.Text.Json;
using AiLocalVoiceServer.Models;
using AiLocalVoiceServer.Services;

namespace AiLocalVoiceServer;

public static class HealthEndpoints
{
    public static void MapHealthEndpoints(this WebApplication app)
    {
        app.MapGet("/health", async (IHardwareCapabilityService hw, IChatInferenceService llm,
            ISpeechToTextService stt, ITextToSpeechService tts, IAppSettingsStore settings,
            CancellationToken ct) =>
        {
            var hwTelemetry = await hw.ProbeAsync(ct);
            var engines = settings.Current.Engines ?? new AppEngineSettings();
            var isOmni = string.Equals(engines.Llm?.Provider, "omni", StringComparison.OrdinalIgnoreCase);
            var sttIsLfm3 = string.Equals(engines.SttProvider, "lfm3", StringComparison.OrdinalIgnoreCase);
            var ttsInfo = tts.GetInfo();
            var ttsName = ttsInfo.Engine switch
            {
                "supertonic" => "Supertonic",
                "kokoro" => "Kokoro",
                "qwen3-tts" => "Qwen3-TTS",
                "lfm3-audio" => "LFM3-Audio",
                "lfm3-omni" => "LFM3-Omni",
                "voxcpm2" => "VoxCPM2 (48 kHz)",
                _ => "nessun motore TTS"
            };
            var llmName = isOmni ? "LFM3-Omni" : "LLM (GGUF)";
            var sttName = isOmni ? "LFM3-Omni" : (sttIsLfm3 ? "LFM3-Audio" : "Parakeet Ultra");
            var models = new List<ModelTelemetry>
            {
                new() { Name = llmName, Type = "chat", Provider = hwTelemetry.LlmMode, Loaded = await llm.IsLoaded, Status = "ready" },
                new() { Name = sttName, Type = "stt", Provider = hwTelemetry.SttMode, Loaded = await stt.IsLoaded, Status = "ready" },
                new() { Name = ttsName, Type = "tts", Provider = ttsInfo.Provider, Loaded = await tts.IsLoaded, Status = ttsInfo.OutputSampleRate == ttsInfo.SampleRate ? "ready" : $"ready ({ttsInfo.SampleRate} Hz → {ttsInfo.OutputSampleRate} Hz)" }
            };

            return Results.Ok(new HealthResponse
            {
                Status = "ok",
                Version = AppVersion.Value,
                Uptime = DateTime.UtcNow,
                Hardware = hwTelemetry,
                Models = models
            });
        })
        .Produces<HealthResponse>()
        .WithTags("Voicebox");
    }
}