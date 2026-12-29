package dev.ailocalvoiceserver.android

import android.content.Context
import io.ktor.http.ContentType
import io.ktor.http.HttpStatusCode
import io.ktor.http.content.PartData
import io.ktor.serialization.kotlinx.json.json
import io.ktor.server.application.ApplicationCall
import io.ktor.server.application.call
import io.ktor.server.application.install
import io.ktor.server.cio.CIO
import io.ktor.server.engine.embeddedServer
import io.ktor.server.plugins.contentnegotiation.ContentNegotiation
import io.ktor.server.plugins.statuspages.StatusPages
import io.ktor.server.request.httpMethod
import io.ktor.server.request.path
import io.ktor.server.request.receive
import io.ktor.server.request.receiveMultipart
import io.ktor.server.response.respond
import io.ktor.server.response.respondBytes
import io.ktor.server.response.respondFile
import io.ktor.server.response.respondText
import io.ktor.server.routing.Route
import io.ktor.server.routing.delete
import io.ktor.server.routing.get
import io.ktor.server.routing.post
import io.ktor.server.routing.put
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
import java.io.ByteArrayOutputStream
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
        val stream: Boolean = false,
        val system_prompt_id: String? = null,
    )

    @Serializable
    data class ServerDefaultsDto(
        val ttsVoice: String = "default",
        val ttsLanguage: String = "it",
        val ttsSpeed: Float = 1.0f,
        val sttLanguage: String = "auto",
        val chatMaxTokens: Int = 256,
        val systemPrompt: String? = null,
    )

    @Serializable
    data class PromptUpsertRequest(
        val id: String? = null,
        val name: String = "",
        val description: String = "",
        val prompt: String = "",
        val setAsDefault: Boolean = false,
    )

    @Serializable
    data class QwenVoiceUpdateRequest(
        val name: String? = null,
        val language: String? = null,
        val referenceText: String? = null,
        val effect: String? = null,
    )

    @Serializable
    data class SpeechRequest(
        val model: String? = null,
        val input: String = "",
        val voice: String? = null,
        val language: String? = null,
        val speed: Float? = null,
        val effect: String? = null,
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
        val promptId: String? = null,
        val responseFormat: String? = null,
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
    var appVersion: String = "1.3.0"

    /** Application context for local stores (PromptStore, QwenVoiceStore, telemetry). */
    @Volatile
    internal var appContext: Context? = null

    /** Optional callback invoked on POST /api/service/shutdown. */
    @Volatile
    internal var onShutdown: (() -> Unit)? = null

    /** Optional callback triggered when settings/voices/prompts change over HTTP. */
    @Volatile
    internal var onDataChanged: (() -> Unit)? = null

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
            val gpuInfo = ApiServer.appContext?.let { runCatching { GpuInfo.detect(it) }.getOrNull() }
            val gpuActive = LlamaEngine.gpuLayers > 0
            val modeLabel = if (gpuActive) "CUDA" else "CPU"
            call.respond(
                buildJsonObject {
                    put("status", "ok")
                    put("version", "${ApiServer.appVersion}-android")
                    put("uptime", java.time.Instant.ofEpochMilli(startedAt).toString())
                    put("omni", LlamaEngine.loaded)
                    put("error", LlamaEngine.lastError ?: "")
                    putJsonObject("hardware") {
                        put("llmMode", modeLabel)
                        put("sttMode", modeLabel)
                        put("ttsMode", if (ApiServer.settings.tts.provider == EngineSettings.TTS_QWEN) "CPU" else modeLabel)
                        put("gpuAvailable", gpuActive)
                        put("gpuName", gpuInfo?.gpu ?: LlamaEngine.backendLabel())
                        put("vramTotalMb", 0L)
                        put("vramFreeMb", 0L)
                        put("cpuThreads", Runtime.getRuntime().availableProcessors())
                        put("device", "android")
                        put("backend", LlamaEngine.backendLabel())
                        put("backendNote", LlamaEngine.backendNote)
                        put("gpuLayers", LlamaEngine.gpuLayers)
                    }
                    putJsonArray("models") {
                        addJsonObject {
                            put("name", "LFM3-Omni")
                            put("type", "chat")
                            put("provider", modeLabel)
                            put("loaded", LlamaEngine.loaded)
                            put("status", if (LlamaEngine.loaded) "ready" else "not loaded")
                        }
                        addJsonObject {
                            put("name", "LFM3-Omni")
                            put("type", "stt")
                            put("provider", modeLabel)
                            put("loaded", LlamaEngine.loaded)
                            put("status", if (LlamaEngine.loaded) "ready" else "not loaded")
                        }
                        addJsonObject {
                            val isQwen = ApiServer.settings.tts.provider == EngineSettings.TTS_QWEN
                            put("name", if (isQwen) "Qwen3-TTS" else "LFM3-Omni")
                            put("type", "tts")
                            put("provider", if (isQwen) "cpu" else modeLabel.lowercase())
                            put("loaded", if (isQwen) QwenTtsEngine.loaded else LlamaEngine.loaded)
                            put("status", if (isQwen) (if (QwenTtsEngine.loaded) "ready" else "lazy-load") else if (LlamaEngine.loaded) "ready" else "not loaded")
                        }
                    }
                    putJsonArray("voices") { LlamaEngine.voices().forEach { add(it) } }
                },
            )
        }

        get("/api/settings") {
            call.respond(ApiServer.settings)
        }
        post("/api/settings") {
            val incoming = call.receive<EngineSettings>().sanitize()
            ApiServer.settings = incoming
            ApiServer.settingsSaver?.invoke(incoming)
            ApiServer.onDataChanged?.invoke()
            call.respond(incoming)
        }
        put("/api/settings") {
            val incoming = call.receive<EngineSettings>().sanitize()
            ApiServer.settings = incoming
            ApiServer.settingsSaver?.invoke(incoming)
            ApiServer.onDataChanged?.invoke()
            call.respond(buildJsonObject {
                put("settings", Json.encodeToJsonElement(EngineSettings.serializer(), incoming))
                put("filePath", ApiServer.appContext?.filesDir?.let { "${it.absolutePath}/settings.json" } ?: "")
            })
        }
        get("/api/defaults") {
            val s = ApiServer.settings
            val ctx = ApiServer.appContext
            val prompt = ctx?.let { PromptStore.getDefault(it).prompt } ?: s.llm.systemPrompt.ifBlank { systemPrompt }
            call.respond(
                ServerDefaultsDto(
                    ttsVoice = s.tts.voice.ifBlank { "default" },
                    ttsLanguage = s.tts.language.ifBlank { "it" },
                    ttsSpeed = s.tts.speed,
                    sttLanguage = s.stt.language.ifBlank { "auto" },
                    chatMaxTokens = 256,
                    systemPrompt = prompt,
                )
            )
        }
        put("/api/defaults") {
            val req = call.receive<ServerDefaultsDto>()
            val cur = ApiServer.settings
            val updated = cur.copy(
                tts = cur.tts.copy(
                    voice = req.ttsVoice.ifBlank { cur.tts.voice },
                    language = req.ttsLanguage.ifBlank { cur.tts.language },
                    speed = req.ttsSpeed.coerceIn(0.1f, 5.0f),
                ),
                stt = cur.stt.copy(language = req.sttLanguage.ifBlank { cur.stt.language }),
                llm = cur.llm.copy(systemPrompt = req.systemPrompt ?: cur.llm.systemPrompt),
            )
            ApiServer.settings = updated
            ApiServer.settingsSaver?.invoke(updated)
            ApiServer.onDataChanged?.invoke()
            call.respond(req)
        }
        get("/api/services") {
            val s = ApiServer.settings
            val runtime = if (LlamaEngine.gpuLayers > 0) LlamaEngine.backendLabel() else "CPU"
            val isQwen = s.tts.provider == EngineSettings.TTS_QWEN
            call.respond(
                buildJsonArray {
                    addJsonObject {
                        put("name", "llm"); put("displayName", "LFM3-Omni (chat)"); put("engine", "llama.cpp")
                        put("loaded", LlamaEngine.loaded); put("provider", "Omni"); put("runtime", runtime)
                        put("threads", s.threads); put("startup", if (s.autoStart) "auto" else "manual"); put("disabled", false)
                    }
                    addJsonObject {
                        put("name", "stt"); put("displayName", "LFM3-Omni (STT)"); put("engine", "llama.cpp")
                        put("loaded", LlamaEngine.loaded); put("provider", "OMNI"); put("runtime", runtime)
                        put("threads", s.threads); put("startup", if (s.autoStart) "auto" else "manual"); put("disabled", false)
                    }
                    addJsonObject {
                        put("name", "tts"); put("displayName", if (isQwen) "qwen3-tts (TTS)" else "lfm3-omni (TTS)")
                        put("engine", if (isQwen) "ONNX" else "llama.cpp")
                        put("loaded", if (isQwen) QwenTtsEngine.loaded else LlamaEngine.loaded)
                        put("provider", if (isQwen) "QWEN" else "OMNI")
                        put("runtime", if (isQwen) (if (QwenTtsEngine.loaded) "ONNX (CPU)" else "pronto (lazy)") else runtime)
                        put("threads", s.threads); put("startup", if (s.autoStart) "auto" else "manual"); put("disabled", false)
                    }
                }
            )
        }
        get("/api/models/status") {
            val ctx = ApiServer.appContext
            val modelFile = ApiServer.settings.modelPath.takeIf { it.isNotBlank() }?.let { java.io.File(it) }
            val qwenBase = ctx?.let { QwenVoiceStore.findBaseInt4Dir(it) }
            val baseDir = modelFile?.parentFile?.absolutePath ?: "/sdcard/Download/LFM3"
            call.respond(
                buildJsonObject {
                    put("configuredPath", baseDir)
                    put("resolvedPath", baseDir)
                    put("exists", modelFile?.isFile == true)
                    put("autoNestedModels", false)
                    put("hasLlmDir", modelFile?.isFile == true)
                    put("hasSttDir", modelFile?.isFile == true)
                    put("hasTtsDir", (modelFile?.isFile == true) || (qwenBase != null))
                    put("llmModelCount", if (modelFile?.isFile == true) 1 else 0)
                    put("qwenInt4Dir", qwenBase?.absolutePath ?: "")
                    put("qwenInt4Available", qwenBase != null)
                }
            )
        }
        get("/api/activity") {
            val take = call.request.queryParameters["take"]?.toIntOrNull() ?: 50
            call.respond(LiveStatus.recent(take))
        }
        get("/api/logs") {
            val take = call.request.queryParameters["take"]?.toIntOrNull() ?: 150
            val raw = ApiServer.logProvider?.invoke() ?: ""
            val lines = raw.lines().filter { it.isNotBlank() }.takeLast(take.coerceIn(1, 500))
            call.respond(
                buildJsonArray {
                    lines.forEach { line ->
                        val m = Regex("""^(\d\d:\d\d:\d\d\.\d+) \[([^]]+)] (.*)$""").matchEntire(line)
                        addJsonObject {
                            put("timestamp", m?.groupValues?.get(1) ?: "")
                            put("level", "Information")
                            put("category", m?.groupValues?.get(2) ?: "android")
                            put("message", m?.groupValues?.get(3) ?: line)
                        }
                    }
                }
            )
        }
        delete("/api/logs") {
            ApiServer.appContext?.let { LogFile.clear(it) }
            call.respond(buildJsonObject { put("cleared", true) })
        }
        // The voice list follows the selected TTS engine & Qwen mode, like desktop GetInfo().
        get("/api/voices") {
            val ctx = ApiServer.appContext
            val cloned = ctx?.let {
                QwenVoiceStore.list(it).map { v -> TtsVoiceInfo("clone:${v.id}", v.name, "cloned") }
            } ?: emptyList()
            call.respond(
                VoiceCatalog.forProvider(
                    ApiServer.settings.tts.provider,
                    ApiServer.omniVoices,
                    ApiServer.settings.tts.qwenMode,
                    cloned,
                )
            )
        }
        get("/api/tts/info") {
            val ctx = ApiServer.appContext
            val provider = ApiServer.settings.tts.provider
            val cloned = ctx?.let {
                QwenVoiceStore.list(it).map { v -> TtsVoiceInfo("clone:${v.id}", v.name, "cloned") }
            } ?: emptyList()
            val list = VoiceCatalog.forProvider(
                provider,
                ApiServer.omniVoices,
                ApiServer.settings.tts.qwenMode,
                cloned,
            )
            call.respond(
                buildJsonObject {
                    put("engine", provider)
                    put("sampleRate", 24000)
                    put("outputSampleRate", 24000)
                    put("speakers", list.size)
                    put("provider", if (provider == EngineSettings.TTS_QWEN) "ONNX (CPU)" else if (LlamaEngine.gpuLayers > 0) LlamaEngine.backendLabel() else "cpu")
                    put("loaded", if (provider == EngineSettings.TTS_QWEN) (QwenTtsEngine.loaded || (ctx?.let { QwenVoiceStore.findBaseInt4Dir(it) } != null)) else LlamaEngine.loaded)
                    putJsonArray("effects") { VoiceEffects.VALID_EFFECTS.forEach { add(it) } }
                    put("qwenMode", ApiServer.settings.tts.qwenMode)
                    put("qwenEffect", ApiServer.settings.tts.qwenEffect)
                    putJsonArray("languages") {
                        listOf("it", "en", "fr", "es", "de", "pt", "ja", "ko", "ru", "zh").forEach { add(it) }
                    }
                    putJsonArray("voices") {
                        list.forEach { v ->
                            addJsonObject {
                                put("id", v.id)
                                put("name", v.name)
                                put("kind", v.kind)
                            }
                        }
                    }
                }
            )
        }
        get("/api/status/live") {
            call.respond(LiveStatus.snapshot(ApiServer.appContext))
        }
        get("/api/environment/check") {
            val ctx = ApiServer.appContext
            if (ctx == null) {
                call.respond(HttpStatusCode.ServiceUnavailable, buildJsonObject { put("error", "Context unavailable") })
                return@get
            }
            call.respond(EnvironmentChecker.run(ctx))
        }
        get("/api/info") {
            call.respond(
                buildJsonObject {
                    put("service", "AiLocalVoiceServer")
                    put("version", "${ApiServer.appVersion}-android")
                    put("platform", "android")
                    put("health", "/health")
                    put("dashboard", "/")
                }
            )
        }
        post("/api/service/shutdown") {
            ApiServer.onShutdown?.invoke()
            call.respond(buildJsonObject { put("stopping", true) })
        }

        // ---- System prompt profiles (same contract as desktop /api/prompts) ----
        get("/api/prompts") {
            val ctx = ApiServer.appContext ?: return@get call.respond(HttpStatusCode.ServiceUnavailable)
            call.respond(PromptStore.load(ctx))
        }
        post("/api/prompts") {
            val ctx = ApiServer.appContext ?: return@post call.respond(HttpStatusCode.ServiceUnavailable)
            val req = call.receive<PromptUpsertRequest>()
            try {
                val created = PromptStore.create(
                    ctx,
                    SystemPromptProfile(req.id ?: "", req.name, req.description, req.prompt),
                    req.setAsDefault,
                )
                ApiServer.onDataChanged?.invoke()
                call.respond(buildJsonObject {
                    put("prompt", Json.encodeToJsonElement(SystemPromptProfile.serializer(), created))
                    put("state", Json.encodeToJsonElement(PromptStoreState.serializer(), PromptStore.load(ctx)))
                })
            } catch (ex: IllegalArgumentException) {
                call.respond(HttpStatusCode.BadRequest, buildJsonObject { put("error", ex.message ?: "invalid prompt") })
            }
        }
        put("/api/prompts/{id}") {
            val ctx = ApiServer.appContext ?: return@put call.respond(HttpStatusCode.ServiceUnavailable)
            val id = call.parameters["id"] ?: return@put call.respond(HttpStatusCode.BadRequest)
            val req = call.receive<PromptUpsertRequest>()
            try {
                val updated = PromptStore.update(ctx, id, SystemPromptProfile(id, req.name, req.description, req.prompt))
                ApiServer.onDataChanged?.invoke()
                call.respond(buildJsonObject {
                    put("prompt", Json.encodeToJsonElement(SystemPromptProfile.serializer(), updated))
                    put("state", Json.encodeToJsonElement(PromptStoreState.serializer(), PromptStore.load(ctx)))
                })
            } catch (ex: NoSuchElementException) {
                call.respond(HttpStatusCode.NotFound, buildJsonObject { put("error", ex.message ?: "not found") })
            } catch (ex: IllegalArgumentException) {
                call.respond(HttpStatusCode.BadRequest, buildJsonObject { put("error", ex.message ?: "invalid") })
            }
        }
        put("/api/prompts/{id}/default") {
            val ctx = ApiServer.appContext ?: return@put call.respond(HttpStatusCode.ServiceUnavailable)
            val id = call.parameters["id"] ?: return@put call.respond(HttpStatusCode.BadRequest)
            try {
                val def = PromptStore.setDefault(ctx, id)
                ApiServer.onDataChanged?.invoke()
                call.respond(buildJsonObject {
                    put("prompt", Json.encodeToJsonElement(SystemPromptProfile.serializer(), def))
                    put("state", Json.encodeToJsonElement(PromptStoreState.serializer(), PromptStore.load(ctx)))
                })
            } catch (ex: NoSuchElementException) {
                call.respond(HttpStatusCode.NotFound, buildJsonObject { put("error", ex.message ?: "not found") })
            }
        }
        delete("/api/prompts/{id}") {
            val ctx = ApiServer.appContext ?: return@delete call.respond(HttpStatusCode.ServiceUnavailable)
            val id = call.parameters["id"] ?: return@delete call.respond(HttpStatusCode.BadRequest)
            try {
                val ok = PromptStore.delete(ctx, id)
                if (!ok) {
                    call.respond(HttpStatusCode.NotFound, buildJsonObject { put("error", "Profilo '$id' non trovato.") })
                } else {
                    ApiServer.onDataChanged?.invoke()
                    call.respond(buildJsonObject {
                        put("deleted", true)
                        put("state", Json.encodeToJsonElement(PromptStoreState.serializer(), PromptStore.load(ctx)))
                    })
                }
            } catch (ex: IllegalStateException) {
                call.respond(HttpStatusCode.BadRequest, buildJsonObject { put("error", ex.message ?: "cannot delete") })
            }
        }

        // ---- Autonomous local Qwen3-TTS cloned voices (same layout/API as desktop) ----
        get("/api/tts/qwen/voices") {
            val ctx = ApiServer.appContext ?: return@get call.respond(HttpStatusCode.ServiceUnavailable)
            call.respond(QwenVoiceStore.getInfo(ctx, ApiServer.settings.tts.qwenMode))
        }
        post("/api/tts/qwen/voices") {
            val ctx = ApiServer.appContext ?: return@post call.respond(HttpStatusCode.ServiceUnavailable)
            var name = ""
            var language = "it"
            var referenceText = ""
            var effect = "none"
            var wavBytes: ByteArray? = null
            var embBytes: ByteArray? = null
            var codesBytes: ByteArray? = null

            val mp = call.receiveMultipart()
            while (true) {
                val part = mp.readPart() ?: break
                when (part) {
                    is PartData.FormItem -> when (part.name) {
                        "name" -> name = part.value
                        "language" -> language = part.value
                        "referenceText" -> referenceText = part.value
                        "effect" -> effect = part.value
                    }
                    is PartData.FileItem -> {
                        val channel = part.provider()
                        val out = ByteArrayOutputStream()
                        val buf = ByteArray(8192)
                        while (true) {
                            val read = channel.readAvailable(buf, 0, buf.size)
                            if (read <= 0) break
                            out.write(buf, 0, read)
                        }
                        when (part.name) {
                            "embedding" -> embBytes = out.toByteArray()
                            "codes" -> codesBytes = out.toByteArray()
                            else -> wavBytes = out.toByteArray()
                        }
                    }
                    else -> {}
                }
                part.dispose?.invoke()
            }

            if (wavBytes == null || wavBytes.isEmpty()) {
                call.respond(HttpStatusCode.BadRequest, buildJsonObject { put("error", "Seleziona un file audio WAV PCM 16-bit.") })
                return@post
            }
            try {
                val created = QwenVoiceStore.create(ctx, name, language, referenceText, effect, wavBytes, embBytes, codesBytes)
                ApiServer.onDataChanged?.invoke()
                call.respond(buildJsonObject {
                    put("voice", Json.encodeToJsonElement(QwenCustomVoice.serializer(), created))
                    put("voices", Json.encodeToJsonElement(QwenVoicesInfo.serializer(), QwenVoiceStore.getInfo(ctx, ApiServer.settings.tts.qwenMode)))
                    put("encodeWarning", "Pre-codifica on-device non ancora attiva su APK: importa embedding.f32 e codes.bin dal desktop.")
                })
            } catch (ex: IllegalArgumentException) {
                call.respond(HttpStatusCode.BadRequest, buildJsonObject { put("error", ex.message ?: "audio non valido") })
            }
        }
        put("/api/tts/qwen/voices/{id}") {
            val ctx = ApiServer.appContext ?: return@put call.respond(HttpStatusCode.ServiceUnavailable)
            val id = call.parameters["id"] ?: return@put call.respond(HttpStatusCode.BadRequest)
            val req = call.receive<QwenVoiceUpdateRequest>()
            try {
                val updated = QwenVoiceStore.update(ctx, id, req.name, req.language, req.referenceText, req.effect)
                ApiServer.onDataChanged?.invoke()
                call.respond(buildJsonObject {
                    put("voice", Json.encodeToJsonElement(QwenCustomVoice.serializer(), updated))
                    put("voices", Json.encodeToJsonElement(QwenVoicesInfo.serializer(), QwenVoiceStore.getInfo(ctx, ApiServer.settings.tts.qwenMode)))
                })
            } catch (ex: NoSuchElementException) {
                call.respond(HttpStatusCode.NotFound, buildJsonObject { put("error", ex.message ?: "not found") })
            }
        }
        delete("/api/tts/qwen/voices/{id}") {
            val ctx = ApiServer.appContext ?: return@delete call.respond(HttpStatusCode.ServiceUnavailable)
            val id = call.parameters["id"] ?: return@delete call.respond(HttpStatusCode.BadRequest)
            val deleted = QwenVoiceStore.delete(ctx, id)
            if (deleted) {
                ApiServer.onDataChanged?.invoke()
                call.respond(buildJsonObject {
                    put("deleted", true)
                    put("voices", Json.encodeToJsonElement(QwenVoicesInfo.serializer(), QwenVoiceStore.getInfo(ctx, ApiServer.settings.tts.qwenMode)))
                })
            } else {
                call.respond(HttpStatusCode.NotFound, buildJsonObject { put("error", "Voce '$id' non trovata.") })
            }
        }
        get("/api/tts/qwen/voices/{id}/audio") {
            val ctx = ApiServer.appContext ?: return@get call.respond(HttpStatusCode.ServiceUnavailable)
            val id = call.parameters["id"] ?: return@get call.respond(HttpStatusCode.BadRequest)
            val file = QwenVoiceStore.getReferenceAudioFile(ctx, id)
            if (file == null || !file.isFile) {
                call.respond(HttpStatusCode.NotFound, buildJsonObject { put("error", "Audio di riferimento non trovato.") })
            } else {
                call.respondFile(file)
            }
        }
        get("/api/tts/qwen/voices/{id}/export") {
            val ctx = ApiServer.appContext ?: return@get call.respond(HttpStatusCode.ServiceUnavailable)
            val id = call.parameters["id"] ?: return@get call.respond(HttpStatusCode.BadRequest)
            val bytes = QwenVoiceStore.exportZip(ctx, id)
            if (bytes == null) {
                call.respond(HttpStatusCode.NotFound, buildJsonObject { put("error", "Voce '$id' non trovata.") })
            } else {
                call.response.headers.append("Content-Disposition", "attachment; filename=\"${id}-qwen-voice.zip\"")
                call.respondBytes(bytes, ContentType("application", "zip"))
            }
        }
        post("/api/tts/qwen/voices/import") {
            val ctx = ApiServer.appContext ?: return@post call.respond(HttpStatusCode.ServiceUnavailable)
            var zipBytes: ByteArray? = null
            var fileName = "imported"
            val mp = call.receiveMultipart()
            while (true) {
                val part = mp.readPart() ?: break
                if (part is PartData.FileItem) {
                    fileName = part.originalFileName?.substringBeforeLast('.')?.replace("-qwen-voice", "") ?: "imported"
                    val channel = part.provider()
                    val out = ByteArrayOutputStream()
                    val buf = ByteArray(8192)
                    while (true) {
                        val read = channel.readAvailable(buf, 0, buf.size)
                        if (read <= 0) break
                        out.write(buf, 0, read)
                    }
                    zipBytes = out.toByteArray()
                }
                part.dispose?.invoke()
            }
            if (zipBytes == null || zipBytes.isEmpty()) {
                call.respond(HttpStatusCode.BadRequest, buildJsonObject { put("error", "Seleziona un archivio .zip della voce.") })
                return@post
            }
            try {
                val imported = QwenVoiceStore.importZip(ctx, zipBytes, fileName)
                ApiServer.onDataChanged?.invoke()
                call.respond(buildJsonObject {
                    put("voice", Json.encodeToJsonElement(QwenCustomVoice.serializer(), imported))
                    put("voices", Json.encodeToJsonElement(QwenVoicesInfo.serializer(), QwenVoiceStore.getInfo(ctx, ApiServer.settings.tts.qwenMode)))
                })
            } catch (ex: IllegalArgumentException) {
                call.respond(HttpStatusCode.BadRequest, buildJsonObject { put("error", ex.message ?: "ZIP non valido") })
            }
        }
        post("/api/tts/qwen/voices/{id}/encode") {
            call.respond(
                HttpStatusCode.ServiceUnavailable,
                buildJsonObject {
                    put("error", "Pre-codifica on-device (ONNX ECAPA-TDNN + Tokenizer) non ancora integrata nell'APK Android. Puoi importare embedding.f32 e codes.bin dal server desktop oppure caricare solo il WAV 24 kHz.")
                }
            )
        }
        post("/api/tts/qwen/voices/encode-all") {
            call.respond(
                HttpStatusCode.ServiceUnavailable,
                buildJsonObject {
                    put("error", "Pre-codifica on-device non ancora integrata nell'APK Android. Importa embedding.f32 e codes.bin dal server desktop.")
                }
            )
        }
        get("/api/log") {
            call.respondText(ApiServer.logProvider?.invoke() ?: "")
        }
        get("/v1/models") {
            call.respond(
                buildJsonObject {
                    put("object", "list")
                    putJsonArray("data") {
                        listOf("local-llm", "local-omni", "lfm3-omni").forEach { id ->
                            addJsonObject {
                                put("id", id); put("object", "model")
                                put("created", System.currentTimeMillis() / 1000)
                                put("owned_by", "local-ai-server")
                            }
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
            val opId = LiveStatus.begin("POST", "/v1/chat/completions")
            try {
                val messages = ArrayList<Pair<String, String>>(request.messages.size + 1)
                val ctx = ApiServer.appContext
                val effectivePrompt = if (ctx != null) {
                    PromptStore.resolve(ctx, request.system_prompt_id ?: ApiServer.settings.llm.defaultPromptId, ApiServer.settings.llm.systemPrompt.ifBlank { null })
                } else {
                    ApiServer.settings.llm.systemPrompt.ifBlank { systemPrompt }
                }
                if (effectivePrompt.isNotBlank() && request.messages.none { it.role == "system" }) {
                    messages.add(Pair("system", effectivePrompt))
                }
                for (message in request.messages) messages.add(Pair(message.role, message.content))
                val temp = request.temperature ?: ApiServer.settings.llm.temperature
                val answer = LlamaEngine.chat(messages, request.max_tokens ?: 256, temp)
                val id = "chatcmpl-" + UUID.randomUUID().toString().take(8)
                val created = System.currentTimeMillis() / 1000
                val model = request.model?.ifBlank { "local-llm" } ?: "local-llm"
                if (request.stream) {
                    val c1 = buildJsonObject {
                        put("id", id); put("object", "chat.completion.chunk"); put("created", created); put("model", model)
                        putJsonArray("choices") {
                            addJsonObject {
                                put("index", 0)
                                putJsonObject("delta") { put("role", "assistant"); put("content", answer) }
                            }
                        }
                    }
                    val c2 = buildJsonObject {
                        put("id", id); put("object", "chat.completion.chunk"); put("created", created); put("model", model)
                        putJsonArray("choices") {
                            addJsonObject {
                                put("index", 0)
                                putJsonObject("delta") {}
                                put("finish_reason", "stop")
                            }
                        }
                    }
                    call.respondText("data: $c1\n\ndata: $c2\n\ndata: [DONE]\n\n", ContentType("text", "event-stream"))
                } else {
                    call.respond(
                        buildJsonObject {
                            put("id", id); put("object", "chat.completion"); put("created", created); put("model", model)
                            putJsonArray("choices") {
                                addJsonObject {
                                    put("index", 0)
                                    putJsonObject("message") { put("role", "assistant"); put("content", answer) }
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
            } finally {
                LiveStatus.end(opId)
            }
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
            when (form.responseFormat?.lowercase()) {
                "text" -> call.respondText(text, ContentType.Text.Plain)
                "verbose_json" -> call.respond(buildJsonObject {
                    put("text", text)
                    put("language", form.language ?: "auto")
                    put("duration", ms)
                })
                else -> call.respond(buildJsonObject {
                    put("text", text)
                    put("success", true)
                    put("language", form.language ?: "auto")
                    put("duration", ms)
                })
            }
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
            when (form.responseFormat?.lowercase()) {
                "text" -> call.respondText(text, ContentType.Text.Plain)
                "verbose_json" -> call.respond(buildJsonObject {
                    put("text", text)
                    put("language", form.language ?: "auto")
                    put("duration", ms)
                })
                else -> call.respond(buildJsonObject {
                    put("text", text)
                    put("success", true)
                    put("language", form.language ?: "auto")
                    put("duration", ms)
                })
            }
        }

        // Voicebox-compatible: exposes local QwenVoiceStore profiles with PC-matching fields.
        get("/profiles") {
            val ctx = ApiServer.appContext
            val profiles = ctx?.let { QwenVoiceStore.list(it) } ?: emptyList()
            call.respond(
                buildJsonArray {
                    profiles.forEachIndexed { idx, v ->
                        addJsonObject {
                            put("id", idx + 1)
                            put("name", v.name)
                            put("voiceFile", "clone:${v.id}")
                            put("language", v.language)
                            put("provider", "qwen")
                            put("createdAt", v.createdAt)
                        }
                    }
                }
            )
        }

        post("/generate") {
            val request = call.receive<GenerateRequest>()
            if (request.text.isBlank()) {
                call.respond(HttpStatusCode.BadRequest, buildJsonObject { put("error", "text is required") })
                return@post
            }
            val voice = request.profileId?.takeIf { it.isNotBlank() && it != "default" }
                ?: ApiServer.settings.tts.voice.ifBlank { "female" }
            val language = request.language?.takeIf { it.isNotBlank() && it != "auto" }
                ?: ApiServer.settings.tts.language.ifBlank { "it" }
            val opId = LiveStatus.begin("POST", "/generate")
            val wav = try {
                synthesizeSpeech(
                    request.text,
                    voice,
                    language,
                    effect = ApiServer.settings.tts.qwenEffect,
                    speed = ApiServer.settings.tts.speed,
                )
            } catch (ex: IllegalStateException) {
                call.respond(HttpStatusCode.ServiceUnavailable, buildJsonObject { put("error", ex.message ?: "TTS non disponibile") })
                return@post
            } catch (ex: Throwable) {
                call.respond(HttpStatusCode.InternalServerError, buildJsonObject { put("error", ex.message ?: ex.javaClass.simpleName) })
                return@post
            } finally {
                LiveStatus.end(opId)
            }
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
            val requestedVoice = request.voice?.takeIf { it.isNotBlank() && it != "default" }
                ?: ApiServer.settings.tts.voice.ifBlank { "female" }
            val opId = LiveStatus.begin("POST", "/v1/audio/speech")
            try {
                val language = request.language?.takeIf { it.isNotBlank() && it != "auto" }
                    ?: ApiServer.settings.tts.language.ifBlank { "it" }
                val speed = request.speed ?: ApiServer.settings.tts.speed
                val wav = synthesizeSpeech(
                    request.input,
                    requestedVoice,
                    language,
                    effect = request.effect ?: ApiServer.settings.tts.qwenEffect,
                    speed = speed,
                )
                call.respondBytes(wav, ContentType("audio", "wav"))
            } catch (ex: IllegalStateException) {
                call.respond(HttpStatusCode.ServiceUnavailable, buildJsonObject { put("error", ex.message ?: "TTS non disponibile") })
            } catch (ex: IllegalArgumentException) {
                call.respond(HttpStatusCode.BadRequest, buildJsonObject { put("error", ex.message ?: "richiesta non valida") })
            } catch (ex: Throwable) {
                call.respond(HttpStatusCode.InternalServerError, buildJsonObject { put("error", ex.message ?: ex.javaClass.simpleName) })
            } finally {
                LiveStatus.end(opId)
            }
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

            val opId = LiveStatus.begin("POST", "/v1/voice/chat")
            try {
                val chatId = form.chatId?.takeIf { it.isNotBlank() } ?: UUID.randomUUID().toString()
                val history = ChatHistory.forChat(chatId)
                var omniUserText = ""
                try { omniUserText = LlamaEngine.transcribe(form.pcm, form.language).trim() }
                catch (e: Exception) { android.util.Log.w("ApiServer", "voice chat: transcript unavailable", e) }
                if (omniUserText.isNotEmpty()) history.add(ChatMessage("user", omniUserText))

                val turns = ArrayList<Pair<String, String>>(history.size + 1)
                val ctx = ApiServer.appContext
                val effectivePrompt = if (ctx != null) {
                    PromptStore.resolve(ctx, form.promptId ?: ApiServer.settings.llm.defaultPromptId, ApiServer.settings.llm.systemPrompt.ifBlank { null })
                } else {
                    ApiServer.settings.llm.systemPrompt.ifBlank { systemPrompt }
                }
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
                val wav = synthesizeSpeech(answer, voice, language)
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
            } finally {
                LiveStatus.end(opId)
            }
        }
    }

    /**
     * Unified local-only TTS router (no remote server forwarding / no failover):
     * - Qwen3-TTS Base INT4 runs locally on-device (ONNX Runtime CPU, zero-copy native KV-cache).
     * - LFM3-Omni runs locally on-device (llama.cpp /tts).
     */
    internal fun synthesizeSpeech(
        text: String,
        voice: String,
        language: String,
        effect: String? = null,
        speed: Float = 1.0f,
    ): ByteArray {
        val cleanVoice = voice.trim()
        if (cleanVoice.startsWith("design:", ignoreCase = true) || cleanVoice.startsWith("(")) {
            throw IllegalArgumentException(
                "Le voci Voice Design / VoxCPM2 non sono supportate su Android: usa una voce Qwen3-TTS o LFM3-Omni locale."
            )
        }

        val isPreset = QwenVoiceStore.isPresetVoice(cleanVoice)
        val useQwen = ApiServer.settings.tts.provider == EngineSettings.TTS_QWEN ||
            cleanVoice.startsWith("clone:", ignoreCase = true) ||
            isPreset

        if (!useQwen) {
            if (!LlamaEngine.loaded) throw IllegalStateException("Il modello omni non è caricato")
            val raw = LlamaEngine.speak(text, cleanVoice, language)
            return VoiceEffects.apply(raw, effect, speed)
        }

        return synthesizeLocalQwen(text, cleanVoice, language, effect, speed)
    }

    private fun synthesizeLocalQwen(
        text: String,
        cleanVoice: String,
        language: String,
        effect: String? = null,
        speed: Float = 1.0f,
    ): ByteArray {
        val isPreset = QwenVoiceStore.isPresetVoice(cleanVoice)

        val ctx = ApiServer.appContext ?: throw IllegalStateException("Context Android non disponibile.")
        val baseDir = QwenVoiceStore.findBaseInt4Dir(ctx)
            ?: throw IllegalStateException("Modello QwenTTS-Base-int4 non trovato in Download/LFM3/QwenTTS-Base-int4.")

        if (!QwenTtsEngine.loaded) {
            val ok = QwenTtsEngine.load(baseDir, ApiServer.settings.threads.coerceIn(2, 6))
            if (!ok) {
                throw IllegalStateException("Impossibile caricare QwenTTS-Base-int4: ${QwenTtsEngine.lastError ?: "errore sconosciuto"}")
            }
        }

        // 1. Check built-in preset voice first (ryan, serena, vivian, aiden, eric, dylan, uncle_fu, ono_anna, sohee).
        if (!cleanVoice.startsWith("clone:", ignoreCase = true) && isPreset) {
            val presetEmb = QwenVoiceStore.loadPresetEmbedding(ctx, cleanVoice)
                ?: throw IllegalStateException("Embedding preset '$cleanVoice' non trovato nell'APK.")
            val dialect = QwenVoiceStore.PRESET_DIALECTS[cleanVoice.lowercase()]
            val raw = QwenTtsEngine.synthesize(
                text = text,
                speakerEmbedding = presetEmb,
                refText = null,
                refAudioCodes = null,
                refAudioFrames = 0,
                language = language.ifBlank { "it" },
                speakerDialect = dialect,
            )
            val fx = effect?.takeIf { it.isNotBlank() && it != "none" } ?: ApiServer.settings.tts.qwenEffect
            return VoiceEffects.apply(raw, fx, speed)
        }

        // 2. Cloned voice (clone:<id> or fallback).
        val profile = QwenVoiceStore.get(ctx, cleanVoice)
            ?: QwenVoiceStore.list(ctx).firstOrNull()
            ?: run {
                // Final fallback: default to "ryan" preset if no cloned voices exist.
                val fallbackEmb = QwenVoiceStore.loadPresetEmbedding(ctx, "ryan")
                    ?: throw IllegalArgumentException("Nessuna voce trovata. Importa una voce clonata o usa un preset (ryan, serena, ...).")
                val raw = QwenTtsEngine.synthesize(
                    text = text,
                    speakerEmbedding = fallbackEmb,
                    refText = null,
                    refAudioCodes = null,
                    refAudioFrames = 0,
                    language = language.ifBlank { "it" },
                )
                return VoiceEffects.apply(raw, effect ?: ApiServer.settings.tts.qwenEffect, speed)
            }

        val embedding = QwenVoiceStore.loadEmbedding(ctx, profile.id)
            ?: throw IllegalStateException("La voce '${profile.name}' non ha embedding.f32. Importa il pacchetto ZIP dal server PC.")

        val codesPair = QwenVoiceStore.loadAudioCodes(ctx, profile.id)
        val raw = QwenTtsEngine.synthesize(
            text = text,
            speakerEmbedding = embedding,
            refText = profile.referenceText.ifBlank { null },
            refAudioCodes = codesPair?.first,
            refAudioFrames = codesPair?.second ?: 0,
            language = language.ifBlank { profile.language },
        )
        val fx = if (profile.effect.isNotBlank() && profile.effect != "none") profile.effect
        else effect ?: ApiServer.settings.tts.qwenEffect
        return VoiceEffects.apply(raw, fx, speed)
    }

    /** Reads a multipart form: the `file` (a 16 kHz WAV) and the optional fields. */
    private suspend fun readAudioForm(call: ApplicationCall): AudioForm? {
        var pcm: ByteArray? = null
        var language: String? = null
        var chatId: String? = null
        var voice: String? = null
        var promptId: String? = null
        var responseFormat: String? = null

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
                    "system_prompt_id", "prompt_id" -> promptId = part.value
                    "response_format" -> responseFormat = part.value
                }
                else -> { }
            }
            part.dispose?.invoke()
        }

        val audio = pcm ?: return null
        return AudioForm(audio, language, chatId, voice, promptId, responseFormat)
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