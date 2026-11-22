using System.Reflection;
using System.Text;
using AiLocalVoiceServer.Services;
using Xunit;

namespace AiLocalVoiceServer.Tests;

/// <summary>
/// The LFM3 engines drift on long texts: the text is spoken in chunks that are then joined.
/// These tests cover the splitter and the WAV join without loading any model.
/// </summary>
public class TtsChunkingTests
{
    private static MethodInfo SplitMethod => typeof(TextToSpeechService)
        .GetMethod("SplitForSpeech", BindingFlags.NonPublic | BindingFlags.Static)
        ?? throw new InvalidOperationException("SplitForSpeech not found");

    private static MethodInfo ConcatMethod => typeof(TextToSpeechService)
        .GetMethod("ConcatenateWav", BindingFlags.NonPublic | BindingFlags.Static)
        ?? throw new InvalidOperationException("ConcatenateWav not found");

    private static List<string> Split(string text, int maxChars)
        => (List<string>)SplitMethod.Invoke(null, new object[] { text, maxChars })!;

    [Fact]
    public void A_short_text_is_a_single_chunk()
    {
        var chunks = Split("Ciao, come stai?", 200);
        Assert.Single(chunks);
        Assert.Equal("Ciao, come stai?", chunks[0]);
    }

    [Fact]
    public void A_long_text_is_split_at_sentence_boundaries()
    {
        var sentence = "Questa è una frase di prova che serve a riempire il limite.";
        var text = string.Join(" ", Enumerable.Repeat(sentence, 12));

        var chunks = Split(text, 200);

        Assert.True(chunks.Count > 1, "the text must be split");
        Assert.All(chunks, c => Assert.True(c.Length <= 200, $"chunk too long: {c.Length}"));
        // No word is lost: every sentence appears at least once.
        foreach (var piece in text.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            Assert.Contains(piece, string.Join(" ", chunks));
    }

    [Fact]
    public void A_single_very_long_word_is_hard_cut()
    {
        var word = new string('a', 500);
        var chunks = Split(word, 200);
        Assert.True(chunks.Count >= 3);
        Assert.All(chunks, c => Assert.True(c.Length <= 200));
    }

    [Fact]
    public void Concatenating_two_wavs_keeps_the_rate_and_adds_the_gap()
    {
        const int rate = 24000;
        const int gapMs = 120;

        var a = Wav(rate, 1000);   // 1000 samples = 2000 bytes
        var b = Wav(rate, 500);    // 500 samples = 1000 bytes

        var joined = (byte[])ConcatMethod.Invoke(null, new object[] { new[] { a, b }, gapMs })!;

        Assert.Equal("RIFF", Encoding.ASCII.GetString(joined, 0, 4));
        Assert.Equal("WAVE", Encoding.ASCII.GetString(joined, 8, 4));
        Assert.Equal(rate, BitConverter.ToInt32(joined, 24));

        var dataLength = BitConverter.ToInt32(joined, 40);
        var gapBytes = (int)(rate * gapMs / 1000) * 2;
        Assert.Equal(2000 + 1000 + gapBytes, dataLength);
        Assert.Equal(44 + dataLength, joined.Length);
    }

    [Fact]
    public void A_single_wav_is_returned_unchanged()
    {
        var a = Wav(24000, 300);
        var joined = (byte[])ConcatMethod.Invoke(null, new object[] { new[] { a }, 120 })!;
        Assert.Same(a, joined);
    }

    /// <summary>A minimal 44-byte PCM WAV header followed by silence.</summary>
    private static byte[] Wav(int sampleRate, int samples)
    {
        var data = new byte[samples * 2];
        var wav = new byte[44 + data.Length];
        Encoding.ASCII.GetBytes("RIFF").CopyTo(wav, 0);
        BitConverter.GetBytes(36 + data.Length).CopyTo(wav, 4);
        Encoding.ASCII.GetBytes("WAVE").CopyTo(wav, 8);
        Encoding.ASCII.GetBytes("fmt ").CopyTo(wav, 12);
        BitConverter.GetBytes(16).CopyTo(wav, 16);
        BitConverter.GetBytes((short)1).CopyTo(wav, 20);
        BitConverter.GetBytes((short)1).CopyTo(wav, 22);
        BitConverter.GetBytes(sampleRate).CopyTo(wav, 24);
        BitConverter.GetBytes(sampleRate * 2).CopyTo(wav, 28);
        BitConverter.GetBytes((short)2).CopyTo(wav, 32);
        BitConverter.GetBytes((short)16).CopyTo(wav, 34);
        Encoding.ASCII.GetBytes("data").CopyTo(wav, 36);
        BitConverter.GetBytes(data.Length).CopyTo(wav, 40);
        Array.Copy(data, 0, wav, 44, data.Length);
        return wav;
    }
}