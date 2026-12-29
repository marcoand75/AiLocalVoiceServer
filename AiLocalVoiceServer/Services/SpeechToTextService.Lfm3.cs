using System.Diagnostics;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using AiLocalVoiceServer.Models;

namespace AiLocalVoiceServer.Services;

public partial class SpeechToTextService
{
    /// <summary>LFM3-Audio STT: llama-server with the audio projector, no Python.</summary>
    private async Task LoadLfm3SttAsync(CancellationToken ct)
    {
        var section = _config.GetSection("Models:Stt:Lfm3");
        var basePath = ModelPaths.ResolveBasePath(_config, _env);
        _lfm3Model = ResolveModelFile(section["Model"], basePath, "llm/lfm3/LFM3-Audio-2B-Q8_0.gguf");
        _lfm3Mmproj = ResolveModelFile(section["Mmproj"], basePath, "llm/lfm3/mmproj-LFM3-Audio-2B-Q8_0.gguf");
        _lfm3Port = int.TryParse(section["Port"], out var p) ? p : 17610;
        if (IsPortOpen(_lfm3Port)) _lfm3Port = FreePort();
        _lfm3BaseUrl = $"http://127.0.0.1:{_lfm3Port}";

        var exe = FindLfm3Exe(section["LlamaDir"]);
        if (exe == null || !File.Exists(_lfm3Model) || !File.Exists(_lfm3Mmproj))
        {
            _logger.LogError("LFM3-Audio STT not available: exe={Exe} model={Model} mmproj={Mmproj}", exe, _lfm3Model, _lfm3Mmproj);
            _isLfm3 = false;
            return;
        }

        var ngl = (!_hw.UseGpu || !_hw.CudaAvailable)
            ? 0
            : (int.TryParse(section["NGpuLayers"] ?? section["GpuLayers"], out var g) && g >= 0 ? g : 0);
        var threads = int.TryParse(section["Threads"], out var t) && t > 0 ? t : 4;

        var psi = new ProcessStartInfo(exe)
        {
            CreateNoWindow = true,
            UseShellExecute = false,
            WorkingDirectory = Path.GetDirectoryName(exe),
        };
        if (ngl == 0)
        {
            // Guarantee 0 VRAM / 0% GPU usage (prevents mmproj offload and CUDA context init).
            psi.Environment["CUDA_VISIBLE_DEVICES"] = "-1";
        }
        psi.ArgumentList.Add("-m"); psi.ArgumentList.Add(_lfm3Model);
        psi.ArgumentList.Add("--mmproj"); psi.ArgumentList.Add(_lfm3Mmproj);
        if (ngl == 0)
        {
            psi.ArgumentList.Add("--device"); psi.ArgumentList.Add("none");
            psi.ArgumentList.Add("--no-mmproj-offload");
        }
        psi.ArgumentList.Add("--host"); psi.ArgumentList.Add("127.0.0.1");
        psi.ArgumentList.Add("--port"); psi.ArgumentList.Add(_lfm3Port.ToString());
        psi.ArgumentList.Add("-ngl"); psi.ArgumentList.Add(ngl.ToString());
        psi.ArgumentList.Add("-c"); psi.ArgumentList.Add("4096");
        psi.ArgumentList.Add("-np"); psi.ArgumentList.Add("1");
        psi.ArgumentList.Add("-t"); psi.ArgumentList.Add(threads.ToString());
        psi.ArgumentList.Add("--no-webui");

        _lfm3Process = Process.Start(psi);
        if (_lfm3Process == null) { _logger.LogError("LFM3-Audio STT: llama-server did not start"); return; }
        ProcessGuard.Assign(_lfm3Process);

        for (var attempt = 0; attempt < 90; attempt++)
        {
            if (ct.IsCancellationRequested)
            {
                StopLfm3Process();
                return;
            }
            if (IsPortOpen(_lfm3Port))
            {
                _isLfm3 = true;
                _provider = ngl > 0 ? "cuda" : "cpu";
                _logger.LogInformation("LFM3-Audio STT ready on {Url} (ngl={Ngl})", _lfm3BaseUrl, ngl);
                return;
            }
            if (_lfm3Process.HasExited)
            {
                _logger.LogError("LFM3-Audio STT: llama-server exited with {Code}", _lfm3Process.ExitCode);
                StopLfm3Process();
                return;
            }
            await Task.Delay(1000, ct);
        }

        _logger.LogError("LFM3-Audio STT: llama-server did not open port {Port}", _lfm3Port);
        StopLfm3Process();
    }

    private void StopLfm3Process()
    {
        try { if (_lfm3Process != null && !_lfm3Process.HasExited) _lfm3Process.Kill(entireProcessTree: true); } catch { }
        try { _lfm3Process?.Dispose(); } catch { }
        _lfm3Process = null;
    }

    private static int FreePort()
    {
        var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        try { return ((System.Net.IPEndPoint)listener.LocalEndpoint).Port; }
        finally { listener.Stop(); }
    }

    private static bool IsPortOpen(int port)
    {
        try
        {
            using var client = new TcpClient();
            var task = client.ConnectAsync("127.0.0.1", port);
            if (task.Wait(300)) { client.Close(); return true; }
        }
        catch { }
        return false;
    }

    private string? FindLfm3Exe(string? configuredDir)
    {
        var projectRoot = _env?.ContentRootPath ?? AppContext.BaseDirectory;
        var candidates = new List<string>();
        if (!string.IsNullOrWhiteSpace(configuredDir))
        {
            var dir = configuredDir.Trim();
            if (!Path.IsPathRooted(dir)) dir = Path.GetFullPath(Path.Combine(projectRoot, dir));
            candidates.Add(Path.Combine(dir, "llama-server.exe"));
        }
        candidates.Add(Path.Combine(projectRoot, "native", "llama-b12547", "llama-server.exe"));
        var nativeDir = LlamaNative.FindNativeDir("llamacpp");
        if (nativeDir != null) candidates.Insert(candidates.Count - 1, Path.Combine(nativeDir, "llama-server.exe"));
        return candidates.FirstOrDefault(File.Exists);
    }

    private static string ResolveModelFile(string? configured, string basePath, string fallbackRelative)
    {
        if (!string.IsNullOrWhiteSpace(configured))
        {
            var path = configured.Trim();
            return Path.IsPathRooted(path) ? path : Path.GetFullPath(Path.Combine(basePath, path));
        }
        return Path.GetFullPath(Path.Combine(basePath, fallbackRelative));
    }

    /// <summary>Transcribes with LFM3-Audio (llama-server, chat API with input_audio).</summary>
    private async Task<TranscriptionResponse> TranscribeLfm3Async(byte[] pcm16kMono, string? language, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var lang = (language ?? "auto").Trim().ToLowerInvariant();
        var prompt = lang is "auto" or "" ? "Perform ASR." : $"Perform ASR in {lang}.";

        var wav = await _audio.WavFromPcmAsync(pcm16kMono, 16000, 16, 1);
        var payload = new
        {
            model = "lfm3-audio",
            messages = new object[]
            {
                new
                {
                    role = "user",
                    content = new object[]
                    {
                        new { type = "text", text = prompt },
                        new { type = "input_audio", input_audio = new { data = Convert.ToBase64String(wav), format = "wav" } },
                    },
                },
            },
            temperature = 0,
            max_tokens = 512,
        };

        using var request = new HttpRequestMessage(HttpMethod.Post, $"{_lfm3BaseUrl}/v1/chat/completions")
        {
            Content = JsonContent.Create(payload),
        };

using var response = await Http.SendAsync(request, ct);
var body = await response.Content.ReadAsStringAsync(ct);
if (!response.IsSuccessStatusCode)
    throw new ModelNotLoadedException($"LFM3-Audio STT: HTTP {(int)response.StatusCode}: {body}");

using var doc = JsonDocument.Parse(body);
var text = doc.RootElement.GetProperty("choices")[0].GetProperty("message").GetProperty("content").GetString()?.Trim() ?? string.Empty;

sw.Stop();
return new TranscriptionResponse { Success = true, Text = text, Language = "auto", DurationMs = sw.Elapsed.TotalMilliseconds };
}
}