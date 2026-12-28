using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using AiLocalVoiceServer;
using AiLocalVoiceServer.Models;

namespace AiLocalVoiceServer.Tests;

public class TestWebApplicationFactory : WebApplicationFactory<Program>
{
    // The settings store must never touch the user's real file
    // (%LOCALAPPDATA%\AiLocalVoiceServer\settings.json): every test gets its own temporary
    // file, seeded from the configuration below, and deleted on dispose.
    private readonly string _settingsPath = Path.Combine(
        Path.GetTempPath(), "ailocalvoiceserver-tests", $"settings-{Guid.NewGuid():N}.json");

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        // Resolve the repo-root models directory. NEVER use AiLocalVoiceServer/models:
        // on Windows (case-insensitive FS) it collides with the C# Models/ code folder.
        var repoRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", ".."));
        var modelsPath = Path.Combine(repoRoot, "models");

        builder.UseEnvironment("Testing");
        builder.ConfigureAppConfiguration((_, config) =>
        {
            config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Server:Host"] = "127.0.0.1",
                ["Server:Port"] = "0",
                ["Models:BasePath"] = modelsPath,
                ["Models:Llm:FileName"] = "llm/qwen2.5-0.5b-instruct-q4_k_m.gguf",
                ["Hardware:ForceCpuOnly"] = "true",
                ["Hardware:ProbeCuda"] = "false",
                ["Settings:Path"] = _settingsPath,
                ["Database:Path"] = ":memory:"
            });
        });
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (!disposing) return;
        try
        {
            if (File.Exists(_settingsPath)) File.Delete(_settingsPath);
            var promptsPath = Path.Combine(
                Path.GetDirectoryName(_settingsPath) ?? string.Empty,
                Path.GetFileNameWithoutExtension(_settingsPath) + ".prompts.json");
            if (File.Exists(promptsPath)) File.Delete(promptsPath);
        }
        catch
        {
            // A leftover temp file is not a test failure.
        }
    }
}