using System.Text.Json;
using AiLocalVoiceServer.Models;
using AiLocalVoiceServer.Services;

namespace AiLocalVoiceServer;

public static class VoiceboxEndpoints
{
    public static void MapVoiceboxEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("").WithTags("Voicebox");

        group.MapGet("/profiles", async (IVoiceboxStore store, CancellationToken ct) =>
        {
            var profiles = await store.ListProfilesAsync(ct);
            return Results.Ok(profiles);
        })
        .Produces<List<VoiceboxProfile>>();

        group.MapPost("/generate", async (GenerateRequest req, ITextToSpeechService tts,
            IVoiceboxStore store, IDefaultsService defaults, CancellationToken ct) =>
        {
            // The profile of the request is the voice: "default" (or nothing) means the
            // default voice of the server, the one the web page writes.
            var d = defaults.Current;
            var voice = string.IsNullOrWhiteSpace(req.ProfileId) || req.ProfileId == "default" ? d.TtsVoice : req.ProfileId!;
            var language = string.IsNullOrWhiteSpace(req.Language) || req.Language == "auto" ? d.TtsLanguage : req.Language!;

            byte[] wav;
            try
            {
                wav = await tts.SynthesizeToWavAsync(req.Text, voice, language, d.TtsSpeed, ct);
            }
            catch (ModelNotLoadedException ex)
            {
                return Results.Problem(ex.Message, statusCode: StatusCodes.Status503ServiceUnavailable);
            }
            catch (InvalidOperationException ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }

            var sampleRate = wav.Length >= 28 && wav[0] == 'R' && wav[1] == 'I' && wav[2] == 'F' && wav[3] == 'F'
                ? BitConverter.ToInt32(wav, 24)
                : 24000;
            if (sampleRate <= 0) sampleRate = 24000;
            var durationMs = ComputeWavDurationMs(wav, sampleRate);

            var resp = new GenerateResponse
            {
                Success = true,
                AudioBase64 = Convert.ToBase64String(wav),
                MimeType = "audio/wav",
                SampleRate = sampleRate,
                DurationMs = durationMs,
                Transcript = req.Text
            };

            await store.SaveGenerationAsync(resp, req.Text, voice, ct);
            return Results.Ok(resp);
        })
        .Produces<GenerateResponse>();

        group.MapPost("/transcribe", async (HttpRequest request, ISpeechToTextService stt,
            IAudioConverterService audio, CancellationToken ct) =>
        {
            var file = request.Form.Files.FirstOrDefault();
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

            return Results.Ok(new TranscribeResponse
            {
                Success = true,
                Text = result.Text,
                Language = result.Language,
                DurationMs = result.DurationMs
            });
        })
        .Accepts<IFormFile>("multipart/form-data")
        .Produces<TranscribeResponse>();
    }

    private static int ComputeWavDurationMs(byte[] wav, int sampleRate)
    {
        try
        {
            var pos = 12;
            while (pos + 8 <= wav.Length)
            {
                var id = System.Text.Encoding.ASCII.GetString(wav, pos, 4);
                var size = BitConverter.ToInt32(wav, pos + 4);
                if (id == "data") return (int)(Math.Max(0, size) * 1000.0 / (sampleRate * 2.0));
                if (size < 0) break;
                pos += 8 + size + (size % 2);
            }
        }
        catch { }
        return (int)(Math.Max(0, wav.Length - 44) * 1000.0 / (sampleRate * 2.0));
    }
}