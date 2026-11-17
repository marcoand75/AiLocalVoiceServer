using System.Text;
using System.Text.Json;
using AiLocalVoiceServer.Models;
using AiLocalVoiceServer.Services;
using Microsoft.Extensions.DependencyInjection;

namespace AiLocalVoiceServer.Tests;

public class SpeechTests : IClassFixture<TestWebApplicationFactory>
{
    private readonly TestWebApplicationFactory _factory;
    private readonly HttpClient _client;

    public SpeechTests(TestWebApplicationFactory factory)
    {
        _factory = factory;
        _client = factory.CreateClient();
    }

    private async Task<bool> EnsureTtsLoadedAsync()
    {
        var tts = _factory.Services.GetRequiredService<ITextToSpeechService>();
        await tts.LoadAsync(); // idempotent; deterministic load for real-path tests
        return tts.IsLoaded.Result;
    }

    private async Task<bool> EnsureSttLoadedAsync()
    {
        var stt = _factory.Services.GetRequiredService<ISpeechToTextService>();
        await stt.LoadAsync();
        return stt.IsLoaded.Result;
    }

    [Fact]
    public async Task SpeechToText_ReturnsWavHeader_Or503_WhenModelMissing()
    {
        var request = new SpeechRequest
        {
            Model = "kokoro-82m",
            Input = "Hello world",
            Voice = "default",
            ResponseFormat = "wav"
        };

        var ttsLoaded = await EnsureTtsLoadedAsync();

        var response = await _client.PostAsync("/v1/audio/speech",
            new StringContent(JsonSerializer.Serialize(request), Encoding.UTF8, "application/json"));

        if (ttsLoaded)
        {
            Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
            Assert.Equal("audio/wav", response.Content.Headers.ContentType?.MediaType);

            var wav = await response.Content.ReadAsByteArrayAsync();
            Assert.True(wav.Length > 44, $"WAV too small: {wav.Length} bytes");
            Assert.Equal("RIFF", Encoding.ASCII.GetString(wav, 0, 4));
            Assert.Equal("WAVE", Encoding.ASCII.GetString(wav, 8, 4));
        }
        else
        {
            Assert.Equal(System.Net.HttpStatusCode.ServiceUnavailable, response.StatusCode);
        }
    }

    [Fact]
    public async Task GenerateVoicebox_ReturnsBase64Audio_Or503_WhenModelMissing()
    {
        var request = new GenerateRequest
        {
            Text = "Hello world",
            ProfileId = "default",
            Format = "wav"
        };

        var ttsLoaded = await EnsureTtsLoadedAsync();

        var response = await _client.PostAsync("/generate",
            new StringContent(JsonSerializer.Serialize(request), Encoding.UTF8, "application/json"));

        if (ttsLoaded)
        {
            Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
            var json = await response.Content.ReadFromJsonAsync<GenerateResponse>();
            Assert.NotNull(json);
            Assert.True(json.Success);
            Assert.NotEmpty(json.AudioBase64);
            Assert.True(json.DurationMs > 0);
        }
        else
        {
            Assert.Equal(System.Net.HttpStatusCode.ServiceUnavailable, response.StatusCode);
        }
    }

    [Fact]
    public async Task RoundTrip_TTS_then_STT_ReturnsText_OrSkips_WhenModelsMissing()
    {
        var ttsLoaded = await EnsureTtsLoadedAsync();
        var sttLoaded = await EnsureSttLoadedAsync();
        if (!ttsLoaded || !sttLoaded)
        {
            // Models not downloaded yet: TTS must fail gracefully with 503.
            var speechReq = new SpeechRequest { Model = "kokoro-82m", Input = "hello world", Voice = "default", ResponseFormat = "wav" };
            var speechResp = await _client.PostAsync("/v1/audio/speech",
                new StringContent(JsonSerializer.Serialize(speechReq), Encoding.UTF8, "application/json"));
            Assert.Equal(System.Net.HttpStatusCode.ServiceUnavailable, speechResp.StatusCode);
            return;
        }

        // 1. Generate audio via TTS
        var speechRequest = new SpeechRequest
        {
            Model = "kokoro-82m",
            Input = "hello world",
            Voice = "default",
            ResponseFormat = "wav"
        };

        var speechResponse = await _client.PostAsync("/v1/audio/speech",
            new StringContent(JsonSerializer.Serialize(speechRequest), Encoding.UTF8, "application/json"));
        Assert.True(speechResponse.IsSuccessStatusCode, await speechResponse.Content.ReadAsStringAsync());
        var wav = await speechResponse.Content.ReadAsByteArrayAsync();
        Assert.True(wav.Length > 44);

        // 2. Transcribe the WAV via OpenAI endpoint
        using var form = new MultipartFormDataContent();
        var audioContent = new ByteArrayContent(wav);
        audioContent.Headers.ContentType = new System.Net.Http.Headers.MediaTypeWithQualityHeaderValue("audio/wav");
        form.Add(audioContent, "file", "speech.wav");
        form.Add(new StringContent("parakeet-ultra"), "model");
        form.Add(new StringContent("json"), "response_format");

        var transcribeResp = await _client.PostAsync("/v1/audio/transcriptions", form);
        Assert.True(transcribeResp.IsSuccessStatusCode, await transcribeResp.Content.ReadAsStringAsync());

        var result = await transcribeResp.Content.ReadFromJsonAsync<TranscriptionResponse>();
        Assert.NotNull(result);
        Assert.True(result.Success);
        Assert.NotEmpty(result.Text);
    }

    [Fact]
    public async Task TranscribeVoicebox_ReturnsText_OrSkips_WhenModelsMissing()
    {
        var ttsLoaded = await EnsureTtsLoadedAsync();
        var sttLoaded = await EnsureSttLoadedAsync();
        if (!ttsLoaded || !sttLoaded)
        {
            return;
        }

        // Generate audio first
        var speechReq = new SpeechRequest
        {
            Model = "kokoro-82m",
            Input = "hello world",
            Voice = "default",
            ResponseFormat = "wav"
        };

        var speechResp = await _client.PostAsync("/v1/audio/speech",
            new StringContent(JsonSerializer.Serialize(speechReq), Encoding.UTF8, "application/json"));
        var wav = await speechResp.Content.ReadAsByteArrayAsync();

        // Transcribe via Voicebox endpoint
        using var form = new MultipartFormDataContent();
        var audioContent = new ByteArrayContent(wav);
        audioContent.Headers.ContentType = new System.Net.Http.Headers.MediaTypeWithQualityHeaderValue("audio/wav");
        form.Add(audioContent, "file", "speech.wav");

        var transcribeResp = await _client.PostAsync("/transcribe", form);
        Assert.True(transcribeResp.IsSuccessStatusCode, await transcribeResp.Content.ReadAsStringAsync());

        var result = await transcribeResp.Content.ReadFromJsonAsync<TranscribeResponse>();
        Assert.NotNull(result);
        Assert.True(result.Success);
        Assert.NotEmpty(result.Text);
    }
}
