using System.Diagnostics;
using NAudio.Wave;
using AiLocalVoiceServer.Models;

namespace AiLocalVoiceServer.Services;

public class AudioConverterService : IAudioConverterService
{
    private readonly ILogger<AudioConverterService> _logger;

    public AudioConverterService(ILogger<AudioConverterService> logger)
    {
        _logger = logger;
    }

    public async Task<byte[]> ToPcm16kMonoAsync(Stream input, string? inputFileName = null, CancellationToken ct = default)
    {
        return await Task.Run(() => ConvertToPcm16kMono(input, inputFileName), ct);
    }

    public async Task<byte[]> ToPcm16kMonoAsync(string filePath, CancellationToken ct = default)
    {
        await using var fs = File.OpenRead(filePath);
        return await ToPcm16kMonoAsync(fs, filePath, ct);
    }

    private byte[] ConvertToPcm16kMono(Stream input, string? inputFileName)
    {
        var ext = !string.IsNullOrEmpty(inputFileName)
            ? Path.GetExtension(inputFileName).ToLowerInvariant()
            : ".wav";

        WaveStream? reader = null;
        try
        {
            reader = ext switch
            {
                ".wav" => new WaveFileReader(input),
                ".mp3" => new Mp3FileReader(input),
                ".ogg" => new WaveFileReader(input),
                ".m4a" or ".aac" => new WaveFileReader(input),
                ".flac" => new WaveFileReader(input),
                _ => new WaveFileReader(input)
            };

            var targetFormat = new WaveFormat(16000, 16, 1);

            if (reader.WaveFormat.SampleRate == 16000 && reader.WaveFormat.Channels == 1 && reader.WaveFormat.BitsPerSample == 16)
            {
                return ReadAllBytes(reader);
            }

            using var resampler = new MediaFoundationResampler(reader, targetFormat) { ResamplerQuality = 48 };
            using var ms = new MemoryStream();
            WaveFileWriter.WriteWavFileToStream(ms, resampler);
            return ms.ToArray();
        }
        finally
        {
            reader?.Dispose();
        }
    }

    private static byte[] ReadAllBytes(WaveStream reader)
    {
        var ms = new MemoryStream();
        reader.CopyTo(ms);
        return ms.ToArray();
    }

    public async Task<byte[]> WavFromPcmAsync(byte[] pcm, int sampleRate = 22050, int bitsPerSample = 16, int channels = 1)
    {
        return await Task.Run(() =>
        {
            var ms = new MemoryStream();
            var format = new WaveFormat(sampleRate, bitsPerSample, channels);
            using (var writer = new WaveFileWriter(ms, format))
            {
                writer.Write(pcm, 0, pcm.Length);
            }
            return ms.ToArray();
        });
    }

    public async Task<byte[]> ResampleAsync(byte[] input, int fromRate, int toRate, int channels)
    {
        return await Task.Run(() =>
        {
            var outFormat = new WaveFormat(toRate, 16, channels);
            using var msIn = new MemoryStream(input);
            using var reader = new WaveFileReader(msIn);
            using var resampler = new MediaFoundationResampler(reader, outFormat) { ResamplerQuality = 48 };
            using var msOut = new MemoryStream();
            WaveFileWriter.WriteWavFileToStream(msOut, resampler);
            return msOut.ToArray();
        });
    }

    public async Task<List<byte[]>> VadSplitAsync(byte[] pcm16kMono, int sampleRate = 16000)
    {
        return await Task.Run(() =>
        {
            var segments = new List<byte[]>();
            int frameMs = 30;
            int frameSize = sampleRate * frameMs / 1000 * 2;
            int silenceThreshold = 500;
            int minSilenceFrames = silenceThreshold / frameMs;
            int maxSegmentSec = 30;
            int maxSegmentSamples = maxSegmentSec * sampleRate * 2;

            var current = new List<byte>();
            int silenceFrames = 0;

            for (int i = 0; i + frameSize <= pcm16kMono.Length; i += frameSize)
            {
                long sumAbs = 0;
                int sampleCount = frameSize / 2;
                for (int j = 0; j < frameSize; j += 2)
                {
                    short sample = BitConverter.ToInt16(pcm16kMono, i + j);
                    sumAbs += sample == short.MinValue ? 32768 : Math.Abs(sample);
                }
                int rms = sampleCount > 0 ? (int)(sumAbs / sampleCount) : 0;

                if (rms < 128)
                {
                    silenceFrames++;
                }
                else
                {
                    if (silenceFrames >= minSilenceFrames && current.Count > 0)
                    {
                        segments.Add(current.ToArray());
                        current.Clear();
                    }
                    silenceFrames = 0;
                }

                for (int j = 0; j < frameSize; j++)
                {
                    current.Add(pcm16kMono[i + j]);
                }

                if (current.Count >= maxSegmentSamples)
                {
                    segments.Add(current.ToArray());
                    current.Clear();
                }
            }

            if (current.Count > 0)
            {
                segments.Add(current.ToArray());
            }

            return segments;
        });
    }
}