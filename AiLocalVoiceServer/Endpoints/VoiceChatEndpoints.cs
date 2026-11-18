using System.Diagnostics;
using System.Text.Json;
using AiLocalVoiceServer.Models;
using AiLocalVoiceServer.Services;

namespace AiLocalVoiceServer;

public static class VoiceChatEndpoints
{
    public static void MapVoiceChatEndpoints(this WebApplication app)
    {
        app.MapPost("/v1/voice/chat", async (HttpRequest request,
            IChatSessionStore sessions, IAudioConverterService audio, ISpeechToTextService stt,
            ChatCompletionService chat, ITextToSpeechService tts, IDefaultsService defaults,
            ILogger<Program> logger, CancellationToken ct) =>
        {
            var file = request.Form.Files.FirstOrDefault();
            if (file == null) return Results.BadRequest(new { error = "file is required" });

            var chatId = request.Form["chat_id"].FirstOrDefault();
            var language = request.Form["language"].FirstOrDefault();
            var voice = request.Form["voice"].FirstOrDefault();
            var speedText = request.Form["speed"].FirstOrDefault();

            // The defaults of the server (the web page writes them) are used when the
            // device does not ask for a specific voice, language or speed.
            var d = defaults.Current;
            var voiceReq = string.IsNullOrWhiteSpace(voice) || voice == "default" ? d.TtsVoice : voice!;
            var langReq = string.IsNullOrWhiteSpace(language) ? null : language!.Trim().ToLowerInvariant();
            // "auto" means "detect the language of the speech": the answer is then spoken
            // in the default language of the server.
            var sttLanguage = langReq == null || langReq == "auto" ? null : langReq;
            var ttsLanguage = langReq == null || langReq == "auto" ? d.TtsLanguage : langReq;
            var speed = d.TtsSpeed;
            if (!string.IsNullOrWhiteSpace(speedText) && float.TryParse(speedText, out var sp) && sp > 0)
                speed = Math.Clamp(sp, 0.1f, 5.0f);

            var session = sessions.GetOrCreate(chatId);
            var total = Stopwatch.StartNew();

            // 1. Transcribe audio
            var swStt = Stopwatch.StartNew();
            await using var ms = new MemoryStream();
            await file.CopyToAsync(ms, ct);
            ms.Position = 0;
            TranscriptionResponse transcription;
            try
            {
                var pcm = await audio.ToPcm16kMonoAsync(ms, file.FileName, ct);
                transcription = await stt.TranscribeAsync(pcm, sttLanguage, ct: ct);
            }
            catch (ModelNotLoadedException ex)
            {
                return Results.Problem(ex.Message, statusCode: StatusCodes.Status503ServiceUnavailable);
            }
            var userText = transcription.Text?.Trim() ?? string.Empty;
            swStt.Stop();
            if (string.IsNullOrEmpty(userText))
                return Results.BadRequest(new { error = "no speech detected" });

            session.Messages.Add(new ChatMessage { Role = "user", Content = userText });

            // 2. LLM chat (with history)
            var swLlm = Stopwatch.StartNew();
            var chatReq = new ChatCompletionRequest
            {
                Model = "local-llm",
                Messages = new List<ChatMessage>(session.Messages),
                MaxTokens = d.ChatMaxTokens,
                Temperature = 0.7f,
            };
            ChatCompletionResponse chatResp;
            try
            {
                chatResp = await chat.CompleteAsync(chatReq, ct);
            }
            catch (ModelNotLoadedException ex)
            {
                return Results.Problem(ex.Message, statusCode: StatusCodes.Status503ServiceUnavailable);
            }
            var assistantText = chatResp.Choices?.FirstOrDefault()?.Message?.Content ?? string.Empty;
            swLlm.Stop();
            session.Messages.Add(new ChatMessage { Role = "assistant", Content = assistantText });
            sessions.Touch(session.Id);

            // 3. TTS
            var swTts = Stopwatch.StartNew();
            byte[] wav;
            try
            {
                wav = await tts.SynthesizeToWavAsync(assistantText, voiceReq, ttsLanguage, speed, ct);
            }
            catch (ModelNotLoadedException ex)
            {
                return Results.Problem(ex.Message, statusCode: StatusCodes.Status503ServiceUnavailable);
            }
            catch (InvalidOperationException ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
            swTts.Stop();

            logger.LogInformation(
                "Voice chat: STT {Stt} ms, LLM {Llm} ms, TTS {Tts} ms (total {Total} ms, voice {Voice}, language {Language}, {Chars} chars)",
                swStt.Elapsed.TotalSeconds.ToString("0.0"), swLlm.Elapsed.TotalSeconds.ToString("0.0"),
                swTts.Elapsed.TotalSeconds.ToString("0.0"), total.Elapsed.TotalSeconds.ToString("0.0"),
                voiceReq, ttsLanguage, assistantText.Length);

            var result = new VoiceChatResponse
            {
                Success = true,
                ChatId = session.Id,
                UserText = userText,
                AssistantText = assistantText,
                AudioBase64 = Convert.ToBase64String(wav),
                MimeType = "audio/wav",
                SampleRate = 24000,
                DurationMs = WavDurationMs(wav, 24000),
            };
            return Results.Ok(result);
        })
        .Accepts<IFormFile>("multipart/form-data")
        .DisableAntiforgery()
        .Produces<VoiceChatResponse>();
    }

    /// <summary>
    /// The length of the audio in milliseconds, read from the data chunk of the WAV:
    /// the client (the device) uses it to time the balloon of the answer.
    /// </summary>
    private static double WavDurationMs(byte[] wav, int fallbackRate)
    {
        try
        {
            // Walks the chunks: "RIFF" + size + "WAVE", then the sub-chunks.
            var pos = 12;
            while (pos + 8 <= wav.Length)
            {
                var id = System.Text.Encoding.ASCII.GetString(wav, pos, 4);
                var size = BitConverter.ToInt32(wav, pos + 4);
                if (id == "data") return size * 1000.0 / (fallbackRate * 2d);
                pos += 8 + size + (size % 2);
            }
        }
        catch { /* the fallback below is enough */ }
        return Math.Max(0, wav.Length - 44) * 1000.0 / (fallbackRate * 2d);
    }
}

public class VoiceChatResponse
{
    public bool Success { get; set; }
    public string ChatId { get; set; } = string.Empty;
    public string UserText { get; set; } = string.Empty;
    public string AssistantText { get; set; } = string.Empty;
    public string AudioBase64 { get; set; } = string.Empty;
    public string MimeType { get; set; } = "audio/wav";
    public int SampleRate { get; set; } = 24000;
    public double DurationMs { get; set; }
}
