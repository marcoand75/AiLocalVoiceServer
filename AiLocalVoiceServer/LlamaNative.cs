namespace AiLocalVoiceServer;

/// <summary>
/// Finds the native library of llama.cpp: the "llamacpp" folder (a build with CUDA
/// support, independent of the project) if it is there, otherwise the one that ships with
/// the LLamaSharp backend.
/// </summary>
internal static class LlamaNative
{
    /// <summary>
    /// The configured folder: an absolute path is used as it is; a relative one is looked
    /// for next to the executable and in the folders above it (the executable lives in
    /// bin/Release/net10.0, so a folder at the root of the repository is found walking up).
    /// </summary>
    public static string? FindNativeDir(string? configured)
    {
        if (string.IsNullOrWhiteSpace(configured)) return null;
        if (Path.IsPathRooted(configured))
            return Directory.Exists(configured) ? configured : null;

        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (int i = 0; i < 6 && dir != null; i++, dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, configured);
            if (Directory.Exists(candidate)) return candidate;
        }
        return null;
    }
}