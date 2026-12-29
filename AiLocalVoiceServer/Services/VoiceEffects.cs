using System.Diagnostics;
using System.Text.Json;

namespace AiLocalVoiceServer.Services;

/// <summary>
/// Optional post-processing audio effects for synthesized cloned voices (via ffmpeg).
/// Fully local and self-contained — no external database or app dependency.
/// </summary>
public static class VoiceEffects
{
    public static readonly string[] ValidEffects = { "none", "deep", "radio", "robotic", "echo" };

    private static readonly Dictionary<string, string> Presets = new(StringComparer.OrdinalIgnoreCase)
    {
        ["deep"] = "[{\"type\":\"pitch_shift\",\"enabled\":true,\"params\":{\"semitones\":-3.0}}," +
                     "{\"type\":\"lowpass\",\"enabled\":true,\"params\":{\"cutoff_frequency_hz\":6000.0}}," +
                     "{\"type\":\"compressor\",\"enabled\":true,\"params\":{\"threshold_db\":-18.0,\"ratio\":3.0,\"attack_ms\":10.0,\"release_ms\":150.0}}]",

        ["radio"] = "[{\"type\":\"highpass\",\"enabled\":true,\"params\":{\"cutoff_frequency_hz\":300.0}}," +
                     "{\"type\":\"lowpass\",\"enabled\":true,\"params\":{\"cutoff_frequency_hz\":3500.0}}," +
                     "{\"type\":\"compressor\",\"enabled\":true,\"params\":{\"threshold_db\":-15.0,\"ratio\":6.0,\"attack_ms\":5.0,\"release_ms\":50.0}}," +
                     "{\"type\":\"gain\",\"enabled\":true,\"params\":{\"gain_db\":6.0}}]",

        ["robotic"] = "[{\"type\":\"chorus\",\"enabled\":true,\"params\":{\"rate_hz\":0.2,\"depth\":1.0,\"feedback\":0.35,\"centre_delay_ms\":7.0,\"mix\":0.5}}]",

        ["echo"] = "[{\"type\":\"reverb\",\"enabled\":true,\"params\":{\"room_size\":0.85,\"damping\":0.3,\"wet_level\":0.45,\"dry_level\":0.55,\"width\":1.0}}," +
                    "{\"type\":\"delay\",\"enabled\":true,\"params\":{\"delay_seconds\":0.25,\"feedback\":0.3,\"mix\":0.2}}]",
    };

    public static string Normalize(string? effect)
    {
        var e = (effect ?? "none").Trim().ToLowerInvariant();
        if (e is "off" or "false" or "auto" or "") return "none";
        return Presets.ContainsKey(e) ? e : "none";
    }

    public static string Apply(ILogger logger, string wavPath, string? mode, int sampleRate = 24000)
    {
        try
        {
            var normalized = Normalize(mode);
            if (normalized == "none" || !Presets.TryGetValue(normalized, out var chain))
                return wavPath;

            var filter = BuildFilter(chain, sampleRate);
            if (string.IsNullOrEmpty(filter)) return wavPath;

            var ffmpeg = FindFfmpeg();
            if (ffmpeg == null)
            {
                logger.LogWarning("ffmpeg not found: voice effect '{Effect}' skipped", normalized);
                return wavPath;
            }

            var output = Path.Combine(Path.GetTempPath(), $"ailocal-fx-{Guid.NewGuid():N}.wav");
            var startInfo = new ProcessStartInfo(ffmpeg)
            {
                CreateNoWindow = true,
                RedirectStandardError = true,
                RedirectStandardOutput = true,
                UseShellExecute = false,
            };
            startInfo.ArgumentList.Add("-y");
            startInfo.ArgumentList.Add("-loglevel"); startInfo.ArgumentList.Add("error");
            startInfo.ArgumentList.Add("-i"); startInfo.ArgumentList.Add(wavPath);
            startInfo.ArgumentList.Add("-af"); startInfo.ArgumentList.Add(filter);
            startInfo.ArgumentList.Add("-ar"); startInfo.ArgumentList.Add(sampleRate.ToString());
            startInfo.ArgumentList.Add("-ac"); startInfo.ArgumentList.Add("1");
            startInfo.ArgumentList.Add(output);

            using var process = Process.Start(startInfo);
            if (process == null) return wavPath;

            var error = process.StandardError.ReadToEnd();
            if (!process.WaitForExit(180_000))
            {
                try { process.Kill(entireProcessTree: true); } catch { }
                logger.LogWarning("ffmpeg effects timed out");
                return wavPath;
            }

            if (process.ExitCode != 0 || !File.Exists(output))
            {
                logger.LogWarning("ffmpeg effects failed ({Code}): {Error}", process.ExitCode, error.Trim());
                return wavPath;
            }

            logger.LogInformation("Voice effect '{Effect}' applied", normalized);
            return output;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Voice effect failed: {Message}", ex.Message);
            return wavPath;
        }
    }

    private static string BuildFilter(string chainJson, int sampleRate)
    {
        try
        {
            var steps = JsonSerializer.Deserialize<List<Step>>(chainJson,
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
            if (steps == null) return string.Empty;

            var filters = new List<string>();
            foreach (var step in steps)
            {
                if (!step.enabled) continue;
                var p = step.Params;
                switch (step.type)
                {
                    case "pitch_shift" when p?.semitones is { } semitones && semitones != 0:
                        var ratio = Math.Pow(2, semitones / 12.0);
                        filters.Add(FormattableString.Invariant($"asetrate={Math.Round(sampleRate * ratio):0}"));
                        filters.Add(FormattableString.Invariant($"aresample={sampleRate}"));
                        filters.Add(FormattableString.Invariant($"atempo={Math.Round(1 / ratio, 4):0.####}"));
                        break;
                    case "lowpass" when p?.cutoff_frequency_hz is { } low:
                        filters.Add(FormattableString.Invariant($"lowpass=f={low:0}"));
                        break;
                    case "highpass" when p?.cutoff_frequency_hz is { } high:
                        filters.Add(FormattableString.Invariant($"highpass=f={high:0}"));
                        break;
                    case "compressor" when p?.threshold_db is { } threshold:
                        filters.Add(FormattableString.Invariant(
                            $"acompressor=threshold={threshold:0.##}dB:ratio={p.ratio ?? 1:0.##}:attack={p.attack_ms ?? 10:0.##}:release={p.release_ms ?? 150:0.##}"));
                        break;
                    case "gain" when p?.gain_db is { } gain:
                        filters.Add(FormattableString.Invariant($"volume={gain:0.##}dB"));
                        break;
                    case "reverb":
                        filters.Add("aecho=0.8:0.9:40|80:0.4|0.25");
                        break;
                    case "delay" when p?.delay_seconds is { } delaySeconds:
                        filters.Add($"aecho=0.8:0.88:{Math.Round(delaySeconds * 1000):0}:0.3");
                        break;
                }
            }
            return string.Join(",", filters);
        }
        catch
        {
            return string.Empty;
        }
    }

    private static string? FindFfmpeg()
    {
        var path = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        foreach (var dir in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                var candidate = Path.Combine(dir, "ffmpeg.exe");
                if (File.Exists(candidate)) return candidate;
            }
            catch { }
        }
        foreach (var candidate in new[]
                 {
                     Path.Combine(AppContext.BaseDirectory, "ffmpeg.exe"),
                     Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "ffmpeg.exe"),
                 })
        {
            try { if (File.Exists(candidate)) return candidate; } catch { }
        }
        return null;
    }

    private sealed class Step
    {
        public string type { get; set; } = string.Empty;
        public bool enabled { get; set; } = true;
        public Params? Params { get; set; }
    }

    private sealed class Params
    {
        public double? semitones { get; set; }
        public double? cutoff_frequency_hz { get; set; }
        public double? threshold_db { get; set; }
        public double? ratio { get; set; }
        public double? attack_ms { get; set; }
        public double? release_ms { get; set; }
        public double? gain_db { get; set; }
        public double? delay_seconds { get; set; }
    }
}
