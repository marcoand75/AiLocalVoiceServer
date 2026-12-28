using AiLocalVoiceServer.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using NAudio.Wave;
using Xunit;

namespace AiLocalVoiceServer.Tests;

public class QwenVoiceStoreTests : IDisposable
{
    private readonly string _tempDir;
    private readonly QwenVoiceStore _store;

    public QwenVoiceStoreTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"ailocal-qwen-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);

        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Models:BasePath"] = _tempDir,
            })
            .Build();

        _store = new QwenVoiceStore(config, NullLogger<QwenVoiceStore>.Instance);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
                Directory.Delete(_tempDir, recursive: true);
        }
        catch { }
    }

    [Fact]
    public async Task Create_List_Get_Embedding_Update_Delete_RoundTrip()
    {
        using var wavStream = BuildSyntheticWav(sampleRate: 16000, seconds: 2.0, leadingSilenceSec: 0.3, trailingSilenceSec: 0.3);

        var created = await _store.CreateAsync(
            name: "Test Voice",
            language: "italian",
            referenceText: "Ciao mondo\r\nseconda riga",
            effect: "deep",
            audioStream: wavStream,
            originalFileName: "sample.wav");

        Assert.Equal("test-voice", created.Id);
        Assert.Equal("Test Voice", created.Name);
        Assert.Equal("it", created.Language);
        Assert.Equal("Ciao mondo seconda riga", created.ReferenceText);
        Assert.Equal("deep", created.Effect);
        Assert.True(created.AudioAvailable);
        Assert.False(created.Encoded);
        Assert.InRange(created.DurationSec, 1.5, 2.3);

        // Verify normalized reference.wav is mono 24 kHz 16-bit PCM.
        var refPath = _store.GetReferenceAudioPath(created.Id);
        Assert.NotNull(refPath);
        Assert.True(File.Exists(refPath));
        using (var reader = new WaveFileReader(refPath!))
        {
            Assert.Equal(24000, reader.WaveFormat.SampleRate);
            Assert.Equal(1, reader.WaveFormat.Channels);
            Assert.Equal(16, reader.WaveFormat.BitsPerSample);
        }

        // Lookup by id, clone:id, and name.
        Assert.Single(_store.List());
        Assert.Equal(created.Id, _store.Get(created.Id)?.Id);
        Assert.Equal(created.Id, _store.Get("clone:" + created.Id)?.Id);
        Assert.Equal(created.Id, _store.Get("test voice")?.Id);

        // Save and reload speaker embedding.
        var embedding = Enumerable.Range(0, 128).Select(i => (float)Math.Sin(i * 0.1)).ToArray();
        _store.SaveEmbedding(created.Id, embedding);

        var reloaded = _store.Get(created.Id);
        Assert.NotNull(reloaded);
        Assert.True(reloaded!.Encoded);
        Assert.Equal(128, reloaded.EmbeddingDim);
        Assert.NotNull(reloaded.EncodedAt);

        var loadedEmb = _store.LoadEmbedding(created.Id);
        Assert.NotNull(loadedEmb);
        Assert.Equal(embedding.Length, loadedEmb!.Length);
        for (int i = 0; i < embedding.Length; i++)
            Assert.Equal(embedding[i], loadedEmb[i]);

        // Save and reload ICL codec codes [1, T, 16].
        var codes = new long[1, 5, 16];
        for (int t = 0; t < 5; t++)
            for (int c = 0; c < 16; c++)
                codes[0, t, c] = t * 100L + c;
        _store.SaveAudioCodes(created.Id, codes);

        var reloadedWithCodes = _store.Get(created.Id);
        Assert.True(reloadedWithCodes!.IclEncoded);
        Assert.Equal(5, reloadedWithCodes.IclFrames);
        var loadedCodes = _store.LoadAudioCodes(created.Id);
        Assert.NotNull(loadedCodes);
        Assert.Equal(1, loadedCodes!.GetLength(0));
        Assert.Equal(5, loadedCodes.GetLength(1));
        Assert.Equal(16, loadedCodes.GetLength(2));
        Assert.Equal(415L, loadedCodes[0, 4, 15]);

        // Update metadata.
        var updated = _store.Update(created.Id, "Renamed Voice", "en", "Hello world", "auto");
        Assert.Equal("Renamed Voice", updated.Name);
        Assert.Equal("en", updated.Language);
        Assert.Equal("Hello world", updated.ReferenceText);
        Assert.Equal("none", updated.Effect);
        Assert.True(updated.Encoded);

        // Delete removes folder.
        Assert.True(_store.Delete(created.Id));
        Assert.Empty(_store.List());
        Assert.False(_store.Delete(created.Id));
    }

    [Fact]
    public void GetVoicesDir_DefaultsToBasePathTtsQwenVoices()
    {
        var expected = Path.Combine(_tempDir, "tts", "qwen", "voices");
        Assert.Equal(expected, _store.GetVoicesDir());
    }

    [Theory]
    [InlineData(null, "none")]
    [InlineData("", "none")]
    [InlineData("auto", "none")]
    [InlineData("off", "none")]
    [InlineData("DEEP", "deep")]
    [InlineData("radio", "radio")]
    [InlineData("robotic", "robotic")]
    [InlineData("echo", "echo")]
    [InlineData("unknown_fx", "none")]
    public void VoiceEffects_Normalize_ReturnsExpectedPreset(string? input, string expected)
    {
        Assert.Equal(expected, VoiceEffects.Normalize(input));
    }

    private static MemoryStream BuildSyntheticWav(int sampleRate, double seconds, double leadingSilenceSec, double trailingSilenceSec)
    {
        var ms = new MemoryStream();
        using (var writer = new WaveFileWriter(new NonClosingStream(ms), new WaveFormat(sampleRate, 16, 1)))
        {
            var lead = (int)(sampleRate * leadingSilenceSec);
            var tone = (int)(sampleRate * seconds);
            var trail = (int)(sampleRate * trailingSilenceSec);

            WriteSamples(writer, new short[lead]);

            var sine = new short[tone];
            for (int i = 0; i < tone; i++)
                sine[i] = (short)(Math.Sin(2 * Math.PI * 220 * i / sampleRate) * 12000);
            WriteSamples(writer, sine);

            WriteSamples(writer, new short[trail]);
        }
        ms.Position = 0;
        return ms;
    }

    private static void WriteSamples(WaveFileWriter writer, short[] samples)
    {
        var bytes = new byte[samples.Length * 2];
        Buffer.BlockCopy(samples, 0, bytes, 0, bytes.Length);
        writer.Write(bytes, 0, bytes.Length);
    }

    private sealed class NonClosingStream(Stream inner) : Stream
    {
        public override bool CanRead => inner.CanRead;
        public override bool CanSeek => inner.CanSeek;
        public override bool CanWrite => inner.CanWrite;
        public override long Length => inner.Length;
        public override long Position { get => inner.Position; set => inner.Position = value; }
        public override void Flush() => inner.Flush();
        public override int Read(byte[] buffer, int offset, int count) => inner.Read(buffer, offset, count);
        public override long Seek(long offset, SeekOrigin origin) => inner.Seek(offset, origin);
        public override void SetLength(long value) => inner.SetLength(value);
        public override void Write(byte[] buffer, int offset, int count) => inner.Write(buffer, offset, count);
    }
}
