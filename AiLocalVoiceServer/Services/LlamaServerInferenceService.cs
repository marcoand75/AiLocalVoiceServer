using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using AiLocalVoiceServer.Models;

namespace AiLocalVoiceServer.Services;

/// <summary>
/// The LLM runs in <c>llama-server.exe</c> — the executable of the llama.cpp build that
/// lives in the "llamacpp" folder, with CUDA support. This backend speaks HTTP with it:
/// the build can be replaced (or updated) without touching this project, and the version
/// of the library does not have to match anything.
///
/// The old backend (LLamaSharp, in-process) is kept in ChatInferenceService for reference:
/// it is faster to start, but its native library must match the version of the package,
/// and with a build that does not match, the model load crashes the process.
/// </summary>
public sealed class LlamaServerInferenceService : IChatInferenceService, IAsyncDisposable
{
    private readonly ILogger<LlamaServerInferenceService> _logger;
    private readonly IConfiguration _config;
    private readonly IHardwareCapabilityService _hw;
    private readonly IAppSettingsStore _settings;
    private readonly IWebHostEnvironment? _env;
    private readonly SemaphoreSlim _semaphore = new(1, 1);
    private readonly HttpClient _http = new() { Timeout = Timeout.InfiniteTimeSpan };
    private Process? _process;
    private string _baseUrl = "";
    private int _port;
    private bool _loaded;
    private bool _isOmni;
    private bool _disposed;

    public Task<bool> IsLoaded => Task.FromResult(_loaded);

    /// <summary>The base URL of llama-server, or null when it is not running.</summary>
    public string? BaseUrl => _loaded && _baseUrl.Length > 0 ? _baseUrl : null;

    /// <summary>True when the loaded model is LFM3-Omni (audio in and out).</summary>
    public bool IsOmni => _isOmni;

    public LlamaServerInferenceService(ILogger<LlamaServerInferenceService> logger, IConfiguration config,
        IHardwareCapabilityService hw, IAppSettingsStore settings, IWebHostEnvironment? env = null)
    {
        _logger = logger;
        _config = config;
        _hw = hw;
        _settings = settings;
        _env = env;
    }

    /// <summary>
    /// The LLM model file name. It is read from the live settings at every load, so a model
    /// changed from the dashboard is used by the next Start/Restart without rebuilding the
    /// service (the DI singletons are created once at startup).
    /// </summary>
    private string ModelFileName =>
        _settings.Current.Engines?.Llm?.FileName
        ?? _config["Models:Llm:FileName"]
        ?? "llm/qwen2.5-0.5b-instruct-q4_k_m.gguf";

    /// <summary>The folder of the llama.cpp build (the one with llama-server.exe).</summary>
    private string? NativeDir => LlamaNative.FindNativeDir(_config["Models:Llm:NativeLibDir"] ?? "llamacpp");

    public async Task LoadAsync(CancellationToken ct = default)
    {
        await _semaphore.WaitAsync(ct);
        try
        {
            if (_loaded) return;

            var llm = _config.GetSection("Models:Llm");
            var omni = _config.GetSection("Models:Omni");
            var basePath = ModelPaths.ResolveBasePath(_config, _env);

            // text (the default): a chat model only. omni: LFM3-Omni-2B, one model for the
            // chat, the recognition and the synthesis (audio in and out).
            _isOmni = string.Equals(_config["Models:Llm:Provider"], "omni", StringComparison.OrdinalIgnoreCase);

            int ngl;
            int ctx;
            int threads;
            string modelPath;
            string? mmprojPath = null;
            float temperature = 0f;

            if (_isOmni)
            {
                var omniSettings = _settings.Current.Engines?.Omni;
                var modelFile = !string.IsNullOrWhiteSpace(omniSettings?.Model)
                    ? omniSettings!.Model!
                    : (omni["Model"] ?? "llm/LFM3-Omni-2B-Q4_0.gguf");
                var mmprojFile = !string.IsNullOrWhiteSpace(omniSettings?.Mmproj)
                    ? omniSettings!.Mmproj!
                    : (omni["Mmproj"] ?? "llm/mmproj-LFM3-Omni-2B-Q4_0.gguf");

                modelPath = Path.Combine(basePath, modelFile);
                mmprojPath = Path.Combine(basePath, mmprojFile);

                ngl = (!_hw.UseGpu || !_hw.CudaAvailable)
                    ? 0
                    : (omniSettings?.NGpuLayers
                        ?? (omni["NGpuLayers"] is { } og && int.TryParse(og, out var ogl) ? ogl : 99));
                ctx = omniSettings?.ContextSize
                    ?? (omni["ContextSize"] is { } oc && int.TryParse(oc, out var ocv) ? ocv : 16384);
                threads = omniSettings?.Threads
                    ?? (omni["Threads"] is { } ot && int.TryParse(ot, out var otv) ? otv : (_hw.CpuThreads > 0 ? _hw.CpuThreads : 4));
                temperature = omniSettings?.Temperature
                    ?? (omni["Temperature"] is { } ote && float.TryParse(ote, NumberStyles.Float, CultureInfo.InvariantCulture, out var otev) ? otev : 0f);

                if (!File.Exists(modelPath))
                {
                    _logger.LogWarning("LFM3-Omni model not found at {Path}; the omni engine stays disabled", modelPath);
                    _isOmni = false;
                    return;
                }
                if (!File.Exists(mmprojPath))
                {
                    _logger.LogWarning("LFM3-Omni projector not found at {Path}; the omni engine stays disabled", mmprojPath);
                    _isOmni = false;
                    return;
                }
            }
            else
            {
                modelPath = Path.Combine(basePath, ModelFileName);
                ngl = (!_hw.UseGpu || !_hw.CudaAvailable)
                    ? 0
                    : ((llm["GpuLayerCount"] is { } g && int.TryParse(g, out var gl)) ? gl : 99);
                ctx = int.TryParse(llm["ContextSize"], out var c) && c > 0 ? c : 4096;
                threads = int.TryParse(llm["Threads"], out var th) && th > 0 ? th : (_hw.CpuThreads > 0 ? _hw.CpuThreads : 4);

                if (!File.Exists(modelPath))
                {
                    _logger.LogWarning("LLM model not found at {Path}; chat disabled", modelPath);
                    return;
                }
            }

            var dir = NativeDir;
            if (_isOmni && !string.IsNullOrWhiteSpace(_settings.Current.Engines?.Omni?.LlamaDir))
            {
                var custom = _settings.Current.Engines.Omni.LlamaDir;
                dir = !string.IsNullOrWhiteSpace(custom)
                    ? (Path.IsPathRooted(custom) ? custom : Path.GetFullPath(Path.Combine(_env?.ContentRootPath ?? AppContext.BaseDirectory, custom)))
                    : dir;
            }
            var server = dir != null ? Path.Combine(dir, "llama-server.exe") : null;
            if (server == null || !File.Exists(server))
            {
                _logger.LogWarning("llama-server.exe not found in {Dir}; chat disabled. " +
                                   "Put the CUDA build of llama.cpp in that folder.", dir ?? "(llamacpp)");
                return;
            }

            _port = FreePort();
            CleanupOrphanedServers(server);
            _baseUrl = $"http://127.0.0.1:{_port}";

            var args = new List<string>
            {
                "-m", modelPath,
                "-ngl", ngl.ToString(),
                "-c", ctx.ToString(),
                "-t", threads.ToString(),
                "--host", "127.0.0.1",
                "--port", _port.ToString()
            };
            // Strict CPU-only: -ngl 0 alone does NOT disable CUDA device selection or
            // mmproj offloading (which defaults to following --device).
            if (ngl == 0)
            {
                if (SupportsFlag(server, "--device"))
                {
                    args.Add("--device");
                    args.Add("none");
                }
            }
            // The projector is what makes the server listen: without it there is no audio in.
            if (mmprojPath != null)
            {
                args.Add("--mmproj");
                args.Add(mmprojPath);
                if (ngl == 0 && SupportsFlag(server, "--no-mmproj-offload"))
                    args.Add("--no-mmproj-offload");
            }
            // LFM3-Omni is not a reasoning model: with reasoning on its turns open with a
            // think block that the voice clients would hear. Older builds have no such flag.
            if (_isOmni)
            {
                if (SupportsReasoning(server))
                {
                    args.Add("--reasoning");
                    args.Add("off");
                }
                else
                {
                    _logger.LogWarning("llama-server has no --reasoning flag ({Server}): the omni turns may include think blocks", server);
                }
                args.Add("--temp");
                args.Add(temperature.ToString("0.###", CultureInfo.InvariantCulture));
            }
            args.Add("--no-webui");
            var psi = new ProcessStartInfo(server)
            {
                UseShellExecute = false,
                WorkingDirectory = dir,
                CreateNoWindow = true,
                RedirectStandardOutput = false,
                RedirectStandardError = false
            };
            if (ngl == 0)
            {
                // Guarantee 0 VRAM / 0% GPU usage even with CUDA-enabled llama.cpp builds.
                psi.Environment["CUDA_VISIBLE_DEVICES"] = "-1";
            }
            foreach (var a in args) psi.ArgumentList.Add(a);

            _process = new Process { StartInfo = psi };
            _process.Start();

            // If this process dies (crash, kill, console closed) Windows kills llama-server too:
            // no more orphaned engines holding the GPU and the model file.
            ProcessGuard.Assign(_process);

            _logger.LogInformation("llama-server started: {Args}", string.Join(" ", args));

            // The model can take a while to load on the GPU: wait for the health endpoint.
            var deadline = DateTime.UtcNow.AddSeconds(240);
            while (DateTime.UtcNow < deadline && !ct.IsCancellationRequested)
            {
                if (_process.HasExited)
                {
                    _logger.LogError("llama-server exited with code {Code} while loading", _process.ExitCode);
                    return;
                }
                if (await ProbeHealthAsync(ct)) { _loaded = true; _logger.LogInformation("LLM ready on {Url} (GPU layers: {N})", _baseUrl, ngl); return; }
                await Task.Delay(500, ct);
            }
            _logger.LogError("llama-server did not become ready in time on {Url}", _baseUrl);
        }
        finally
        {
            _semaphore.Release();
        }
    }

    private async Task<bool> ProbeHealthAsync(CancellationToken ct)
    {
        try
        {
            using var resp = await _http.GetAsync($"{_baseUrl}/health", ct);
            if (!resp.IsSuccessStatusCode) return false;
            var json = await resp.Content.ReadAsStringAsync(ct);
            try
            {
                using var doc = JsonDocument.Parse(json);
                return doc.RootElement.TryGetProperty("status", out var status)
                    && string.Equals(status.GetString(), "ok", StringComparison.OrdinalIgnoreCase);
            }
            catch (JsonException)
            {
                return false;
            }
        }
        catch { return false; }
    }

    /// <summary>
    /// True when this llama-server knows --reasoning (b11960+). The omni model needs it,
    /// because it is not a reasoning model and its think blocks would be spoken.
    /// </summary>
    private static bool SupportsReasoning(string server) => SupportsFlag(server, "--reasoning");

    private static bool SupportsFlag(string server, string flag)
    {
        try
        {
            var psi = new ProcessStartInfo(server)
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            psi.ArgumentList.Add("--help");

            using var process = Process.Start(psi);
            if (process == null) return false;

            // Both pipes are drained before waiting: the help is small but the buffer is not.
            var stdout = process.StandardOutput.ReadToEndAsync();
            var stderr = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(5000))
            {
                try { process.Kill(entireProcessTree: true); } catch { /* it is going away */ }
                return false;
            }

            return stdout.GetAwaiter().GetResult().Contains(flag, StringComparison.Ordinal)
                || stderr.GetAwaiter().GetResult().Contains(flag, StringComparison.Ordinal);
        }
        catch
        {
            return false;
        }
    }

    private static int FreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try { return ((IPEndPoint)listener.LocalEndpoint).Port; }
        finally { listener.Stop(); }
    }

    public async Task<string> CompleteAsync(ChatCompletionRequest req, CancellationToken ct = default)
    {
        var sb = new StringBuilder();
        await foreach (var token in StreamAsync(req, ct)) sb.Append(token);
        // The models that end with a marker can leave the backslash that preceded it, or a
        // fragment of the marker itself: none of that is part of the answer, and the device
        // would read it out loud.
        var text = sb.ToString();
        var cut = MarkerIndex(text);
        if (cut >= 0) text = text[..cut];
        return text.TrimEnd('\\', ' ', '\t', '\r', '\n', '|', '>');
    }

    /// <summary>
    /// Where the end marker of the answer begins (the standard ChatML one, or the fragment
    /// that some models write as plain text): -1 when there is none.
    /// </summary>
    private static int MarkerIndex(string text)
    {
        var cut = text.LastIndexOf("<|", StringComparison.Ordinal);
        // Some models write the end token as text without the opening: the tail is still
        // a marker, not an answer.
        foreach (var tail in new[] { "|>", "end|>" })
        {
            var k = text.LastIndexOf(tail, StringComparison.Ordinal);
            if (k >= 0 && k + tail.Length >= text.Length - 2 && (cut < 0 || k < cut)) cut = k;
        }
        return cut;
    }

    public async IAsyncEnumerable<string> StreamAsync(ChatCompletionRequest req, CancellationToken ct = default)
    {
        if (!_loaded || _baseUrl.Length == 0)
            throw new ModelNotLoadedException("The LLM is not loaded: put the CUDA build of llama.cpp in the llamacpp folder.");

        // The omni model has its own chat template: the messages go to the server as they
        // are, not through the ChatML prompt built for the text models.
        if (_isOmni)
        {
            await foreach (var token in StreamOmniAsync(req, ct)) yield return token;
            yield break;
        }

        await _semaphore.WaitAsync(ct);
        try
        {
            var body = new Dictionary<string, object?>
            {
                ["prompt"] = BuildPrompt(req.Messages),
                ["n_predict"] = req.MaxTokens,
                ["temperature"] = req.Temperature <= 0 ? 0.7 : req.Temperature,
                ["top_p"] = 0.9,
                ["top_k"] = 40,
                ["repeat_penalty"] = 1.1,
                ["seed"] = Environment.TickCount,
                ["cache_prompt"] = true,
                // The prompt is ChatML: the answer ends at the end token. Without this the
                // model can write it as text and it ends up in the balloon.
                ["stop"] = new[] { "⍰", "<|im_start|>" },
                ["stream"] = true
            };

            using var request = new HttpRequestMessage(HttpMethod.Post, $"{_baseUrl}/completion")
            {
                Content = JsonContent.Create(body)
            };

            HttpResponseMessage resp;
            try
            {
                resp = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            }
            catch (HttpRequestException ex)
            {
                // llama-server is not listening (crashed, stopped, or still starting): the
                // client gets a clear 503 instead of an unhandled 500.
                _loaded = false;
                _logger.LogError(ex, "llama-server is not reachable at {Url}: the LLM engine is stopped", _baseUrl);
                throw new ModelNotLoadedException(
                    "The LLM engine is not reachable (llama-server stopped): start it with POST /api/services/llm/start.");
            }

            using (resp)
            {
            if (!resp.IsSuccessStatusCode)
            {
                var err = await resp.Content.ReadAsStringAsync(ct);
                _logger.LogWarning("llama-server answered {Code}: {Body}", (int)resp.StatusCode, err);
                throw new ModelNotLoadedException($"llama-server error {(int)resp.StatusCode}");
            }

            await using var stream = await resp.Content.ReadAsStreamAsync(ct);
            using var reader = new StreamReader(stream, Encoding.UTF8);
            var think = new ThinkFilter();
            var mark = new StringBuilder();
            int dropped = 0;
            bool ended = false;  // the end marker arrived: the answer is over
            while (!ct.IsCancellationRequested)
            {
                var line = await reader.ReadLineAsync(ct);
                if (line == null) break;
                if (line.Length < 6 || !line.StartsWith("data:")) continue;
                var payload = line[5..].Trim();
                if (payload.Length == 0) continue;
                if (payload == "[DONE]") break;

                string? delta;
                bool stop;
                try
                {
                    using var doc = JsonDocument.Parse(payload);
                    var root = doc.RootElement;
                    delta = root.TryGetProperty("content", out var c) ? c.GetString() : null;
                    stop = root.TryGetProperty("stop", out var s) && s.ValueKind == JsonValueKind.True;
                }
                catch (JsonException) { continue; }

                // The ChatML end marker written as text: everything from it on is not part
                // of the answer. The marker can be split between two chunks, so once it
                // appears the rest of the stream is ignored.
                if (delta is { Length: > 0 })
                {
                    // The end marker: everything from it on is not part of the answer. Some
                    // models write it as text without the opening (or split in two chunks),
                    // so the tail of the chunk counts too, and the stream ends there.
                    var marker = MarkerIndex(delta);
                    if (marker >= 0)
                    {
                        delta = delta[..marker];
                        ended = true;
                    }
                    var clean = think.Filter(CleanMarkers(delta, mark));
                    if (clean.Length > 0)
                    {
                        if (think.WasFiltering) dropped++;
                        yield return clean;
                    }
                }
                if (stop || ended) break;
            }
            var tail = think.Flush();
            if (tail.Length > 0) yield return tail;
            if (dropped > 0) _logger.LogInformation("The reasoning of the model was dropped ({N} chunks)", dropped);
            }
        }
        finally
        {
            _semaphore.Release();
        }
    }

    /// <summary>
    /// The ChatML markers must never reach the client: llama.cpp can write them as text
    // (the stop sequence is the first defence, this is the second). A marker split between
    /// two chunks is held back until the next one, like the reasoning filter.
    /// </summary>
    private static string CleanMarkers(string text, StringBuilder mark)
    {
        if (text.Length == 0) return string.Empty;
        var s = mark.Append(text).ToString();
        mark.Clear();

        var sb = new StringBuilder(s.Length);
        int i = 0;
        while (i < s.Length)
        {
            int start = s.IndexOf("<|", i, StringComparison.Ordinal);
            if (start < 0)
            {
                sb.Append(s, i, s.Length - i);
                break;
            }
            int end = s.IndexOf("|>", start + 2, StringComparison.Ordinal);
            if (end < 0)
            {
                // The marker is not complete yet (it can be split in two chunks): what is
                // before it is text, the rest waits for the next chunk.
                sb.Append(s, i, start - i);
                mark.Append(s, start, s.Length - start);
                break;
            }
            sb.Append(s, i, start - i);
            i = end + 2;
        }

        // A "<" at the very end can be the beginning of a marker: it waits too.
        if (mark.Length == 0)
        {
            var t = sb.ToString();
            if (t.EndsWith("<"))
            {
                mark.Append("<");
                sb.Length -= 1;
            }
        }
        return sb.ToString();
    }

    /// <summary>
    /// Chat with the omni model: the messages are sent as they are (the server applies the
    /// chat template of LFM3-Omni) and the answer is read from the OpenAI-compatible stream.
    /// </summary>
    private async IAsyncEnumerable<string> StreamOmniAsync(ChatCompletionRequest req, CancellationToken ct = default)
    {
        await _semaphore.WaitAsync(ct);
        try
        {
            var body = new Dictionary<string, object?>
            {
                ["model"] = "omni",
                ["messages"] = BuildOmniMessages(req.Messages),
                ["max_tokens"] = req.MaxTokens,
                ["temperature"] = req.Temperature <= 0 ? 0.0 : req.Temperature,
                ["stream"] = true,
            };

            using var request = new HttpRequestMessage(HttpMethod.Post, $"{_baseUrl}/v1/chat/completions")
            {
                Content = JsonContent.Create(body)
            };

            HttpResponseMessage resp;
            try
            {
                resp = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            }
            catch (HttpRequestException ex)
            {
                _loaded = false;
                _logger.LogError(ex, "llama-server is not reachable at {Url}: the omni engine is stopped", _baseUrl);
                throw new ModelNotLoadedException(
                    "The omni engine is not reachable (llama-server stopped): start it with POST /api/services/llm/start.");
            }

            using (resp)
            {
                if (!resp.IsSuccessStatusCode)
                {
                    var err = await resp.Content.ReadAsStringAsync(ct);
                    _logger.LogWarning("llama-server answered {Code}: {Body}", (int)resp.StatusCode, err);
                    throw new ModelNotLoadedException($"llama-server error {(int)resp.StatusCode}");
                }

                await using var stream = await resp.Content.ReadAsStreamAsync(ct);
                using var reader = new StreamReader(stream, Encoding.UTF8);
                while (!ct.IsCancellationRequested)
                {
                    var line = await reader.ReadLineAsync(ct);
                    if (line == null) break;
                    if (line.Length < 6 || !line.StartsWith("data:")) continue;
                    var payload = line[5..].Trim();
                    if (payload.Length == 0) continue;
                    if (payload == "[DONE]") break;

                    string? delta;
                    try
                    {
                        using var doc = JsonDocument.Parse(payload);
                        var root = doc.RootElement;
                        delta = root.TryGetProperty("choices", out var choices)
                                && choices.ValueKind == JsonValueKind.Array
                                && choices.GetArrayLength() > 0
                                && choices[0].TryGetProperty("delta", out var d)
                                && d.TryGetProperty("content", out var c)
                            ? c.GetString()
                            : null;
                    }
                    catch (JsonException) { continue; }

                    if (!string.IsNullOrEmpty(delta)) yield return delta;
                }
            }
        }
        finally
        {
            _semaphore.Release();
        }
    }

    /// <summary>The messages for the omni model, with the system prompt when the client sent none.</summary>
    private List<Dictionary<string, string>> BuildOmniMessages(List<ChatMessage> messages)
    {
        var list = new List<Dictionary<string, string>>();
        var hasSystem = messages.Exists(m => string.Equals(m.Role, "system", StringComparison.OrdinalIgnoreCase));
        if (!hasSystem && !string.IsNullOrWhiteSpace(OmniSystemPrompt))
            list.Add(new Dictionary<string, string> { ["role"] = "system", ["content"] = OmniSystemPrompt });

        // The 2B omni model loses the thread when too many turns are re-sent as text: only
        // the recent ones travel (the system message, if any, is kept).
        const int maxMessages = 8;
        var start = Math.Max(0, messages.Count - maxMessages);
        for (var i = start; i < messages.Count; i++)
        {
            var m = messages[i];
            list.Add(new Dictionary<string, string>
            {
                ["role"] = string.IsNullOrWhiteSpace(m.Role) ? "user" : m.Role,
                ["content"] = m.Content ?? string.Empty,
            });
        }
        return list;
    }

    /// <summary>The character of the omni assistant (Models:Omni:SystemPrompt, else the global one).</summary>
    private string OmniSystemPrompt =>
        (_config["Models:Omni:SystemPrompt"] ?? _config["Defaults:SystemPrompt"] ?? "").Trim();

    public async Task SwitchModelAsync(string fileName, CancellationToken ct = default)
    {
        // Persist and validate first: a failed engine start must not leave the dashboard
        // showing a selection that was never saved.
        _settings.SetLlmModel(fileName);
        await StopAsync(ct);
        await LoadAsync(ct);
    }

    /// <summary>The same model, started again (the "reload" of the old backend).</summary>
    public async Task ReloadAsync(CancellationToken ct = default)
    {
        await StopAsync(ct);
        await LoadAsync(ct);
    }

    /// <summary>
    /// Removes the llama-server processes left behind by a previous run of this server:
    /// they keep the GPU and the model file busy and make the next start fail or slow down.
    /// Only the processes started before this one and belonging to the same llama.cpp folder
    /// are touched, so a second instance that is running is never killed.
    /// </summary>
    private void CleanupOrphanedServers(string serverExe)
    {
        try
        {
            var ourStart = Process.GetCurrentProcess().StartTime;
            var serverDir = Path.GetDirectoryName(serverExe);
            if (string.IsNullOrEmpty(serverDir)) return;

            foreach (var candidate in Process.GetProcessesByName("llama-server"))
            {
                try
                {
                    if (candidate.StartTime >= ourStart) continue;
                    var path = candidate.MainModule?.FileName;
                    if (string.IsNullOrEmpty(path)) continue;
                    if (!string.Equals(Path.GetDirectoryName(path), serverDir, StringComparison.OrdinalIgnoreCase)) continue;

                    candidate.Kill(entireProcessTree: true);
                    _logger.LogWarning("Removed an orphan llama-server (pid {Pid}) left by a previous run", candidate.Id);
                }
                catch
                {
                    // Access denied or the process ended: nothing to do.
                }
                finally
                {
                    candidate.Dispose();
                }
            }
        }
        catch
        {
            // The cleanup is best effort: a failure here must not stop the engine.
        }
    }

    public async Task StopAsync(CancellationToken ct = default)
    {
        if (_process == null) { _loaded = false; return; }
        try
        {
            if (!_process.HasExited)
            {
                _process.Kill(entireProcessTree: true);
                await _process.WaitForExitAsync(ct);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "llama-server did not stop cleanly");
        }
        finally
        {
            _process.Dispose();
            _process = null;
            _loaded = false;
            _isOmni = false;
        }
    }

    private string BuildPrompt(List<ChatMessage> messages)
    {
        var sb = new StringBuilder();
        // The character of the assistant: the prompt of the server (the web page writes it
        // in the defaults). A client that sends its own system message wins: it asked for
        // something precise and it must not be overwritten.
        var system = SystemPrompt;
        var hasSystem = messages.Exists(m => string.Equals(m.Role, "system", StringComparison.OrdinalIgnoreCase));
        if (!hasSystem && !string.IsNullOrWhiteSpace(system))
            sb.Append("<|im_start|>system\n").Append(system).Append("<|im_end|>\n");

        foreach (var m in messages)
            sb.Append($"<|im_start|>{m.Role}\n{m.Content}<|im_end|>\n");
        sb.Append("<|im_start|>assistant\n");
        return sb.ToString();
    }

    /// <summary>The system prompt of the server, read at every request (the defaults save it).</summary>
    private string SystemPrompt =>
        (_config["Defaults:SystemPrompt"] ?? _config["Models:Llm:SystemPrompt"] ?? "").Trim();

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        await StopAsync();
        _http.Dispose();
        _semaphore.Dispose();
    }
}