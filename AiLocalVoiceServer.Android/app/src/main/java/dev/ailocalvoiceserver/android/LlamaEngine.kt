package dev.ailocalvoiceserver.android

import android.util.Base64
import android.util.Log
import kotlinx.serialization.Serializable
import kotlinx.serialization.encodeToString
import kotlinx.serialization.json.Json

/**
 * The omni engine: a single native core (llama.cpp + the LFM3-Omni projector) for
 * chat, speech recognition and speech synthesis. The library is `libailocal_llama.so`,
 * built from llama.cpp as described in README.md.
 *
 * Every native call returns a String so the JNI stays trivial:
 *  - load     -> "ok" or an error message
    /// - transcribe -> the transcript
 *  - chat     -> the answer
 *  - speak    -> a base64 WAV
 */
object LlamaEngine {
    private const val TAG = "LlamaEngine"

    /** Active providers, used as the engine tag of the log lines. */
    @Volatile
    var llmProvider: String = "omni"
    @Volatile
    var sttProvider: String = "omni"
    @Volatile
    var ttsProvider: String = "lfm3-omni"

    /** Optional KEY=VALUE overrides for the Vulkan env, pushed for experiments. */
    private const val ENV_FILE = "/data/local/tmp/ggml_vk.env"

    @Serializable
    data class Msg(val role: String, val content: String)

    @Volatile
    var loaded: Boolean = false
        private set

    @Volatile
    var lastError: String? = null
        private set

    @Volatile
    private var available = false

    // "CPU" or "GPU · Vulkan": set at startup from the bundled libraries.
    @Volatile
    private var backend = "CPU"

    fun setBackend(value: String) { backend = value }

    /** Offloaded layers actually in use; 0 means the model runs on the CPU. */
    @Volatile
    var gpuLayers: Int = 0

    /** The GPU actually doing the work, or CPU when nothing is offloaded. */
    fun backendLabel(): String = if (gpuLayers > 0) backend else "CPU"

    /** Writable dir for the compiled OpenCL kernels; set it from the Activity. */
    @Volatile
    var kernelCacheDir: String? = null

    /**
     * The app's native lib dir, where libggml-*.so live. GGML_BACKEND_DL dlopens
     * the backends from here; set it from the Activity before [load].
     */
    @Volatile
    var nativeLibDir: String? = null

    /** Context size; can be overridden with AILOCAL_CTX in [ENV_FILE]. */
    @Volatile
    var contextSize: Int = 16384

    /** Applies the env overrides. Call before reading [contextSize]. */
    fun prepare() { tuneVulkanEnv() }

    external fun nativeLoad(modelPath: String, mmprojPath: String, gpuLayers: Int, threads: Int, contextSize: Int, libDir: String): String
    external fun nativeFree()
    external fun nativeTranscribe(pcm16Base64: String, language: String?): String
    external fun nativeLastStats(): String
    external fun nativeChat(messagesJson: String, maxTokens: Int, temperature: Float): String
    external fun nativeSpeak(text: String, voice: String, lang: String): String
    external fun nativeVoices(): String

    /**
     * The Adreno Vulkan drivers advertise cooperative-matrix features they do not
     * implement correctly: llama.cpp then loads the model on the GPU but produces
     * garbled text. Turn the feature off before the native library reads its
     * environment (it samples these once, when the device is initialised).
     *
     * Extra KEY=VALUE lines can be dropped in [ENV_FILE] to experiment without a
     * rebuild; they override the defaults.
     */
    private fun tuneVulkanEnv() {
        val set = linkedMapOf(
            "GGML_VK_DISABLE_COOPMAT" to "1",
            "GGML_VK_DISABLE_COOPMAT2" to "1",
            "GGML_VK_DISABLE_COOPMAT_MAINTENANCE1" to "1",
            "GGML_VK_DISABLE_COOPMAT2_DECODE_VECTOR" to "1",
        )
        runCatching {
            val file = java.io.File(ENV_FILE)
            if (file.isFile) {
                for (raw in file.readLines()) {
                    val t = raw.trim()
                    if (t.isEmpty() || t.startsWith("#")) continue
                    val i = t.indexOf('=')
                    if (i > 0) set[t.substring(0, i).trim()] = t.substring(i + 1).trim()
                }
            }
        }
        for ((key, value) in set) {
            runCatching { android.system.Os.setenv(key, value, true) }
        }
        // Keep the compiled OpenCL kernels on disk: rebuilding them costs seconds
        // on every start otherwise.
        kernelCacheDir?.let { dir ->
            runCatching { android.system.Os.setenv("GGML_OPENCL_KERNEL_CACHE_DIR", dir, true) }
        }
        runCatching {
            java.io.File(ENV_FILE).takeIf { it.isFile }?.readLines()?.forEach { raw ->
                val t = raw.trim()
                if (t.startsWith("AILOCAL_CTX")) {
                    t.substringAfter('=', t).trim().toIntOrNull()?.let { contextSize = it }
                }
            }
        }
    }

    private fun ensureLibrary(): Boolean {
        if (available) return true
        tuneVulkanEnv()
        available = try {
            System.loadLibrary("ailocal_llama")
            true
        } catch (e: Throwable) {
            lastError = "Libreria nativa libailocal_llama.so non disponibile: ${e.message}"
            Log.w(TAG, lastError!!)
            false
        }
        return available
    }

    fun load(modelPath: String, mmprojPath: String, gpuLayers: Int, threads: Int, contextSize: Int): Boolean {
        if (!ensureLibrary()) return false
        loaded = try {
            val result = nativeLoad(modelPath, mmprojPath, gpuLayers, threads, contextSize, nativeLibDir ?: "")
            if (result.equals("ok", ignoreCase = true)) {
                lastError = null
                true
            } else if (gpuLayers > 0) {
                // The GPU could not be used (no Vulkan device, or the model does not fit):
                // fall back to the CPU instead of leaving the engine unusable.
        android.util.Log.w("LlamaEngine", "GPU load failed ($result), retrying on CPU")
        try { nativeFree() } catch (_: Throwable) { }
        val cpu = nativeLoad(modelPath, mmprojPath, 0, threads, contextSize, nativeLibDir ?: "")
        if (cpu.equals("ok", ignoreCase = true)) {
            setBackend("CPU · fallback")
            lastError = null
            true
        } else {
            lastError = cpu
            false
        }
            } else {
                lastError = result
                Log.e(TAG, "load failed: $result")
                false
            }
        } catch (e: Throwable) {
            lastError = "load failed: ${e.message}"
            Log.e(TAG, "load failed", e)
            false
        }
        return loaded
    }

    fun free() {
        if (!available) return
        try {
            nativeFree()
        } catch (_: Throwable) {
        }
        loaded = false
    }

    /** Speech to text: PCM16 mono 16 kHz -> the transcript. */
    fun transcribe(pcm16kMono: ByteArray, language: String?): String {
        if (!loaded) throw IllegalStateException("Il modello omni non è caricato")
        val t0 = System.currentTimeMillis()
        val result = nativeTranscribe(Base64.encodeToString(pcm16kMono, Base64.NO_WRAP), language)
        if (result.startsWith("not implemented")) {
            throw IllegalStateException("Il riconoscimento vocale non è ancora collegato (nativeTranscribe)")
        }
        LogFile.append(
            "stt/$sttProvider",
            "ASR: ${result.length} chars in ${System.currentTimeMillis() - t0} ms",
        )
        return stripThink(result)
    }

    // Statistics of the last turn, for the performance card.
    @Volatile
    var lastTokens: Int = 0
        private set

    @Volatile
    var lastMs: Long = 0L
        private set

    val lastTps: Double
        get() = if (lastMs > 0) lastTokens * 1000.0 / lastMs else 0.0

    /** Chat: the messages go to the model as they are (the omni template is applied). */
    fun chat(messages: List<Pair<String, String>>, maxTokens: Int, temperature: Float): String {
        if (!loaded) throw IllegalStateException("Il modello omni non è caricato")
        // The JNI parses "role\tcontent" lines: tabs and newlines are flattened.
        val encoded = messages.joinToString("\n") { (role, content) ->
            "$role\t${content.replace('\n', ' ').replace('\t', ' ')}"
        }
        val answer = stripThink(nativeChat(encoded, maxTokens, temperature))
        val stats = nativeLastStats().split(',')
        lastTokens = stats.getOrNull(0)?.toIntOrNull() ?: 0
        lastMs = stats.getOrNull(1)?.toLongOrNull() ?: 0L
        Log.d(TAG, "chat: ${answer.length} chars | $lastTokens tok in ${lastMs} ms (${String.format("%.1f", lastTps)} tok/s)")
        // The log page shows the timing of each step, not the whole answer.
        val preview = answer.take(80).replace('\n', ' ')
        LogFile.append(
            "llm/$llmProvider",
            "chat: $lastTokens tok in ${lastMs} ms (${String.format("%.1f", lastTps)} tok/s) | \"$preview\"",
        )
        return answer
    }

    /** The model may emit an empty think block: it is not part of the answer. */
    private fun stripThink(text: String): String =
        text.replace(Regex("<think>.*?</think>", setOf(RegexOption.IGNORE_CASE)), "").trim()

    /** Text to speech: the WAV (base64) is returned by the native core. */
    fun speak(text: String, voice: String, lang: String): ByteArray {
        if (!loaded) throw IllegalStateException("Il modello omni non è caricato")
        val t0 = System.currentTimeMillis()
        val base64 = nativeSpeak(text, voice, lang)
        if (base64.startsWith("not implemented")) {
            throw IllegalStateException("La sintesi vocale non è ancora collegata (nativeSpeak)")
        }
        LogFile.append(
            "tts/$ttsProvider",
            "tts: ${text.length} chars -> ${base64.length} b64 in ${System.currentTimeMillis() - t0} ms",
        )
        return Base64.decode(base64, Base64.DEFAULT)
    }

    fun voices(): List<String> {
        if (!available) return emptyList()
        return try {
            nativeVoices().split(',').map { it.trim() }.filter { it.isNotEmpty() }
        } catch (_: Throwable) {
            emptyList()
        }
    }
}