using Microsoft.Data.Sqlite;
using AiLocalVoiceServer.Models;

namespace AiLocalVoiceServer.Services;

public class VoiceboxStore : IVoiceboxStore, IDisposable
{
    private readonly ILogger<VoiceboxStore> _logger;
    private readonly string _connectionString;
    private readonly bool _inMemory;
    private readonly SemaphoreSlim _initLock = new(1, 1);
    private SqliteConnection? _masterConnection;
    private volatile bool _initialized;

    public VoiceboxStore(ILogger<VoiceboxStore> logger, IConfiguration config)
    {
        _logger = logger;
        var dbPath = config["Database:Path"] ?? "./voicebox.db";
        var b = new SqliteConnectionStringBuilder { Mode = SqliteOpenMode.ReadWriteCreate };
        if (dbPath == ":memory:")
        {
            // Unique per-instance named shared in-memory DB so parallel test fixtures never collide.
            b.DataSource = $"vb_{Guid.NewGuid():N}";
            b.Mode = SqliteOpenMode.Memory;
            b.Cache = SqliteCacheMode.Shared;
            _inMemory = true;
        }
        else if (dbPath.StartsWith("file:"))
        {
            b.DataSource = dbPath;
        }
        else
        {
            b.DataSource = Path.GetFullPath(dbPath);
        }
        _connectionString = b.ToString();
    }

    private async Task<SqliteConnection> OpenAsync(CancellationToken ct)
    {
        if (_inMemory)
        {
            if (_masterConnection == null)
            {
                _masterConnection = new SqliteConnection(_connectionString);
                await _masterConnection.OpenAsync(ct);
            }
            return _masterConnection;
        }
        var c = new SqliteConnection(_connectionString);
        await c.OpenAsync(ct);
        return c;
    }

    private async Task ReleaseConnectionAsync(SqliteConnection conn)
    {
        if (!_inMemory)
        {
            await conn.DisposeAsync();
        }
    }

    private async Task EnsureInitAsync()
    {
        if (_initialized) return;
        await _initLock.WaitAsync();
        try
        {
            if (_initialized) return;
            var conn = await OpenAsync(CancellationToken.None);
            try
            {
                using var cmd = conn.CreateCommand();
                cmd.CommandText = @"
                    CREATE TABLE IF NOT EXISTS profiles (
                        id INTEGER PRIMARY KEY,
                        name TEXT NOT NULL,
                        voice_file TEXT NOT NULL,
                        language TEXT DEFAULT 'en',
                        provider TEXT DEFAULT 'kokoro',
                        created_at TEXT DEFAULT CURRENT_TIMESTAMP
                    );
                    CREATE TABLE IF NOT EXISTS generations (
                        id INTEGER PRIMARY KEY,
                        text TEXT NOT NULL,
                        profile_id TEXT NOT NULL,
                        audio_base64 TEXT NOT NULL,
                        duration_ms INTEGER DEFAULT 0,
                        created_at TEXT DEFAULT CURRENT_TIMESTAMP
                    );
                ";
                await cmd.ExecuteNonQueryAsync();
                _initialized = true;
            }
            finally
            {
                await ReleaseConnectionAsync(conn);
            }
        }
        finally
        {
            _initLock.Release();
        }
    }

    public async Task InitializeAsync(CancellationToken ct = default)
    {
        await EnsureInitAsync();
    }

    public async Task<VoiceboxProfile?> GetProfileAsync(string id, CancellationToken ct = default)
    {
        await EnsureInitAsync();
        var conn = await OpenAsync(ct);
        try
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT id, name, voice_file, language, provider FROM profiles WHERE id = @id";
            cmd.Parameters.AddWithValue("@id", id);
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            if (await reader.ReadAsync(ct))
            {
                return new VoiceboxProfile
                {
                    Id = reader.GetInt32(0),
                    Name = reader.GetString(1),
                    VoiceFile = reader.GetString(2),
                    Language = reader.GetString(3),
                    Provider = reader.GetString(4)
                };
            }
            return null;
        }
        finally
        {
            await ReleaseConnectionAsync(conn);
        }
    }

    public async Task<List<VoiceboxProfile>> ListProfilesAsync(CancellationToken ct = default)
    {
        await EnsureInitAsync();
        var conn = await OpenAsync(ct);
        try
        {
            var list = new List<VoiceboxProfile>();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT id, name, voice_file, language, provider FROM profiles ORDER BY id";
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                list.Add(new VoiceboxProfile
                {
                    Id = reader.GetInt32(0),
                    Name = reader.GetString(1),
                    VoiceFile = reader.GetString(2),
                    Language = reader.GetString(3),
                    Provider = reader.GetString(4)
                });
            }
            return list;
        }
        finally
        {
            await ReleaseConnectionAsync(conn);
        }
    }

    public async Task<VoiceboxProfile> SaveProfileAsync(VoiceboxProfile profile, CancellationToken ct = default)
    {
        await EnsureInitAsync();
        var conn = await OpenAsync(ct);
        try
        {
            using var cmd = conn.CreateCommand();
            if (profile.Id > 0)
            {
                cmd.CommandText = @"
                    UPDATE profiles SET name=@name, voice_file=@vf, language=@lang, provider=@prov WHERE id=@id";
                cmd.Parameters.AddWithValue("@id", profile.Id);
            }
            else
            {
                cmd.CommandText = @"
                    INSERT INTO profiles (name, voice_file, language, provider)
                    VALUES (@name, @vf, @lang, @prov);
                    SELECT last_insert_rowid();";
            }
            cmd.Parameters.AddWithValue("@name", profile.Name);
            cmd.Parameters.AddWithValue("@vf", profile.VoiceFile);
            cmd.Parameters.AddWithValue("@lang", profile.Language);
            cmd.Parameters.AddWithValue("@prov", profile.Provider);

            if (profile.Id == 0)
            {
                await using var reader = await cmd.ExecuteReaderAsync(ct);
                if (await reader.ReadAsync(ct))
                {
                    profile.Id = reader.GetInt32(0);
                }
            }
            else
            {
                await cmd.ExecuteNonQueryAsync(ct);
            }
            return profile;
        }
        finally
        {
            await ReleaseConnectionAsync(conn);
        }
    }

    public async Task<GenerateResponse> SaveGenerationAsync(GenerateResponse resp, string text, string profileId, CancellationToken ct = default)
    {
        await EnsureInitAsync();
        var conn = await OpenAsync(ct);
        try
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = @"
                INSERT INTO generations (text, profile_id, audio_base64, duration_ms)
                VALUES (@text, @pid, @audio, @dur);";
            cmd.Parameters.AddWithValue("@text", text);
            cmd.Parameters.AddWithValue("@pid", profileId);
            cmd.Parameters.AddWithValue("@audio", resp.AudioBase64);
            cmd.Parameters.AddWithValue("@dur", resp.DurationMs);
            await cmd.ExecuteNonQueryAsync(ct);
            return resp;
        }
        finally
        {
            await ReleaseConnectionAsync(conn);
        }
    }

    public async Task<List<GenerationRecord>> GetHistoryAsync(int limit = 50, CancellationToken ct = default)
    {
        await EnsureInitAsync();
        var conn = await OpenAsync(ct);
        try
        {
            var list = new List<GenerationRecord>();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT id, text, profile_id, audio_base64, duration_ms, created_at FROM generations ORDER BY id DESC LIMIT @limit";
            cmd.Parameters.AddWithValue("@limit", limit);
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                list.Add(new GenerationRecord
                {
                    Id = reader.GetInt32(0),
                    Text = reader.GetString(1),
                    ProfileId = reader.GetString(2),
                    AudioBase64 = reader.GetString(3),
                    DurationMs = reader.GetInt32(4),
                    CreatedAt = DateTime.Parse(reader.GetString(5))
                });
            }
            return list;
        }
        finally
        {
            await ReleaseConnectionAsync(conn);
        }
    }

    public void Dispose()
    {
        _masterConnection?.Dispose();
        _initLock.Dispose();
    }
}
