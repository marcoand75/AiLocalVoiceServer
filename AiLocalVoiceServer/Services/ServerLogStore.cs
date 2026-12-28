namespace AiLocalVoiceServer.Services;

public sealed record ServerLogEntry(
    long Seq,
    DateTime Timestamp,
    string Level,
    string Category,
    string Message,
    string? Exception);

public interface IServerLogStore
{
    void Add(LogLevel level, string category, string message, Exception? exception);
    IReadOnlyList<ServerLogEntry> Recent(int take = 150, string? minLevel = null);
    void Clear();
}

/// <summary>
/// Thread-safe bounded ring buffer of server log entries so the dashboard console can
/// show real engine startup events, warnings, errors and timings without needing access
/// to the terminal window.
/// </summary>
public sealed class ServerLogStore : IServerLogStore
{
    private const int Capacity = 400;
    private readonly object _lock = new();
    private readonly Queue<ServerLogEntry> _entries = new(Capacity);
    private long _seq;

    public void Add(LogLevel level, string category, string message, Exception? exception)
    {
        if (level == LogLevel.None) return;
        var entry = new ServerLogEntry(
            Interlocked.Increment(ref _seq),
            DateTime.UtcNow,
            FormatLevel(level),
            ShortCategory(category),
            message,
            exception?.Message);

        lock (_lock)
        {
            while (_entries.Count >= Capacity) _entries.Dequeue();
            _entries.Enqueue(entry);
        }
    }

    public IReadOnlyList<ServerLogEntry> Recent(int take = 150, string? minLevel = null)
    {
        var limit = Math.Clamp(take, 1, Capacity);
        var minRank = ParseLevelRank(minLevel);

        lock (_lock)
        {
            return _entries
                .Reverse()
                .Where(e => LevelRank(e.Level) >= minRank)
                .Take(limit)
                .ToList();
        }
    }

    public void Clear()
    {
        lock (_lock) { _entries.Clear(); }
    }

    private static string ShortCategory(string category)
    {
        if (string.IsNullOrEmpty(category)) return "app";
        var dot = category.LastIndexOf('.');
        return dot >= 0 && dot < category.Length - 1 ? category[(dot + 1)..] : category;
    }

    private static string FormatLevel(LogLevel level) => level switch
    {
        LogLevel.Trace => "trace",
        LogLevel.Debug => "debug",
        LogLevel.Information => "info",
        LogLevel.Warning => "warn",
        LogLevel.Error => "error",
        LogLevel.Critical => "error",
        _ => "info",
    };

    private static int ParseLevelRank(string? minLevel) => (minLevel ?? string.Empty).Trim().ToLowerInvariant() switch
    {
        "trace" => 0,
        "debug" => 1,
        "info" or "information" => 2,
        "warn" or "warning" => 3,
        "err" or "error" or "critical" => 4,
        _ => 1, // default: debug+ (excludes trace spam)
    };

    private static int LevelRank(string level) => level switch
    {
        "trace" => 0,
        "debug" => 1,
        "info" => 2,
        "warn" => 3,
        "error" => 4,
        _ => 2,
    };
}

public sealed class ServerLogProvider : ILoggerProvider
{
    private readonly IServerLogStore _store;

    public ServerLogProvider(IServerLogStore store)
    {
        _store = store;
    }

    public ILogger CreateLogger(string categoryName) => new RingLogger(_store, categoryName);

    public void Dispose() { }

    private sealed class RingLogger : ILogger
    {
        private readonly IServerLogStore _store;
        private readonly string _category;

        public RingLogger(IServerLogStore store, string category)
        {
            _store = store;
            _category = category;
        }

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Information;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(logLevel)) return;
            var message = formatter(state, exception);
            if (string.IsNullOrEmpty(message) && exception == null) return;
            _store.Add(logLevel, _category, message, exception);
        }
    }
}
