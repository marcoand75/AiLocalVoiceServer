using System.Text;
using System.Text.Json;
using AiLocalVoiceServer.Models;
using AiLocalVoiceServer.Services;
using Microsoft.Extensions.DependencyInjection;

namespace AiLocalVoiceServer.Tests;

public class ChatTests : IClassFixture<TestWebApplicationFactory>
{
    private readonly TestWebApplicationFactory _factory;
    private readonly HttpClient _client;

    public ChatTests(TestWebApplicationFactory factory)
    {
        _factory = factory;
        _client = factory.CreateClient();
    }

    private async Task<bool> EnsureLlmLoadedAsync()
    {
        var llm = _factory.Services.GetRequiredService<IChatInferenceService>();
        await llm.LoadAsync(); // idempotent; deterministic load for real-path tests
        return await llm.IsLoaded;
    }

    [Fact]
    public async Task ChatCompletion_NonStreaming_ReturnsResponse()
    {
        var request = new ChatCompletionRequest
        {
            Model = "local-llm",
            Messages = new List<ChatMessage>
            {
                new() { Role = "user", Content = "Hello" }
            },
            MaxTokens = 10
        };

        var llmLoaded = await EnsureLlmLoadedAsync();

        var response = await _client.PostAsync("/v1/chat/completions",
            new StringContent(JsonSerializer.Serialize(request), Encoding.UTF8, "application/json"));

        if (llmLoaded)
        {
            Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
            var json = await response.Content.ReadFromJsonAsync<ChatCompletionResponse>();
            Assert.NotNull(json);
            Assert.Equal("chat.completion", json.Object);
            Assert.NotEmpty(json.Choices);
            Assert.Equal(0, json.Choices[0].Index);
        }
        else
        {
            Assert.Equal(System.Net.HttpStatusCode.ServiceUnavailable, response.StatusCode);
        }
    }

    [Fact]
    public async Task ChatCompletion_Streaming_ReturnsSSE()
    {
        var request = new ChatCompletionRequest
        {
            Model = "local-llm",
            Messages = new List<ChatMessage>
            {
                new() { Role = "user", Content = "Hi" }
            },
            Stream = true,
            MaxTokens = 10
        };

        var llmLoaded = await EnsureLlmLoadedAsync();

        var response = await _client.PostAsync("/v1/chat/completions",
            new StringContent(JsonSerializer.Serialize(request), Encoding.UTF8, "application/json"));

        if (llmLoaded)
        {
            Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
            Assert.Equal("text/event-stream", response.Content.Headers.ContentType?.MediaType);

            var content = await response.Content.ReadAsStringAsync();
            Assert.Contains("data: [DONE]", content);
        }
        else
        {
            Assert.Equal(System.Net.HttpStatusCode.ServiceUnavailable, response.StatusCode);
        }
    }
}