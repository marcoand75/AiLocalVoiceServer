using System.Text.Json;
using System.Text.Json.Nodes;
using AiLocalVoiceServer.Models;
using AiLocalVoiceServer.Services;

namespace AiLocalVoiceServer;

public static class ManagementEndpoints
{
    public static void MapManagementEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/api").WithTags("Management");

        group.MapGet("/services", async (IChatInferenceService llm, ISpeechToTextService stt,
            ITextToSpeechService tts, IHardwareCapabilityService hw, IConfiguration cfg, CancellationToken ct) =>
        {
            var h = await hw.ProbeAsync(ct);
            return Results.Ok(new[]
            {
                new { name = "llm", displayName = "LLM (GGUF)", loaded = await llm.IsLoaded, provider = h.LlmMode, threads = 4, startup = cfg["Services:llm:Startup"] ?? "auto" },
                new { name = "stt", displayName = "Parakeet (STT)", loaded = await stt.IsLoaded, provider = h.SttMode, threads = 2, startup = cfg["Services:stt:Startup"] ?? "auto" },
                new { name = "tts", displayName = "Kokoro (TTS)", loaded = await tts.IsLoaded, provider = h.TtsMode, threads = 2, startup = cfg["Services:tts:Startup"] ?? "auto" },
            });
        });

        group.MapPost("/services/{name}/start", async (string name, IChatInferenceService llm,
            ISpeechToTextService stt, ITextToSpeechService tts, CancellationToken ct) =>
        {
            switch (name.ToLowerInvariant())
            {
                case "llm": await llm.ReloadAsync(ct); break;
                case "stt": await stt.ReloadAsync(ct); break;
                case "tts": await tts.ReloadAsync(ct); break;
                default: return Results.NotFound(new { error = $"unknown service '{name}'" });
            }
            return Results.Ok(new { name, started = true });
        });

        group.MapPost("/services/{name}/stop", async (string name, IChatInferenceService llm,
            ISpeechToTextService stt, ITextToSpeechService tts, CancellationToken ct) =>
        {
            switch (name.ToLowerInvariant())
            {
                case "llm": await llm.StopAsync(ct); break;
                case "stt": await stt.StopAsync(ct); break;
                case "tts": await tts.StopAsync(ct); break;
                default: return Results.NotFound(new { error = $"unknown service '{name}'" });
            }
            return Results.Ok(new { name, stopped = true });
        });

        group.MapPost("/services/{name}/reload", async (string name, IChatInferenceService llm,
            ISpeechToTextService stt, ITextToSpeechService tts, CancellationToken ct) =>
        {
            switch (name.ToLowerInvariant())
            {
                case "llm": await llm.ReloadAsync(ct); break;
                case "stt": await stt.ReloadAsync(ct); break;
                case "tts": await tts.ReloadAsync(ct); break;
                default: return Results.NotFound(new { error = $"unknown service '{name}'" });
            }
            return Results.Ok(new { name, reloaded = true });
        });

        group.MapPut("/services/{name}/startup", (string name, StartupTypeRequest req, IConfiguration cfg, IWebHostEnvironment env) =>
        {
            var type = (req.Type ?? "auto").ToLowerInvariant();
            if (type != "auto" && type != "manual" && type != "disabled")
                return Results.BadRequest(new { error = "type must be auto|manual|disabled" });
            if (name.ToLowerInvariant() is not ("llm" or "stt" or "tts"))
                return Results.NotFound(new { error = $"unknown service '{name}'" });

            try
            {
                var path = Path.Combine(env.ContentRootPath, "appsettings.json");
                if (!File.Exists(path)) path = "appsettings.json";
                if (File.Exists(path))
                {
                    var node = JsonNode.Parse(File.ReadAllText(path)) as JsonObject ?? new JsonObject();
                    if (node["Services"] is not JsonObject svc) { svc = new JsonObject(); node["Services"] = svc; }
                    if (svc[name] is not JsonObject entry) { entry = new JsonObject(); svc[name] = entry; }
                    entry["Startup"] = type;
                    File.WriteAllText(path, node.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
                }
            }
            catch (Exception ex)
            {
                return Results.Problem(ex.Message, statusCode: 500);
            }
            return Results.Ok(new { name, startup = type });
        });

        group.MapGet("/activity", (IOperationTracker tracker, int? take) =>
        {
            return Results.Ok(tracker.Recent(take ?? 50));
        });

        group.MapGet("/config", (IConfiguration cfg) =>
        {
            var models = cfg.GetSection("Models");
            return Results.Ok(new
            {
                basePath = models["BasePath"],
                llm = models.GetSection("Llm").Get<Dictionary<string, string>>(),
                stt = models.GetSection("Stt").Get<Dictionary<string, string>>(),
                tts = models.GetSection("Tts").Get<Dictionary<string, string>>(),
                hardware = cfg.GetSection("Hardware").Get<Dictionary<string, string>>(),
                services = cfg.GetSection("Services").Get<Dictionary<string, Dictionary<string, string>>>(),
                server = new { host = cfg["Server:Host"], port = cfg["Server:Port"] },
            });
        });
    }
}

public record StartupTypeRequest(string? Type);