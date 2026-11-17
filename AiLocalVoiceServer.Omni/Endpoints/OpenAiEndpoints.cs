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

        group.MapPost("/chat/completions", async (ChatCompletionRequest req, ChatCompletionService chat,
            CancellationToken ct) =>
        {
            if (req.Stream)
            {
                var ms = new MemoryStream();
                var writer = new StreamWriter(ms, Encoding.UTF8);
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

                try
                {
                    await foreach (var token in stream)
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
                        await writer.WriteAsync("data: " + JsonSerializer.Serialize(chunk) + "\n");
                        await writer.FlushAsync();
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
                    await writer.WriteAsync("data: " + JsonSerializer.Serialize(finalChunk) + "\n");
                    await writer.WriteAsync("data: [DONE]\n");
                    await writer.FlushAsync();
                }
                catch (ModelNotLoadedException ex)
                {
                    await writer.WriteAsync("data: " + JsonSerializer.Serialize(new { error = ex.Message }) + "\n");
                    await writer.WriteAsync("data: [DONE]\n");
                    await writer.FlushAsync();
                }

                ms.Position = 0;
                return Results.Stream(ms, "text/event-stream");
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
            IAudioConverterService audio, ISpeechToTextService stt, CancellationToken ct) =>
        {
            return await HandleTranscriptionAsync(request, file, audio, stt, ct);
        })
        .Accepts<IFormFile>("multipart/form-data")
        .DisableAntiforgery()
        .Produces<TranscriptionResponse>();

        // OpenAI-compatible alias: speech translation to English (Parakeet auto-detects
        // the source language and returns the transcribed text).
        group.MapPost("/audio/translations", async (HttpRequest request, IFormFile? file,
            IAudioConverterService audio, ISpeechToTextService stt, CancellationToken ct) =>
        {
            return await HandleTranscriptionAsync(request, file, audio, stt, ct);
        })
        .Accepts<IFormFile>("multipart/form-data")
        .DisableAntiforgery()
        .Produces<TranscriptionResponse>();

        group.MapPost("/audio/speech", async (SpeechRequest req, ITextToSpeechService tts,
            CancellationToken ct) =>
        {
            byte[] wav;
            try
            {
                wav = await tts.SynthesizeToWavAsync(req.Input, req.Voice, req.Language, req.Speed, ct);
            }
            catch (ModelNotLoadedException ex)
            {
                return Results.Problem(ex.Message, statusCode: StatusCodes.Status503ServiceUnavailable);
            }
            catch (InvalidOperationException ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }

            return Results.File(wav, "audio/wav", "speech.wav");
        })
        .Produces<byte[]>();
    }

    private static async Task<IResult> HandleTranscriptionAsync(HttpRequest request, IFormFile? file,
        IAudioConverterService audio, ISpeechToTextService stt, CancellationToken ct)
    {
        if (file == null)
        {
            return Results.BadRequest(new { error = "file is required" });
        }

        await using var ms = new MemoryStream();
        await file.CopyToAsync(ms, ct);
        ms.Position = 0;

        TranscriptionResponse result;
        try
        {
            var pcm = await audio.ToPcm16kMonoAsync(ms, file.FileName, ct);
            result = await stt.TranscribeAsync(pcm, ct: ct);
        }
        catch (ModelNotLoadedException ex)
        {
            return Results.Problem(ex.Message, statusCode: StatusCodes.Status503ServiceUnavailable);
        }

        var format = request.Form["response_format"].FirstOrDefault() ?? "json";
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
                Text = result.Text,
                Language = result.Language,
                DurationMs = result.DurationMs
            })
        };
    }
}
