namespace AiLocalVoiceServer.Services;

public record OperationEntry(
    Guid Id,
    string Method,
    string Path,
    DateTime StartedAt,
    DateTime? CompletedAt,
    int? StatusCode,
    string? Error);

public interface IOperationTracker
{
    OperationEntry Start(string method, string path);
    void Complete(OperationEntry op, int statusCode);
    void Fail(OperationEntry op, string error);
    IReadOnlyList<OperationEntry> Recent(int take = 50);
    IReadOnlyList<OperationEntry> Active();
}

public sealed class OperationTracker : IOperationTracker
{
    private readonly object _lock = new();
    private readonly List<OperationEntry> _entries = new();
    private readonly Dictionary<Guid, OperationEntry> _active = new();
    private const int Max = 100;

    public OperationEntry Start(string method, string path)
    {
        var op = new OperationEntry(Guid.NewGuid(), method, path, DateTime.UtcNow, null, null, null);
        lock (_lock)
        {
            _entries.Add(op);
            _active[op.Id] = op;
            Trim();
        }
        return op;
    }

    public void Complete(OperationEntry op, int statusCode)
    {
        lock (_lock)
        {
            _active.Remove(op.Id);
            var i = _entries.FindIndex(e => e.Id == op.Id);
            if (i >= 0) _entries[i] = _entries[i] with { CompletedAt = DateTime.UtcNow, StatusCode = statusCode };
        }
    }

    public void Fail(OperationEntry op, string error)
    {
        lock (_lock)
        {
            _active.Remove(op.Id);
            var i = _entries.FindIndex(e => e.Id == op.Id);
            if (i >= 0) _entries[i] = _entries[i] with { CompletedAt = DateTime.UtcNow, StatusCode = 500, Error = error };
        }
    }

    public IReadOnlyList<OperationEntry> Recent(int take = 50)
    {
        lock (_lock) { return _entries.OrderByDescending(e => e.StartedAt).Take(take).ToList(); }
    }

    public IReadOnlyList<OperationEntry> Active()
    {
        lock (_lock) { return _active.Values.OrderBy(e => e.StartedAt).ToList(); }
    }

    private void Trim()
    {
        if (_entries.Count > Max) _entries.RemoveRange(0, _entries.Count - Max);
    }
}
