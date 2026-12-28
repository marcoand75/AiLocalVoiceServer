namespace AiLocalVoiceServer.Services;

public sealed record ModelsPathStatus(
    string ConfiguredPath,
    string ResolvedPath,
    bool Exists,
    bool HasLlmDir,
    bool HasSttDir,
    bool HasTtsDir,
    bool AutoNestedModels,
    int LlmModelCount);

/// <summary>
/// Resolves the models base directory deterministically. Absolute config values
/// are used as-is (and if the chosen folder wraps a single "models" subfolder
/// containing llm/stt/tts, that inner folder is resolved automatically so users
/// can point either at the parent folder or directly at "models").
/// Relative values (and the default "../models") are resolved against the content
/// root, the app base directory and the current working directory, walking UP the
/// directory tree until a directory containing llm/stt/tts is found.
/// </summary>
public static class ModelPaths
{
    public static string NormalizeConfiguredPath(string? configured)
    {
        var raw = (configured ?? string.Empty).Trim();
        // Users frequently paste paths from Windows Explorer ("Copy as path").
        if (raw.Length >= 2 && raw[0] == '"' && raw[^1] == '"')
            raw = raw[1..^1].Trim();
        return raw.Length == 0 ? "../models" : raw;
    }

    public static string ResolveBasePath(IConfiguration config, IWebHostEnvironment? env = null)
        => InspectBasePath(config, env).ResolvedPath;

    public static ModelsPathStatus InspectBasePath(IConfiguration config, IWebHostEnvironment? env = null)
    {
        var configured = NormalizeConfiguredPath(config["Models:BasePath"]);
        string resolved;
        bool autoNested = false;

        if (Path.IsPathRooted(configured))
        {
            var full = Path.GetFullPath(configured);
            if (Directory.Exists(full))
            {
                if (LooksLikeModelsDir(full))
                {
                    resolved = full;
                }
                else
                {
                    var nested = Path.Combine(full, "models");
                    if (Directory.Exists(nested) && LooksLikeModelsDir(nested))
                    {
                        resolved = nested;
                        autoNested = true;
                    }
                    else
                    {
                        resolved = full;
                    }
                }
            }
            else
            {
                // Keep explicit absolute path so the UI can warn clearly instead of
                // silently switching to an unrelated default folder.
                resolved = full;
            }
        }
        else
        {
            resolved = ResolveRelativePath(configured, env, out autoNested);
        }

        var exists = Directory.Exists(resolved);
        var llmDir = Path.Combine(resolved, "llm");
        var sttDir = Path.Combine(resolved, "stt");
        var ttsDir = Path.Combine(resolved, "tts");
        var hasLlm = exists && Directory.Exists(llmDir);
        var hasStt = exists && Directory.Exists(sttDir);
        var hasTts = exists && Directory.Exists(ttsDir);
        var llmCount = hasLlm ? ListLlmModelFiles(resolved).Count : 0;

        return new ModelsPathStatus(configured, resolved, exists, hasLlm, hasStt, hasTts, autoNested, llmCount);
    }

    /// <summary>
    /// Lists selectable LLM GGUF files under &lt;basePath&gt;/llm (including subfolders),
    /// excluding multimodal projector files (mmproj-*.gguf). Paths use forward slashes
    /// relative to the llm folder.
    /// </summary>
    public static List<string> ListLlmModelFiles(string basePath)
    {
        var dir = Path.Combine(basePath, "llm");
        if (!Directory.Exists(dir)) return new List<string>();

        try
        {
            return Directory.GetFiles(dir, "*.gguf", SearchOption.AllDirectories)
                .Where(f => !Path.GetFileName(f).StartsWith("mmproj", StringComparison.OrdinalIgnoreCase))
                .Select(f => Path.GetRelativePath(dir, f).Replace('\\', '/'))
                .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
        catch
        {
            return new List<string>();
        }
    }

    private static string ResolveRelativePath(string configured, IWebHostEnvironment? env, out bool autoNested)
    {
        autoNested = false;
        var roots = new List<string>();
        if (env != null && !string.IsNullOrWhiteSpace(env.ContentRootPath)) roots.Add(env.ContentRootPath);
        roots.Add(AppContext.BaseDirectory);
        roots.Add(Environment.CurrentDirectory);

        // 1. Try the configured relative path against each root (and parents).
        foreach (var root in roots)
        {
            var found = SearchUpward(root, configured, out autoNested);
            if (found != null) return found;
        }

        // 2. Fallback: look for any "models" directory with expected content.
        foreach (var root in roots)
        {
            var found = FindModelsDir(root);
            if (found != null) return found;
        }

        // 3. Last resort: original behavior.
        return Path.GetFullPath(Path.Combine(roots[0], configured));
    }

    private static string? SearchUpward(string start, string relative, out bool autoNested)
    {
        autoNested = false;
        var dir = new DirectoryInfo(start);
        for (int i = 0; i < 8 && dir != null; i++)
        {
            var candidate = Path.GetFullPath(Path.Combine(dir.FullName, relative));
            if (Directory.Exists(candidate))
            {
                if (LooksLikeModelsDir(candidate))
                    return candidate;
                var nested = Path.Combine(candidate, "models");
                if (Directory.Exists(nested) && LooksLikeModelsDir(nested))
                {
                    autoNested = true;
                    return nested;
                }
                // also accept if it simply exists (for custom layouts)
                if (i == 0)
                    return candidate;
            }
            dir = dir.Parent;
        }
        return null;
    }

    private static string? FindModelsDir(string start)
    {
        var dir = new DirectoryInfo(start);
        for (int i = 0; i < 8 && dir != null; i++)
        {
            var candidate = Path.Combine(dir.FullName, "models");
            if (Directory.Exists(candidate) && LooksLikeModelsDir(candidate))
                return candidate;
            dir = dir.Parent;
        }
        return null;
    }

    private static bool LooksLikeModelsDir(string path)
    {
        // Accept if it has at least one of the expected subfolders/files.
        return Directory.Exists(Path.Combine(path, "llm"))
            || Directory.Exists(Path.Combine(path, "stt"))
            || Directory.Exists(Path.Combine(path, "tts"))
            || File.Exists(Path.Combine(path, "llm", "qwen2.5-0.5b-instruct-q4_k_m.gguf"));
    }
}
