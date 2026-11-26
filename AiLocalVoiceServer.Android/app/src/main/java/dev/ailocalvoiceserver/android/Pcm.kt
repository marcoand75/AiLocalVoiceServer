package dev.ailocalvoiceserver.android

import java.nio.ByteBuffer
import java.nio.ByteOrder

/**
 * Minimal WAV reader: it returns the PCM16 samples of the `data` subchunk as mono
 * 16 kHz, the format the omni audio encoder expects.
 *
 * Only PCM 16-bit is supported (what the ESP32 and the recorder send). A 24 kHz file
 * is resampled with linear interpolation; the audio is mono by contract.
 */
object Pcm {

    fun wavToPcm16(wav: ByteArray): ByteArray {
        if (wav.size < 44) return wav

        var channels = 1
        var rate = 16000
        var bits = 16
        var dataOffset = -1
        var dataLength = 0

        var pos = 12
        while (pos + 8 <= wav.size) {
            val id = String(wav, pos, 4, Charsets.US_ASCII)
            val size = readInt32(wav, pos + 4)
            when (id) {
                "fmt " -> {
                    channels = readInt16(wav, pos + 10).toInt().coerceAtLeast(1)
                    rate = readInt32(wav, pos + 12)
                    bits = readInt16(wav, pos + 22).toInt()
                }
                "data" -> {
                    dataOffset = pos + 8
                    dataLength = size.coerceAtMost(wav.size - dataOffset)
                    break
                }
            }
            pos += 8 + size + (size % 2)
        }

        if (dataOffset < 0 || bits != 16) return wav

        val bytesPerSample = 2 * channels
        val samples = dataLength / bytesPerSample
        if (samples <= 0) return ByteArray(0)

        val mono = ShortArray(samples)
        var i = 0
        while (i < samples) {
            var sum = 0
            for (c in 0 until channels) {
                sum += readInt16(wav, dataOffset + (i * channels + c) * 2).toInt()
            }
            mono[i] = (sum / channels).toShort()
            i++
        }

        if (rate == 16000) return toLe(mono)

        // Linear resampling to 16 kHz.
        val outLength = (samples.toLong() * 16000 / rate).toInt().coerceAtLeast(1)
        val out = ShortArray(outLength)
        i = 0
        while (i < outLength) {
            val src = i.toDouble() * rate / 16000
            val i0 = src.toInt().coerceAtMost(samples - 1)
            val i1 = (i0 + 1).coerceAtMost(samples - 1)
            val frac = (src - i0).toFloat()
            out[i] = (mono[i0] * (1f - frac) + mono[i1] * frac).toInt().toShort()
            i++
        }
        return toLe(out)
    }

    private fun toLe(samples: ShortArray): ByteArray {
        val buffer = ByteBuffer.allocate(samples.size * 2).order(ByteOrder.LITTLE_ENDIAN)
        samples.forEach { buffer.putShort(it) }
        return buffer.array()
    }

    private fun readInt16(bytes: ByteArray, offset: Int): Short =
        ((bytes[offset].toInt() and 0xFF) or (bytes[offset + 1].toInt() shl 8)).toShort()

    private fun readInt32(bytes: ByteArray, offset: Int): Int {
        var value = 0
        for (i in 0 until 4) value = value or ((bytes[offset + i].toInt() and 0xFF) shl (8 * i))
        return value
    }
}

/** Builds a 44-byte PCM WAV header in front of raw samples. */
object Wav {
    fun wrap(pcm: ByteArray, sampleRate: Int, channels: Int, bits: Int): ByteArray {
        val bytesPerSample = bits / 8
        val byteRate = sampleRate * channels * bytesPerSample
        val dataLength = pcm.size

        val wav = ByteArray(44 + dataLength)
        fun ascii(offset: Int, s: String) = s.toByteArray(Charsets.US_ASCII).copyInto(wav, offset)
        fun i32(offset: Int, v: Int) {
            wav[offset] = (v and 0xFF).toByte()
            wav[offset + 1] = ((v shr 8) and 0xFF).toByte()
            wav[offset + 2] = ((v shr 16) and 0xFF).toByte()
            wav[offset + 3] = ((v shr 24) and 0xFF).toByte()
        }

        ascii(0, "RIFF")
        i32(4, 36 + dataLength)
        ascii(8, "WAVE")
        ascii(12, "fmt ")
        i32(16, 16)
        wav[20] = 1
        wav[22] = channels.toByte()
        i32(24, sampleRate)
        i32(28, byteRate)
        wav[32] = (channels * bytesPerSample).toByte()
        wav[34] = bits.toByte()
        ascii(36, "data")
        i32(40, dataLength)
        pcm.copyInto(wav, 44)
        return wav
    }
}