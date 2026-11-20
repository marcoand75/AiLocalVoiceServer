using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using AiLocalVoiceServer.Models;

namespace AiLocalVoiceServer.Services;

/// <summary>The result of one speech-to-speech turn with the omni model.</summary>
public sealed record OmniTurnResult
{
    public bool Success { get; init; }
    /// <summary>The answer of the model (may be empty when only the audio is wanted).</summary>
    public string Text { get; init; } = string.Empty;
    /// <summary>PCM16 mono at <see cref="OutputSampleRate"/>.</summary>
    public byte[] AudioPcm16Mono { get; init; } = Array.Empty<byte>();
    public int OutputSampleRate { get; init; } = 24000;
    public string? Error { get; init; }
}

/// <summary>
/// Speech-to-speech with the omni model over the /v1/realtime WebSocket of llama-server.
///
/// One session is kept per chat id: the model then holds the conversation itself, turn after
/// turn. Re-sending the history as text (what a stateless /v1/chat/completions call does)
/// makes this 2B model lose the thread, so a live session is the reliable way to keep a
/// dialogue going.
/// </summary>
public sealed class OmniRealtimeService : IAsyncDisposable
{
    private readonly ConcurrentDictionary<string, RealtimeSession> _sessions = new(StringComparer.Ordinal);
    private readonly ILogger<OmniRealtimeService> _logger;
    private readonly IChatInferenceService _llm;
    private readonly IConfiguration _config;

    public OmniRealtimeService(ILogger<OmniRealtimeService> logger, IChatInferenceService llm, IConfiguration config)
    {
        _logger = logger;
        _llm = llm;
        _config = config;
    }

    /// <summary>
    /// Sends <paramref name="pcm16kMono"/> on the session of <paramref name="chatId"/> and returns
    /// the answer. The session keeps the previous turns, so nothing has to be re-sent.
    /// Never throws: a failure comes back as <see cref="OmniTurnResult.Success"/> false.
    /// </summary>
    public async Task<OmniTurnResult> SpeakAsync(string chatId, byte[] pcm16kMono, string? voice,
        string? instructions, CancellationToken ct)
    {
        var baseUrl = _llm.BaseUrl;
        if (string.IsNullOrEmpty(baseUrl) || !_llm.IsOmni)
            return new OmniTurnResult { Error = "the omni engine is not running" };

        if (pcm16kMono.Length < 2)
            return new OmniTurnResult { Success = true };

        var session = _sessions.GetOrAdd(chatId, id => new RealtimeSession(id, baseUrl, _logger, _config));
        return await session.SpeakAsync(pcm16kMono, voice, instructions, ct);
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var session in _sessions.Values)
            await session.DisposeAsync();
        _sessions.Clear();
    }
}

/// <summary>One live conversation with the omni model.</summary>
public sealed class RealtimeSession : IAsyncDisposable
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly string _id;
    private readonly string _baseUrl;
    private readonly ILogger _logger;
    private readonly IConfiguration _config;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly CancellationTokenSource _lifetime = new();

    private ClientWebSocket? _ws;
    private Task? _reader;
    private TaskCompletionSource<OmniTurnResult>? _pending;
    private MemoryStream? _audio;
    private StringBuilder? _text;
    private int _outputRate = 24000;
    private bool _disposed;

    public RealtimeSession(string id, string baseUrl, ILogger logger, IConfiguration config)
    {
        _id = id;
        _baseUrl = baseUrl;
        _logger = logger;
        _config = config;
    }

    public async Task<OmniTurnResult> SpeakAsync(byte[] pcm, string? voice, string? instructions, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            if (!await EnsureConnectedAsync(voice, instructions, ct))
                return new OmniTurnResult { Error = "cannot open the realtime session" };

            var completion = new TaskCompletionSource<OmniTurnResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            _audio = new MemoryStream();
            _text = new StringBuilder();
            _pending = completion;

            // The audio, in 100 ms frames: the model prefills while it arrives.
            for (var offset = 0; offset < pcm.Length; offset += FrameBytes)
            {
                var length = Math.Min(FrameBytes, pcm.Length - offset);
                await SendAsync(new Dictionary<string, object?>
                {
                    ["type"] = "input_audio_buffer.append",
                    ["audio"] = Convert.ToBase64String(pcm, offset, length),
                }, ct);
            }

            await SendAsync(new Dictionary<string, object?>
            {
                ["type"] = "input_audio_buffer.commit",
            }, ct);

            await SendAsync(new Dictionary<string, object?>
            {
                ["type"] = "response.create",
            }, ct);

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(180));
            return await completion.Task.WaitAsync(timeout.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return new OmniTurnResult { Error = "the omni answer timed out" };
        }
        catch (WebSocketException ex)
        {
            _logger.LogWarning(ex, "Omni session {Id}: the socket failed", _id);
            await ResetAsync();
            return new OmniTurnResult { Error = ex.Message };
        }
        finally
        {
            _pending = null;
            _audio = null;
            _text = null;
            _gate.Release();
        }
    }

    /// <summary>100 ms of PCM16 mono at 16 kHz.</summary>
    private const int FrameBytes = 3200;

    private async Task<bool> EnsureConnectedAsync(string? voice, string? instructions, CancellationToken ct)
    {
        if (_ws?.State == WebSocketState.Open && _reader?.IsCompleted == false)
            return true;

        await ResetAsync();

        var wsUrl = _baseUrl.Replace("https://", "wss://").Replace("http://", "ws://") + "/v1/realtime";
        var ws = new ClientWebSocket();
        try
        {
            await ws.ConnectAsync(new Uri(wsUrl), ct);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Omni session {Id}: cannot connect to {Url}", _id, wsUrl);
            return false;
        }

        _ws = ws;
        // The reader lives for the whole session, not for the request that opened it:
        // tying it to the request token would close the conversation after the first turn.
        _reader = Task.Run(() => ReadLoopAsync(ws, _lifetime.Token));

        // The instructions are the system prompt; the session keeps the turns after it.
        var omni = _config.GetSection("Models:Omni");
        var forceVoice = bool.TryParse(omni["ForceVoice"], out var fv) && fv;
        var defaultVoice = omni["Voice"] ?? "female";
        var chosenVoice = (forceVoice || string.IsNullOrWhiteSpace(voice)) ? defaultVoice : voice!;
        if (!string.Equals(chosenVoice, "male", StringComparison.OrdinalIgnoreCase)) chosenVoice = "female";

        var lang = (omni["Language"] ?? string.Empty).Trim().ToLowerInvariant();
        var forceLang = bool.TryParse(omni["ForceLanguage"], out var fl) && fl && lang.Length > 0;
        var sessionInstructions = forceLang
            ? ((instructions ?? "") + "\n\nSpeak in " + LanguageName(lang) + ".").Trim()
            : instructions ?? string.Empty;

        await SendAsync(new Dictionary<string, object?>
        {
            ["type"] = "session.update",
            ["session"] = new Dictionary<string, object?>
            {
                ["type"] = "realtime",
                ["instructions"] = sessionInstructions,
                ["voice"] = chosenVoice,
                ["output_modalities"] = new[] { "audio", "text" },
                ["audio"] = new Dictionary<string, object?>
                {
                    ["input"] = new Dictionary<string, object?>
                    {
                        ["format"] = new Dictionary<string, object?> { ["rate"] = 16000 },
                    },
                },
            },
        }, ct);

        _logger.LogInformation("Omni session {Id}: open ({Voice})", _id, chosenVoice);
        return true;
    }

    private async Task ReadLoopAsync(ClientWebSocket ws, CancellationToken ct)
    {
        try
        {
            while (ws.State == WebSocketState.Open && !ct.IsCancellationRequested)
            {
                var message = await ReceiveAsync(ws, ct);
                if (message == null) break;
                Handle(message);
                if (_pending?.Task.IsCompleted == true) continue;
            }
        }
        catch (Exception ex) when (ex is WebSocketException or OperationCanceledException or IOException)
        {
            // The session is closed: the pending turn is completed in the finally block.
        }
        finally
        {
            CompletePending(new OmniTurnResult { Error = "the realtime session is closed" });
        }
    }

    /// <summary>Applies one event of the realtime protocol.</summary>
    private void Handle(string message)
    {
        JsonDocument doc;
        try { doc = JsonDocument.Parse(message); }
        catch (JsonException) { return; }

        using (doc)
        {
            var root = doc.RootElement;
            if (!root.TryGetProperty("type", out var typeElement)) return;
            var type = typeElement.GetString();

            switch (type)
            {
                case "session.created":
                case "session.updated":
                    if (root.TryGetProperty("session", out var s)
                        && s.TryGetProperty("audio", out var a)
                        && a.TryGetProperty("output", out var o)
                        && o.TryGetProperty("format", out var f)
                        && f.TryGetProperty("rate", out var r)
                        && r.TryGetInt32(out var rate))
                        _outputRate = rate;
                    break;

                case "response.output_audio.delta":
                    if (_audio != null && root.TryGetProperty("delta", out var d)
                        && d.GetString() is { Length: > 0 } b64)
                    {
                        var bytes = Convert.FromBase64String(b64);
                        _audio.Write(bytes, 0, bytes.Length);
                    }
                    break;

                case "response.output_text.delta":
                    if (_text != null && root.TryGetProperty("delta", out var t) && t.GetString() is { } piece)
                        _text.Append(piece);
                    break;

                case "response.done":
                    CompletePending(new OmniTurnResult
                    {
                        Success = (_audio?.Length ?? 0) > 0 || (_text?.Length ?? 0) > 0,
                        Text = _text?.ToString().Trim() ?? string.Empty,
                        AudioPcm16Mono = _audio?.ToArray() ?? Array.Empty<byte>(),
                        OutputSampleRate = _outputRate,
                        Error = (_audio?.Length ?? 0) > 0 || (_text?.Length ?? 0) > 0
                            ? null
                            : "the omni model produced no answer",
                    });
                    break;

                case "error":
                    _logger.LogWarning("Omni session {Id} error: {Body}", _id, message);
                    CompletePending(new OmniTurnResult { Error = ExtractError(message) });
                    break;
            }
        }
    }

    private void CompletePending(OmniTurnResult result)
    {
        var pending = _pending;
        _pending = null;
        pending?.TrySetResult(result);
    }

    private async Task SendAsync(Dictionary<string, object?> payload, CancellationToken ct)
    {
        var ws = _ws;
        if (ws == null || ws.State != WebSocketState.Open)
            throw new WebSocketException(WebSocketError.ConnectionClosedPrematurely, "the realtime session is closed");

        var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(payload, Json));
        await ws.SendAsync(bytes, WebSocketMessageType.Text, endOfMessage: true, ct);
    }

    private static async Task<string?> ReceiveAsync(ClientWebSocket ws, CancellationToken ct)
    {
        var buffer = new byte[16384];
        await using var stream = new MemoryStream();

        while (true)
        {
            var result = await ws.ReceiveAsync(buffer, ct);
            if (result.MessageType == WebSocketMessageType.Close) return null;
            stream.Write(buffer, 0, result.Count);
            if (result.EndOfMessage) break;
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }

    private async Task ResetAsync()
    {
        if (_ws != null)
        {
            try
            {
                if (_ws.State == WebSocketState.Open)
                    await _ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "reset", CancellationToken.None);
            }
            catch { /* it is going away anyway */ }
            _ws.Dispose();
            _ws = null;
        }

        _reader = null;
        CompletePending(new OmniTurnResult { Error = "the realtime session was reset" });
    }

    /// <summary>The language of the forced instruction: the model card uses the English name.</summary>
    private static string LanguageName(string code) => code switch
    {
        "it" => "Italian",
        "en" => "English",
        "fr" => "French",
        "es" => "Spanish",
        "de" => "German",
        "pt" => "Portuguese",
        _ => code,
    };

    private static string ExtractError(string message)
    {
        try
        {
            using var doc = JsonDocument.Parse(message);
            var root = doc.RootElement;
            if (root.TryGetProperty("error", out var error))
            {
                if (error.TryGetProperty("message", out var msg) && msg.GetString() is { } text)
                    return text;
                return error.ToString();
            }
        }
        catch (JsonException) { }

        return message;
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        try { _lifetime.Cancel(); } catch { /* already disposed */ }
        await ResetAsync();
        _gate.Dispose();
        _lifetime.Dispose();
    }
}