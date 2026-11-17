using System.Diagnostics;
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
    private readonly IWebHostEnvironment? _env;
    private readonly SemaphoreSlim _semaphore = new(1, 1);
    private readonly HttpClient _http = new() { Timeout = Timeout.InfiniteTimeSpan };
    private string _modelFileName;

    private Process? _process;
    private string _baseUrl = "";
    private int _port;
    private bool _loaded;
    private bool _disposed;

    public Task<bool> IsLoaded => Task.FromResult(_loaded);

    public LlamaServerInferenceService(ILogger<LlamaServerInferenceService> logger, IConfiguration config,
        IHardwareCapabilityService hw, IWebHostEnvironment? env = null)
    {
        _logger = logger;
        _config = config;
        _hw = hw;
        _env = env;
        _modelFileName = config["Models:Llm:FileName"] ?? "llm/qwen2.5-0.5b-instruct-q4_k_m.gguf";
    }

    /// <summary>The folder of the llama.cpp build (the one with llama-server.exe).</summary>
    private string? NativeDir => LlamaNative.FindNativeDir(_config["Models:Llm:NativeLibDir"] ?? "llamacpp");

    public async Task LoadAsync(CancellationToken ct = default)
    {
        await _semaphore.WaitAsync(ct);
        try
        {
            if (_loaded) return;

            var llm = _config.GetSection("Models:Llm");
            var basePath = ModelPaths.ResolveBasePath(_config, _env);
            var modelPath = Path.Combine(basePath, _modelFileName);
            if (!File.Exists(modelPath))
            {
                _logger.LogWarning("LLM model not found at {Path}; chat disabled", modelPath);
                return;
            }

            var dir = NativeDir;
            var server = dir != null ? Path.Combine(dir, "llama-server.exe") : null;
            if (server == null || !File.Exists(server))
            {
                _logger.LogWarning("llama-server.exe not found in {Dir}; chat disabled. " +
                                   "Put the CUDA build of llama.cpp in that folder.", dir ?? "(llamacpp)");
                return;
            }

            _port = FreePort();
            _baseUrl = $"http://127.0.0.1:{_port}";
            var ngl = (llm["GpuLayerCount"] is { } g && int.TryParse(g, out var gl)) ? gl
                : (_hw.UseGpu && _hw.CudaAvailable ? 99 : 0);
            var ctx = int.Parse(llm["ContextSize"] ?? "4096");
            var threads = int.Parse(llm["Threads"] ?? (_hw.CpuThreads > 0 ? _hw.CpuThreads.ToString() : "4"));

            var args = new List<string>
            {
                "-m", modelPath,
                "-ngl", ngl.ToString(),
                "-c", ctx.ToString(),
                "-t", threads.ToString(),
                "--host", "127.0.0.1",
                "--port", _port.ToString(),
                "--no-webui"
            };
            var psi = new ProcessStartInfo(server)
            {
                UseShellExecute = false,
                WorkingDirectory = dir,
                CreateNoWindow = true,
                RedirectStandardOutput = false,
                RedirectStandardError = false
            };
            foreach (var a in args) psi.ArgumentList.Add(a);

            _process = new Process { StartInfo = psi };
            _process.Start();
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
            return json.Contains("\"ok\"", StringComparison.OrdinalIgnoreCase)
                   || json.Contains("ok", StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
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
        return sb.ToString();
    }

    public async IAsyncEnumerable<string> StreamAsync(ChatCompletionRequest req, CancellationToken ct = default)
    {
        if (!_loaded || _baseUrl.Length == 0)
            throw new ModelNotLoadedException("The LLM is not loaded: put the CUDA build of llama.cpp in the llamacpp folder.");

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
                ["stream"] = true
            };

            using var request = new HttpRequestMessage(HttpMethod.Post, $"{_baseUrl}/completion")
            {
                Content = JsonContent.Create(body)
            };
            using var resp = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            if (!resp.IsSuccessStatusCode)
            {
                var err = await resp.Content.ReadAsStringAsync(ct);
                _logger.LogWarning("llama-server answered {Code}: {Body}", (int)resp.StatusCode, err);
                throw new ModelNotLoadedException($"llama-server error {(int)resp.StatusCode}");
            }

            await using var stream = await resp.Content.ReadAsStreamAsync(ct);
            using var reader = new StreamReader(stream, Encoding.UTF8);
            var think = new ThinkFilter();
            int dropped = 0;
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

                if (delta is { Length: > 0 })
                {
                    var clean = think.Filter(delta);
                    if (clean.Length > 0)
                    {
                        if (think.WasFiltering) dropped++;
                        yield return clean;
                    }
                }
                if (stop) break;
            }
            var tail = think.Flush();
            if (tail.Length > 0) yield return tail;
            if (dropped > 0) _logger.LogInformation("The reasoning of the model was dropped ({N} chunks)", dropped);
        }
        finally
        {
            _semaphore.Release();
        }
    }

    public async Task SwitchModelAsync(string fileName, CancellationToken ct = default)
    {
        await StopAsync(ct);
        _modelFileName = fileName;
        _config["Models:Llm:FileName"] = fileName;
        PersistModelChoice(fileName);
        await LoadAsync(ct);
    }

    /// <summary>The same model, started again (the "reload" of the old backend).</summary>
    public async Task ReloadAsync(CancellationToken ct = default)
    {
        await StopAsync(ct);
        await LoadAsync(ct);
    }

    private void PersistModelChoice(string fileName)
    {
        var path = _env != null ? Path.Combine(_env.ContentRootPath, "appsettings.json") : "appsettings.json";
        if (!File.Exists(path)) path = Path.GetFullPath("appsettings.json");
        if (!File.Exists(path)) return;
        try
        {
            var node = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(path)) as System.Text.Json.Nodes.JsonObject
                       ?? new System.Text.Json.Nodes.JsonObject();
            if (node["Models"] is not System.Text.Json.Nodes.JsonObject models)
            {
                models = new System.Text.Json.Nodes.JsonObject();
                node["Models"] = models;
            }
            if (models["Llm"] is not System.Text.Json.Nodes.JsonObject llm)
            {
                llm = new System.Text.Json.Nodes.JsonObject();
                models["Llm"] = llm;
            }
            llm["FileName"] = fileName;
            var tmp = path + ".tmp";
            File.WriteAllText(tmp, node.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
            File.Copy(tmp, path, overwrite: true);
            File.Delete(tmp);
            _logger.LogInformation("The LLM model is now {FileName} (saved in {Path})", fileName, path);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "The LLM model choice cannot be saved in {Path}", path);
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
        }
    }

    private static string BuildPrompt(List<ChatMessage> messages)
    {
        var sb = new StringBuilder();
        foreach (var m in messages)
            sb.Append($"<|im_start|>{m.Role}\n{m.Content}<|im_end|>\n");
        sb.Append("<|im_start|>assistant\n");
        return sb.ToString();
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        await StopAsync();
        _http.Dispose();
        _semaphore.Dispose();
    }
}