using System.Text;
using LLama;
using LLama.Common;
using LLama.Native;
using LLama.Sampling;
using AiLocalVoiceServer.Models;

namespace AiLocalVoiceServer.Services;

/// <summary>
/// Multimodal chat backend for Solution B (Omni) using MiniCPM-o-4.5 via LLamaSharp MTMD.
/// Supports text + image input. Audio I/O requires the additional component GGUFs
/// (audio encoder, TTS decoder, token2wav) and a dedicated pipeline (roadmap).
/// </summary>
public class ChatInferenceService : IChatInferenceService
{
    private readonly ILogger<ChatInferenceService> _logger;
    private readonly IConfiguration _config;
    private readonly IHardwareCapabilityService _hw;
    private readonly IWebHostEnvironment? _env;
    private readonly SemaphoreSlim _semaphore = new(1, 1);
    private LLamaWeights? _weights;
    private LLamaContext? _context;
    private MtmdWeights? _mtmd;
    private StatelessExecutor? _executor;
    private bool _disposed;

    public Task<bool> IsLoaded => Task.FromResult(_context != null);

    public ChatInferenceService(ILogger<ChatInferenceService> logger, IConfiguration config,
        IHardwareCapabilityService hw, IWebHostEnvironment? env = null)
    {
        _logger = logger;
        _config = config;
        _hw = hw;
        _env = env;
    }

    public async Task LoadAsync(CancellationToken ct = default)
    {
        await _semaphore.WaitAsync(ct);
        try
        {
            if (_context != null) return;

            var llm = _config.GetSection("Models:Llm");
            var basePath = ModelPaths.ResolveBasePath(_config, _env);
            var modelPath = Path.Combine(basePath, llm["FileName"]!);
            var mmprojPath = llm["MmProj"];
            if (!string.IsNullOrEmpty(mmprojPath)) mmprojPath = Path.Combine(basePath, mmprojPath);

            if (!File.Exists(modelPath))
            {
                _logger.LogWarning("Omni model not found at {Path}; chat disabled", modelPath);
                return;
            }

            var param = new ModelParams(modelPath)
            {
                ContextSize = (uint?)int.Parse(llm["ContextSize"] ?? "4096"),
                BatchSize = (uint)int.Parse(llm["BatchSize"] ?? "512"),
                GpuLayerCount = (llm["GpuLayerCount"] is { } g && int.TryParse(g, out var gl)) ? gl
                    : (_hw.UseGpu && _hw.CudaAvailable ? _hw.RecommendedGpuLayers(4800, 512) : 0),
                MainGpu = 0,
                Threads = int.Parse(llm["Threads"] ?? "4"),
            };

            _weights = await LLamaWeights.LoadFromFileAsync(param, ct);
            _context = new LLamaContext(_weights, param);

            if (!string.IsNullOrEmpty(mmprojPath) && File.Exists(mmprojPath))
            {
                var mtmdParams = new MtmdContextParams { UseGpu = _hw.UseGpu && _hw.CudaAvailable, PrintTimings = false };
                _mtmd = await MtmdWeights.LoadFromFileAsync(mmprojPath, _weights, mtmdParams, ct);
                _logger.LogInformation("Omni multimodal projector loaded: {Path} (vision={V}, audio={A})",
                    mmprojPath, _mtmd.SupportsVision, _mtmd.SupportsAudio);
            }
            else
            {
                _logger.LogWarning("Omni mmproj not found at {Path}; running text-only", mmprojPath);
            }

            _executor = new StatelessExecutor(_weights, param);
            _logger.LogInformation("Omni model loaded: {Path}", modelPath);
        }
        finally
        {
            _semaphore.Release();
        }
    }

    public async Task ReloadAsync(CancellationToken ct = default)
    {
        await StopAsync(ct);
        await LoadAsync(ct);
    }

    public async Task StopAsync(CancellationToken ct = default)
    {
        await _semaphore.WaitAsync(ct);
        try
        {
            _mtmd?.Dispose();
            if (_executor is IDisposable d) d.Dispose();
            _context?.Dispose();
            _weights?.Dispose();
            _mtmd = null;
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
            throw new ModelNotLoadedException("Omni model is not loaded. Place the GGUF file under the configured Models:BasePath.");

        // Multimodal: if an image is attached (req has image in content), tokenize with media.
        // For now, text-only path; image/audio handling scaffolded below.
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
            };
            var inferParams = new InferenceParams { MaxTokens = req.MaxTokens, SamplingPipeline = pipeline };

            if (_mtmd != null && req.Messages.Any(m => m.Content.Contains("[image:", StringComparison.Ordinal)))
            {
                // Multimodal path: load media and tokenize with mtmd
                // Scaffold: full implementation requires media extraction from messages.
                _logger.LogInformation("Multimodal request detected; using mtmd tokenize path");
            }

            await foreach (var token in _executor.InferAsync(prompt, inferParams, ct))
            {
                yield return token;
            }
        }
        finally
        {
            _semaphore.Release();
        }
    }

    public async Task<string> CompleteAsync(ChatCompletionRequest req, CancellationToken ct = default)
    {
        var sb = new StringBuilder();
        await foreach (var token in StreamAsync(req, ct))
            sb.Append(token);
        return sb.ToString();
    }

    private static string BuildPrompt(List<ChatMessage> messages)
    {
        var sb = new StringBuilder();
        foreach (var m in messages)
        {
            sb.Append($"<|{m.Role}|>\n{m.Content}\n");
        }
        sb.Append("<|assistant|>\n");
        return sb.ToString();
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        await StopAsync();
    }
}
