package dev.ailocalvoiceserver.android

import io.ktor.http.ContentType
import io.ktor.http.HttpStatusCode
import io.ktor.http.content.PartData
import io.ktor.serialization.kotlinx.json.json
import io.ktor.server.application.ApplicationCall
import io.ktor.server.application.call
import io.ktor.server.application.install
import io.ktor.server.cio.CIO
import io.ktor.server.engine.ApplicationEngine
import io.ktor.server.engine.embeddedServer
import io.ktor.server.plugins.contentnegotiation.ContentNegotiation
import io.ktor.server.plugins.statuspages.StatusPages
import io.ktor.server.request.receive
import io.ktor.server.request.receiveMultipart
import io.ktor.server.response.respond
import io.ktor.server.response.respondBytes
import io.ktor.server.response.respondText
import io.ktor.server.routing.Route
import io.ktor.server.routing.get
import io.ktor.server.routing.post
import io.ktor.server.routing.routing
import io.ktor.utils.io.readAvailable
import kotlinx.serialization.Serializable
import kotlinx.serialization.json.Json
import kotlinx.serialization.json.add
import kotlinx.serialization.json.addJsonObject
import kotlinx.serialization.json.buildJsonArray
import kotlinx.serialization.json.buildJsonObject
import kotlinx.serialization.json.put
import kotlinx.serialization.json.putJsonArray
import kotlinx.serialization.json.putJsonObject
import java.util.UUID

/**
 * The same HTTP API as the Windows server, served by the phone:
 *
 *   GET  /health
 *   GET  /v1/models
 *   POST /v1/chat/completions
 *   POST /v1/audio/transcriptions
 *   POST /v1/audio/speech
 *   POST /v1/voice/chat
 *
 * Every endpoint is backed by the omni model (LlamaEngine): the phone runs the whole
    /// pipeline locally and the ESP32 keeps its current calls.
 *
 * The responses are built with buildJsonObject: a plain Map with mixed value types
    /// (string + boolean + list) is not serializable by kotlinx on Android.
 */
object ApiServer {

    /** The same character as the desktop default (Defaults:SystemPrompt). */
    const val DEFAULT_SYSTEM_PROMPT =
        "Sei Sparky, l'assistente vocale di un piccolo robot portatile con schermo touch. " +
        "Rispondi in italiano, con precisione e cortesia, in due o tre frasi. " +
        "Se la richiesta è ambigua fai una sola domanda breve di chiarimento. " +
        "Non inventare nulla: se non sai, dillo con semplicità."

    @Serializable
    data class ChatMessage(val role: String, val content: String = "")

    @Serializable
    data class ChatRequest(
        val model: String? = null,
        val messages: List<ChatMessage> = emptyList(),
        val max_tokens: Int? = null,
        val temperature: Float? = null,
    )

    @Serializable
    data class SpeechRequest(
        val model: String? = null,
        val input: String = "",
        val voice: String? = null,
        val language: String? = null,
        val speed: Float? = null,
    )

    @Serializable
    data class GenerateRequest(
        val text: String = "",
        val profileId: String? = null,
        val language: String? = null,
        val format: String? = null,
    )

    /** The audio of a request: PCM16 mono 16 kHz plus the form fields. */
    data class AudioForm(
        val pcm: ByteArray,
        val language: String? = null,
        val chatId: String? = null,
        val voice: String? = null,
    )

    @Volatile
    var running: Boolean = false
        private set

    @Volatile
    var port: Int = 17500
        private set

    /** The system prompt (Models:Omni/SystemPrompt, else Defaults:SystemPrompt). */
    @Volatile
    private var systemPrompt: String = DEFAULT_SYSTEM_PROMPT

    /** Current engine selection, published by the Activity (mirror of /api/settings). */
    @Volatile
    var settings: EngineSettings = EngineSettings()

    /** Persists a POST /api/settings body; set by the Activity to SettingsStore. */
    @Volatile
    internal var settingsSaver: ((EngineSettings) -> Unit)? = null

    /** Speakers enumerated by the Omni engine (mtmd), for the lfm3-omni voice list. */
    @Volatile
    var omniVoices: List<String> = emptyList()

    /** Returns the engine log; set by the Activity (ApiServer has no Context). */
    @Volatile
    internal var logProvider: (() -> String)? = null

    /** Version reported by /health; set by MainActivity from PackageInfo. */
    @Volatile
    var appVersion: String = "1.1.0"

    private var server: io.ktor.server.engine.EmbeddedServer<*, *>? = null

    /** When this process started, for the `uptime` field of /health. */
    private val startedAt = System.currentTimeMillis()

    fun start(port: Int, systemPrompt: String = DEFAULT_SYSTEM_PROMPT, bindAddress: String = "0.0.0.0") {
        stop()
        this.port = port
        this.systemPrompt = systemPrompt.ifBlank { DEFAULT_SYSTEM_PROMPT }
        server = embeddedServer(CIO, port = port, host = bindAddress) {
            install(ContentNegotiation) { json(Json { ignoreUnknownKeys = true; encodeDefaults = true }) }
            // On Android a missing dependency shows up as a bare 500: the message is
            // returned instead, so the error can be read without a debugger.
            install(StatusPages) {
                exception<Throwable> { call, cause ->
                    call.respondText(
                        text = "error: ${cause.message}\n${cause.stackTraceToString().take(1200)}",
                        status = HttpStatusCode.InternalServerError,
                    )
                }
            }
            routing { routes() }
        }.also { it.start(wait = false) }
        running = true
        LogFile.append("api", "server in ascolto su $bindAddress:$port")
    }

    fun stop() {
        server?.stop(1000, 5000)
        server = null
        running = false
    }

    /** Drops every chat history (the button in the Chat screen). */
    fun clearHistory() {
        ChatHistory.clear()
    }

    private fun Route.routes() {
        // The status dashboard, the same look as the desktop one.
        get("/") {
            call.respondText(text = DashboardPage.HTML, contentType = ContentType.Text.Html)
        }
        get("/index.html") {
            call.respondText(text = DashboardPage.HTML, contentType = ContentType.Text.Html)
        }
        get("/favicon.ico") {
            call.respond(HttpStatusCode.NoContent)
        }

        get("/health") {
            call.respond(
                buildJsonObject {
                    put("status", "ok")
                    put("version", "${ApiServer.appVersion}-android")
                    put("uptime", java.time.Instant.ofEpochMilli(startedAt).toString())
                    put("omni", LlamaEngine.loaded)
                    put("error", LlamaEngine.lastError ?: "")
                    putJsonObject("hardware") {
                        put("device", "android")
                        put("backend", LlamaEngine.backendLabel())
                        put("backendNote", LlamaEngine.backendNote)
                        put("gpuLayers", LlamaEngine.gpuLayers)
                        put("gpuAvailable", LlamaEngine.gpuLayers > 0)
                        put("cpuThreads", Runtime.getRuntime().availableProcessors())
                    }
                    putJsonArray("models") {
                        addJsonObject {
                            put("name", "LFM3-Omni")
                            put("type", "chat")
                            put("provider", "llama.cpp")
                            put("loaded", LlamaEngine.loaded)
                            put("status", if (LlamaEngine.loaded) "ready" else "not loaded")
                        }
                    }
                    putJsonArray("voices") { LlamaEngine.voices().forEach { add(it) } }
                },
            )
        }

        // Engine selection, mirroring the desktop /api/settings and /api/services.
        get("/api/settings") {
            call.respond(ApiServer.settings)
        }
        post("/api/settings") {
            val incoming = call.receive<EngineSettings>()
            ApiServer.settings = incoming
            ApiServer.settingsSaver?.invoke(incoming)
            call.respond(incoming)
        }
        get("/api/services") {
            call.respond(
                buildJsonObject {
                    put("llm", buildJsonObject {
                        put("provider", ApiServer.settings.llm.provider)
                        put("loaded", LlamaEngine.loaded)
                    })
                    put("stt", buildJsonObject { put("provider", ApiServer.settings.stt.provider) })
                    put("tts", buildJsonObject { put("provider", ApiServer.settings.tts.provider) })
                    put("gpuLayers", ApiServer.settings.gpuLayers)
                    put("threads", ApiServer.settings.threads)
                    put("contextSize", ApiServer.settings.contextSize)
                },
            )
        }
        // The voice list follows the selected TTS engine, like the desktop GetInfo().
        get("/api/voices") {
            call.respond(VoiceCatalog.forProvider(ApiServer.settings.tts.provider, ApiServer.omniVoices))
        }
        get("/api/log") {
            call.respondText(ApiServer.logProvider?.invoke() ?: "")
        }
        get("/v1/models") {
            call.respond(
                buildJsonObject {
                    put("object", "list")
                    putJsonArray("data") {
                        addJsonObject {
                            put("id", "local-omni")
                            put("object", "model")
                            put("created", System.currentTimeMillis() / 1000)
                            put("owned_by", "local-ai-server")
                        }
                    }
                },
            )
        }

        post("/v1/chat/completions") {
            if (!LlamaEngine.loaded) {
                call.respond(
                    HttpStatusCode.ServiceUnavailable,
                    buildJsonObject { put("error", "Il modello omni non è caricato") },
                )
                return@post
            }
            val request = call.receive<ChatRequest>()
            val messages = ArrayList<Pair<String, String>>(request.messages.size + 1)
            // Same rule as the desktop: if the client sends no system message, the configured
            // one is prepended (otherwise the model has no character and no language).
            val effectivePrompt = ApiServer.settings.llm.systemPrompt.ifBlank { systemPrompt }
            if (effectivePrompt.isNotBlank() && request.messages.none { it.role == "system" }) {
                messages.add(Pair("system", effectivePrompt))
            }
            for (message in request.messages) messages.add(Pair(message.role, message.content))
            val temp = request.temperature ?: ApiServer.settings.llm.temperature
            val answer = LlamaEngine.chat(messages, request.max_tokens ?: 256, temp)
            call.respond(
                buildJsonObject {
                    put("id", "chatcmpl-" + UUID.randomUUID().toString().take(8))
                    put("object", "chat.completion")
                    put("created", System.currentTimeMillis() / 1000)
                    put("model", "local-omni")
                    putJsonArray("choices") {
                        addJsonObject {
                            put("index", 0)
                            putJsonObject("message") {
                                put("role", "assistant")
                                put("content", answer)
                            }
                            put("finish_reason", "stop")
                        }
                    }
                    putJsonObject("usage") {
                        put("prompt_tokens", LlamaEngine.lastPromptTokens)
                        put("completion_tokens", LlamaEngine.lastTokens)
                        put("total_tokens", LlamaEngine.lastPromptTokens + LlamaEngine.lastTokens)
                    }
                },
            )
        }

        post("/v1/audio/transcriptions") {
            val form = readAudioForm(call)
            if (form == null) {
                call.respond(
                    HttpStatusCode.BadRequest,
                    buildJsonObject { put("error", "file is required") },
                )
                return@post
            }
            if (!LlamaEngine.loaded) {
                call.respond(
                    HttpStatusCode.ServiceUnavailable,
                    buildJsonObject { put("error", "Il modello omni non è caricato") },
                )
                return@post
            }
            val start = System.nanoTime()
            val text = LlamaEngine.transcribe(form.pcm, form.language)
            val ms = (System.nanoTime() - start) / 1_000_000.0
            call.respond(
                buildJsonObject {
                    put("text", text)
                    put("success", true)
                    put("language", form.language ?: "auto")
                    put("duration", ms)
                },
            )
        }

        post("/v1/audio/translations") {
            val form = readAudioForm(call)
            if (form == null) {
                call.respond(HttpStatusCode.BadRequest, buildJsonObject { put("error", "file is required") })
                return@post
            }
            if (!LlamaEngine.loaded) {
                call.respond(HttpStatusCode.ServiceUnavailable, buildJsonObject { put("error", "Il modello omni non è caricato") })
                return@post
            }
            val start = System.nanoTime()
            val text = LlamaEngine.transcribe(form.pcm, form.language)
            val ms = (System.nanoTime() - start) / 1_000_000.0
            call.respond(
                buildJsonObject {
                    put("text", text)
                    put("success", true)
                    put("language", form.language ?: "auto")
                    put("duration", ms)
                },
            )
        }

        // Voicebox-compatible: the Android app has no voice profiles.
        get("/profiles") {
            call.respond(buildJsonArray { })
        }

        post("/generate") {
            val request = call.receive<GenerateRequest>()
            if (request.text.isBlank()) {
                call.respond(HttpStatusCode.BadRequest, buildJsonObject { put("error", "text is required") })
                return@post
            }
            if (!LlamaEngine.loaded) {
                call.respond(HttpStatusCode.ServiceUnavailable, buildJsonObject { put("error", "Il modello omni non è caricato") })
                return@post
            }
            val voice = request.profileId?.takeIf { it.isNotBlank() && it != "default" }
                ?: ApiServer.settings.tts.voice.ifBlank { "female" }
            val language = request.language?.takeIf { it.isNotBlank() && it != "auto" }
                ?: ApiServer.settings.tts.language.ifBlank { "it" }
            val wav = LlamaEngine.speak(request.text, voice, language)
            val durationMs = ((wav.size - 44L).coerceAtLeast(0L) * 1000L) / (24000L * 2L)
            call.respond(
                buildJsonObject {
                    put("success", true)
                    put("audioBase64", android.util.Base64.encodeToString(wav, android.util.Base64.NO_WRAP))
                    put("mimeType", "audio/wav")
                    put("sampleRate", 24000)
                    put("durationMs", durationMs)
                    put("transcript", request.text)
                },
            )
        }

        post("/transcribe") {
            val form = readAudioForm(call)
            if (form == null || !LlamaEngine.loaded) {
                call.respond(HttpStatusCode.ServiceUnavailable, buildJsonObject { put("error", "Il modello omni non è caricato") })
                return@post
            }
            val start = System.nanoTime()
            val text = LlamaEngine.transcribe(form.pcm, form.language)
            val ms = (System.nanoTime() - start) / 1_000_000.0
            call.respond(
                buildJsonObject {
                    put("success", true)
                    put("text", text)
                    put("language", form.language ?: "auto")
                    put("durationMs", ms)
                },
            )
        }

        post("/v1/audio/speech") {
            val request = call.receive<SpeechRequest>()
            if (request.input.isBlank()) {
                call.respond(
                    HttpStatusCode.BadRequest,
                    buildJsonObject { put("error", "input is required") },
                )
                return@post
            }
            if (!LlamaEngine.loaded) {
                call.respond(
                    HttpStatusCode.ServiceUnavailable,
                    buildJsonObject { put("error", "Il modello omni non è caricato") },
                )
                return@post
            }
            val voice = request.voice?.takeIf { it.isNotBlank() && it != "default" }
                ?: ApiServer.settings.tts.voice.ifBlank { "female" }
            val language = request.language?.takeIf { it.isNotBlank() && it != "auto" }
                ?: ApiServer.settings.tts.language.ifBlank { "it" }
            val wav = LlamaEngine.speak(request.input, voice, language)
            call.respondBytes(wav, ContentType("audio", "wav"))
        }

        post("/v1/voice/chat") {
            val form = readAudioForm(call)
            if (form == null) {
                call.respond(
                    HttpStatusCode.BadRequest,
                    buildJsonObject { put("error", "file is required") },
                )
                return@post
            }
            if (!LlamaEngine.loaded) {
                call.respond(
                    HttpStatusCode.ServiceUnavailable,
                    buildJsonObject { put("error", "Il modello omni non è caricato") },
                )
                return@post
            }

            val chatId = form.chatId?.takeIf { it.isNotBlank() } ?: UUID.randomUUID().toString()
            val history = ChatHistory.forChat(chatId)
            var omniUserText = ""
            try { omniUserText = LlamaEngine.transcribe(form.pcm, form.language).trim() }
            catch (e: Exception) { android.util.Log.w("ApiServer", "voice chat: transcript unavailable", e) }
            if (omniUserText.isNotEmpty()) history.add(ChatMessage("user", omniUserText))

            // The system prompt is part of the request, exactly as in the classic chain.
            val turns = ArrayList<Pair<String, String>>(history.size + 1)
            val effectivePrompt = ApiServer.settings.llm.systemPrompt.ifBlank { systemPrompt }
            if (effectivePrompt.isNotBlank() && history.none { it.role == "system" }) {
                turns.add(Pair("system", effectivePrompt))
            }
            for (message in history) turns.add(Pair(message.role, message.content))
            val answer = LlamaEngine.chat(turns, 256, ApiServer.settings.llm.temperature)
            if (answer.isNotBlank()) history.add(ChatMessage("assistant", answer))

            val voice = form.voice?.takeIf { it.isNotBlank() && it != "default" }
                ?: ApiServer.settings.tts.voice.ifBlank { "female" }
            val language = form.language?.takeIf { it.isNotBlank() && it != "auto" }
                ?: ApiServer.settings.tts.language.ifBlank { "it" }
            val wav = LlamaEngine.speak(answer, voice, language)
            val durationMs = ((wav.size - 44L).coerceAtLeast(0L) * 1000L) / (24000L * 2L)
            call.respond(
                buildJsonObject {
                    put("success", true)
                    put("chatId", chatId)
                    put("userText", omniUserText)
                    put("assistantText", answer)
                    put("audioBase64", android.util.Base64.encodeToString(wav, android.util.Base64.NO_WRAP))
                    put("mimeType", "audio/wav")
                    put("sampleRate", 24000)
                    put("durationMs", durationMs)
                },
            )
        }
    }

    /** Reads a multipart form: the `file` (a 16 kHz WAV) and the optional fields. */
    private suspend fun readAudioForm(call: ApplicationCall): AudioForm? {
        var pcm: ByteArray? = null
        var language: String? = null
        var chatId: String? = null
        var voice: String? = null

        // Ktor 3: readPart() returns null when the stream is over; the file is a ByteReadChannel.
        val multipart = call.receiveMultipart()
        while (true) {
            val part = multipart.readPart() ?: break
            when (part) {
                is PartData.FileItem -> {
                    // readAvailable() until the channel is drained: readByteArray(n) wants exactly n bytes.
                    val channel = part.provider()
                    val out = java.io.ByteArrayOutputStream()
                    val buffer = ByteArray(8192)
                    while (true) {
                        val read = channel.readAvailable(buffer, 0, buffer.size)
                        if (read <= 0) break
                        out.write(buffer, 0, read)
                    }
                    pcm = Pcm.wavToPcm16(out.toByteArray())
                }
                is PartData.FormItem -> when (part.name) {
                    "language" -> language = part.value
                    "chat_id" -> chatId = part.value
                    "voice" -> voice = part.value
                }
                else -> { }
            }
            part.dispose?.invoke()
        }

        val audio = pcm ?: return null
        return AudioForm(audio, language, chatId, voice)
    }
}

/** Two minutes of chat history per chat_id, the same TTL as the Windows server. */
private object ChatHistory {
    private class Entry(var at: Long, val messages: MutableList<ApiServer.ChatMessage>)

    private val chats = HashMap<String, Entry>()

    @Synchronized
    fun clear() {
        chats.clear()
    }

    @Synchronized
    fun forChat(chatId: String): MutableList<ApiServer.ChatMessage> {
        val now = System.currentTimeMillis()
        val existing = chats[chatId]
        if (existing != null && now - existing.at < 120_000) {
            existing.at = now
            return existing.messages
        }
        val fresh = mutableListOf<ApiServer.ChatMessage>()
        chats[chatId] = Entry(now, fresh)
        return fresh
    }
}