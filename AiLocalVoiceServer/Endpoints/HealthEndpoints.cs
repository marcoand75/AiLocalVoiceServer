using System.Text.Json;
using Microsoft.OpenApi.Models;
using AiLocalVoiceServer.Models;
using AiLocalVoiceServer.Services;

namespace AiLocalVoiceServer;

public static class HealthEndpoints
{
    public static void MapHealthEndpoints(this WebApplication app)
    {
        app.MapGet("/health", async (IHardwareCapabilityService hw, IChatInferenceService llm,
            ISpeechToTextService stt, ITextToSpeechService tts, IVoiceboxStore store,
            CancellationToken ct) =>
        {
            var hwTelemetry = await hw.ProbeAsync(ct);
            var ttsInfo = tts.GetInfo();
            var ttsName = ttsInfo.Engine switch
            {
                "supertonic" => "Supertonic",
                "kokoro" => "Kokoro",
                _ => "nessun motore TTS"
            };
            var models = new List<ModelTelemetry>
            {
                new() { Name = "LLM (GGUF)", Type = "chat", Provider = hwTelemetry.LlmMode, Loaded = await llm.IsLoaded, Status = "ready" },
                new() { Name = "Parakeet Ultra", Type = "stt", Provider = hwTelemetry.SttMode, Loaded = await stt.IsLoaded, Status = "ready" },
                new() { Name = ttsName, Type = "tts", Provider = hwTelemetry.TtsMode, Loaded = await tts.IsLoaded, Status = ttsInfo.OutputSampleRate == ttsInfo.SampleRate ? "ready" : $"ready ({ttsInfo.SampleRate} Hz → {ttsInfo.OutputSampleRate} Hz)" }
            };

            return Results.Ok(new HealthResponse
            {
                Status = "ok",
                Version = "1.0.0",
                Uptime = DateTime.UtcNow,
                Hardware = hwTelemetry,
                Models = models
            });
        })
        .Produces<HealthResponse>()
        .WithTags("Voicebox");
    }
}