using System.Text;
using System.Text.Json;
using AiLocalVoiceServer.Models;

namespace AiLocalVoiceServer.Tests;

public class ModelsTests : IClassFixture<TestWebApplicationFactory>
{
    private readonly TestWebApplicationFactory _factory;
    private readonly HttpClient _client;

    public ModelsTests(TestWebApplicationFactory factory)
    {
        _factory = factory;
        _client = factory.CreateClient();
    }

    [Fact]
    public async Task GetModels_ReturnsList()
    {
        var response = await _client.GetAsync("/v1/models");
        Assert.True(response.IsSuccessStatusCode);

        var json = await response.Content.ReadFromJsonAsync<ModelsListResponse>();
        Assert.NotNull(json);
        Assert.Equal("list", json.Object);
        Assert.NotEmpty(json.Data);
        Assert.Contains(json.Data, m => m.Id == "local-llm");
        Assert.Contains(json.Data, m => m.Id == "parakeet-ultra");
        Assert.Contains(json.Data, m => m.Id == "kokoro-82m");
    }
}