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
                ["Server:AuthEnabled"] = "false",
                ["Models:BasePath"] = modelsPath,
                ["Models:Llm:FileName"] = "llm/qwen2.5-0.5b-instruct-q4_k_m.gguf",
                ["Hardware:ForceCpuOnly"] = "true",
                ["Hardware:ProbeCuda"] = "false",
                ["Database:Path"] = ":memory:"
            });
        });
    }
}
