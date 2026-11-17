using Microsoft.Extensions.Hosting;

namespace AiLocalVoiceServer.Services;

/// <summary>
/// Resolves the models base directory deterministically. Absolute config values
/// are used as-is. Relative values (and the default "../models") are resolved
/// against the content root, the app base directory and the current working
/// directory, walking UP the directory tree until a directory containing a
/// "models" folder with the expected subfolders (llm/stt/tts) is found. This
/// makes the server work regardless of where the binary is launched from.
/// </summary>
public static class ModelPaths
{
    public static string ResolveBasePath(IConfiguration config, IWebHostEnvironment? env = null)
    {
        var configured = config["Models:BasePath"];
        if (string.IsNullOrEmpty(configured)) configured = "../models";

        if (Path.IsPathRooted(configured))
        {
            if (Directory.Exists(configured)) return configured;
            // fall through to search if the absolute path doesn't exist
        }

        var roots = new List<string>();
        if (env != null) roots.Add(env.ContentRootPath);
        roots.Add(AppContext.BaseDirectory);
        roots.Add(Environment.CurrentDirectory);

        // 1. Try the configured relative path against each root (and parents).
        foreach (var root in roots)
        {
            var found = SearchUpward(root, configured);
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

    private static string? SearchUpward(string start, string relative)
    {
        var dir = new DirectoryInfo(start);
        for (int i = 0; i < 8 && dir != null; i++)
        {
            var candidate = Path.GetFullPath(Path.Combine(dir.FullName, relative));
            if (Directory.Exists(candidate) && LooksLikeModelsDir(candidate))
                return candidate;
            // also accept if it simply exists (for custom layouts)
            if (Directory.Exists(candidate) && i == 0)
                return candidate;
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
