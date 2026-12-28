using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using AiLocalVoiceServer.Services;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace AiLocalVoiceServer.Tests;

public class SettingsOnlyTestWebApplicationFactory : TestWebApplicationFactory
{
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.ConfigureAppConfiguration((_, config) =>
        {
            config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Server:Announce:Enabled"] = "false",
                ["Services:llm:Startup"] = "manual",
                ["Services:stt:Startup"] = "manual",
                ["Services:tts:Startup"] = "manual",
            });
        });
    }
}

public class AppSettingsAndHardwareTests : IClassFixture<SettingsOnlyTestWebApplicationFactory>
{
    private readonly HttpClient _client;

    public AppSettingsAndHardwareTests(SettingsOnlyTestWebApplicationFactory factory)
    {
        _client = factory.CreateClient();
    }

    [Fact]
    public async Task PutSettings_PreservesOmniChunkingAndClearsOptionalOverrides()
    {
        var initial = await _client.PutAsJsonAsync("/api/settings", new
        {
            engines = new
            {
                omni = new
                {
                    systemPrompt = "Custom prompt",
                    ttsMaxChars = 140,
                    ttsGapMs = 90
                },
                qwen = new
                {
                    modelDir = "C:\\Temp\\QwenTest"
                }
            }
        });
        Assert.Equal(HttpStatusCode.OK, initial.StatusCode);

        // A partial update touching UI language only must preserve Omni TtsMaxChars / TtsGapMs.
        var partial = await _client.PutAsJsonAsync("/api/settings", new
        {
            ui = new { language = "en" }
        });
        Assert.Equal(HttpStatusCode.OK, partial.StatusCode);

        using (var doc = JsonDocument.Parse(await partial.Content.ReadAsStringAsync()))
        {
            var omni = doc.RootElement.GetProperty("settings").GetProperty("engines").GetProperty("omni");
            Assert.Equal(140, omni.GetProperty("ttsMaxChars").GetInt32());
            Assert.Equal(90, omni.GetProperty("ttsGapMs").GetInt32());
            Assert.Equal("Custom prompt", omni.GetProperty("systemPrompt").GetString());
        }

        // Sending empty string explicitly must clear optional path / prompt overrides.
        var cleared = await _client.PutAsJsonAsync("/api/settings", new
        {
            engines = new
            {
                omni = new { systemPrompt = "" },
                qwen = new { modelDir = "" }
            }
        });
        Assert.Equal(HttpStatusCode.OK, cleared.StatusCode);

        using var clearedDoc = JsonDocument.Parse(await cleared.Content.ReadAsStringAsync());
        var engines = clearedDoc.RootElement.GetProperty("settings").GetProperty("engines");
        Assert.Equal(string.Empty, engines.GetProperty("omni").GetProperty("systemPrompt").GetString());
        Assert.Equal(string.Empty, engines.GetProperty("qwen").GetProperty("modelDir").GetString());
    }

    [Fact]
    public async Task PutSettings_ManualServiceModeRemainsManual()
    {
        var response = await _client.PutAsJsonAsync("/api/settings", new
        {
            services = new { stt = "manual" }
        });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var services = doc.RootElement.GetProperty("settings").GetProperty("services");
        Assert.Equal("manual", services.GetProperty("stt").GetString());
    }

    [Fact]
    public async Task GetFavicon_ReturnsNoContent()
    {
        var response = await _client.GetAsync("/favicon.ico");
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
    }

    [Fact]
    public async Task HardwareCapability_ForceCpuOverridesEngineCudaSettings()
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Hardware:Device"] = "cpu",
                ["Hardware:ProbeCuda"] = "false",
                ["Models:Llm:Provider"] = "llama",
                ["Models:Stt:Provider"] = "cuda",
                ["Models:Tts:Provider"] = "qwen",
                ["Models:Tts:Qwen:Device"] = "cuda"
            })
            .Build();

        var hw = new HardwareCapabilityService(NullLogger<HardwareCapabilityService>.Instance, config);
        var telemetry = await hw.ProbeAsync();

        Assert.True(hw.ForceCpuOnly);
        Assert.False(hw.UseGpu);
        Assert.Equal("CPU", telemetry.LlmMode);
        Assert.Equal("CPU", telemetry.SttMode);
        Assert.Equal("CPU", telemetry.TtsMode);
    }

    [Fact]
    public async Task PutSettings_PreservesLfm3TtsChunkingOnPartialUpdate()
    {
        var initial = await _client.PutAsJsonAsync("/api/settings", new
        {
            engines = new
            {
                lfm3 = new
                {
                    maxChars = 155,
                    gapMs = 85
                }
            }
        });
        Assert.Equal(HttpStatusCode.OK, initial.StatusCode);

        var partial = await _client.PutAsJsonAsync("/api/settings", new
        {
            ui = new { language = "it" }
        });
        Assert.Equal(HttpStatusCode.OK, partial.StatusCode);

        using var doc = JsonDocument.Parse(await partial.Content.ReadAsStringAsync());
        var lfm3 = doc.RootElement.GetProperty("settings").GetProperty("engines").GetProperty("lfm3");
        Assert.Equal(155, lfm3.GetProperty("maxChars").GetInt32());
        Assert.Equal(85, lfm3.GetProperty("gapMs").GetInt32());
    }

    [Fact]
    public void ModelPaths_InspectsCustomFolderAndNestedModelsAndExcludesMmproj()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "ailocal-modelpaths-" + Guid.NewGuid().ToString("N"));
        try
        {
            var nestedLlm = Path.Combine(tempRoot, "models", "llm");
            var subLlm = Path.Combine(nestedLlm, "lfm3");
            Directory.CreateDirectory(subLlm);
            File.WriteAllText(Path.Combine(nestedLlm, "chat.gguf"), "x");
            File.WriteAllText(Path.Combine(subLlm, "sub-chat.gguf"), "x");
            File.WriteAllText(Path.Combine(nestedLlm, "mmproj-omni.gguf"), "x");

            // Quoted parent path auto-resolves nested "models" directory.
            var cfg = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Models:BasePath"] = $"\"{tempRoot}\""
                })
                .Build();

            var status = ModelPaths.InspectBasePath(cfg);
            Assert.True(status.Exists);
            Assert.True(status.AutoNestedModels);
            Assert.Equal(Path.Combine(tempRoot, "models"), status.ResolvedPath);
            Assert.True(status.HasLlmDir);
            Assert.Equal(2, status.LlmModelCount);

            var files = ModelPaths.ListLlmModelFiles(status.ResolvedPath);
            Assert.Contains("chat.gguf", files);
            Assert.Contains("lfm3/sub-chat.gguf", files);
            Assert.DoesNotContain(files, f => f.Contains("mmproj", StringComparison.OrdinalIgnoreCase));

            // Explicit missing absolute path is preserved instead of silently jumping elsewhere.
            var missingPath = Path.Combine(tempRoot, "does-not-exist");
            var missingCfg = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Models:BasePath"] = missingPath
                })
                .Build();
            var missingStatus = ModelPaths.InspectBasePath(missingCfg);
            Assert.False(missingStatus.Exists);
            Assert.Equal(missingPath, missingStatus.ResolvedPath);
        }
        finally
        {
            try { if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, true); } catch { }
        }
    }

    [Fact]
    public async Task ModelsStatusAndLogsEndpoints_ReturnExpectedPayloads()
    {
        var statusResp = await _client.GetAsync("/api/models/status");
        Assert.Equal(HttpStatusCode.OK, statusResp.StatusCode);
        using (var doc = JsonDocument.Parse(await statusResp.Content.ReadAsStringAsync()))
        {
            Assert.True(doc.RootElement.TryGetProperty("resolvedPath", out _));
            Assert.True(doc.RootElement.TryGetProperty("hasLlamaServer", out _));
        }

        var logsResp = await _client.GetAsync("/api/logs?take=20&level=info");
        Assert.Equal(HttpStatusCode.OK, logsResp.StatusCode);

        var clearResp = await _client.DeleteAsync("/api/logs");
        Assert.Equal(HttpStatusCode.OK, clearResp.StatusCode);
    }

    [Fact]
    public async Task PutSettings_AcceptsSubfolderLlmModelAndRejectsTraversal()
    {
        var ok = await _client.PutAsJsonAsync("/api/settings", new
        {
            engines = new
            {
                llm = new { fileName = "llm/lfm3/sample.gguf" }
            }
        });
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);

        var bad = await _client.PutAsJsonAsync("/api/settings", new
        {
            engines = new
            {
                llm = new { fileName = "llm/../secret.gguf" }
            }
        });
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
    }

    [Fact]
    public async Task PromptsCrudAndDefaultSync_WorkCorrectly()
    {
        // Seeded default list exists.
        var listResp = await _client.GetAsync("/api/prompts");
        Assert.Equal(HttpStatusCode.OK, listResp.StatusCode);

        // Create a new profile.
        var createResp = await _client.PostAsJsonAsync("/api/prompts", new
        {
            id = "test-bot",
            name = "Test Bot",
            description = "Prompt di test",
            prompt = "Rispondi sempre con OK."
        });
        Assert.Equal(HttpStatusCode.OK, createResp.StatusCode);

        // Set as default and verify Defaults:SystemPrompt synced.
        var defResp = await _client.PutAsync("/api/prompts/test-bot/default", null);
        Assert.Equal(HttpStatusCode.OK, defResp.StatusCode);
        var defaultsResp = await _client.GetAsync("/api/defaults");
        using (var d = JsonDocument.Parse(await defaultsResp.Content.ReadAsStringAsync()))
        {
            Assert.Equal("Rispondi sempre con OK.", d.RootElement.GetProperty("systemPrompt").GetString());
        }

        // Update profile.
        var updResp = await _client.PutAsJsonAsync("/api/prompts/test-bot", new
        {
            name = "Test Bot v2",
            description = "Aggiornato",
            prompt = "Rispondi in breve."
        });
        Assert.Equal(HttpStatusCode.OK, updResp.StatusCode);

        // Delete profile (auto-promotes another default).
        var delResp = await _client.DeleteAsync("/api/prompts/test-bot");
        Assert.Equal(HttpStatusCode.OK, delResp.StatusCode);
    }

    [Fact]
    public async Task EnvironmentCheckAndCatalog_ReturnValidPayloads()
    {
        var envResp = await _client.GetAsync("/api/environment/check");
        Assert.Equal(HttpStatusCode.OK, envResp.StatusCode);
        using (var doc = JsonDocument.Parse(await envResp.Content.ReadAsStringAsync()))
        {
            Assert.True(doc.RootElement.TryGetProperty("summary", out _));
            Assert.True(doc.RootElement.GetProperty("checks").GetArrayLength() >= 6);
        }

        var catResp = await _client.GetAsync("/api/models/catalog");
        Assert.Equal(HttpStatusCode.OK, catResp.StatusCode);
        using (var doc = JsonDocument.Parse(await catResp.Content.ReadAsStringAsync()))
        {
            Assert.True(doc.RootElement.GetProperty("items").GetArrayLength() >= 5);
        }
    }

    [Fact]
    public async Task PutSettings_PersistsTrayUiPreferences()
    {
        var resp = await _client.PutAsJsonAsync("/api/settings", new
        {
            ui = new
            {
                trayEnabled = true,
                minimizeToTray = false,
                closeToTray = true,
                confirmClose = false
            }
        });
        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);

        // Partial update must keep the saved tray preferences untouched.
        var partial = await _client.PutAsJsonAsync("/api/settings", new
        {
            ui = new { language = "en" }
        });
        Assert.Equal(HttpStatusCode.OK, partial.StatusCode);

        using var doc = JsonDocument.Parse(await partial.Content.ReadAsStringAsync());
        var ui = doc.RootElement.GetProperty("settings").GetProperty("ui");
        Assert.True(ui.GetProperty("trayEnabled").GetBoolean());
        Assert.False(ui.GetProperty("minimizeToTray").GetBoolean());
        Assert.True(ui.GetProperty("closeToTray").GetBoolean());
        Assert.False(ui.GetProperty("confirmClose").GetBoolean());
    }

    [Fact]
    public async Task LiveStatusEndpoint_ReturnsMemoryAndIdleState()
    {
        var resp = await _client.GetAsync("/api/status/live");
        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);

        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
        var root = doc.RootElement;
        Assert.Equal("idle", root.GetProperty("state").GetString());
        Assert.Equal(0, root.GetProperty("activeCount").GetInt32());
        Assert.True(root.GetProperty("memory").GetProperty("serverRamMb").GetInt64() >= 0);
        Assert.True(root.TryGetProperty("gpu", out _));
        Assert.True(root.TryGetProperty("engines", out _));
    }
}
