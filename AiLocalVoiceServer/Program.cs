using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using AiLocalVoiceServer;
using AiLocalVoiceServer.Models;
using AiLocalVoiceServer.Services;
using LLama.Native;

var builder = WebApplication.CreateBuilder(args);

var serverLogs = new ServerLogStore();
builder.Services.AddSingleton<IServerLogStore>(serverLogs);
builder.Logging.AddProvider(new ServerLogProvider(serverLogs));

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
    // The LLM runs in llama-server.exe (the build in the "llamacpp" folder): the version
    // of the library does not have to match this project, and CUDA is used if the build
    // has it. ChatInferenceService (LLamaSharp, in-process) is kept for reference.
    builder.Services.AddSingleton<IChatInferenceService, LlamaServerInferenceService>();
builder.Services.AddSingleton<ChatCompletionService>();
builder.Services.AddSingleton<ISpeechToTextService, SpeechToTextService>();
builder.Services.AddSingleton<IQwenVoiceStore, QwenVoiceStore>();
builder.Services.AddSingleton<ITextToSpeechService, TextToSpeechService>();
// One speech-to-speech turn with the omni model (llama-server /v1/realtime).
builder.Services.AddSingleton<OmniRealtimeService>();
builder.Services.AddSingleton<IOperationTracker, OperationTracker>();
builder.Services.AddSingleton<IChatSessionStore, ChatSessionStore>();
builder.Services.AddSingleton<IAppSettingsStore, AppSettingsStore>();
builder.Services.AddSingleton<IDefaultsService, DefaultsService>();
builder.Services.AddSingleton<IPromptStore, PromptStore>();
builder.Services.AddSingleton<EnvironmentCheckService>();
builder.Services.AddSingleton<ModelCatalogService>();
builder.Services.AddSingleton<LiveTelemetryService>();
builder.Services.AddHostedService<StartupLoader>();
// Advertise the server on the LAN via mDNS/DNS-SD so that clients
// (e.g. ESP32) can discover it without fixed IP configuration.
builder.Services.AddHostedService<ServiceDiscoveryAnnouncer>();

// Loopback by default: the server applies no authentication, so it must not listen on
// every network interface unless the user asks for it. To expose it on the LAN
// (for example to an ESP32) set Server:Host = "0.0.0.0" in appsettings.json, or the
// environment variable Server__Host=0.0.0.0.
var host = builder.Configuration["Server:Host"] ?? "127.0.0.1";
var port = builder.Configuration["Server:Port"] ?? "17500";
builder.WebHost.UseUrls($"http://{host}:{port}");

var app = builder.Build();

// Resolve the local settings store before the hosted services start. The constructor reads
// (or creates) the local JSON file and applies its values to the live configuration.
app.Services.GetRequiredService<IAppSettingsStore>();

// llama.cpp: choose the native library BEFORE any model is loaded.
// 1) the "llamacpp" folder (a build with CUDA support, independent of this project);
// 2) the backend that ships with LLamaSharp (runtimes/win-x64/native/cuda12).
// With both the CPU and the CUDA backend packages the library that wins is decided by the
// order of the initializers, so the choice is made here, explicitly.
// This runs after the local settings have been applied, so a custom
// Models:Llm:NativeLibDir chosen in the dashboard is respected.
var llamacppDir = LlamaNative.FindNativeDir(builder.Configuration["Models:Llm:NativeLibDir"] ?? "llamacpp");

// ONNX Runtime (STT and TTS) loads onnxruntime_providers_cuda.dll with the standard search
// path, and that provider needs cuDNN: the libraries (cudnn64_9.dll and the cudnn_*64_9.dll)
// are in the same folder, which is not searched. It goes on the PATH of this process.
var ortNative = Path.Combine(AppContext.BaseDirectory, "runtimes", "win-x64", "native");
if (Directory.Exists(ortNative))
{
    var path = Environment.GetEnvironmentVariable("PATH") ?? "";
    if (!path.Split(';').Contains(ortNative, StringComparer.OrdinalIgnoreCase))
    {
        Environment.SetEnvironmentVariable("PATH", ortNative + ";" + path);
        Console.WriteLine($"onnxruntime: native folder on the PATH ({ortNative})");
    }
}

// cuDNN 9: the Conv nodes of Supertonic and of the Qwen3-TTS Base model need it on CUDA.
// It is not next to onnxruntime_providers_cuda.dll, so its folder goes on the PATH before
// any ONNX session is created. Default: %LOCALAPPDATA%\AiLocalVoiceServer\cudnn.
var cudnnDir = builder.Configuration["Models:Tts:CudnnPath"];
if (string.IsNullOrWhiteSpace(cudnnDir))
    cudnnDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AiLocalVoiceServer", "cudnn");
if (Directory.Exists(cudnnDir) && File.Exists(Path.Combine(cudnnDir, "cudnn64_9.dll")))
{
    var cudnnPath = Environment.GetEnvironmentVariable("PATH") ?? "";
    if (!cudnnPath.Split(';').Contains(cudnnDir, StringComparer.OrdinalIgnoreCase))
    {
        Environment.SetEnvironmentVariable("PATH", cudnnDir + ";" + cudnnPath);
        Console.WriteLine($"onnxruntime: cuDNN from {cudnnDir}");
    }
}
var llamacppDll = llamacppDir != null ? Path.Combine(llamacppDir, "llama.dll") : null;
var isStrictCpu = string.Equals(builder.Configuration["Hardware:Device"], "cpu", StringComparison.OrdinalIgnoreCase)
    || string.Equals(builder.Configuration["Hardware:ForceCpuOnly"], "true", StringComparison.OrdinalIgnoreCase);
if (isStrictCpu)
{
    Environment.SetEnvironmentVariable("CUDA_VISIBLE_DEVICES", "-1");
    Console.WriteLine("Hardware: CUDA_VISIBLE_DEVICES=-1 (strict CPU mode: GPU/VRAM completely hidden)");
}
try
{
    if (isStrictCpu)
    {
        Console.WriteLine("llama.cpp: strict CPU mode active (in-process CUDA initialization skipped)");
    }
    else if (llamacppDll != null && File.Exists(llamacppDll))
    {
        // The dependencies (ggml*.dll, cudart) are in the same folder: the process must
        // find them, and the default search path does not include it.
        var path = Environment.GetEnvironmentVariable("PATH") ?? "";
        if (!path.Split(';').Contains(llamacppDir!, StringComparer.OrdinalIgnoreCase))
            Environment.SetEnvironmentVariable("PATH", llamacppDir + ";" + path);

        var mtmd = Path.Combine(llamacppDir!, "mtmd.dll");
        NativeLibraryConfig.All.WithLibrary(llamacppDll, File.Exists(mtmd) ? mtmd : null);
        NativeApi.llama_empty_call();
        Console.WriteLine($"llama.cpp: native library from {llamacppDir}");
    }
    else
    {
        NativeLibraryConfig.All.WithCuda();
        NativeApi.llama_empty_call();
        Console.WriteLine("llama.cpp: CUDA backend from the LLamaSharp package");
    }
}
catch (Exception ex)
{
    // The details matter: the message of the outer exception says nothing about which
    // DLL is missing. The inner one does, and the two Load calls below say whether the
    // library next to the exe and the CUDA one can be loaded at all.
    Console.Error.WriteLine($"llama.cpp: the CUDA library was not loaded: {ex}");
    Console.Error.WriteLine($"llama.cpp: inner: {(ex.InnerException?.ToString() ?? "(none)")}");
    var cudaDir = Path.Combine(AppContext.BaseDirectory, "runtimes", "win-x64", "native", "cuda12");
    foreach (var (label, probe) in new[]
             {
                 ("next to the exe", "llama"),
                 ("cuda12", Path.Combine(cudaDir, "llama.dll")),
                 ("cuda12 ggml-cuda", Path.Combine(cudaDir, "ggml-cuda.dll")),
                 ("llamacpp", llamacppDll ?? "")
             })
    {
        if (string.IsNullOrEmpty(probe)) continue;
        try
        {
            NativeLibrary.Load(probe);
            Console.Error.WriteLine($"llama.cpp: load {label} ({probe}) -> OK");
        }
        catch (Exception e2)
        {
            Console.Error.WriteLine($"llama.cpp: load {label} ({probe}) -> {e2.Message}");
        }
    }
}

app.UseCors();

// One line per request. The ASP.NET Core middleware writes six lines for every call
// (executing endpoint, setting status, writing value, executed, request starting, request
// finished), which makes the console unreadable. The endpoints the dashboard polls every
// 8 seconds go to Debug; everything else (actions and API calls) goes to Information.
app.Use(async (context, next) =>
{
    var started = Stopwatch.StartNew();
    try
    {
        await next();
    }
    finally
    {
        started.Stop();
        var request = context.Request;
        var path = request.Path.Value ?? string.Empty;
        var status = context.Response.StatusCode;

        if (request.Method == "GET" && IsPollingEndpoint(path))
        {
            app.Logger.LogDebug("{Method} {Path} -> {Status} ({Ms:F0} ms)",
                request.Method, path, status, started.Elapsed.TotalMilliseconds);
        }
        else
        {
            app.Logger.LogInformation("{Method} {Path} -> {Status} ({Ms:F0} ms)",
                request.Method, path, status, started.Elapsed.TotalMilliseconds);
        }
    }
});

static bool IsPollingEndpoint(string path) =>
    path.StartsWith("/health", StringComparison.Ordinal)
    || path.StartsWith("/api/activity", StringComparison.Ordinal)
    || path.StartsWith("/api/logs", StringComparison.Ordinal)
    || path.StartsWith("/api/status/live", StringComparison.Ordinal)
    || path.StartsWith("/api/models/status", StringComparison.Ordinal)
    || path.StartsWith("/api/models/downloads", StringComparison.Ordinal)
    || path.StartsWith("/api/models/catalog", StringComparison.Ordinal)
    || path.StartsWith("/api/environment/check", StringComparison.Ordinal)
    || path.StartsWith("/api/prompts", StringComparison.Ordinal)
    || path.StartsWith("/api/settings", StringComparison.Ordinal)
    || path.StartsWith("/api/services", StringComparison.Ordinal)
    || path.StartsWith("/api/llm/models", StringComparison.Ordinal)
    || path.StartsWith("/api/tts/info", StringComparison.Ordinal)
    || path.StartsWith("/api/tts/qwen/voices", StringComparison.Ordinal);
// Static files served from embedded resource (dashboard.html); no wwwroot on disk needed.

// Track all API requests for the activity dashboard.
app.Use(async (ctx, next) =>
{
    var tracker = ctx.RequestServices.GetRequiredService<IOperationTracker>();
    var path = ctx.Request.Path.Value ?? "";
    var skip = path.StartsWith("/openapi") || path.StartsWith("/swagger")
        || path.Contains('.') || path == "/favicon.ico"
        || (ctx.Request.Method == "GET" && IsPollingEndpoint(path));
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
app.MapGet("/favicon.ico", () => Results.NoContent());

// One JSON file per language, embedded (wwwroot/i18n/*.json). The fallback below would
// otherwise answer the dashboard HTML for any unknown path.
app.MapGet("/i18n/{lang}.json", (string lang) =>
{
    var code = string.Equals(lang, "en", StringComparison.OrdinalIgnoreCase) ? "en" : "it";
    var asm = typeof(Program).Assembly;
    using var stream = asm.GetManifestResourceStream($"i18n-{code}.json");
    if (stream == null) return Results.NotFound();
    using var reader = new StreamReader(stream);
    return Results.Content(reader.ReadToEnd(), "application/json; charset=utf-8");
});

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
    version = AppVersion.Value,
    docs = "/openapi/v1.json",
    health = "/health",
    dashboard = "/"
});

app.Run();

/// <summary>The version of the running build, read from the assembly metadata.</summary>
static class AppVersion
{
    public static readonly string Value = Resolve();

    private static string Resolve()
    {
        var assembly = typeof(Program).Assembly;
        var informational = assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (!string.IsNullOrWhiteSpace(informational))
            return informational.Split('+')[0]; // drop the source revision suffix
        return assembly.GetName().Version?.ToString() ?? "0.0.0";
    }
}

public partial class Program { }