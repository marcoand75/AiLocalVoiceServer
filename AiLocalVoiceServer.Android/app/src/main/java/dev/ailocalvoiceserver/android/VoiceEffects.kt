package dev.ailocalvoiceserver.android

import java.nio.ByteBuffer
import java.nio.ByteOrder
import kotlin.math.PI
import kotlin.math.abs
import kotlin.math.cos
import kotlin.math.pow
import kotlin.math.sin
import kotlin.math.sqrt

/**
 * Pure-Kotlin post-processing audio effects & speed scaling for 24 kHz mono 16-bit PCM WAV,
 * mirroring desktop VoiceEffects.cs without requiring ffmpeg on Android.
 *
 * Supported effects: "none", "deep", "radio", "robotic", "echo".
 */
object VoiceEffects {
    val VALID_EFFECTS = listOf("none", "deep", "radio", "robotic", "echo")

    fun normalize(effect: String?): String {
        val e = (effect ?: "none").trim().lowercase()
        return when (e) {
            "deep", "radio", "robotic", "echo" -> e
            else -> "none"
        }
    }

    fun apply(wavBytes: ByteArray, effect: String?, speed: Float = 1.0f): ByteArray {
        val fx = normalize(effect)
        val spd = speed.coerceIn(0.5f, 2.0f)
        if (fx == "none" && abs(spd - 1.0f) < 0.02f) return wavBytes
        if (wavBytes.size <= 44) return wavBytes

        val sr = readSampleRate(wavBytes)
        val samples = decodePcm16(wavBytes)
        if (samples.isEmpty()) return wavBytes

        var buf = samples
        when (fx) {
            "deep" -> {
                // -3 semitones pitch shift (WSOLA-lite via resample + simple tempo stretch),
                // 6 kHz lowpass, gentle compressor.
                val ratio = 2.0.pow(-3.0 / 12.0).toFloat()
                buf = resample(buf, (buf.size / ratio).toInt().coerceAtLeast(1))
                buf = lowpass(buf, sr, 6000f)
                buf = compress(buf, thresholdDb = -18f, ratio = 3f)
            }
            "radio" -> {
                // Bandpass 300..3500 Hz + heavy compression + +6 dB makeup gain.
                buf = highpass(buf, sr, 300f)
                buf = lowpass(buf, sr, 3500f)
                buf = compress(buf, thresholdDb = -15f, ratio = 6f)
                val gain = 10.0.pow(6.0 / 20.0).toFloat()
                for (i in buf.indices) buf[i] = (buf[i] * gain).coerceIn(-0.98f, 0.98f)
            }
            "robotic" -> {
                // Modulated chorus / metallic ring effect matching desktop robotic preset.
                val out = FloatArray(buf.size)
                val baseDelay = (sr * 0.007f).toInt().coerceAtLeast(1)
                val depth = (sr * 0.002f).toInt().coerceAtLeast(1)
                for (i in buf.indices) {
                    val lfo = sin(2.0 * PI * 3.5 * i / sr).toFloat()
                    val delay = (baseDelay + (depth * lfo).toInt()).coerceIn(1, buf.size - 1)
                    val delayed = if (i >= delay) buf[i - delay] else 0f
                    val ring = 0.7f + 0.3f * sin(2.0 * PI * 55.0 * i / sr).toFloat()
                    out[i] = (buf[i] * 0.55f * ring + delayed * 0.45f).coerceIn(-0.98f, 0.98f)
                }
                buf = out
            }
            "echo" -> {
                // Multi-tap reverb + 250 ms delay tail.
                val extra = (sr * 0.45f).toInt()
                val out = FloatArray(buf.size + extra)
                System.arraycopy(buf, 0, out, 0, buf.size)
                val taps = arrayOf(
                    (sr * 0.040f).toInt() to 0.32f,
                    (sr * 0.080f).toInt() to 0.22f,
                    (sr * 0.250f).toInt() to 0.28f,
                )
                for (i in out.indices) {
                    var sum = out[i]
                    for ((d, g) in taps) {
                        if (i >= d) sum += out[i - d] * g
                    }
                    out[i] = sum.coerceIn(-0.98f, 0.98f)
                }
                buf = out
            }
        }

        if (abs(spd - 1.0f) >= 0.02f) {
            // Pitch-preserving overlap-add time stretch (WSOLA-lite).
            buf = timeStretch(buf, sr, spd)
        }

        return encodePcm16Wav(buf, sr)
    }

    private fun readSampleRate(wav: ByteArray): Int {
        if (wav.size < 28) return 24000
        return ByteBuffer.wrap(wav, 24, 4).order(ByteOrder.LITTLE_ENDIAN).int.coerceIn(8000, 48000)
    }

    private fun decodePcm16(wav: ByteArray): FloatArray {
        val pcmLen = wav.size - 44
        val n = pcmLen / 2
        val bb = ByteBuffer.wrap(wav, 44, n * 2).order(ByteOrder.LITTLE_ENDIAN)
        return FloatArray(n) { bb.short.toFloat() / 32768f }
    }

    private fun encodePcm16Wav(samples: FloatArray, sampleRate: Int): ByteArray {
        val pcm = ByteArray(samples.size * 2)
        val bb = ByteBuffer.wrap(pcm).order(ByteOrder.LITTLE_ENDIAN)
        for (x in samples) {
            bb.putShort((x.coerceIn(-1f, 1f) * 32767f).toInt().toShort())
        }
        return Wav.wrap(pcm, sampleRate, 1, 16)
    }

    private fun lowpass(input: FloatArray, sr: Int, cutoffHz: Float): FloatArray {
        val rc = 1.0f / (2.0f * PI.toFloat() * cutoffHz)
        val dt = 1.0f / sr
        val alpha = dt / (rc + dt)
        val out = FloatArray(input.size)
        var y = 0f
        for (i in input.indices) {
            y += alpha * (input[i] - y)
            out[i] = y
        }
        return out
    }

    private fun highpass(input: FloatArray, sr: Int, cutoffHz: Float): FloatArray {
        val rc = 1.0f / (2.0f * PI.toFloat() * cutoffHz)
        val dt = 1.0f / sr
        val alpha = rc / (rc + dt)
        val out = FloatArray(input.size)
        var y = 0f
        var prevX = 0f
        for (i in input.indices) {
            y = alpha * (y + input[i] - prevX)
            prevX = input[i]
            out[i] = y
        }
        return out
    }

    private fun compress(input: FloatArray, thresholdDb: Float, ratio: Float): FloatArray {
        val thr = 10.0.pow(thresholdDb / 20.0).toFloat()
        val out = FloatArray(input.size)
        var env = 0f
        for (i in input.indices) {
            val a = abs(input[i])
            env = if (a > env) env * 0.9f + a * 0.1f else env * 0.998f + a * 0.002f
            val gain = if (env > thr && env > 1e-6f) {
                val target = thr + (env - thr) / ratio
                target / env
            } else 1f
            out[i] = (input[i] * gain).coerceIn(-0.98f, 0.98f)
        }
        return out
    }

    private fun resample(input: FloatArray, outLen: Int): FloatArray {
        if (input.size < 2 || outLen <= 1) return input
        val ratio = (input.size - 1).toDouble() / (outLen - 1)
        return FloatArray(outLen) { i ->
            val p = i * ratio
            val idx = p.toInt().coerceIn(0, input.size - 1)
            val next = (idx + 1).coerceAtMost(input.size - 1)
            val f = (p - idx).toFloat()
            input[idx] * (1f - f) + input[next] * f
        }
    }

    /** Pitch-preserving Hann overlap-add time stretch (speed > 1.0 = faster, < 1.0 = slower). */
    private fun timeStretch(input: FloatArray, sr: Int, speed: Float): FloatArray {
        val win = (sr * 0.032f).toInt().coerceIn(256, 2048)
        val hopOut = win / 2
        val hopIn = (hopOut * speed).toInt().coerceAtLeast(1)
        if (input.size <= win) return input
        val estOut = ((input.size - win) / hopIn + 2) * hopOut + win
        val out = FloatArray(estOut)
        val norm = FloatArray(estOut)
        val window = FloatArray(win) { i -> (0.5 * (1.0 - cos(2.0 * PI * i / (win - 1)))).toFloat() }
        var inPos = 0
        var outPos = 0
        while (inPos + win <= input.size && outPos + win <= estOut) {
            for (i in 0 until win) {
                val w = window[i]
                out[outPos + i] += input[inPos + i] * w
                norm[outPos + i] += w
            }
            inPos += hopIn
            outPos += hopOut
        }
        val finalLen = (outPos + hopOut).coerceAtMost(estOut)
        return FloatArray(finalLen) { i ->
            if (norm[i] > 1e-4f) (out[i] / norm[i]).coerceIn(-0.98f, 0.98f) else 0f
        }
    }
}
