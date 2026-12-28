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
    private readonly IPromptStore? _prompts;

    public ChatCompletionService(IChatInferenceService llm, IMemoryCache cache, ILogger<ChatCompletionService> logger,
        IPromptStore? prompts = null)
    {
        _llm = llm;
        _cache = cache;
        _logger = logger;
        _prompts = prompts;
    }

    private ChatCompletionRequest ApplyPromptProfile(ChatCompletionRequest req)
    {
        if (string.IsNullOrWhiteSpace(req.SystemPromptId) || _prompts == null) return req;
        var hasSystem = req.Messages.Exists(m => string.Equals(m.Role, "system", StringComparison.OrdinalIgnoreCase));
        if (hasSystem) return req;
        var profile = _prompts.Get(req.SystemPromptId);
        if (profile == null)
        {
            _logger.LogWarning("System prompt profile '{Id}' not found; using default", req.SystemPromptId);
            return req;
        }
        var copy = new List<ChatMessage>(req.Messages.Count + 1)
        {
            new() { Role = "system", Content = profile.Prompt }
        };
        copy.AddRange(req.Messages);
        return new ChatCompletionRequest
        {
            Model = req.Model,
            Messages = copy,
            Temperature = req.Temperature,
            MaxTokens = req.MaxTokens,
            Stream = req.Stream,
            SystemPromptId = req.SystemPromptId,
        };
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

        return _llm.StreamAsync(ApplyPromptProfile(req), ct);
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

        var text = await _llm.CompleteAsync(ApplyPromptProfile(req), ct);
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