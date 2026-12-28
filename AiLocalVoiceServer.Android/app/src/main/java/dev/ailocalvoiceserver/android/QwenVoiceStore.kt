package dev.ailocalvoiceserver.android

import android.content.Context
import kotlinx.serialization.Serializable
import kotlinx.serialization.json.Json
import java.io.ByteArrayOutputStream
import java.io.File
import java.nio.ByteBuffer
import java.nio.ByteOrder
import java.time.Instant
import kotlin.math.abs

@Serializable
data class QwenCustomVoice(
    val id: String = "",
    val name: String = "",
    val language: String = "it",
    val referenceText: String = "",
    val effect: String = "none",
    val durationSec: Double = 0.0,
    val audioAvailable: Boolean = false,
    val encoded: Boolean = false,
    val embeddingDim: Int = 0,
    val iclEncoded: Boolean = false,
    val iclFrames: Int = 0,
    val createdAt: String = Instant.now().toString(),
    val encodedAt: String? = null,
)

@Serializable
data class QwenVoicesInfo(
    val referencesDir: String = "",
    val modelDir: String = "",
    val presets: List<String> = emptyList(),
    val cloned: List<TtsVoiceInfo> = emptyList(),
    val customVoices: List<QwenCustomVoice> = emptyList(),
    val cloneLoaded: Boolean = false,
    val baseAvailable: Boolean = false,
    val runtimeNote: String = "",
)

/**
 * Autonomous local storage for Qwen3-TTS cloned voices on Android.
 * Uses the exact same per-voice layout as desktop AiLocalVoiceServer:
 *   filesDir/qwen-voices/<id>/
 *     - profile.json
 *     - reference.wav   (normalized mono 24 kHz 16-bit PCM WAV, trimmed silence, max 20 s)
 *     - embedding.f32   (optional imported/pre-encoded ECAPA-TDNN float32 LE embedding)
 *     - codes.bin       (optional imported/pre-encoded [1, T, 16] ICL codec codes)
 */
object QwenVoiceStore {
    const val TARGET_SAMPLE_RATE = 24000
    private const val MAX_SECONDS = 20
    private const val SUBDIR = "qwen-voices"

    val PRESETS = listOf(
        "ryan", "serena", "vivian", "aiden", "eric", "dylan", "uncle_fu", "ono_anna", "sohee"
    )

    val PRESET_DIALECTS = mapOf(
        "eric" to "sichuan_dialect",
        "dylan" to "beijing_dialect",
    )

    fun isPresetVoice(name: String?): Boolean {
        val clean = (name ?: "").trim().lowercase()
        return clean in PRESETS
    }

    /**
     * Loads a built-in Qwen3-TTS preset speaker embedding (1024 float32 LE) extracted from
     * `elbruno/Qwen3-TTS-12Hz-0.6B-CustomVoice-ONNX` and bundled in `assets/qwen_presets/`.
     */
    fun loadPresetEmbedding(context: Context, name: String): FloatArray? {
        val clean = name.trim().lowercase()
        if (clean !in PRESETS) return null
        return runCatching {
            context.assets.open("qwen_presets/$clean.f32").use { stream ->
                val bytes = stream.readBytes()
                if (bytes.isEmpty() || bytes.size % 4 != 0) return null
                val floats = FloatArray(bytes.size / 4)
                ByteBuffer.wrap(bytes).order(ByteOrder.LITTLE_ENDIAN).asFloatBuffer().get(floats)
                floats
            }
        }.getOrNull()
    }

    private val json = Json {
        ignoreUnknownKeys = true
        encodeDefaults = true
        prettyPrint = true
    }

    private val lock = Any()

    fun voicesDir(context: Context): File = File(context.filesDir, SUBDIR).apply { mkdirs() }

    /** Looks for QwenTTS-Base-int4 in app storage or Download/LFM3. */
    fun findBaseInt4Dir(context: Context): File? {
        val candidates = listOfNotNull(
            context.getExternalFilesDir(null)?.let { File(it, "models/QwenTTS-Base-int4") },
            context.getExternalFilesDir(null)?.let { File(it, "models/tts/ElBruno/QwenTTS-Base-int4") },
            File("/sdcard/Download/LFM3/QwenTTS-Base-int4"),
            File("/sdcard/Download/QwenTTS-Base-int4"),
        )
        return candidates.firstOrNull { dir ->
            dir.isDirectory && File(dir, "talker_prefill.onnx").isFile && File(dir, "speaker_encoder.onnx").isFile
        }
    }

    fun getInfo(context: Context, mode: String = "presets"): QwenVoicesInfo {
        val dir = voicesDir(context)
        val baseDir = findBaseInt4Dir(context)
        val custom = list(context)
        return QwenVoicesInfo(
            referencesDir = dir.absolutePath,
            modelDir = baseDir?.absolutePath ?: "",
            presets = PRESETS,
            cloned = custom.map { TtsVoiceInfo(id = "clone:${it.id}", name = it.name, kind = "cloned") },
            customVoices = custom,
            cloneLoaded = QwenTtsEngine.loaded,
            baseAvailable = baseDir != null,
            runtimeNote = when {
                QwenTtsEngine.loaded -> "Qwen3-TTS INT4 attivo (CPU ONNX, KV-cache nativo zero-copy, 9 preset + voci clonate ICL)."
                baseDir != null -> "QwenTTS-Base-int4 pronto su disco (9 preset inclusi + voci clonate). Caricamento lazy alla prima sintesi."
                else -> "Copia la cartella QwenTTS-Base-int4 in Download/LFM3/ per attivare la sintesi Qwen3-TTS on-device."
            },
        )
    }

    fun list(context: Context): List<QwenCustomVoice> = synchronized(lock) {
        val root = voicesDir(context)
        if (!root.isDirectory) return emptyList()
        root.listFiles()
            ?.filter { it.isDirectory }
            ?.mapNotNull { readVoiceFromDir(it) }
            ?.sortedBy { it.name.lowercase() }
            ?: emptyList()
    }

    fun get(context: Context, idOrName: String?): QwenCustomVoice? {
        if (idOrName.isNullOrBlank()) return null
        val key = idOrName.trim().removePrefix("clone:").trim()
        return list(context).firstOrNull {
            it.id.equals(key, ignoreCase = true) || it.name.equals(key, ignoreCase = true)
        }
    }

    fun getReferenceAudioFile(context: Context, id: String): File? {
        val voice = get(context, id) ?: return null
        val f = File(File(voicesDir(context), voice.id), "reference.wav")
        return if (f.isFile) f else null
    }

    fun loadEmbedding(context: Context, id: String): FloatArray? {
        val voice = get(context, id) ?: return null
        val f = File(File(voicesDir(context), voice.id), "embedding.f32")
        if (!f.isFile || f.length() == 0L || f.length() % 4L != 0L) return null
        val bytes = f.readBytes()
        val floats = FloatArray(bytes.size / 4)
        ByteBuffer.wrap(bytes).order(ByteOrder.LITTLE_ENDIAN).asFloatBuffer().get(floats)
        return floats
    }

    /** Returns Pair(flattened [1, T, 16] codes, T frames) or null. */
    fun loadAudioCodes(context: Context, id: String): Pair<LongArray, Int>? {
        val voice = get(context, id) ?: return null
        val f = File(File(voicesDir(context), voice.id), "codes.bin")
        if (!f.isFile || f.length() < 12L) return null
        val bytes = f.readBytes()
        val bb = ByteBuffer.wrap(bytes).order(ByteOrder.LITTLE_ENDIAN)
        val d0 = bb.getInt(0)
        val d1 = bb.getInt(4)
        val d2 = bb.getInt(8)
        if (d0 <= 0 || d1 <= 0 || d2 != 16) return null
        val expected = 12L + d0.toLong() * d1.toLong() * d2.toLong() * 8L
        if (bytes.size.toLong() != expected) return null
        val longs = LongArray(d0 * d1 * d2)
        bb.position(12)
        bb.asLongBuffer().get(longs)
        return longs to d1
    }

    fun create(
        context: Context,
        name: String,
        language: String?,
        referenceText: String?,
        effect: String?,
        wavBytes: ByteArray,
        embeddingBytes: ByteArray? = null,
        codesBytes: ByteArray? = null,
    ): QwenCustomVoice = synchronized(lock) {
        val cleanName = name.trim()
        if (cleanName.isEmpty()) throw IllegalArgumentException("Il nome della voce è obbligatorio.")

        val root = voicesDir(context)
        val id = ensureUniqueId(root, slugify(cleanName))
        val dir = File(root, id).apply { mkdirs() }

        val (normWav, durationSec) = normalizeWavTo24kMono(wavBytes)
        File(dir, "reference.wav").writeBytes(normWav)

        if (embeddingBytes != null && embeddingBytes.isNotEmpty() && embeddingBytes.size % 4 == 0) {
            File(dir, "embedding.f32").writeBytes(embeddingBytes)
        }
        if (codesBytes != null && codesBytes.size >= 12) {
            File(dir, "codes.bin").writeBytes(codesBytes)
        }

        val profile = QwenCustomVoice(
            id = id,
            name = cleanName.take(80),
            language = normalizeLang(language),
            referenceText = (referenceText ?: "").replace("\r\n", " ").replace("\n", " ").trim(),
            effect = normalizeEffect(effect),
            durationSec = (Math.round(durationSec * 100.0) / 100.0),
            audioAvailable = true,
            createdAt = Instant.now().toString(),
        )
        writeProfile(dir, profile)
        readVoiceFromDir(dir) ?: profile
    }

    fun update(
        context: Context,
        id: String,
        name: String?,
        language: String?,
        referenceText: String?,
        effect: String?,
    ): QwenCustomVoice = synchronized(lock) {
        val voice = get(context, id) ?: throw NoSuchElementException("Voce '$id' non trovata.")
        val dir = File(voicesDir(context), voice.id)
        val updated = voice.copy(
            name = if (!name.isNullOrBlank()) name.trim().take(80) else voice.name,
            language = if (language != null) normalizeLang(language) else voice.language,
            referenceText = if (referenceText != null) referenceText.replace("\r\n", " ").replace("\n", " ").trim() else voice.referenceText,
            effect = if (effect != null) normalizeEffect(effect) else voice.effect,
        )
        writeProfile(dir, updated)
        readVoiceFromDir(dir) ?: updated
    }

    fun delete(context: Context, id: String): Boolean = synchronized(lock) {
        val voice = get(context, id) ?: return false
        val dir = File(voicesDir(context), voice.id)
        if (!dir.isDirectory) return false
        dir.deleteRecursively()
    }

    /** Imports a portable .zip pack exported from PC (or Android) preserving exact embedding.f32 and codes.bin. */
    fun importZip(context: Context, zipBytes: ByteArray, fallbackName: String = "Imported voice"): QwenCustomVoice =
        synchronized(lock) {
            var profileJson: String? = null
            var refTxt: String? = null
            var wavBytes: ByteArray? = null
            var embBytes: ByteArray? = null
            var codesBytes: ByteArray? = null

            java.util.zip.ZipInputStream(java.io.ByteArrayInputStream(zipBytes)).use { zis ->
                while (true) {
                    val entry = zis.nextEntry ?: break
                    if (!entry.isDirectory) {
                        val name = File(entry.name).name.lowercase()
                        val data = zis.readBytes()
                        when (name) {
                            "profile.json" -> profileJson = String(data, Charsets.UTF_8)
                            "reference.txt" -> refTxt = String(data, Charsets.UTF_8)
                            "reference.wav" -> wavBytes = data
                            "embedding.f32" -> embBytes = data
                            "codes.bin" -> codesBytes = data
                        }
                    }
                    zis.closeEntry()
                }
            }

            val wav = wavBytes ?: throw IllegalArgumentException("Lo ZIP deve contenere reference.wav.")
            val parsed = profileJson?.let {
                runCatching { json.decodeFromString<QwenCustomVoice>(it) }.getOrNull()
            }
            val voiceName = parsed?.name?.takeIf { it.isNotBlank() } ?: fallbackName
            val refText = parsed?.referenceText?.takeIf { it.isNotBlank() } ?: refTxt ?: ""

            val root = voicesDir(context)
            val preferred = parsed?.id?.takeIf { it.isNotBlank() }?.let { slugify(it) } ?: slugify(voiceName)
            val id = ensureUniqueId(root, preferred)
            val dir = File(root, id).apply { mkdirs() }

            // Preserve PC's already-normalized 24 kHz WAV directly when valid, otherwise normalize.
            val (normWav, durationSec) = runCatching { normalizeWavTo24kMono(wav) }
                .getOrElse { wav to (parsed?.durationSec ?: 0.0) }
            File(dir, "reference.wav").writeBytes(normWav)
            if (embBytes != null && embBytes!!.isNotEmpty() && embBytes!!.size % 4 == 0) {
                File(dir, "embedding.f32").writeBytes(embBytes!!)
            }
            if (codesBytes != null && codesBytes!!.size >= 12) {
                File(dir, "codes.bin").writeBytes(codesBytes!!)
            }
            File(dir, "reference.txt").writeText(refText, Charsets.UTF_8)

            val profile = QwenCustomVoice(
                id = id,
                name = voiceName.take(80),
                language = normalizeLang(parsed?.language),
                referenceText = refText.replace("\r\n", " ").replace("\n", " ").trim(),
                effect = normalizeEffect(parsed?.effect),
                durationSec = Math.round(durationSec * 100.0) / 100.0,
                audioAvailable = true,
                createdAt = parsed?.createdAt ?: Instant.now().toString(),
            )
            writeProfile(dir, profile)
            readVoiceFromDir(dir) ?: profile
        }

    /** Exports a voice as a portable .zip pack compatible with desktop /api/tts/qwen/voices/import. */
    fun exportZip(context: Context, id: String): ByteArray? = synchronized(lock) {
        val voice = get(context, id) ?: return null
        val dir = File(voicesDir(context), voice.id)
        if (!dir.isDirectory) return null
        val out = ByteArrayOutputStream()
        java.util.zip.ZipOutputStream(out).use { zos ->
            for (name in listOf("profile.json", "reference.wav", "embedding.f32", "codes.bin")) {
                val f = File(dir, name)
                if (!f.isFile) continue
                zos.putNextEntry(java.util.zip.ZipEntry(name))
                zos.write(f.readBytes())
                zos.closeEntry()
            }
            zos.putNextEntry(java.util.zip.ZipEntry("reference.txt"))
            zos.write(voice.referenceText.toByteArray(Charsets.UTF_8))
            zos.closeEntry()
        }
        out.toByteArray()
    }

    /**
     * Parses a PCM16 WAV (any sample rate, mono or stereo), converts to mono, resamples linearly
     * to 24 kHz, trims leading/trailing silence, limits to 20 s, gently peak-normalizes, and
     * returns a clean 24 kHz / 16-bit / mono WAV.
     */
    private fun normalizeWavTo24kMono(input: ByteArray): Pair<ByteArray, Double> {
        if (input.size < 44) throw IllegalArgumentException("File audio WAV non valido o troppo corto.")
        val buf = ByteBuffer.wrap(input).order(ByteOrder.LITTLE_ENDIAN)
        if (String(input, 0, 4, Charsets.US_ASCII) != "RIFF" ||
            String(input, 8, 4, Charsets.US_ASCII) != "WAVE"
        ) {
            throw IllegalArgumentException("Su Android sono supportati file WAV PCM 16-bit (usa anche il registratore integrato).")
        }

        var sampleRate = 24000
        var channels = 1
        var bitsPerSample = 16
        var audioFormat = 1
        var dataOffset = -1
        var dataLength = 0

        var pos = 12
        while (pos + 8 <= input.size) {
            val id = String(input, pos, 4, Charsets.US_ASCII)
            val size = buf.getInt(pos + 4)
            val next = pos + 8
            if (id == "fmt " && next + 16 <= input.size) {
                audioFormat = buf.getShort(next).toInt() and 0xFFFF
                channels = (buf.getShort(next + 2).toInt() and 0xFFFF).coerceAtLeast(1)
                sampleRate = buf.getInt(next + 4).coerceAtLeast(8000)
                bitsPerSample = buf.getShort(next + 14).toInt() and 0xFFFF
            } else if (id == "data") {
                dataOffset = next
                dataLength = size.coerceIn(0, input.size - next)
                break
            }
            pos = next + size + (size and 1)
        }

        if (dataOffset < 0 || dataLength <= 0 || audioFormat != 1 || bitsPerSample != 16) {
            throw IllegalArgumentException("Formato WAV non supportato: serve PCM 16-bit non compresso.")
        }

        val frameBytes = channels * 2
        val totalFrames = dataLength / frameBytes
        if (totalFrames < sampleRate / 2) {
            throw IllegalArgumentException("L'audio è troppo corto (serve almeno ~1 secondo di voce).")
        }

        val mono = FloatArray(totalFrames)
        for (i in 0 until totalFrames) {
            var sum = 0f
            val base = dataOffset + i * frameBytes
            for (c in 0 until channels) {
                val s = buf.getShort(base + c * 2).toFloat() / 32768f
                sum += s
            }
            mono[i] = (sum / channels).coerceIn(-1f, 1f)
        }

        val outCount = if (sampleRate == TARGET_SAMPLE_RATE) {
            mono.size
        } else {
            ((mono.size.toLong() * TARGET_SAMPLE_RATE) / sampleRate).toInt().coerceAtLeast(1)
        }
        val resampled = if (sampleRate == TARGET_SAMPLE_RATE) {
            mono
        } else {
            val ratio = (mono.size - 1).toDouble() / (outCount - 1).coerceAtLeast(1)
            FloatArray(outCount) { i ->
                val srcPos = i * ratio
                val idx = srcPos.toInt().coerceIn(0, mono.size - 1)
                val nextIdx = (idx + 1).coerceAtMost(mono.size - 1)
                val frac = (srcPos - idx).toFloat()
                mono[idx] * (1f - frac) + mono[nextIdx] * frac
            }
        }

        val threshold = 0.008f
        var start = 0
        while (start < resampled.size && abs(resampled[start]) < threshold) start++
        var end = resampled.size - 1
        while (end > start && abs(resampled[end]) < threshold) end--
        val maxSamples = TARGET_SAMPLE_RATE * MAX_SECONDS
        val trimmedLen = (end - start + 1).coerceAtMost(maxSamples)
        if (trimmedLen < TARGET_SAMPLE_RATE / 2) {
            throw IllegalArgumentException("L'audio contiene troppo poco parlato utile (minimo ~1 s).")
        }

        var peak = 0f
        for (i in 0 until trimmedLen) {
            val a = abs(resampled[start + i])
            if (a > peak) peak = a
        }
        val gain = if (peak > 0.001f && peak < 0.7f) minOf(4f, 0.89f / peak) else 1f

        val pcmOut = ByteArray(trimmedLen * 2)
        val outBuf = ByteBuffer.wrap(pcmOut).order(ByteOrder.LITTLE_ENDIAN)
        for (i in 0 until trimmedLen) {
            val v = (resampled[start + i] * gain).coerceIn(-1f, 1f)
            outBuf.putShort((v * 32767f).toInt().toShort())
        }

        val wav = Wav.wrap(pcmOut, TARGET_SAMPLE_RATE, 1, 16)
        return wav to (trimmedLen.toDouble() / TARGET_SAMPLE_RATE)
    }

    private fun readVoiceFromDir(dir: File): QwenCustomVoice? = runCatching {
        val profileFile = File(dir, "profile.json")
        if (!profileFile.isFile) return null
        val v = json.decodeFromString<QwenCustomVoice>(profileFile.readText())
        val refExists = File(dir, "reference.wav").isFile
        val embFile = File(dir, "embedding.f32")
        val embOk = embFile.isFile && embFile.length() > 0 && embFile.length() % 4L == 0L
        val embDim = if (embOk) (embFile.length() / 4L).toInt() else 0

        val codesFile = File(dir, "codes.bin")
        var iclOk = false
        var iclFrames = 0
        if (codesFile.isFile && codesFile.length() >= 12) {
            val hdr = ByteArray(12)
            codesFile.inputStream().use { it.read(hdr) }
            val bb = ByteBuffer.wrap(hdr).order(ByteOrder.LITTLE_ENDIAN)
            val d0 = bb.getInt(0)
            val d1 = bb.getInt(4)
            val d2 = bb.getInt(8)
            if (d0 > 0 && d1 > 0 && d2 > 0 &&
                codesFile.length() == 12L + d0.toLong() * d1.toLong() * d2.toLong() * 8L
            ) {
                iclOk = true
                iclFrames = d1
            }
        }
        v.copy(
            id = dir.name,
            audioAvailable = refExists,
            encoded = embOk,
            embeddingDim = embDim,
            iclEncoded = iclOk,
            iclFrames = iclFrames,
        )
    }.getOrNull()

    private fun writeProfile(dir: File, profile: QwenCustomVoice) {
        val target = File(dir, "profile.json")
        val tmp = File(dir, "profile.json.tmp")
        tmp.writeText(json.encodeToString(profile))
        tmp.renameTo(target)
    }

    private fun ensureUniqueId(root: File, base: String): String {
        if (!File(root, base).exists()) return base
        for (i in 2..999) {
            val cand = "$base-$i"
            if (!File(root, cand).exists()) return cand
        }
        return "$base-${System.currentTimeMillis() % 10000}"
    }

    private fun slugify(raw: String): String =
        raw.lowercase().replace(Regex("[^a-z0-9]+"), "-").trim('-').take(40).ifEmpty { "voice" }

    private fun normalizeLang(lang: String?): String {
        val clean = (lang ?: "it").trim().lowercase()
        return if (clean.length >= 2) clean.substring(0, 2) else "it"
    }

    private fun normalizeEffect(effect: String?): String {
        return when ((effect ?: "none").trim().lowercase()) {
            "deep", "radio", "robotic", "echo" -> effect!!.trim().lowercase()
            else -> "none"
        }
    }
}
