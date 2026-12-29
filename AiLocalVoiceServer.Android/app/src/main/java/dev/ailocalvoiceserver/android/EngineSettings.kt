package dev.ailocalvoiceserver.android

import kotlinx.serialization.Serializable

/**
 * Engine selection for Android (100% local on-device engines only — no remote failover):
 *
 *   LLM: "omni" (LFM3-Omni chat+STT+TTS) | "text" (GGUF text-only LLM via llama.cpp)
 *   STT: "omni" (LFM3-Omni on-device /v1/audio/transcriptions)
 *   TTS: "lfm3-omni" (LFM3-Omni on-device /tts) | "qwen" (Qwen3-TTS Base INT4 ONNX CPU on-device)
 *
 * Non-bundled desktop engines (VoxCPM2, Supertonic, Kokoro, Parakeet/sherpa-onnx) are
 * intentionally excluded so Android exposes only engines that genuinely run locally.
 */

/** One selectable TTS voice. kind = "preset" | "cloned" (same as desktop TtsVoiceInfo). */
@Serializable
data class TtsVoiceInfo(val id: String, val name: String, val kind: String = "preset")

/** LLM routing: "omni" runs the multimodal model, "text" a text-only GGUF model. */
@Serializable
data class LlmEngineSettings(
    val provider: String = "omni",
    val model: String = "",
    val temperature: Float = 0.0f,
    val systemPrompt: String = "",
    val defaultPromptId: String = "sparky",
)

/** STT routing: LFM3-Omni on-device /v1/audio/transcriptions. */
@Serializable
data class SttEngineSettings(
    val provider: String = "omni",
    val model: String = "",
    val language: String = "it",
    val translate: Boolean = false,
)

/** TTS routing: LFM3-Omni (/tts) or Qwen3-TTS Base INT4 (ONNX CPU, local voice store). */
@Serializable
data class TtsEngineSettings(
    val provider: String = "lfm3-omni",
    val voice: String = "female",
    val language: String = "it",
    /** Speech rate multiplier (applied locally in Kotlin). */
    val speed: Float = 1.0f,
    /** Qwen3-TTS mode: "presets" | "clone" | "both". */
    val qwenMode: String = "both",
    /** Qwen3-TTS variant: mobile uses the smallest "0.6b_int4". */
    val qwenVariant: String = "0.6b_int4",
    /** Qwen3-TTS default effect: "none" | "deep" | "radio" | "robotic" | "echo". */
    val qwenEffect: String = "none",
)

@Serializable
data class EngineSettings(
    val llm: LlmEngineSettings = LlmEngineSettings(),
    val stt: SttEngineSettings = SttEngineSettings(),
    val tts: TtsEngineSettings = TtsEngineSettings(),
    val gpuLayers: Int = 0,
    val threads: Int = 4,
    // 8192 is the safe default for a 2B model on a phone: KV cache grows with context.
    val contextSize: Int = 8192,
    val port: Int = 17500,
    val bindAddress: String = "0.0.0.0",
    val autoStart: Boolean = true,
    val keepScreenOn: Boolean = false,
    val modelPath: String = "",
    val mmprojPath: String = "",
) {
    /** Migrates any legacy/remote provider values saved by older APKs to supported local engines. */
    fun sanitize(): EngineSettings {
        val validLlm = if (llm.provider == PROVIDER_TEXT) PROVIDER_TEXT else PROVIDER_OMNI
        val validStt = PROVIDER_OMNI
        val validTts = if (tts.provider == TTS_QWEN) TTS_QWEN else TTS_OMNI
        val validMode = when (tts.qwenMode.lowercase()) {
            "presets", "clone", "both" -> tts.qwenMode.lowercase()
            else -> "both"
        }
        val cleanVoice = if (tts.voice.startsWith("design:", ignoreCase = true) || tts.voice.startsWith("(")) {
            if (validTts == TTS_QWEN) "ryan" else "female"
        } else {
            tts.voice.ifBlank { if (validTts == TTS_QWEN) "ryan" else "female" }
        }
        return copy(
            llm = llm.copy(provider = validLlm),
            stt = stt.copy(provider = validStt),
            tts = tts.copy(provider = validTts, qwenMode = validMode, voice = cleanVoice),
        )
    }

    companion object {
        const val PROVIDER_OMNI = "omni"
        const val PROVIDER_TEXT = "text"

        const val TTS_OMNI = "lfm3-omni"
        const val TTS_QWEN = "qwen"

        fun llmLabel(provider: String) = when (provider) {
            PROVIDER_TEXT -> "Solo testo (GGUF)"
            else -> "LFM3-Omni (chat+STT+TTS)"
        }

        fun sttLabel(provider: String) = "LFM3-Omni (locale)"

        fun ttsLabel(provider: String) = when (provider) {
            TTS_QWEN -> "Qwen3-TTS INT4 (locale)"
            else -> "LFM3-Omni (locale)"
        }
    }
}

/**
 * Voice list for the on-device Android TTS engines (LFM3-Omni and Qwen3-TTS Base INT4).
 */
object VoiceCatalog {
    fun forProvider(
        provider: String,
        omniVoices: List<String>,
        qwenMode: String = "both",
        qwenCloned: List<TtsVoiceInfo> = emptyList(),
    ): List<TtsVoiceInfo> = when (provider) {
        EngineSettings.TTS_QWEN -> buildList {
            if (qwenMode == "presets" || qwenMode == "both") {
                QwenVoiceStore.PRESETS.forEach { add(TtsVoiceInfo(it, titleCase(it), "preset")) }
            }
            if (qwenMode == "clone" || qwenMode == "both") {
                addAll(qwenCloned)
            }
        }
        else -> (if (omniVoices.isNotEmpty()) omniVoices else listOf("female", "male"))
            .map { TtsVoiceInfo(it, titleCase(it)) }
    }

    private fun titleCase(id: String) =
        id.replaceFirstChar { if (it.isLowerCase()) it.titlecase() else it.toString() }

    fun label(provider: String, id: String, qwenCloned: List<TtsVoiceInfo> = emptyList()): String =
        forProvider(provider, emptyList(), "both", qwenCloned).firstOrNull { it.id.equals(id, ignoreCase = true) }?.name ?: id
}
