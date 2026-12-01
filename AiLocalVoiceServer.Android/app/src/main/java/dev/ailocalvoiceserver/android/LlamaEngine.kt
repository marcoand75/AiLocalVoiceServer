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

    /**
     * What the native core really did. The GPU is a runtime plugin: the `.so` can be
     * bundled and still unusable (no Vulkan driver, model too big, driver error on the
     * first decode), so the state is read back from the native core after the load.
     */
    @Serializable
    data class BackendInfo(
        val hasGpu: Boolean = false,
        val gpuName: String = "",
        val gpuDesc: String = "",
        val ngl: Int = 0,
        val ctx: Int = 0,
        val threads: Int = 0,
        val cfg: String = "",
        val fallback: Boolean = false,
        val reason: String = "",
        val devices: String = "",
    ) {
        /** "Vulkan (Adreno (TM) 740)" when the GPU is really running, "CPU" otherwise. */
        val label: String
            get() = if (ngl > 0) {
                val name = if (gpuName.isBlank()) "GPU" else gpuName
                if (gpuDesc.isBlank()) name else "$name ($gpuDesc)"
            } else "CPU"

        /** Why the GPU was dropped, empty when it is in use. */
        val note: String
            get() = when {
                !fallback -> ""
                reason.isBlank() -> "GPU non disponibile: uso la CPU"
                else -> "GPU non disponibile ($reason): uso la CPU"
            }
    }

    @Volatile
    var loaded: Boolean = false
        private set

    @Volatile
    var lastError: String? = null
        private set

    @Volatile
    private var available = false

    // What is bundled in the APK ("GPU · Vulkan" when libggml-vulkan.so is there).
    @Volatile
    private var bundledBackend = "CPU"

    fun setBackend(value: String) { bundledBackend = value }

    /** The backend really in use, filled by the native core after the load. */
    @Volatile
    var backendInfo: BackendInfo = BackendInfo()
        private set

    /** A note about the fallback, shown in the dashboard. */
    @Volatile
    var backendNote: String = ""
        private set

    /** Offloaded layers actually in use; 0 means the model runs on the CPU. */
    @Volatile
    var gpuLayers: Int = 0

    /** The GPU actually doing the work, or CPU when nothing is offloaded. */
    fun backendLabel(): String = if (loaded) backendInfo.label else bundledBackend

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
    var contextSize: Int = 8192

    /** Applies the env overrides. Call before reading [contextSize]. */
    fun prepare() { tuneVulkanEnv() }

    external fun nativeLoad(modelPath: String, mmprojPath: String, gpuLayers: Int, threads: Int, contextSize: Int, libDir: String): String
    external fun nativeFree()
    external fun nativeTranscribe(pcm16Base64: String, language: String?): String
    external fun nativeLastStats(): String
    external fun nativeChat(messagesJson: String, maxTokens: Int, temperature: Float): String
    external fun nativeSpeak(text: String, voice: String, lang: String): String
    external fun nativeVoices(): String
    external fun nativeBackendInfo(): String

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
                if (t.substringBefore('=').trim() == "AILOCAL_CTX") {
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

    /**
     * Reads the backend state from the native core ("gpu=1;gpu_name=Vulkan;...").
     * The UI shows what is really running, not what was requested.
     */
    private fun refreshBackendInfo() {
        val raw = runCatching { nativeBackendInfo() }.getOrNull() ?: return
        val map = raw.split(';').mapNotNull {
            val i = it.indexOf('=')
            if (i <= 0) null else it.substring(0, i) to it.substring(i + 1)
        }.toMap()
        val info = BackendInfo(
            hasGpu = map["gpu"] == "1",
            gpuName = map["gpu_name"].orEmpty(),
            gpuDesc = map["gpu_desc"].orEmpty(),
            ngl = map["ngl"]?.toIntOrNull() ?: 0,
            ctx = map["ctx"]?.toIntOrNull() ?: 0,
            threads = map["threads"]?.toIntOrNull() ?: 0,
            cfg = map["cfg"].orEmpty(),
            fallback = map["fallback"] == "1",
            reason = map["reason"].orEmpty(),
            devices = map["devices"].orEmpty(),
        )
        backendInfo = info
        backendNote = info.note
        gpuLayers = info.ngl
        Log.i(TAG, "backend: ${info.label} ngl=${info.ngl} cfg=${info.cfg} devices=${info.devices}")
        if (info.fallback) {
            Log.w(TAG, info.note)
            LogFile.append("engine", info.note)
        }
    }

    fun load(modelPath: String, mmprojPath: String, gpuLayers: Int, threads: Int, contextSize: Int): Boolean {
        if (!ensureLibrary()) return false
        loaded = try {
            val result = nativeLoad(modelPath, mmprojPath, gpuLayers, threads, contextSize, nativeLibDir ?: "")
            if (result.equals("ok", ignoreCase = true)) {
                lastError = null
                refreshBackendInfo()
                true
            } else if (gpuLayers > 0 && !backendInfo.fallback) {
                // The native core falls back to the CPU by itself; this is the safety
                // net for a native library built before that fallback existed.
                Log.w(TAG, "GPU load failed ($result), retrying on the CPU")
                try { nativeFree() } catch (_: Throwable) { }
                val cpu = nativeLoad(modelPath, mmprojPath, 0, threads, contextSize, nativeLibDir ?: "")
                if (cpu.equals("ok", ignoreCase = true)) {
                    refreshBackendInfo()
                    backendNote = "GPU non disponibile ($result): uso la CPU"
                    lastError = null
                    true
                } else {
                    lastError = cpu
                    Log.e(TAG, "load failed: $cpu")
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

    /** Tokens of the prompt of the last turn, counted by the native tokenizer. */
    @Volatile
    var lastPromptTokens: Int = 0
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
        lastPromptTokens = stats.getOrNull(2)?.toIntOrNull() ?: 0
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