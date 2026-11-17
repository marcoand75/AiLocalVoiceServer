using System.Text.Json;
using Microsoft.Extensions.Caching.Memory;
using AiLocalVoiceServer.Models;
using AiLocalVoiceServer.Services;

namespace AiLocalVoiceServer.Services;

public class ChatCompletionService
{
    private readonly IChatInferenceService _llm;
    private readonly IMemoryCache _cache;
    private readonly ILogger<ChatCompletionService> _logger;

    public ChatCompletionService(IChatInferenceService llm, IMemoryCache cache, ILogger<ChatCompletionService> logger)
    {
        _llm = llm;
        _cache = cache;
        _logger = logger;
    }

    public async Task<IAsyncEnumerable<string>> StreamCompletionAsync(ChatCompletionRequest req, CancellationToken ct = default)
    {
        if (!await _llm.IsLoaded)
        {
            await _llm.LoadAsync(ct);
        }

        if (!await _llm.IsLoaded)
        {
            throw new ModelNotLoadedException("LLM model is not loaded. Place the GGUF file under the configured Models:BasePath.");
        }

        return _llm.StreamAsync(req, ct);
    }

    public async Task<ChatCompletionResponse> CompleteAsync(ChatCompletionRequest req, CancellationToken ct = default)
    {
        if (!await _llm.IsLoaded)
        {
            await _llm.LoadAsync(ct);
        }

        if (!await _llm.IsLoaded)
        {
            throw new ModelNotLoadedException("LLM model is not loaded. Place the GGUF file under the configured Models:BasePath.");
        }

        var text = await _llm.CompleteAsync(req, ct);
        return new ChatCompletionResponse
        {
            Model = req.Model,
            Choices = new List<ChatCompletionResponse.Choice>
            {
                new()
                {
                    Index = 0,
                    Message = new ChatMessage { Role = "assistant", Content = text },
                    FinishReason = "stop"
                }
            }
        };
    }
}