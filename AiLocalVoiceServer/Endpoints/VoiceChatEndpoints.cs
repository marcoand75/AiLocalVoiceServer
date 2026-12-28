using System.Diagnostics;
using System.Text;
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
            IPromptStore prompts,
            IChatInferenceService llm, OmniRealtimeService omni, IConfiguration config,
            ILogger<Program> logger, CancellationToken ct) =>
        {
            var file = request.Form.Files.FirstOrDefault();
            if (file == null) return Results.BadRequest(new { error = "file is required" });

            var chatId = request.Form["chat_id"].FirstOrDefault();
            var language = request.Form["language"].FirstOrDefault();
            var voice = request.Form["voice"].FirstOrDefault();
            var speedText = request.Form["speed"].FirstOrDefault();
            var mode = request.Form["mode"].FirstOrDefault();
            var promptId = request.Form["system_prompt_id"].FirstOrDefault()
                ?? request.Form["prompt_id"].FirstOrDefault();
            var resolvedPrompt = prompts.ResolvePromptText(promptId);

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
            if (!string.IsNullOrWhiteSpace(speedText) && float.TryParse(speedText, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var sp) && sp > 0)
                speed = Math.Clamp(sp, 0.1f, 5.0f);

            var session = sessions.GetOrCreate(chatId);
            var total = Stopwatch.StartNew();

            // The audio of the request, read once: the omni mode and the classic chain both
            // start from the same PCM.
            await using var ms = new MemoryStream();
            await file.CopyToAsync(ms, ct);
            ms.Position = 0;
            var pcm = await audio.ToPcm16kMonoAsync(ms, file.FileName, ct);
            ms.Position = 0;

            // One model for everything (omni mode): the audio goes to the realtime session of
            // the chat. It is opt-in (mode=omni) because the 2B model does not hold a text
            // dialogue reliably: the classic chain below is the default and the safer one.
            if (string.Equals(mode, "omni", StringComparison.OrdinalIgnoreCase) && llm.IsOmni)
            {
                var turn = await omni.SpeakAsync(session.Id, pcm, voiceReq, resolvedPrompt, ct);
                if (turn.Success && turn.AudioPcm16Mono.Length > 0)
                {
                    // In a realtime session the text channel carries the transcript of the user,
                    // not the answer: the answer is read from the audio the model generated.
                    var omniUserText = string.Empty;
                    var answerText = turn.Text;
                    var omniWav = await audio.WavFromPcmAsync(turn.AudioPcm16Mono, turn.OutputSampleRate);
                    try
                    {
                        omniUserText = (await stt.TranscribeAsync(pcm, sttLanguage, ct: ct)).Text?.Trim() ?? string.Empty;
                        using var answerStream = new MemoryStream(omniWav);
                        answerStream.Position = 0;
                        var answerPcm = await audio.ToPcm16kMonoAsync(answerStream, "answer.wav", ct);
                        answerText = (await stt.TranscribeAsync(answerPcm, sttLanguage, ct: ct)).Text?.Trim() ?? turn.Text;
                    }
                    catch (Exception ex) when (ex is ModelNotLoadedException or HttpRequestException)
                    {
                        logger.LogWarning(ex, "Voice chat (omni): the transcripts are not available");
                    }

                    if (omniUserText.Length > 0)
                        session.Messages.Add(new ChatMessage { Role = "user", Content = omniUserText });
                    if (answerText.Length > 0)
                        session.Messages.Add(new ChatMessage { Role = "assistant", Content = answerText });
                    sessions.Touch(session.Id);

                    logger.LogInformation(
                        "Voice chat (omni): {Chars} chars, {Ms} ms, {Rate} Hz | chat={ChatId} | user=\"{User}\" | assistant=\"{Assistant}\"",
                        answerText.Length, total.Elapsed.TotalMilliseconds, turn.OutputSampleRate,
                        session.Id, OneLine(omniUserText), OneLine(answerText));
                    return Results.Ok(new VoiceChatResponse
                    {
                        Success = true,
                        ChatId = session.Id,
                        UserText = omniUserText,
                        AssistantText = answerText,
                        AudioBase64 = Convert.ToBase64String(omniWav),
                        MimeType = "audio/wav",
                        SampleRate = turn.OutputSampleRate,
                        DurationMs = WavDurationMs(omniWav, turn.OutputSampleRate),
                    });
                }
                logger.LogWarning(
                    "Voice chat (omni): the turn failed ({Error}); the classic chain is used",
                    turn.Error);
            }

            // 1. Transcribe audio
            var swStt = Stopwatch.StartNew();
            TranscriptionResponse transcription;
            try
            {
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
            var voiceTemp = llm.IsOmni
                ? (float.TryParse(config["Models:Omni:Temperature"], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var ot) ? ot : 0f)
                : 0.7f;
            var chatReq = new ChatCompletionRequest
            {
                Model = "local-llm",
                Messages = new List<ChatMessage>(session.Messages),
                MaxTokens = d.ChatMaxTokens,
                Temperature = voiceTemp,
                SystemPromptId = promptId,
            };
            ChatCompletionResponse chatResp;
            try
            {
                chatResp = await chat.CompleteAsync(chatReq, ct);
            }
            catch (ModelNotLoadedException ex)
            {
                // Keep session history clean when the LLM could not answer this turn.
                if (session.Messages.Count > 0) session.Messages.RemoveAt(session.Messages.Count - 1);
                return Results.Problem(ex.Message, statusCode: StatusCodes.Status503ServiceUnavailable);
            }
            var assistantText = chatResp.Choices?.FirstOrDefault()?.Message?.Content ?? string.Empty;

            // The 2B omni model can latch onto the previous answer and repeat it, especially in
            // Italian. When the new answer repeats the last one, the turn is retried with the
            // last user message only: that breaks the loop without a new request from the device.
            if (llm.IsOmni && LooksLikePreviousAnswer(assistantText, session.Messages))
            {
                logger.LogWarning("Voice chat: the answer repeated the previous one, retrying without history");
                var retry = new ChatCompletionRequest
                {
                    Model = "local-llm",
                    Messages = new List<ChatMessage>
                    {
                        new() { Role = "user", Content = userText },
                    },
                    MaxTokens = d.ChatMaxTokens,
                    Temperature = voiceTemp,
                    SystemPromptId = promptId,
                };
                var retryResp = await chat.CompleteAsync(retry, ct);
                var retryText = retryResp.Choices?.FirstOrDefault()?.Message?.Content ?? string.Empty;
                if (retryText.Length > 0) assistantText = retryText;
            }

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

            var sampleRate = ReadWavSampleRate(wav, 24000);
            var durationMs = WavDurationMs(wav, sampleRate);
            var audioB64 = Convert.ToBase64String(wav);
            logger.LogInformation(
                "Voice chat: STT {Stt} s, LLM {Llm} s, TTS {Tts} s (total {Total} s, voice {Voice}, language {Language}, {Chars} chars) | chat={ChatId} | audio={Bytes} B ({Duration} s, base64 {B64} B) | user=\"{User}\" | assistant=\"{Assistant}\"",
                swStt.Elapsed.TotalSeconds.ToString("0.0"), swLlm.Elapsed.TotalSeconds.ToString("0.0"),
                swTts.Elapsed.TotalSeconds.ToString("0.0"), total.Elapsed.TotalSeconds.ToString("0.0"),
                voiceReq, ttsLanguage, assistantText.Length,
                session.Id, wav.Length, (durationMs / 1000.0).ToString("0.0"), audioB64.Length,
                OneLine(userText), OneLine(assistantText));

            // If the device hung up while the answer was being built, the audio was never read:
            // it is a client problem (timeout or buffer), not a synthesis problem.
            if (request.HttpContext.RequestAborted.IsCancellationRequested)
                logger.LogWarning(
                    "Voice chat: the client closed the connection before the answer (chat={ChatId})",
                    session.Id);

            var result = new VoiceChatResponse
            {
                Success = true,
                ChatId = session.Id,
                UserText = userText,
                AssistantText = assistantText,
                AudioBase64 = audioB64,
                MimeType = "audio/wav",
                SampleRate = sampleRate,
                DurationMs = durationMs,
            };
            return Results.Ok(result);
        })
        .Accepts<IFormFile>("multipart/form-data")
        .DisableAntiforgery()
        .Produces<VoiceChatResponse>();
    }

    /// <summary>True when the answer repeats the last answer of the chat (the model looped).</summary>
    private static bool LooksLikePreviousAnswer(string answer, List<ChatMessage> history)
    {
        if (string.IsNullOrWhiteSpace(answer)) return false;
        var previous = history.LastOrDefault(m => string.Equals(m.Role, "assistant", StringComparison.OrdinalIgnoreCase))
            ?.Content;
        if (string.IsNullOrWhiteSpace(previous)) return false;

        var a = NormalizeForCompare(answer);
        var b = NormalizeForCompare(previous);
        if (a.Length < 10 || b.Length < 10) return false;

        var prefix = Math.Min(18, Math.Min(a.Length, b.Length));
        if (a.AsSpan(0, prefix).SequenceEqual(b.AsSpan(0, prefix))) return true;
        return a.Contains(b, StringComparison.Ordinal) || b.Contains(a, StringComparison.Ordinal);
    }

    /// <summary>Lowercase, letters and digits only, single spaces: for comparing two answers.</summary>
    private static string NormalizeForCompare(string text)
    {
        var sb = new StringBuilder(text.Length);
        foreach (var ch in text.ToLowerInvariant())
        {
            if (char.IsLetterOrDigit(ch)) sb.Append(ch);
            else if (char.IsWhiteSpace(ch) && sb.Length > 0 && sb[^1] != ' ') sb.Append(' ');
        }
        return sb.ToString().Trim();
    }

    /// <summary>The text for the log: one line, at most 2000 characters.</summary>
    private static string OneLine(string? text, int max = 2000)
    {
        if (string.IsNullOrWhiteSpace(text)) return string.Empty;
        var flat = text.Replace('\r', ' ').Replace('\n', ' ').Trim();
        return flat.Length <= max ? flat : flat[..max] + "…";
    }

    private static int ReadWavSampleRate(byte[] wav, int fallbackRate)
        => wav.Length >= 28 && wav[0] == 'R' && wav[1] == 'I' && wav[2] == 'F' && wav[3] == 'F'
            ? BitConverter.ToInt32(wav, 24)
            : fallbackRate;

    /// <summary>
    /// The length of the audio in milliseconds, read from the data chunk of the WAV:
    /// the client (the device) uses it to time the balloon of the answer.
    /// </summary>
    private static double WavDurationMs(byte[] wav, int fallbackRate)
    {
        try
        {
            var rate = ReadWavSampleRate(wav, fallbackRate);
            if (rate <= 0) rate = fallbackRate;
            var pos = 12;
            while (pos + 8 <= wav.Length)
            {
                var id = System.Text.Encoding.ASCII.GetString(wav, pos, 4);
                var size = BitConverter.ToInt32(wav, pos + 4);
                if (id == "data") return size * 1000.0 / (rate * 2d);
                if (size < 0) break;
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
