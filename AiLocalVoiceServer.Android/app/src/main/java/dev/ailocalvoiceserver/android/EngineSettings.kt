package dev.ailocalvoiceserver.android

import kotlinx.serialization.Serializable

/**
 * Engine selection, mirroring the desktop app (appsettings.json):
 *
 *   Models:Llm:Provider = "text" | "omni"
 *   Models:Stt:Provider = "omni" | "sherpa" | "lfm3"
 *   Models:Tts:Provider = "lfm3-omni" | "supertonic" | "kokoro"
 *
 * Each provider carries its own tunables, like the desktop sections
 * (Models:Llm / Models:Stt / Models:Tts), so the web page and the app can edit
 * them independently of the active selection.
 *
 * Qwen3-TTS and VoiceBox are desktop-only and deliberately absent here.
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
)

/** STT routing: the Omni engine's /v1/audio/transcriptions, or sherpa-onnx. */
@Serializable
data class SttEngineSettings(
    val provider: String = "omni",
    val model: String = "",
    val language: String = "it",
    val translate: Boolean = false,
)

/** TTS routing: the Omni engine's /tts, or sherpa-onnx (Supertonic/Kokoro). */
@Serializable
data class TtsEngineSettings(
    val provider: String = "lfm3-omni",
    val voice: String = "female",
    val language: String = "it",
    /** Speech rate multiplier (all engines). */
    val speed: Float = 1.0f,
    /** Supertonic flow-matching steps (Models:Tts:Supertonic:NumSteps, default 8). */
    val steps: Int = 8,
    /** Supertonic speaker id; empty = the engine's default. */
    val speaker: String = "",
)

@Serializable
data class EngineSettings(
    val llm: LlmEngineSettings = LlmEngineSettings(),
    val stt: SttEngineSettings = SttEngineSettings(),
    val tts: TtsEngineSettings = TtsEngineSettings(),
    val gpuLayers: Int = 0,
    val threads: Int = 4,
    // 8192 is the safe default for a 2B model on a phone: the KV cache grows with
    // the context and 16k makes the app a candidate for the low-memory killer.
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
        const val TTS_SUPERTONIC = "supertonic"
        const val TTS_KOKORO = "kokoro"

        /** Provider labels for the UI, mirroring the desktop names. */
        fun llmLabel(provider: String) = when (provider) {
            PROVIDER_TEXT -> "Solo testo"
            else -> "Omni (testo+voce+visione)"
        }

        fun sttLabel(provider: String) = when (provider) {
            PROVIDER_SHERPA -> "Sherpa-onnx"
            else -> "Omni"
        }

        fun ttsLabel(provider: String) = when (provider) {
            TTS_SUPERTONIC -> "Supertonic (sherpa-onnx)"
            TTS_KOKORO -> "Kokoro (sherpa-onnx)"
            else -> "LFM3-Omni"
        }

        /** True when the provider needs the sherpa-onnx runtime, not bundled yet. */
        fun needsSherpa(provider: String) =
            provider == PROVIDER_SHERPA || provider == TTS_SUPERTONIC || provider == TTS_KOKORO
    }
}

/**
 * The voice list depends on the selected TTS engine, like the desktop's
 * GetInfo().Voices: the Omni engine enumerates its own speakers, while the
 * sherpa-onnx voices come from the model files (Supertonic style vector, Kokoro
 * speaker table).
 */
object VoiceCatalog {
    /** Supertonic: 10 speakers, multilingual (Models:Tts:Supertonic). */
    private val SUPERSONIC = listOf(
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

    /** Kokoro v0.19: English speakers only (Models:Tts:Kokoro). */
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

    fun forProvider(provider: String, omniVoices: List<String>): List<TtsVoiceInfo> = when (provider) {
        EngineSettings.TTS_SUPERTONIC -> SUPERSONIC.map { TtsVoiceInfo(it.first, it.second) }
        EngineSettings.TTS_KOKORO -> KOKORO.map { TtsVoiceInfo(it.first, it.second) }
        else -> omniVoices.map { TtsVoiceInfo(it, titleCase(it)) }
    }

    private fun titleCase(id: String) =
        id.replaceFirstChar { if (it.isLowerCase()) it.titlecase() else it.toString() }

    /** Labels for the web page's <select>. */
    fun label(provider: String, id: String): String =
        forProvider(provider, emptyList()).firstOrNull { it.id == id }?.name ?: id
}