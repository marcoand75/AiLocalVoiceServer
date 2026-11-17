using System.Text.Json;
using AiLocalVoiceServer;
using AiLocalVoiceServer.Models;
using AiLocalVoiceServer.Services;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddEndpointsApiExplorer();
builder.Services.AddOpenApi();
builder.Services.AddMemoryCache();
builder.Services.AddHttpClient();
builder.Services.AddControllers();
builder.Services.AddCors(options =>
{
    options.AddDefaultPolicy(p =>
    {
        var origins = builder.Configuration.GetSection("Server:CorsOrigins").Get<List<string>>() ?? new List<string>();
        if (origins.Count > 0)
        {
            p.WithOrigins(origins.ToArray())
             .AllowAnyHeader()
             .AllowAnyMethod();
        }
        else
        {
            // Self-hosted local server: allow any origin so browser-based
            // clients (e.g. Voicebox web UI) can call the API directly.
            p.AllowAnyOrigin()
             .AllowAnyHeader()
             .AllowAnyMethod();
        }
    });
});

builder.Services.Configure<JsonSerializerOptions>(o =>
{
    o.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
    o.WriteIndented = true;
});

builder.Services.AddSingleton<IHardwareCapabilityService, HardwareCapabilityService>();
builder.Services.AddSingleton<IAudioConverterService, AudioConverterService>();
builder.Services.AddSingleton<IVoiceboxStore, VoiceboxStore>();
builder.Services.AddSingleton<IChatInferenceService, ChatInferenceService>();
builder.Services.AddSingleton<ChatCompletionService>();
builder.Services.AddSingleton<ISpeechToTextService, SpeechToTextService>();
builder.Services.AddSingleton<ITextToSpeechService, TextToSpeechService>();
builder.Services.AddSingleton<IOperationTracker, OperationTracker>();
builder.Services.AddSingleton<IChatSessionStore, ChatSessionStore>();
builder.Services.AddSingleton<IDefaultsService, DefaultsService>();
builder.Services.AddHostedService<StartupLoader>();

var host = builder.Configuration["Server:Host"] ?? "0.0.0.0";
var port = builder.Configuration["Server:Port"] ?? "17493";
builder.WebHost.UseUrls($"http://{host}:{port}");

var app = builder.Build();

app.UseCors();
// Static files served from embedded resource (dashboard.html); no wwwroot on disk needed.

// Track all API requests for the activity dashboard.
app.Use(async (ctx, next) =>
{
    var tracker = ctx.RequestServices.GetRequiredService<IOperationTracker>();
    var path = ctx.Request.Path.Value ?? "";
    var skip = path.StartsWith("/openapi") || path.StartsWith("/swagger")
        || path.Contains('.') || path == "/favicon.ico";
    OperationEntry? op = skip ? null : tracker.Start(ctx.Request.Method, path);
    try
    {
        await next();
        if (op != null) tracker.Complete(op, ctx.Response.StatusCode);
    }
    catch (Exception ex)
    {
        if (op != null) tracker.Fail(op, ex.Message);
        throw;
    }
});

app.MapOpenApi();
app.MapControllers();
app.MapHealthEndpoints();
app.MapOpenAiEndpoints();
app.MapVoiceboxEndpoints();
app.MapVoiceChatEndpoints();
app.MapManagementEndpoints();

// Embedded dashboard HTML (works regardless of working directory / publish layout).
string dashboardHtml;
var asm = typeof(Program).Assembly;
using (var s = asm.GetManifestResourceStream("dashboard.html"))
{
    if (s != null)
    {
        using var r = new StreamReader(s);
        dashboardHtml = r.ReadToEnd();
    }
    else
    {
        var fallback = Path.Combine(AppContext.BaseDirectory, "wwwroot", "index.html");
        dashboardHtml = File.Exists(fallback) ? File.ReadAllText(fallback) : "<h1>Dashboard not available</h1>";
    }
}

app.MapGet("/", () => Results.Content(dashboardHtml, "text/html"));

app.MapFallback(async (HttpContext ctx) =>
{
    if (ctx.Request.Path.StartsWithSegments("/api") || ctx.Request.Path.StartsWithSegments("/v1"))
    {
        ctx.Response.StatusCode = StatusCodes.Status404NotFound;
        return;
    }
    ctx.Response.ContentType = "text/html; charset=utf-8";
    await ctx.Response.WriteAsync(dashboardHtml);
});

app.MapGet("/api/info", () => new
{
    service = "AiLocalVoiceServer",
    version = "1.0.0",
    docs = "/openapi/v1.json",
    health = "/health",
    dashboard = "/"
});

app.Run();

public partial class Program { }