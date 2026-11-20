using System.Collections.Concurrent;
using AiLocalVoiceServer.Models;

namespace AiLocalVoiceServer.Services;

public class ChatSession
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public List<ChatMessage> Messages { get; } = new();
    public DateTime LastActivity { get; set; } = DateTime.UtcNow;
    public bool IsExpired(TimeSpan ttl) => DateTime.UtcNow - LastActivity > ttl;
}

public interface IChatSessionStore
{
    ChatSession GetOrCreate(string? id);
    void Touch(string id);
    void Remove(string id);
}

public class ChatSessionStore : IChatSessionStore
{
    private readonly ConcurrentDictionary<string, ChatSession> _sessions = new();
    private static readonly TimeSpan Ttl = TimeSpan.FromMinutes(2);

    public ChatSession GetOrCreate(string? id)
    {
        Cleanup();

        if (!string.IsNullOrEmpty(id))
        {
            if (_sessions.TryGetValue(id, out var existing) && !existing.IsExpired(Ttl))
            {
                existing.LastActivity = DateTime.UtcNow;
                return existing;
            }

            // The first time this id is seen: the session keeps it, so the next request
            // with the same chat_id finds it and the conversation goes on. (Creating a
            // session with a fresh GUID here lost the history on every single turn.)
            var known = new ChatSession { Id = id };
            _sessions[id] = known;
            return known;
        }

        var session = new ChatSession();
        _sessions[session.Id] = session;
        return session;
    }

    public void Touch(string id)
    {
        if (_sessions.TryGetValue(id, out var s)) s.LastActivity = DateTime.UtcNow;
    }

    public void Remove(string id) => _sessions.TryRemove(id, out _);

    private void Cleanup()
    {
        foreach (var kv in _sessions)
        {
            if (kv.Value.IsExpired(Ttl)) _sessions.TryRemove(kv.Key, out _);
        }
    }
}
