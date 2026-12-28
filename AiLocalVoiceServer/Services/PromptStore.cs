using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using AiLocalVoiceServer.Models;

namespace AiLocalVoiceServer.Services;

public sealed class SystemPromptProfile
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string Prompt { get; set; } = string.Empty;
}

public sealed class PromptCatalogState
{
    public string DefaultId { get; set; } = "default";
    public List<SystemPromptProfile> Prompts { get; set; } = new();
}

public interface IPromptStore
{
    string FilePath { get; }
    PromptCatalogState GetState();
    IReadOnlyList<SystemPromptProfile> List();
    SystemPromptProfile? Get(string? id);
    SystemPromptProfile GetDefault();
    string? ResolvePromptText(string? promptId);
    SystemPromptProfile Create(SystemPromptProfile input, bool setAsDefault = false);
    SystemPromptProfile Update(string id, SystemPromptProfile input);
    bool Delete(string id);
    SystemPromptProfile SetDefault(string id);
}

/// <summary>
/// Persists multiple named system prompt profiles next to settings.json (prompts.json).
/// One profile is always marked as default and synced to Defaults:SystemPrompt so clients
/// that omit system_prompt_id continue working identically.
/// </summary>
public sealed class PromptStore : IPromptStore
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    private readonly ILogger<PromptStore> _logger;
    private readonly IDefaultsService _defaults;
    private readonly object _lock = new();
    private PromptCatalogState _state;

    public string FilePath { get; }

    public PromptStore(ILogger<PromptStore> logger, IAppSettingsStore settings, IDefaultsService defaults)
    {
        _logger = logger;
        _defaults = defaults;
        var settingsDir = Path.GetDirectoryName(settings.FilePath);
        var settingsName = Path.GetFileNameWithoutExtension(settings.FilePath);
        var promptsFile = string.Equals(settingsName, "settings", StringComparison.OrdinalIgnoreCase)
            ? "prompts.json"
            : $"{settingsName}.prompts.json";
        FilePath = string.IsNullOrWhiteSpace(settingsDir)
            ? Path.GetFullPath(promptsFile)
            : Path.Combine(settingsDir, promptsFile);
        _state = LoadOrSeed();
    }

    public PromptCatalogState GetState()
    {
        lock (_lock)
        {
            return new PromptCatalogState
            {
                DefaultId = _state.DefaultId,
                Prompts = _state.Prompts.Select(Clone).ToList(),
            };
        }
    }

    public IReadOnlyList<SystemPromptProfile> List()
    {
        lock (_lock) { return _state.Prompts.Select(Clone).ToList(); }
    }

    public SystemPromptProfile? Get(string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;
        var key = id.Trim();
        lock (_lock)
        {
            var found = _state.Prompts.FirstOrDefault(p =>
                string.Equals(p.Id, key, StringComparison.OrdinalIgnoreCase)
                || string.Equals(p.Name, key, StringComparison.OrdinalIgnoreCase));
            return found == null ? null : Clone(found);
        }
    }

    public SystemPromptProfile GetDefault()
    {
        lock (_lock)
        {
            var found = _state.Prompts.FirstOrDefault(p =>
                string.Equals(p.Id, _state.DefaultId, StringComparison.OrdinalIgnoreCase))
                ?? _state.Prompts.FirstOrDefault();
            return found != null
                ? Clone(found)
                : new SystemPromptProfile
                {
                    Id = "default",
                    Name = "Predefinito",
                    Prompt = _defaults.Current.SystemPrompt ?? string.Empty,
                };
        }
    }

    public string? ResolvePromptText(string? promptId)
    {
        if (!string.IsNullOrWhiteSpace(promptId))
        {
            var match = Get(promptId);
            if (match != null) return match.Prompt;
            _logger.LogWarning("Requested system_prompt_id '{Id}' not found; falling back to default", promptId);
        }
        return _defaults.Current.SystemPrompt;
    }

    public SystemPromptProfile Create(SystemPromptProfile input, bool setAsDefault = false)
    {
        if (input == null) throw new ArgumentException("Prompt payload is required.");
        var name = (input.Name ?? string.Empty).Trim();
        if (name.Length == 0) throw new ArgumentException("Prompt name is required.");

        lock (_lock)
        {
            var baseId = Slugify(string.IsNullOrWhiteSpace(input.Id) ? name : input.Id);
            var id = EnsureUniqueId(baseId);
            var profile = new SystemPromptProfile
            {
                Id = id,
                Name = name.Length > 80 ? name[..80] : name,
                Description = (input.Description ?? string.Empty).Trim(),
                Prompt = DefaultsService.NormalizeSystemPrompt(input.Prompt),
            };
            _state.Prompts.Add(profile);
            if (setAsDefault || _state.Prompts.Count == 1)
            {
                _state.DefaultId = profile.Id;
                SyncDefaultToSettings(profile.Prompt);
            }
            Persist(_state);
            return Clone(profile);
        }
    }

    public SystemPromptProfile Update(string id, SystemPromptProfile input)
    {
        if (string.IsNullOrWhiteSpace(id)) throw new ArgumentException("Prompt id is required.");
        if (input == null) throw new ArgumentException("Prompt payload is required.");

        lock (_lock)
        {
            var idx = _state.Prompts.FindIndex(p => string.Equals(p.Id, id.Trim(), StringComparison.OrdinalIgnoreCase));
            if (idx < 0) throw new KeyNotFoundException($"Prompt '{id}' not found.");

            var existing = _state.Prompts[idx];
            var name = string.IsNullOrWhiteSpace(input.Name) ? existing.Name : input.Name.Trim();
            existing.Name = name.Length > 80 ? name[..80] : name;
            existing.Description = (input.Description ?? existing.Description).Trim();
            existing.Prompt = DefaultsService.NormalizeSystemPrompt(input.Prompt);

            if (string.Equals(_state.DefaultId, existing.Id, StringComparison.OrdinalIgnoreCase))
                SyncDefaultToSettings(existing.Prompt);

            Persist(_state);
            return Clone(existing);
        }
    }

    public bool Delete(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return false;
        lock (_lock)
        {
            if (_state.Prompts.Count <= 1)
                throw new InvalidOperationException("Cannot delete the last remaining system prompt.");

            var removed = _state.Prompts.RemoveAll(p =>
                string.Equals(p.Id, id.Trim(), StringComparison.OrdinalIgnoreCase));
            if (removed == 0) return false;

            if (!_state.Prompts.Any(p => string.Equals(p.Id, _state.DefaultId, StringComparison.OrdinalIgnoreCase)))
            {
                var nextDefault = _state.Prompts[0];
                _state.DefaultId = nextDefault.Id;
                SyncDefaultToSettings(nextDefault.Prompt);
            }
            Persist(_state);
            return true;
        }
    }

    public SystemPromptProfile SetDefault(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) throw new ArgumentException("Prompt id is required.");
        lock (_lock)
        {
            var found = _state.Prompts.FirstOrDefault(p =>
                string.Equals(p.Id, id.Trim(), StringComparison.OrdinalIgnoreCase));
            if (found == null) throw new KeyNotFoundException($"Prompt '{id}' not found.");

            _state.DefaultId = found.Id;
            SyncDefaultToSettings(found.Prompt);
            Persist(_state);
            return Clone(found);
        }
    }

    private void SyncDefaultToSettings(string promptText)
    {
        var current = _defaults.Current;
        current.SystemPrompt = promptText;
        _defaults.Update(current);
    }

    private PromptCatalogState LoadOrSeed()
    {
        if (File.Exists(FilePath))
        {
            try
            {
                var parsed = JsonSerializer.Deserialize<PromptCatalogState>(File.ReadAllText(FilePath), JsonOpts);
                if (parsed?.Prompts is { Count: > 0 })
                {
                    if (!parsed.Prompts.Any(p => string.Equals(p.Id, parsed.DefaultId, StringComparison.OrdinalIgnoreCase)))
                        parsed.DefaultId = parsed.Prompts[0].Id;
                    return parsed;
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Could not read {Path}; seeding default prompt profiles", FilePath);
            }
        }

        var currentPrompt = _defaults.Current.SystemPrompt ?? string.Empty;
        var seeded = new PromptCatalogState
        {
            DefaultId = "default",
            Prompts = new List<SystemPromptProfile>
            {
                new()
                {
                    Id = "default",
                    Name = "Vocale (predefinito)",
                    Description = "Assistente vocale naturale, frasi brevi e adatte alla lettura ad alta voce.",
                    Prompt = currentPrompt,
                },
                new()
                {
                    Id = "conciso",
                    Name = "Conciso e diretto",
                    Description = "Risposte molto brevi (1-2 frasi), senza preamboli.",
                    Prompt = "Rispondi in italiano in modo estremamente conciso e diretto, massimo una o due frasi brevi. Niente markdown, elenchi o emoji.",
                },
                new()
                {
                    Id = "tecnico",
                    Name = "Assistente tecnico",
                    Description = "Spiegazioni precise e pratiche per domande tecniche e di programmazione.",
                    Prompt = "Sei un assistente tecnico preciso e pragmatico. Rispondi in italiano con chiarezza, evitando giri di parole inutili. Se non sei sicuro di un dato, dichiaralo chiaramente.",
                },
            },
        };
        Persist(seeded);
        return seeded;
    }

    private void Persist(PromptCatalogState state)
    {
        try
        {
            var dir = Path.GetDirectoryName(FilePath);
            if (!string.IsNullOrWhiteSpace(dir)) Directory.CreateDirectory(dir);
            var tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(state, JsonOpts), Encoding.UTF8);
            File.Move(tmp, FilePath, overwrite: true);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not save prompt profiles to {Path}", FilePath);
            throw;
        }
    }

    private string EnsureUniqueId(string baseId)
    {
        if (!_state.Prompts.Any(p => string.Equals(p.Id, baseId, StringComparison.OrdinalIgnoreCase)))
            return baseId;
        for (int i = 2; i < 1000; i++)
        {
            var candidate = $"{baseId}-{i}";
            if (!_state.Prompts.Any(p => string.Equals(p.Id, candidate, StringComparison.OrdinalIgnoreCase)))
                return candidate;
        }
        return $"{baseId}-{Guid.NewGuid():N}"[..Math.Min(baseId.Length + 7, 48)];
    }

    private static string Slugify(string raw)
    {
        var lower = (raw ?? string.Empty).Trim().ToLowerInvariant();
        var cleaned = Regex.Replace(lower, @"[^a-z0-9]+", "-").Trim('-');
        if (cleaned.Length == 0) cleaned = "prompt";
        return cleaned.Length > 40 ? cleaned[..40].Trim('-') : cleaned;
    }

    private static SystemPromptProfile Clone(SystemPromptProfile p) => new()
    {
        Id = p.Id,
        Name = p.Name,
        Description = p.Description,
        Prompt = p.Prompt,
    };
}
