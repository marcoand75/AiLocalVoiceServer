package dev.ailocalvoiceserver.android

import kotlinx.serialization.Serializable

/**
 * Engine selection, mirroring the desktop app (v1.3.0):
 *
 *   Models:Llm:Provider = "text" | "omni"
 *   Models:Stt:Provider = "omni" | "sherpa"
 *   Models:Tts:Provider = "lfm3-omni" | "qwen" | "supertonic" | "kokoro"
 *
 * Note: Qwen3-TTS Base INT4 runs natively on-device via [QwenTtsEngine] (ONNX Runtime CPU
 * with native zero-copy KV-cache, supporting 9 built-in preset voices + full ICL cloned voices).
 */

/** One selectable TTS voice. kind = "preset" | "cloned" (same as desktop TtsVoiceInfo). */
@Serializable
data class TtsVoiceInfo(val id: String, val name: String, val kind: String = "preset")

/** LLM routing: "omni" runs the multimodal model, "text" a text-only one. */
@Serializable
data class LlmEngineSettings(
    val provider: String = "omni",
    val model: String = "",
    val temperature: Float = 0.0f,
    val systemPrompt: String = "",
    val defaultPromptId: String = "sparky",
)

/** STT routing: the Omni engine's /v1/audio/transcriptions, or sherpa-onnx. */
@Serializable
data class SttEngineSettings(
    val provider: String = "omni",
    val model: String = "",
    val language: String = "it",
    val translate: Boolean = false,
)

/** TTS routing: Omni /tts, Qwen3-TTS Base INT4 (local voice store), or sherpa-onnx. */
@Serializable
data class TtsEngineSettings(
    val provider: String = "lfm3-omni",
    val voice: String = "female",
    val language: String = "it",
    /** Speech rate multiplier (all engines). */
    val speed: Float = 1.0f,
    /** Supertonic flow-matching steps (default 8). */
    val steps: Int = 8,
    /** Supertonic speaker id; empty = engine default. */
    val speaker: String = "",
    /** Qwen3-TTS mode: "presets" | "clone" | "both". */
    val qwenMode: String = "both",
    /** Qwen3-TTS variant: mobile defaults to the smallest "0.6b_int4". */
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
    companion object {
        const val PROVIDER_OMNI = "omni"
        const val PROVIDER_TEXT = "text"
        const val PROVIDER_SHERPA = "sherpa"

        const val TTS_OMNI = "lfm3-omni"
        const val TTS_QWEN = "qwen"
        const val TTS_SUPERTONIC = "supertonic"
        const val TTS_KOKORO = "kokoro"

        fun llmLabel(provider: String) = when (provider) {
            PROVIDER_TEXT -> "Solo testo"
            else -> "Omni (testo+voce+visione)"
        }

        fun sttLabel(provider: String) = when (provider) {
            PROVIDER_SHERPA -> "Sherpa-onnx"
            else -> "Omni"
        }

        fun ttsLabel(provider: String) = when (provider) {
            TTS_QWEN -> "Qwen3-TTS INT4"
            TTS_SUPERTONIC -> "Supertonic (sherpa-onnx)"
            TTS_KOKORO -> "Kokoro (sherpa-onnx)"
            else -> "LFM3-Omni"
        }

        fun needsSherpa(provider: String) =
            provider == PROVIDER_SHERPA || provider == TTS_SUPERTONIC || provider == TTS_KOKORO
    }
}

/**
 * The voice list follows the selected TTS engine (and Qwen mode: presets / clone / both),
 * matching the desktop GetInfo() / GetQwenVoices() logic.
 */
object VoiceCatalog {
    private val SUPERTONIC = listOf(
        "female" to "Female",
        "male" to "Male",
        "speaker3" to "Speaker 3",
        "speaker4" to "Speaker 4",
        "speaker5" to "Speaker 5",
        "speaker6" to "Speaker 6",
        "speaker7" to "Speaker 7",
        "speaker8" to "Speaker 8",
        "speaker9" to "Speaker 9",
        "speaker10" to "Speaker 10",
    )

    private val KOKORO = listOf(
        "af" to "AF · Sky",
        "af_bella" to "AF · Bella",
        "af_nicole" to "AF · Nicole",
        "af_sarah" to "AF · Sarah",
        "am_adam" to "AM · Adam",
        "am_michael" to "AM · Michael",
        "bf_emma" to "BF · Emma",
        "bm_george" to "BM · George",
        "bm_lewis" to "BM · Lewis",
    )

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
        EngineSettings.TTS_SUPERTONIC -> SUPERTONIC.map { TtsVoiceInfo(it.first, it.second) }
        EngineSettings.TTS_KOKORO -> KOKORO.map { TtsVoiceInfo(it.first, it.second) }
        else -> (if (omniVoices.isNotEmpty()) omniVoices else listOf("female", "male"))
            .map { TtsVoiceInfo(it, titleCase(it)) }
    }

    private fun titleCase(id: String) =
        id.replaceFirstChar { if (it.isLowerCase()) it.titlecase() else it.toString() }

    fun label(provider: String, id: String): String =
        forProvider(provider, emptyList()).firstOrNull { it.id == id }?.name ?: id
}
