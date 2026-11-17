using AiLocalVoiceServer.Services;

namespace AiLocalVoiceServer;

public class StartupLoader : BackgroundService
{
    private readonly IServiceProvider _sp;
    private readonly ILogger<StartupLoader> _logger;
    private readonly IConfiguration _config;

    public StartupLoader(IServiceProvider sp, ILogger<StartupLoader> logger, IConfiguration config)
    {
        _sp = sp;
        _logger = logger;
        _config = config;
    }

    private string StartupType(string name) =>
        _config[$"Services:{name}:Startup"] ?? "auto";

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            _logger.LogInformation("Probing hardware...");
            var hw = _sp.GetRequiredService<IHardwareCapabilityService>();
            var telemetry = await hw.ProbeAsync(stoppingToken);
            _logger.LogInformation("Hardware: LLM={Llm} STT={Stt} TTS={Tts} GPU={Gpu} VRAM={Vram}MB",
                telemetry.LlmMode, telemetry.SttMode, telemetry.TtsMode,
                telemetry.GpuAvailable, telemetry.VramFreeMb);

            if (StartupType("stt") == "auto")
            {
                _logger.LogInformation("Loading STT engine...");
                var stt = _sp.GetRequiredService<ISpeechToTextService>();
                await stt.LoadAsync(stoppingToken);
            }
            else
            {
                _logger.LogInformation("STT startup type '{Type}': skipping auto-load", StartupType("stt"));
            }

            if (StartupType("tts") == "auto")
            {
                _logger.LogInformation("Loading TTS engine...");
                var tts = _sp.GetRequiredService<ITextToSpeechService>();
                await tts.LoadAsync(stoppingToken);
            }
            else
            {
                _logger.LogInformation("TTS startup type '{Type}': skipping auto-load", StartupType("tts"));
            }

            if (StartupType("llm") == "auto")
            {
                _logger.LogInformation("Loading LLM engine...");
                var llm = _sp.GetRequiredService<IChatInferenceService>();
                await llm.LoadAsync(stoppingToken);
            }
            else
            {
                _logger.LogInformation("LLM startup type '{Type}': skipping auto-load", StartupType("llm"));
            }

            _logger.LogInformation("Initializing Voicebox store...");
            var store = _sp.GetRequiredService<IVoiceboxStore>();
            await store.InitializeAsync(stoppingToken);

            _logger.LogInformation("All engines loaded. Server ready.");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Startup loading failed; server will run with degraded functionality");
        }
    }
}