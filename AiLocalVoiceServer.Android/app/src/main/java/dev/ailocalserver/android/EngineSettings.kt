package dev.ailocalserver.android

import kotlinx.serialization.Serializable

/**
 * Engine selection, mirroring the desktop app (appsettings.json):
 *
 *   Models:Llm:Provider = "text" | "omni"
 *   Models:Stt:Provider = "omni" | "sherpa" | "lfm3"
 *   Models:Tts:Provider = "lfm3-omni" | "supertonic" | "kokoro"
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
)

/** STT routing: the Omni engine's /v1/audio/transcriptions, or sherpa-onnx. */
@Serializable
data class SttEngineSettings(
    val provider: String = "omni",
    val model: String = "",
    val language: String = "it",
)

/** TTS routing: the Omni engine's /tts, or sherpa-onnx (Supertonic/Kokoro). */
@Serializable
data class TtsEngineSettings(
    val provider: String = "lfm3-omni",
    val voice: String = "female",
    val language: String = "it",
)

@Serializable
data class EngineSettings(
    val llm: LlmEngineSettings = LlmEngineSettings(),
    val stt: SttEngineSettings = SttEngineSettings(),
    val tts: TtsEngineSettings = TtsEngineSettings(),
    val gpuLayers: Int = 0,
    val threads: Int = 4,
    val contextSize: Int = 16384,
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
    }
}