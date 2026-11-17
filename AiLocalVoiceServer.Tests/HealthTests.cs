using System.Text;
using System.Text.Json;
using AiLocalVoiceServer.Models;

namespace AiLocalVoiceServer.Tests;

public class HealthTests : IClassFixture<TestWebApplicationFactory>
{
    private readonly TestWebApplicationFactory _factory;
    private readonly HttpClient _client;

    public HealthTests(TestWebApplicationFactory factory)
    {
        _factory = factory;
        _client = factory.CreateClient();
    }

    [Fact]
    public async Task GetHealth_ReturnsOk()
    {
        var response = await _client.GetAsync("/health");
        Assert.True(response.IsSuccessStatusCode);

        var json = await response.Content.ReadFromJsonAsync<HealthResponse>();
        Assert.NotNull(json);
        Assert.Equal("ok", json.Status);
        Assert.Equal("CPU", json.Hardware.LlmMode);
        Assert.Equal("CPU", json.Hardware.SttMode);
        Assert.Equal("CPU", json.Hardware.TtsMode);
        Assert.False(json.Hardware.GpuAvailable);
        Assert.Equal(3, json.Models.Count);
    }

    [Fact]
    public async Task GetRoot_ReturnsServiceInfo()
    {
        var response = await _client.GetAsync("/");
        Assert.True(response.IsSuccessStatusCode);
        var content = await response.Content.ReadAsStringAsync();
        Assert.Contains("AiLocalVoiceServer", content);
    }
}