using System.IO;
using System.Text;
using System.Text.Json;
using AiLocalVoiceServer.Models;
using AiLocalVoiceServer.Services;

namespace AiLocalVoiceServer;

public static class OpenAiEndpoints
{
    public static void MapOpenAiEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/v1").WithTags("OpenAI");

        group.MapGet("/models", (IConfiguration cfg) =>
        {
            var list = new ModelsListResponse();
            list.Data.Add(new ModelInfo { Id = "local-llm", OwnedBy = "local-ai-server" });
            list.Data.Add(new ModelInfo { Id = "parakeet-ultra", OwnedBy = "local-ai-server" });
            list.Data.Add(new ModelInfo { Id = "kokoro-82m", OwnedBy = "local-ai-server" });
            return Results.Ok(list);
        })
        .Produces<ModelsListResponse>();

        group.MapPost("/chat/completions", async (HttpContext httpContext, ChatCompletionRequest req, ChatCompletionService chat,
            CancellationToken ct) =>
        {
            if (req.Stream)
            {
                var id = $"chatcmpl-{Guid.NewGuid():N}";
                var created = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                var model = req.Model;

                IAsyncEnumerable<string> stream;
                try
                {
                    stream = await chat.StreamCompletionAsync(req, ct);
                }
                catch (ModelNotLoadedException ex)
                {
                    return Results.Problem(ex.Message, statusCode: StatusCodes.Status503ServiceUnavailable);
                }

                httpContext.Response.ContentType = "text/event-stream; charset=utf-8";
                httpContext.Response.Headers.CacheControl = "no-cache";
                httpContext.Response.Headers.Connection = "keep-alive";

                try
                {
                    await foreach (var token in stream.WithCancellation(ct))
                    {
                        var chunk = new ChatCompletionChunk
                        {
                            Id = id,
                            Created = created,
                            Model = model,
                            Choices = new List<ChatCompletionChunk.ChunkChoice>
                            {
                                new() { Index = 0, Delta = new ChatMessage { Role = "assistant", Content = token } }
                            }
                        };
                        await httpContext.Response.WriteAsync("data: " + JsonSerializer.Serialize(chunk) + "\n\n", ct);
                        await httpContext.Response.Body.FlushAsync(ct);
                    }

                    var finalChunk = new ChatCompletionChunk
                    {
                        Id = id,
                        Created = created,
                        Model = model,
                        Choices = new List<ChatCompletionChunk.ChunkChoice>
                        {
                            new() { Index = 0, Delta = new ChatMessage(), FinishReason = "stop" }
                        }
                    };
                    await httpContext.Response.WriteAsync("data: " + JsonSerializer.Serialize(finalChunk) + "\n\n", ct);
                    await httpContext.Response.WriteAsync("data: [DONE]\n\n", ct);
                    await httpContext.Response.Body.FlushAsync(ct);
                }
                catch (ModelNotLoadedException ex)
                {
                    await httpContext.Response.WriteAsync("data: " + JsonSerializer.Serialize(new { error = ex.Message }) + "\n\n", ct);
                    await httpContext.Response.WriteAsync("data: [DONE]\n\n", ct);
                    await httpContext.Response.Body.FlushAsync(ct);
                }

                return Results.Empty;
            }

            try
            {
                var response = await chat.CompleteAsync(req, ct);
                return Results.Ok(response);
            }
            catch (ModelNotLoadedException ex)
            {
                return Results.Problem(ex.Message, statusCode: StatusCodes.Status503ServiceUnavailable);
            }
        })
        .Produces<ChatCompletionResponse>();

        group.MapPost("/audio/transcriptions", async (HttpRequest request, IFormFile? file,
            IAudioConverterService audio, ISpeechToTextService stt, IDefaultsService defaults, ILogger<Program> logger, CancellationToken ct) =>
        {
            return await HandleTranscriptionAsync(request, file, audio, stt, defaults, logger, ct);
        })
        .Accepts<IFormFile>("multipart/form-data")
        .DisableAntiforgery()
        .Produces<TranscriptionResponse>();

        // OpenAI-compatible alias: speech translation to English (Parakeet auto-detects
        // the source language and returns the transcribed text).
        group.MapPost("/audio/translations", async (HttpRequest request, IFormFile? file,
            IAudioConverterService audio, ISpeechToTextService stt, IDefaultsService defaults, ILogger<Program> logger, CancellationToken ct) =>
        {
            return await HandleTranscriptionAsync(request, file, audio, stt, defaults, logger, ct);
        })
        .Accepts<IFormFile>("multipart/form-data")
        .DisableAntiforgery()
        .Produces<TranscriptionResponse>();

        group.MapPost("/audio/speech", async (SpeechRequest req, ITextToSpeechService tts,
            IDefaultsService defaults, CancellationToken ct) =>
        {
            // The client can ask for a voice, a language and a speed: when it does not,
            // the defaults of the server are used (the web page writes them).
            var d = defaults.Current;
            var voice = string.IsNullOrWhiteSpace(req.Voice) || req.Voice == "default" ? d.TtsVoice : req.Voice;
            var language = string.IsNullOrWhiteSpace(req.Language) || req.Language == "auto" ? d.TtsLanguage : req.Language;
            var speed = req.Speed.HasValue && req.Speed.Value > 0 ? req.Speed.Value : d.TtsSpeed;

            byte[] wav;
            try
            {
                wav = tts is TextToSpeechService impl && (req.FlowSteps.HasValue || req.CfgScale.HasValue)
                    ? await impl.SynthesizeToWavAsync(req.Input, voice, language, speed, req.FlowSteps, req.CfgScale, ct)
                    : await tts.SynthesizeToWavAsync(req.Input, voice, language, speed, ct);
                if (!string.IsNullOrWhiteSpace(req.Effect) && VoiceEffects.Normalize(req.Effect) != "none")
                {
                    var tmp = Path.Combine(Path.GetTempPath(), $"ailocal-fxin-{Guid.NewGuid():N}.wav");
                    try
                    {
                        await File.WriteAllBytesAsync(tmp, wav, ct);
                        var sr = wav.Length > 28 ? BitConverter.ToInt32(wav, 24) : 24000;
                        var outPath = VoiceEffects.Apply(app.Logger, tmp, req.Effect, sr > 0 ? sr : 24000);
                        if (outPath != tmp && File.Exists(outPath))
                        {
                            wav = await File.ReadAllBytesAsync(outPath, ct);
                            try { File.Delete(outPath); } catch { }
                        }
                    }
                    finally { try { File.Delete(tmp); } catch { } }
                }
            }
            catch (ModelNotLoadedException ex)
            {
                return Results.Problem(ex.Message, statusCode: StatusCodes.Status503ServiceUnavailable);
            }
            catch (InvalidOperationException ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }

            if (string.Equals(req.ResponseFormat, "opus", StringComparison.OrdinalIgnoreCase))
            {
                var opus = VoxCpm2Engine.TryTranscodeToOpus(app.Logger, wav, 64);
                if (opus != null)
                    return Results.File(opus, "audio/ogg; codecs=opus", "speech.ogg");
            }

            return Results.File(wav, "audio/wav", "speech.wav");
        })
        .Produces<byte[]>();
    }

    private static async Task<IResult> HandleTranscriptionAsync(HttpRequest request, IFormFile? file,
        IAudioConverterService audio, ISpeechToTextService stt, IDefaultsService defaults, ILogger<Program> logger, CancellationToken ct)
    {
        if (file == null)
        {
            return Results.BadRequest(new { error = "file is required" });
        }

        await using var ms = new MemoryStream();
        await file.CopyToAsync(ms, ct);
        ms.Position = 0;

        // The language of the form: "auto" (or nothing) means "detect it", a code means
        // "that language". When the form says nothing at all, the default of the server is used.
        var requested = request.Form["language"].FirstOrDefault();
        string? language;
        if (string.IsNullOrWhiteSpace(requested))
            language = defaults.Current.SttLanguage == "auto" ? null : defaults.Current.SttLanguage;
        else if (requested.Trim().Equals("auto", StringComparison.OrdinalIgnoreCase))
            language = null;
        else
            language = requested.Trim().ToLowerInvariant();

        TranscriptionResponse result;
        try
        {
            var pcm = await audio.ToPcm16kMonoAsync(ms, file.FileName, ct);
            result = await stt.TranscribeAsync(pcm, language, ct: ct);
        }
        catch (ModelNotLoadedException ex)
        {
            return Results.Problem(ex.Message, statusCode: StatusCodes.Status503ServiceUnavailable);
        }

        var format = request.Form["response_format"].FirstOrDefault() ?? "json";

        // The text of the recording, as the STT heard it: it is the input of the chat.
        logger.LogInformation("Transcription: {Chars} chars in {Ms} ms | text=\"{Text}\"",
            result.Text?.Length ?? 0, result.DurationMs.ToString("0"), result.Text ?? string.Empty);

        return format switch
        {
            "text" => Results.Text(result.Text),
            "verbose_json" => Results.Json(new
            {
                text = result.Text,
                language = result.Language,
                duration = result.DurationMs
            }),
            _ => Results.Json(new TranscriptionResponse
            {
                Success = true,
                Text = result.Text ?? string.Empty,
                Language = result.Language,
                DurationMs = result.DurationMs
            })
        };
    }
}
