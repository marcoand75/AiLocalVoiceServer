package dev.ailocalserver.android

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

    external fun nativeLoad(modelPath: String, mmprojPath: String, gpuLayers: Int, threads: Int, contextSize: Int): String
    external fun nativeFree()
    external fun nativeTranscribe(pcm16Base64: String, language: String?): String
    external fun nativeChat(messagesJson: String, maxTokens: Int, temperature: Float): String
    external fun nativeSpeak(text: String, voice: String, lang: String): String
    external fun nativeVoices(): String

    private fun ensureLibrary(): Boolean {
        if (available) return true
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
            val result = nativeLoad(modelPath, mmprojPath, gpuLayers, threads, contextSize)
            if (result.equals("ok", ignoreCase = true)) {
                lastError = null
                true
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
        val result = nativeTranscribe(Base64.encodeToString(pcm16kMono, Base64.NO_WRAP), language)
        if (result.startsWith("not implemented")) {
            throw IllegalStateException("Il riconoscimento vocale non è ancora collegato (nativeTranscribe)")
        }
        return stripThink(result)
    }

    /** Chat: the messages go to the model as they are (the omni template is applied). */
    fun chat(messages: List<Pair<String, String>>, maxTokens: Int, temperature: Float): String {
        if (!loaded) throw IllegalStateException("Il modello omni non è caricato")
        // The JNI parses "role\tcontent" lines: tabs and newlines are flattened.
        val encoded = messages.joinToString("\n") { (role, content) ->
            "$role\t${content.replace('\n', ' ').replace('\t', ' ')}"
        }
        return stripThink(nativeChat(encoded, maxTokens, temperature))
    }

    /** The model may emit an empty think block: it is not part of the answer. */
    private fun stripThink(text: String): String =
        text.replace(Regex("<think>.*?</think>", setOf(RegexOption.IGNORE_CASE)), "").trim()

    /** Text to speech: the WAV (base64) is returned by the native core. */
    fun speak(text: String, voice: String, lang: String): ByteArray {
        if (!loaded) throw IllegalStateException("Il modello omni non è caricato")
        val base64 = nativeSpeak(text, voice, lang)
        if (base64.startsWith("not implemented")) {
            throw IllegalStateException("La sintesi vocale non è ancora collegata (nativeSpeak)")
        }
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