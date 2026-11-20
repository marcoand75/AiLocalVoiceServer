using System.Diagnostics;
using System.Text;
using System.Collections.Generic;
using LLama;
using LLama.Common;
using LLama.Sampling;
using AiLocalVoiceServer.Models;

namespace AiLocalVoiceServer.Services;

public class ChatInferenceService : IChatInferenceService
{
    private readonly ILogger<ChatInferenceService> _logger;
    private readonly IConfiguration _config;
    private readonly IHardwareCapabilityService _hw;
    private readonly IWebHostEnvironment? _env;
    private readonly SemaphoreSlim _semaphore = new(1, 1);
    private LLamaWeights? _weights;
    private LLamaContext? _context;
    private StatelessExecutor? _executor;
    private string _modelFileName;
    private bool _disposed;

    public Task<bool> IsLoaded => Task.FromResult(_context != null);

    // The in-process backend has no HTTP server to share: the omni mode is a feature of
    // the llama-server backend (LlamaServerInferenceService).
    public string? BaseUrl => null;
    public bool IsOmni => false;

    public ChatInferenceService(ILogger<ChatInferenceService> logger, IConfiguration config, IHardwareCapabilityService hw, IWebHostEnvironment? env = null)
    {
        _logger = logger;
        _config = config;
        _hw = hw;
        _env = env;
        _modelFileName = config["Models:Llm:FileName"] ?? "llm/qwen2.5-0.5b-instruct-q4_k_m.gguf";
    }

    public async Task LoadAsync(CancellationToken ct = default)
    {
        await _semaphore.WaitAsync(ct);
        try
        {
            if (_context != null) return;

            var models = _config.GetSection("Models");
            var llm = models.GetSection("Llm");
            var basePath = ModelPaths.ResolveBasePath(_config, _env);
            var modelPath = Path.Combine(basePath, _modelFileName);

            if (!File.Exists(modelPath))
            {
                _logger.LogWarning("LLM model not found at {Path}; chat disabled", modelPath);
                return;
            }

            var param = new ModelParams(modelPath)
            {
                ContextSize = (uint?)int.Parse(llm["ContextSize"] ?? "4096"),
                BatchSize = (uint)int.Parse(llm["BatchSize"] ?? "512"),
                GpuLayerCount = (llm["GpuLayerCount"] is { } g && int.TryParse(g, out var gl)) ? gl
                    : (_hw.UseGpu && _hw.CudaAvailable ? _hw.RecommendedGpuLayers(379, 512) : 0),
                MainGpu = 0,
                Threads = int.Parse(llm["Threads"] ?? "4")
            };

            _weights = await LLamaWeights.LoadFromFileAsync(param, ct);
            _context = new LLamaContext(_weights, param);
            _executor = new StatelessExecutor(_weights, param);
            _logger.LogInformation("LLM context loaded: {Path}", modelPath);
        }
        finally
        {
            _semaphore.Release();
        }
    }

    public async Task ReloadAsync(CancellationToken ct = default)
    {
        await _semaphore.WaitAsync(ct);
        try
        {
            if (_executor is IDisposable d) d.Dispose();
            _context?.Dispose();
            _weights?.Dispose();
            _executor = null;
            _context = null;
            _weights = null;
        }
        finally
        {
            _semaphore.Release();
        }
        await LoadAsync(ct);
    }

    public async Task StopAsync(CancellationToken ct = default)
    {
        await _semaphore.WaitAsync(ct);
        try
        {
            if (_executor is IDisposable d) d.Dispose();
            _context?.Dispose();
            _weights?.Dispose();
            _executor = null;
            _context = null;
            _weights = null;
        }
        finally
        {
            _semaphore.Release();
        }
    }
    public async IAsyncEnumerable<string> StreamAsync(ChatCompletionRequest req, CancellationToken ct = default)
    {
        if (_executor == null)
        {
            throw new ModelNotLoadedException("LLM model is not loaded. Place the GGUF file under the configured Models:BasePath.");
        }

        await _semaphore.WaitAsync(ct);
        try
        {
            var prompt = BuildPrompt(req.Messages);
            var pipeline = new DefaultSamplingPipeline
            {
                Temperature = req.Temperature,
                TopP = 0.9f,
                TopK = 40,
                RepeatPenalty = 1.1f,
                PresencePenalty = 0.0f,
                FrequencyPenalty = 0.0f,
                Seed = (uint)Environment.TickCount
            };

            var inferParams = new InferenceParams
            {
                MaxTokens = req.MaxTokens,
                SamplingPipeline = pipeline
            };

            // The models that think out loud write the reasoning before the answer: it is
            // dropped here, so every caller (the chat, the voice chat, the stream) sends
            // only the real reply - the device would otherwise speak the reasoning.
            var think = new ThinkFilter();
            int dropped = 0;
            await foreach (var token in _executor.InferAsync(prompt, inferParams, ct))
            {
                var clean = think.Filter(token);
                if (clean.Length == 0) continue;
                if (think.WasFiltering) dropped++;
                yield return clean;
            }
            var tail = think.Flush();
            if (tail.Length > 0) yield return tail;
            if (dropped > 0)
                _logger.LogInformation("The reasoning of the model was dropped from the answer ({Chunks} chunks)", dropped);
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
        await LoadAsync(ct);
        PersistModelChoice(fileName);
    }

    /// <summary>The model chosen from the web page survives a restart of the server.</summary>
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

    public async Task<string> CompleteAsync(ChatCompletionRequest req, CancellationToken ct = default)
    {
        var sb = new StringBuilder();
        await foreach (var token in StreamAsync(req, ct))
        {
            sb.Append(token);
        }
        return sb.ToString();
    }

    private static string BuildPrompt(List<ChatMessage> messages)
    {
        var sb = new StringBuilder();
        foreach (var m in messages)
        {
            sb.Append($"<|im_start|>{m.Role}\n{m.Content}<|im_end|>\n");
        }
        sb.Append("<|im_start|>assistant\n");
        return sb.ToString();
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        await _semaphore.WaitAsync();
        try
        {
            if (_executor is IDisposable d) d.Dispose();
            _context?.Dispose();
            _weights?.Dispose();
            _executor = null;
            _context = null;
            _weights = null;
        }
        finally
        {
            _semaphore.Release();
        }
    }
}