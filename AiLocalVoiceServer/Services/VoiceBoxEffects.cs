using System.Diagnostics;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace AiLocalVoiceServer.Services;

/// <summary>
/// VoiceBox does not return the raw output of the TTS model: every cloned profile has an
/// effects chain (typically pitch_shift -3 semitones, lowpass 6 kHz, compressor) that gives
/// the voice its final timbre. This reproduces that chain with ffmpeg, so a voice cloned here
/// sounds like the same voice in VoiceBox instead of a higher, thinner one.
///
/// The chains are read from voicebox.db (read-only). When VoiceBox is not installed, or
/// ffmpeg is not available, the audio is returned untouched.
/// </summary>
internal static class VoiceBoxEffects
{
    private static readonly Dictionary<string, Dictionary<string, string?>> ChainCache =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The built-in VoiceBox presets (same chains as the effect_presets table).</summary>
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

    /// <summary>
    /// Applies the effects chain of a cloned voice with ffmpeg.
    /// mode: auto (the chain of the VoiceBox profile, or "deep" when it has none),
    /// none, deep, radio, robotic, echo.
    /// Returns the path to read: the original when there is nothing to do.
    /// </summary>
    public static string Apply(ILogger logger, string wavPath, string referencePath, string mode = "auto", string? voiceBoxDir = null, int sampleRate = 24000)
    {
        try
        {
            var chain = ResolveChain(mode, referencePath, voiceBoxDir);
            if (string.IsNullOrWhiteSpace(chain))
            {
                logger.LogInformation("VoiceBox effects: none for this voice (mode {Mode})", mode);
                return wavPath;
            }

            var filter = BuildFilter(chain, sampleRate);
            if (string.IsNullOrEmpty(filter)) return wavPath;

            var ffmpeg = FindFfmpeg();
            if (ffmpeg == null)
            {
                logger.LogWarning("ffmpeg not found: the VoiceBox effects chain of this voice is skipped");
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
            startInfo.ArgumentList.Add("-loglevel");
            startInfo.ArgumentList.Add("error");
            startInfo.ArgumentList.Add("-i");
            startInfo.ArgumentList.Add(wavPath);
            startInfo.ArgumentList.Add("-af");
            startInfo.ArgumentList.Add(filter);
            startInfo.ArgumentList.Add("-ar");
            startInfo.ArgumentList.Add(sampleRate.ToString());
            startInfo.ArgumentList.Add("-ac");
            startInfo.ArgumentList.Add("1");
            startInfo.ArgumentList.Add(output);

            using var process = Process.Start(startInfo);
            if (process == null) return wavPath;

            var error = process.StandardError.ReadToEnd();
            if (!process.WaitForExit(60_000))
            {
                try { process.Kill(entireProcessTree: true); } catch { /* ignore */ }
                logger.LogWarning("ffmpeg effects timed out");
                return wavPath;
            }

            if (process.ExitCode != 0 || !File.Exists(output))
            {
                logger.LogWarning("ffmpeg effects failed ({Code}): {Error}", process.ExitCode, error.Trim());
                return wavPath;
            }

            logger.LogInformation("VoiceBox effects applied: {Filter}", filter);
            return output;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "VoiceBox effects failed: {Message}", ex.Message);
            return wavPath;
        }
    }

    /// <summary>Chooses the chain: the requested preset, or the one of the VoiceBox profile.</summary>
    private static string? ResolveChain(string mode, string referencePath, string? voiceBoxDir)
    {
        var normalized = (mode ?? "auto").Trim().ToLowerInvariant();

        if (normalized is "none" or "off" or "false") return null;

        if (Presets.TryGetValue(normalized, out var preset)) return preset;

        // auto: the chain assigned to the profile in VoiceBox. If the profile has none,
        // there is no effect (exactly what VoiceBox does): the "deep" preset is only for
        // those who ask for it explicitly.
        var chains = LoadChains(voiceBoxDir);
        var profileId = Path.GetFileName(Path.GetDirectoryName(referencePath) ?? string.Empty);
        if (!string.IsNullOrEmpty(profileId)
            && chains.TryGetValue(profileId, out var chain)
            && !string.IsNullOrWhiteSpace(chain))
        {
            return chain;
        }

        return null;
    }

    /// <summary>The effects chains of the VoiceBox profiles, read once per folder.</summary>
    private static Dictionary<string, string?> LoadChains(string? voiceBoxDir)
    {
        var dir = ResolveDir(voiceBoxDir);
        if (ChainCache.TryGetValue(dir, out var cached)) return cached;

        var map = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var db = Path.Combine(dir, "voicebox.db");
            if (File.Exists(db))
            {
                using var connection = new SqliteConnection($"Data Source={db};Mode=ReadOnly");
                connection.Open();

                using var command = connection.CreateCommand();
                command.CommandText = "SELECT id, effects_chain FROM profiles";
                using var reader = command.ExecuteReader();
                var withEffects = 0;
                while (reader.Read())
                {
                    var id = reader.GetString(0);
                    var chain = reader.IsDBNull(1) ? null : reader.GetString(1);
                    if (!string.IsNullOrWhiteSpace(chain))
                    {
                        map[id] = chain;
                        withEffects++;
                    }
                    else if (!map.ContainsKey(id))
                    {
                        map[id] = null;
                    }
                }
            }
        }
        catch
        {
            // No VoiceBox: the cloned voices stay as the model made them.
        }

        ChainCache[dir] = map;
        return map;
    }

    /// <summary>The configured folder, or the standard VoiceBox one.</summary>
    private static string ResolveDir(string? voiceBoxDir)
    {
        if (!string.IsNullOrWhiteSpace(voiceBoxDir))
        {
            var path = voiceBoxDir.Trim();
            return Path.IsPathRooted(path)
                ? path
                : Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, path));
        }

        return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "sh.voicebox.app");
    }

    /// <summary>Translates a VoiceBox effects chain into an ffmpeg -af filter.</summary>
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
                        // Invariant: on an Italian system "1,1892" would become two filters.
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

                    // ffmpeg has no reverb: a short echo approximates the VoiceBox effect.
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
        catch (Exception ex)
        {
            Console.Error.WriteLine($"VoiceBox effects: chain parse failed ({ex.Message})");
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
            catch
            {
                // keep looking
            }
        }

        foreach (var candidate in new[]
                 {
                     Path.Combine(AppContext.BaseDirectory, "ffmpeg.exe"),
                     Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "ffmpeg.exe"),
                 })
        {
            try
            {
                if (File.Exists(candidate)) return candidate;
            }
            catch
            {
                // keep looking
            }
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