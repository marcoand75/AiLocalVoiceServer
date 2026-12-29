package dev.ailocalvoiceserver.android

import android.Manifest
import android.content.ClipData
import android.content.ClipboardManager
import android.content.Context
import android.content.pm.PackageManager
import android.media.AudioFormat
import android.media.AudioRecord
import android.media.MediaRecorder
import androidx.compose.animation.AnimatedVisibility
import androidx.compose.animation.core.RepeatMode
import androidx.compose.animation.core.animateFloat
import androidx.compose.animation.core.infiniteRepeatable
import androidx.compose.animation.core.rememberInfiniteTransition
import androidx.compose.animation.core.tween
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.horizontalScroll
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.automirrored.filled.Send
import androidx.compose.material.icons.automirrored.filled.VolumeUp
import androidx.compose.material.icons.filled.Close
import androidx.compose.material.icons.filled.ContentCopy
import androidx.compose.material.icons.filled.DeleteSweep
import androidx.compose.material.icons.filled.ExpandLess
import androidx.compose.material.icons.filled.ExpandMore
import androidx.compose.material.icons.filled.Mic
import androidx.compose.material.icons.filled.RecordVoiceOver
import androidx.compose.material.icons.filled.Stop
import androidx.compose.material.icons.filled.Tune
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.draw.scale
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.font.FontFamily
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.core.content.ContextCompat
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import java.io.ByteArrayOutputStream
import java.util.concurrent.atomic.AtomicBoolean
import kotlin.math.sqrt

/**
 * Interactive Push-To-Talk 16 kHz mono PCM16 recorder with live RMS level, elapsed timer,
 * clean stop-and-send, cancel, and a 25-second safety limit.
 */
internal class PttRecorder {
    private val active = AtomicBoolean(false)
    private val cancelled = AtomicBoolean(false)
    private var record: AudioRecord? = null
    private var thread: Thread? = null
    private var output = ByteArrayOutputStream()

    @Volatile
    var rmsLevel: Float = 0f
        private set

    @Volatile
    var startTimeMs: Long = 0L
        private set

    @Volatile
    private var onAutoMax: (() -> Unit)? = null

    val isRecording: Boolean get() = active.get()

    @Suppress("MissingPermission")
    fun start(maxSeconds: Int = 25, onMaxReached: (() -> Unit)? = null): Boolean {
        if (active.get()) return false
        val rate = 16000
        val min = AudioRecord.getMinBufferSize(rate, AudioFormat.CHANNEL_IN_MONO, AudioFormat.ENCODING_PCM_16BIT)
        val bufferSize = maxOf(min * 2, rate)
        val ar = try {
            AudioRecord(
                MediaRecorder.AudioSource.VOICE_RECOGNITION,
                rate,
                AudioFormat.CHANNEL_IN_MONO,
                AudioFormat.ENCODING_PCM_16BIT,
                bufferSize,
            )
        } catch (_: Throwable) {
            AudioRecord(
                MediaRecorder.AudioSource.MIC,
                rate,
                AudioFormat.CHANNEL_IN_MONO,
                AudioFormat.ENCODING_PCM_16BIT,
                bufferSize,
            )
        }
        if (ar.state != AudioRecord.STATE_INITIALIZED) {
            ar.release()
            return false
        }

        output = ByteArrayOutputStream()
        cancelled.set(false)
        active.set(true)
        rmsLevel = 0f
        startTimeMs = System.currentTimeMillis()
        onAutoMax = onMaxReached
        record = ar

        ar.startRecording()
        val maxMs = maxSeconds * 1000L
        thread = Thread {
            val buf = ShortArray(1024)
            try {
                while (active.get() && !cancelled.get()) {
                    val read = ar.read(buf, 0, buf.size)
                    if (read > 0) {
                        var sumSq = 0.0
                        val bytes = ByteArray(read * 2)
                        for (i in 0 until read) {
                            val s = buf[i]
                            sumSq += (s / 32768.0) * (s / 32768.0)
                            bytes[i * 2] = (s.toInt() and 0xFF).toByte()
                            bytes[i * 2 + 1] = ((s.toInt() shr 8) and 0xFF).toByte()
                        }
                        output.write(bytes)
                        val rms = sqrt(sumSq / read).toFloat()
                        rmsLevel = (rms * 5.0f).coerceIn(0f, 1f)
                    }
                    if (System.currentTimeMillis() - startTimeMs >= maxMs) {
                        active.set(false)
                        onAutoMax?.invoke()
                        break
                    }
                }
            } finally {
                runCatching { ar.stop() }
                runCatching { ar.release() }
                rmsLevel = 0f
            }
        }.apply {
            name = "ptt-recorder"
            isDaemon = true
            start()
        }
        return true
    }

    /** Stops recording and returns the captured 16 kHz mono PCM16 WAV (empty if cancelled/too short). */
    fun stop(): ByteArray {
        val wasRunning = active.getAndSet(false)
        if (!wasRunning && thread == null) return ByteArray(0)
        runCatching { thread?.join(1500) }
        thread = null
        record = null
        if (cancelled.get()) {
            output.reset()
            return ByteArray(0)
        }
        val pcm = output.toByteArray()
        output.reset()
        // Ignore accidental micro-taps under ~0.3 s (9600 bytes at 16 kHz PCM16).
        if (pcm.size < 9600) return ByteArray(0)
        return Wav.wrap(pcm, 16000, 1, 16)
    }

    fun cancel() {
        cancelled.set(true)
        active.set(false)
        runCatching { thread?.join(1000) }
        thread = null
        record = null
        output.reset()
        rmsLevel = 0f
    }
}

/** Rich chat message item displayed inside the mobile Playground. */
internal data class PlaygroundMessage(
    val id: Long = System.nanoTime(),
    val role: String, // "user" | "assistant"
    val text: String,
    val meta: String = "",
    val cachedWav: ByteArray? = null,
    val cachedKey: String = "",
)

private val PLAYGROUND_LANGUAGES = listOf(
    "it" to "IT",
    "en" to "EN",
    "fr" to "FR",
    "es" to "ES",
    "de" to "DE",
    "pt" to "PT",
    "ja" to "JA",
    "ko" to "KO",
    "ru" to "RU",
    "zh" to "ZH",
)

/**
 * Full-featured mobile Playground + Chat screen mirroring the desktop Playground:
 * - Collapsible quick-settings bar (Prompt, Language, Engine, Qwen mode, Voice, Effect, Speed)
 * - Mode switch: "Chat LLM" (LLM + optional auto-TTS) or "Solo Voce" (direct TTS, works even without LFM3-Omni!)
 * - Real interactive Push-To-Talk (tap to start/stop with live level bar, timer, and cancel)
 * - Per-message Play/Stop (cached WAV or synthesize on-demand with the currently selected voice) & Copy
 */
@OptIn(ExperimentalMaterial3Api::class)
@Composable
internal fun PlaygroundChatScreen(
    modifier: Modifier,
    loaded: Boolean,
    chat: List<PlaygroundMessage>,
    onChatChange: (List<PlaygroundMessage>) -> Unit,
    draft: String,
    onDraft: (String) -> Unit,
    busy: Boolean,
    onBusyChange: (Boolean) -> Unit,
    promptVersion: Int,
    selectedPromptId: String,
    onSelectPrompt: (String) -> Unit,
    customSystemPrompt: String,
    temperature: Float,
    language: String,
    onLanguage: (String) -> Unit,
    ttsProvider: String,
    onTtsProvider: (String) -> Unit,
    qwenMode: String,
    onQwenMode: (String) -> Unit,
    qwenEffect: String,
    onQwenEffect: (String) -> Unit,
    voice: String,
    onVoice: (String) -> Unit,
    speed: Float,
    onSpeed: (Float) -> Unit,
    omniVoices: List<String>,
    voicesVersion: Int,
    onClearChats: () -> Unit,
    onMessage: (String) -> Unit,
) {
    val context = LocalContext.current
    val scope = rememberCoroutineScope()
    val scrollState = rememberScrollState()

    val promptState = remember(promptVersion) { PromptStore.load(context) }
    val qwenInfo = remember(voicesVersion, qwenMode) { QwenVoiceStore.getInfo(context, qwenMode) }
    val availableVoices = remember(ttsProvider, qwenMode, omniVoices, qwenInfo.cloned) {
        VoiceCatalog.forProvider(ttsProvider, omniVoices, qwenMode, qwenInfo.cloned)
    }

    var configExpanded by remember { mutableStateOf(false) }
    var ttsOnlyMode by remember { mutableStateOf(!loaded && qwenInfo.baseAvailable) }
    var autoSpeak by remember { mutableStateOf(true) }
    var phaseText by remember { mutableStateOf("") }
    var playingMsgId by remember { mutableStateOf<Long?>(null) }

    // Push-to-talk state
    val recorder = remember { PttRecorder() }
    var isRecording by remember { mutableStateOf(false) }
    var recElapsedMs by remember { mutableStateOf(0L) }
    var recLevel by remember { mutableStateOf(0f) }

    // Keep voice valid when engine/mode switches.
    LaunchedEffect(availableVoices) {
        if (availableVoices.isNotEmpty() && availableVoices.none { it.id.equals(voice, ignoreCase = true) }) {
            onVoice(availableVoices.first().id)
        }
    }

    // Release recorder cleanly if tab changes.
    DisposableEffect(Unit) {
        onDispose {
            if (recorder.isRecording) recorder.cancel()
        }
    }

    // Live timer + RMS polling while recording.
    LaunchedEffect(isRecording) {
        while (isRecording) {
            recElapsedMs = (System.currentTimeMillis() - recorder.startTimeMs).coerceAtLeast(0L)
            recLevel = recorder.rmsLevel
            delay(60)
        }
        recElapsedMs = 0L
        recLevel = 0f
    }

    LaunchedEffect(chat.size, phaseText) {
        scrollState.animateScrollTo(scrollState.maxValue)
    }

    val currentVoiceLabel = remember(voice, availableVoices) {
        availableVoices.firstOrNull { it.id.equals(voice, ignoreCase = true) }?.name ?: voice
    }
    val currentVoiceKey = "$ttsProvider|$voice|$language|$qwenEffect|${"%.2f".format(speed)}"
    val currentPromptName = promptState.prompts.firstOrNull { it.id.equals(selectedPromptId, ignoreCase = true) }?.name
        ?: selectedPromptId

    val qwenReady = qwenInfo.baseAvailable || QwenTtsEngine.loaded
    val canSpeak = when {
        ttsProvider == EngineSettings.TTS_QWEN || voice.startsWith("clone:") || QwenVoiceStore.isPresetVoice(voice) ->
            qwenReady
        else -> loaded
    }

    fun playAudio(msgId: Long, wav: ByteArray) {
        playingMsgId = msgId
        Player.play(context, wav) {
            if (playingMsgId == msgId) playingMsgId = null
        }
    }

    fun synthesizeForMessage(text: String, msgId: Long?, updateChat: Boolean = true) {
        if (!canSpeak) {
            onMessage(
                if (ttsProvider == EngineSettings.TTS_QWEN) "QwenTTS-Base-int4 non trovato in Download/LFM3/."
                else "Avvia prima il motore LFM3-Omni."
            )
            return
        }
        onBusyChange(true)
        val engineLabel = if (ttsProvider == EngineSettings.TTS_QWEN) "Qwen3-TTS" else "Omni"
        phaseText = "🔊 Sintesi ($engineLabel · $currentVoiceLabel)…"
        scope.launch {
            val t0 = System.currentTimeMillis()
            try {
                val wav = withContext(Dispatchers.Default) {
                    ApiServer.synthesizeSpeech(
                        text = text,
                        voice = voice,
                        language = language,
                        effect = qwenEffect,
                        speed = speed,
                    )
                }
                val sec = (System.currentTimeMillis() - t0) / 1000.0
                val durSec = ((wav.size - 44).coerceAtLeast(0)) / (24000.0 * 2.0)
                val targetId = msgId ?: System.nanoTime()
                if (updateChat) {
                    val idx = chat.indexOfFirst { it.id == msgId }
                    if (idx >= 0) {
                        val updated = chat.toMutableList()
                        val prev = updated[idx]
                        updated[idx] = prev.copy(
                            cachedWav = wav,
                            cachedKey = currentVoiceKey,
                            meta = (if (prev.meta.isNotBlank()) "${prev.meta} · " else "") +
                                "$currentVoiceLabel %.1fs audio (%.1fs)".format(durSec, sec),
                        )
                        onChatChange(updated)
                    } else {
                        onChatChange(
                            chat + PlaygroundMessage(
                                id = targetId,
                                role = "assistant",
                                text = text,
                                meta = "$currentVoiceLabel · $language · $qwenEffect · %.1fs audio in %.1fs".format(durSec, sec),
                                cachedWav = wav,
                                cachedKey = currentVoiceKey,
                            )
                        )
                    }
                }
                playAudio(targetId, wav)
            } catch (t: Throwable) {
                LogFile.append("playground", "tts error: ${t.message}")
                onMessage(t.message ?: "Errore sintesi vocale")
            } finally {
                phaseText = ""
                onBusyChange(false)
            }
        }
    }

    fun sendText() {
        val text = draft.trim()
        if (text.isEmpty() || busy) return
        onDraft("")

        if (ttsOnlyMode) {
            synthesizeForMessage(text, msgId = null, updateChat = true)
            return
        }

        if (!loaded) {
            onMessage("Avvia LFM3-Omni oppure passa alla modalità 'Solo Voce'.")
            return
        }

        val userMsg = PlaygroundMessage(role = "user", text = text, meta = language.uppercase())
        val updatedChat = chat + userMsg
        onChatChange(updatedChat)
        onBusyChange(true)
        phaseText = "💭 Risposta LLM ($currentPromptName)…"

        scope.launch {
            try {
                val activePrompt = PromptStore.resolve(context, selectedPromptId, customSystemPrompt.ifBlank { null })
                val turns = buildList {
                    add("system" to activePrompt)
                    updatedChat.takeLast(12).forEach { add(it.role to it.text) }
                }
                val answer = withContext(Dispatchers.Default) {
                    LlamaEngine.chat(turns, 256, temperature)
                }
                val baseMeta = if (LlamaEngine.lastTokens > 0) {
                    "${LlamaEngine.lastTokens} tok · %.1f tok/s".format(LlamaEngine.lastTps)
                } else ""
                val msgId = System.nanoTime()
                var newWav: ByteArray? = null
                var finalMeta = baseMeta
                if (autoSpeak && canSpeak && answer.isNotBlank()) {
                    phaseText = "🔊 Sintesi ($currentVoiceLabel)…"
                    val t0 = System.currentTimeMillis()
                    newWav = runCatching {
                        withContext(Dispatchers.Default) {
                            ApiServer.synthesizeSpeech(answer, voice, language, effect = qwenEffect, speed = speed)
                        }
                    }.onFailure {
                        LogFile.append("playground", "auto-tts error: ${it.message}")
                        onMessage("Audio non generato: ${it.message}")
                    }.getOrNull()
                    if (newWav != null) {
                        val genSec = (System.currentTimeMillis() - t0) / 1000.0
                        finalMeta = listOf(baseMeta, "$currentVoiceLabel (%.1fs)".format(genSec))
                            .filter { it.isNotBlank() }.joinToString(" · ")
                    }
                }
                val assistantMsg = PlaygroundMessage(
                    id = msgId,
                    role = "assistant",
                    text = answer,
                    meta = finalMeta,
                    cachedWav = newWav,
                    cachedKey = if (newWav != null) currentVoiceKey else "",
                )
                onChatChange(updatedChat + assistantMsg)
                if (newWav != null) playAudio(msgId, newWav)
            } catch (t: Throwable) {
                LogFile.append("chat", "chat error: ${t.message}")
                onMessage(t.message ?: Lang.s("android.loadError", "errore"))
            } finally {
                phaseText = ""
                onBusyChange(false)
            }
        }
    }

    fun processRecordedWav(wav: ByteArray) {
        if (wav.size <= 44) {
            onMessage("Registrazione troppo breve.")
            return
        }
        onBusyChange(true)
        phaseText = "📝 Trascrizione vocale (${language.uppercase()})…"
        scope.launch {
            try {
                val pcm = withContext(Dispatchers.Default) { Pcm.wavToPcm16(wav) }
                val userText = withContext(Dispatchers.Default) {
                    LlamaEngine.transcribe(pcm, language).trim()
                }
                if (userText.isBlank()) {
                    onMessage("Nessun parlato rilevato.")
                    return@launch
                }

                val userMsg = PlaygroundMessage(role = "user", text = userText, meta = "🎤 ${language.uppercase()}")
                val afterUser = chat + userMsg
                onChatChange(afterUser)

                if (ttsOnlyMode) {
                    phaseText = "🔊 Ripeto con $currentVoiceLabel…"
                    val outWav = withContext(Dispatchers.Default) {
                        ApiServer.synthesizeSpeech(userText, voice, language, effect = qwenEffect, speed = speed)
                    }
                    val aId = System.nanoTime()
                    onChatChange(
                        afterUser + PlaygroundMessage(
                            id = aId,
                            role = "assistant",
                            text = userText,
                            meta = "Eco TTS · $currentVoiceLabel",
                            cachedWav = outWav,
                            cachedKey = currentVoiceKey,
                        )
                    )
                    playAudio(aId, outWav)
                    return@launch
                }

                phaseText = "💭 Risposta LLM ($currentPromptName)…"
                val activePrompt = PromptStore.resolve(context, selectedPromptId, customSystemPrompt.ifBlank { null })
                val turns = buildList {
                    add("system" to activePrompt)
                    afterUser.takeLast(12).forEach { add(it.role to it.text) }
                }
                val answer = withContext(Dispatchers.Default) {
                    LlamaEngine.chat(turns, 256, temperature)
                }
                val baseMeta = if (LlamaEngine.lastTokens > 0) {
                    "${LlamaEngine.lastTokens} tok · %.1f tok/s".format(LlamaEngine.lastTps)
                } else ""

                var speech: ByteArray? = null
                var finalMeta = baseMeta
                if (autoSpeak && canSpeak && answer.isNotBlank()) {
                    phaseText = "🔊 Sintesi ($currentVoiceLabel)…"
                    val t0 = System.currentTimeMillis()
                    speech = withContext(Dispatchers.Default) {
                        ApiServer.synthesizeSpeech(answer, voice, language, effect = qwenEffect, speed = speed)
                    }
                    finalMeta = listOf(baseMeta, "$currentVoiceLabel (%.1fs)".format((System.currentTimeMillis() - t0) / 1000.0))
                        .filter { it.isNotBlank() }.joinToString(" · ")
                }
                val aId = System.nanoTime()
                onChatChange(
                    afterUser + PlaygroundMessage(
                        id = aId,
                        role = "assistant",
                        text = answer,
                        meta = finalMeta,
                        cachedWav = speech,
                        cachedKey = if (speech != null) currentVoiceKey else "",
                    )
                )
                if (speech != null) playAudio(aId, speech)
            } catch (t: Throwable) {
                LogFile.append("voice", "ptt error: ${t.message}")
                onMessage(t.message ?: "Errore push-to-talk")
            } finally {
                phaseText = ""
                onBusyChange(false)
            }
        }
    }

    fun togglePtt() {
        if (isRecording) {
            isRecording = false
            val wav = recorder.stop()
            processRecordedWav(wav)
            return
        }
        if (!loaded) {
            onMessage("Avvia prima LFM3-Omni per usare il riconoscimento vocale (STT).")
            return
        }
        if (ContextCompat.checkSelfPermission(context, Manifest.permission.RECORD_AUDIO)
            != PackageManager.PERMISSION_GRANTED
        ) {
            onMessage(Lang.s("android.micPermissionRequired", "Concedi il permesso microfono nelle impostazioni dell'app."))
            return
        }
        Player.stop()
        playingMsgId = null
        val ok = recorder.start(maxSeconds = 25) {
            scope.launch(Dispatchers.Main) {
                if (isRecording) {
                    isRecording = false
                    val wav = recorder.stop()
                    processRecordedWav(wav)
                }
            }
        }
        if (ok) {
            isRecording = true
        } else {
            onMessage(Lang.s("android.micUnavailable", "Microfono non disponibile."))
        }
    }

    Column(
        modifier = modifier
            .fillMaxSize()
            .padding(horizontal = 12.dp, vertical = 8.dp),
        verticalArrangement = Arrangement.spacedBy(8.dp),
    ) {
        // ---- Top Playground Control Summary & Collapsible Drawer ----
        Card(
            colors = CardDefaults.cardColors(containerColor = MaterialTheme.colorScheme.surfaceContainerHigh),
            shape = RoundedCornerShape(14.dp),
        ) {
            Column(Modifier.padding(10.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
                Row(
                    modifier = Modifier.fillMaxWidth().clickable { configExpanded = !configExpanded },
                    verticalAlignment = Alignment.CenterVertically,
                    horizontalArrangement = Arrangement.spacedBy(6.dp),
                ) {
                    Icon(Icons.Default.Tune, contentDescription = null, modifier = Modifier.size(18.dp), tint = MaterialTheme.colorScheme.primary)
                    Row(
                        modifier = Modifier.weight(1f).horizontalScroll(rememberScrollState()),
                        horizontalArrangement = Arrangement.spacedBy(6.dp),
                        verticalAlignment = Alignment.CenterVertically,
                    ) {
                        SummaryBadge(if (ttsOnlyMode) "Solo TTS" else "Chat LLM")
                        SummaryBadge(language.uppercase())
                        SummaryBadge(
                            when (ttsProvider) {
                                EngineSettings.TTS_QWEN -> "Qwen · $currentVoiceLabel"
                                else -> "Omni · $currentVoiceLabel"
                            }
                        )
                        if (qwenEffect != "none") SummaryBadge("FX: $qwenEffect")
                        if (kotlin.math.abs(speed - 1.0f) >= 0.05f) SummaryBadge("%.2f×".format(speed))
                    }
                    Icon(
                        if (configExpanded) Icons.Default.ExpandLess else Icons.Default.ExpandMore,
                        contentDescription = "Espandi impostazioni Playground",
                    )
                }

                AnimatedVisibility(visible = configExpanded) {
                    Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
                        HorizontalDivider()

                        // Mode toggle + Auto-speak
                        Row(
                            verticalAlignment = Alignment.CenterVertically,
                            horizontalArrangement = Arrangement.spacedBy(6.dp),
                            modifier = Modifier.fillMaxWidth(),
                        ) {
                            FilterChip(
                                selected = !ttsOnlyMode,
                                onClick = { ttsOnlyMode = false },
                                label = { Text("Chat LLM", fontSize = 12.sp) },
                            )
                            FilterChip(
                                selected = ttsOnlyMode,
                                onClick = { ttsOnlyMode = true },
                                label = { Text("Solo Voce (TTS)", fontSize = 12.sp) },
                            )
                            Spacer(Modifier.weight(1f))
                            if (!ttsOnlyMode) {
                                Text("Auto-voce", style = MaterialTheme.typography.labelSmall)
                                Switch(
                                    checked = autoSpeak,
                                    onCheckedChange = { autoSpeak = it },
                                    modifier = Modifier.scale(0.8f),
                                )
                            }
                        }

                        // Prompt selector (only in LLM mode)
                        if (!ttsOnlyMode) {
                            CompactRowLabel("Prompt di sistema")
                            Row(
                                modifier = Modifier.horizontalScroll(rememberScrollState()),
                                horizontalArrangement = Arrangement.spacedBy(6.dp),
                            ) {
                                promptState.prompts.forEach { p ->
                                    FilterChip(
                                        selected = p.id.equals(selectedPromptId, ignoreCase = true),
                                        onClick = { onSelectPrompt(p.id) },
                                        label = { Text(p.name, fontSize = 11.sp) },
                                    )
                                }
                            }
                        }

                        // Language selector
                        CompactRowLabel("Lingua (STT / TTS)")
                        Row(
                            modifier = Modifier.horizontalScroll(rememberScrollState()),
                            horizontalArrangement = Arrangement.spacedBy(6.dp),
                        ) {
                            PLAYGROUND_LANGUAGES.forEach { (code, label) ->
                                FilterChip(
                                    selected = language.equals(code, ignoreCase = true),
                                    onClick = { onLanguage(code) },
                                    label = { Text(label, fontSize = 11.sp) },
                                )
                            }
                        }

                        // TTS Engine selector
                        CompactRowLabel("Motore vocale")
                        Row(
                            modifier = Modifier.horizontalScroll(rememberScrollState()),
                            horizontalArrangement = Arrangement.spacedBy(6.dp),
                        ) {
                            FilterChip(
                                selected = ttsProvider == EngineSettings.TTS_OMNI,
                                onClick = { onTtsProvider(EngineSettings.TTS_OMNI) },
                                label = { Text("LFM3-Omni", fontSize = 11.sp) },
                            )
                            FilterChip(
                                selected = ttsProvider == EngineSettings.TTS_QWEN,
                                onClick = { onTtsProvider(EngineSettings.TTS_QWEN) },
                                label = { Text("Qwen3-TTS INT4", fontSize = 11.sp) },
                            )
                        }

                        // Voice filter (Preset / Cloned / Both) for local Qwen3-TTS
                        if (ttsProvider == EngineSettings.TTS_QWEN) {
                            Row(horizontalArrangement = Arrangement.spacedBy(6.dp)) {
                                listOf(
                                    "presets" to "Preset (9)",
                                    "clone" to "Clonate (${qwenInfo.customVoices.size})",
                                    "both" to "Entrambe",
                                ).forEach { (id, lbl) ->
                                    FilterChip(
                                        selected = qwenMode == id,
                                        onClick = { onQwenMode(id) },
                                        label = { Text(lbl, fontSize = 11.sp) },
                                    )
                                }
                            }
                        }

                        // Voice selector
                        CompactRowLabel("Voce (${availableVoices.size})")
                        if (availableVoices.isEmpty()) {
                            Text("Nessuna voce disponibile per questa modalità.", style = MaterialTheme.typography.labelSmall)
                        } else {
                            Row(
                                modifier = Modifier.horizontalScroll(rememberScrollState()),
                                horizontalArrangement = Arrangement.spacedBy(6.dp),
                            ) {
                                availableVoices.forEach { v ->
                                    FilterChip(
                                        selected = voice.equals(v.id, ignoreCase = true),
                                        onClick = { onVoice(v.id) },
                                        label = { Text(if (v.kind == "cloned") "★ ${v.name}" else v.name, fontSize = 11.sp) },
                                    )
                                }
                            }
                        }

                        // Effects + Speed
                        CompactRowLabel("Effetto & Velocità (${"%.2f×".format(speed)})")
                        Row(
                            modifier = Modifier.horizontalScroll(rememberScrollState()),
                            horizontalArrangement = Arrangement.spacedBy(6.dp),
                        ) {
                            VoiceEffects.VALID_EFFECTS.forEach { fx ->
                                FilterChip(
                                    selected = qwenEffect == fx,
                                    onClick = { onQwenEffect(fx) },
                                    label = { Text(fx, fontSize = 11.sp) },
                                )
                            }
                        }
                        Slider(
                            value = speed.coerceIn(0.6f, 1.6f),
                            onValueChange = { onSpeed((Math.round(it * 20f) / 20f)) },
                            valueRange = 0.6f..1.6f,
                        )
                    }
                }
            }
        }

        // ---- Chat History Area ----
        Card(
            modifier = Modifier.weight(1f).fillMaxWidth(),
            shape = RoundedCornerShape(14.dp),
        ) {
            Column(
                Modifier
                    .fillMaxSize()
                    .verticalScroll(scrollState)
                    .padding(12.dp),
                verticalArrangement = Arrangement.spacedBy(10.dp),
            ) {
                if (chat.isEmpty() && !busy) {
                    Column(
                        modifier = Modifier.fillMaxWidth().padding(vertical = 28.dp),
                        horizontalAlignment = Alignment.CenterHorizontally,
                        verticalArrangement = Arrangement.spacedBy(6.dp),
                    ) {
                        Icon(
                            Icons.Default.RecordVoiceOver,
                            contentDescription = null,
                            tint = MaterialTheme.colorScheme.primary.copy(alpha = 0.7f),
                            modifier = Modifier.size(36.dp),
                        )
                        Text(
                            if (ttsOnlyMode) "Modalità Solo Voce (TTS)" else "Playground Vocale & Chat",
                            style = MaterialTheme.typography.titleSmall,
                            fontWeight = FontWeight.SemiBold,
                        )
                        Text(
                            if (ttsOnlyMode) "Scrivi una frase per sintetizzarla con $currentVoiceLabel."
                            else "Scrivi un messaggio o tocca il microfono per parlare (Push-To-Talk).",
                            style = MaterialTheme.typography.bodySmall,
                            color = MaterialTheme.colorScheme.onSurfaceVariant,
                        )
                    }
                }

                chat.forEach { msg ->
                    val isUser = msg.role == "user"
                    Row(
                        modifier = Modifier.fillMaxWidth(),
                        horizontalArrangement = if (isUser) Arrangement.End else Arrangement.Start,
                    ) {
                        Surface(
                            color = if (isUser) MaterialTheme.colorScheme.primaryContainer
                            else MaterialTheme.colorScheme.surfaceVariant,
                            shape = RoundedCornerShape(
                                topStart = 14.dp,
                                topEnd = 14.dp,
                                bottomStart = if (isUser) 14.dp else 4.dp,
                                bottomEnd = if (isUser) 4.dp else 14.dp,
                            ),
                            modifier = Modifier.widthIn(max = 310.dp),
                        ) {
                            Column(Modifier.padding(10.dp), verticalArrangement = Arrangement.spacedBy(4.dp)) {
                                Row(
                                    verticalAlignment = Alignment.CenterVertically,
                                    horizontalArrangement = Arrangement.spacedBy(6.dp),
                                ) {
                                    Text(
                                        if (isUser) Lang.s("android.you", "Tu")
                                        else if (ttsOnlyMode) currentVoiceLabel else "Assistente",
                                        style = MaterialTheme.typography.labelSmall,
                                        fontWeight = FontWeight.SemiBold,
                                        color = if (isUser) MaterialTheme.colorScheme.onPrimaryContainer
                                        else MaterialTheme.colorScheme.primary,
                                        modifier = Modifier.weight(1f),
                                    )
                                    // Copy button
                                    Icon(
                                        Icons.Default.ContentCopy,
                                        contentDescription = "Copia",
                                        modifier = Modifier
                                            .size(16.dp)
                                            .clickable {
                                                val cm = context.getSystemService(Context.CLIPBOARD_SERVICE) as ClipboardManager
                                                cm.setPrimaryClip(ClipData.newPlainText("chat", msg.text))
                                                onMessage("Testo copiato")
                                            },
                                        tint = MaterialTheme.colorScheme.onSurfaceVariant,
                                    )
                                    // Per-message Play / Stop TTS button
                                    if (!isUser) {
                                        val isThisPlaying = playingMsgId == msg.id
                                        Icon(
                                            if (isThisPlaying) Icons.Default.Stop else Icons.AutoMirrored.Filled.VolumeUp,
                                            contentDescription = if (isThisPlaying) "Ferma audio" else "Ascolta con voce selezionata",
                                            modifier = Modifier
                                                .size(18.dp)
                                                .clickable {
                                                    if (isThisPlaying) {
                                                        Player.stop()
                                                        playingMsgId = null
                                                    } else if (msg.cachedWav != null && msg.cachedKey == currentVoiceKey) {
                                                        playAudio(msg.id, msg.cachedWav)
                                                    } else {
                                                        synthesizeForMessage(msg.text, msg.id, updateChat = true)
                                                    }
                                                },
                                            tint = if (isThisPlaying) MaterialTheme.colorScheme.error else MaterialTheme.colorScheme.primary,
                                        )
                                    }
                                }
                                Text(msg.text, style = MaterialTheme.typography.bodyMedium)
                                if (msg.meta.isNotBlank()) {
                                    Text(
                                        msg.meta,
                                        style = MaterialTheme.typography.labelSmall,
                                        fontFamily = FontFamily.Monospace,
                                        fontSize = 10.sp,
                                        color = MaterialTheme.colorScheme.onSurfaceVariant,
                                    )
                                }
                            }
                        }
                    }
                }

                if (busy && phaseText.isNotBlank()) {
                    Surface(
                        color = MaterialTheme.colorScheme.tertiaryContainer,
                        shape = RoundedCornerShape(10.dp),
                        modifier = Modifier.fillMaxWidth(),
                    ) {
                        Column(Modifier.padding(10.dp), verticalArrangement = Arrangement.spacedBy(6.dp)) {
                            Text(phaseText, style = MaterialTheme.typography.labelMedium, fontWeight = FontWeight.Medium)
                            LinearProgressIndicator(modifier = Modifier.fillMaxWidth())
                        }
                    }
                }
            }
        }

        // ---- Live Push-To-Talk Recording Bar ----
        AnimatedVisibility(visible = isRecording) {
            val pulse = rememberInfiniteTransition(label = "ptt")
                .animateFloat(
                    initialValue = 0.92f,
                    targetValue = 1.08f,
                    animationSpec = infiniteRepeatable(tween(550), RepeatMode.Reverse),
                    label = "scale",
                )
            Surface(
                color = MaterialTheme.colorScheme.errorContainer,
                shape = RoundedCornerShape(14.dp),
                modifier = Modifier.fillMaxWidth(),
            ) {
                Row(
                    Modifier.padding(horizontal = 12.dp, vertical = 10.dp),
                    verticalAlignment = Alignment.CenterVertically,
                    horizontalArrangement = Arrangement.spacedBy(10.dp),
                ) {
                    Box(
                        Modifier
                            .size(12.dp)
                            .scale(pulse.value)
                            .clip(CircleShape)
                            .background(MaterialTheme.colorScheme.error),
                    )
                    Text(
                        "%.1f s".format(recElapsedMs / 1000.0),
                        style = MaterialTheme.typography.labelLarge,
                        fontFamily = FontFamily.Monospace,
                        fontWeight = FontWeight.Bold,
                        color = MaterialTheme.colorScheme.onErrorContainer,
                    )
                    LinearProgressIndicator(
                        progress = { recLevel },
                        modifier = Modifier.weight(1f).height(8.dp).clip(RoundedCornerShape(4.dp)),
                        color = MaterialTheme.colorScheme.error,
                    )
                    IconButton(
                        onClick = {
                            isRecording = false
                            recorder.cancel()
                            onMessage("Registrazione annullata")
                        },
                        modifier = Modifier.size(34.dp),
                    ) {
                        Icon(Icons.Default.Close, contentDescription = "Annulla", tint = MaterialTheme.colorScheme.onErrorContainer)
                    }
                }
            }
        }

        // ---- Composer Row (Text + Clear + Send + Push-To-Talk) ----
        Row(
            modifier = Modifier.fillMaxWidth(),
            verticalAlignment = Alignment.CenterVertically,
            horizontalArrangement = Arrangement.spacedBy(6.dp),
        ) {
            OutlinedTextField(
                value = draft,
                onValueChange = onDraft,
                placeholder = {
                    Text(
                        if (ttsOnlyMode) "Testo da leggere ($currentVoiceLabel)…"
                        else Lang.s("android.message", "Messaggio…"),
                        maxLines = 1,
                    )
                },
                maxLines = 3,
                shape = RoundedCornerShape(22.dp),
                modifier = Modifier.weight(1f),
            )
            if (chat.isNotEmpty() && !isRecording && !busy) {
                IconButton(
                    onClick = {
                        Player.stop()
                        playingMsgId = null
                        onClearChats()
                    },
                ) {
                    Icon(Icons.Default.DeleteSweep, contentDescription = "Azzera chat")
                }
            }
            val sendEnabled = !busy && !isRecording && draft.isNotBlank() && (if (ttsOnlyMode) canSpeak else loaded)
            FilledIconButton(
                onClick = { sendText() },
                enabled = sendEnabled,
                modifier = Modifier.size(46.dp),
            ) {
                Icon(
                    if (ttsOnlyMode) Icons.AutoMirrored.Filled.VolumeUp else Icons.AutoMirrored.Filled.Send,
                    contentDescription = if (ttsOnlyMode) "Synthesize" else "Invia",
                )
            }
            FilledIconButton(
                onClick = { togglePtt() },
                enabled = !busy,
                colors = IconButtonDefaults.filledIconButtonColors(
                    containerColor = if (isRecording) MaterialTheme.colorScheme.error else MaterialTheme.colorScheme.secondaryContainer,
                    contentColor = if (isRecording) MaterialTheme.colorScheme.onError else MaterialTheme.colorScheme.onSecondaryContainer,
                ),
                modifier = Modifier.size(46.dp),
            ) {
                Icon(
                    if (isRecording) Icons.Default.Stop else Icons.Default.Mic,
                    contentDescription = if (isRecording) "Ferma e invia" else "Push-To-Talk",
                )
            }
        }
    }
}

@Composable
private fun SummaryBadge(text: String) {
    Surface(
        color = MaterialTheme.colorScheme.secondaryContainer,
        shape = RoundedCornerShape(8.dp),
    ) {
        Text(
            text,
            style = MaterialTheme.typography.labelSmall,
            fontWeight = FontWeight.Medium,
            modifier = Modifier.padding(horizontal = 8.dp, vertical = 3.dp),
            maxLines = 1,
        )
    }
}

@Composable
private fun CompactRowLabel(text: String) {
    Text(
        text,
        style = MaterialTheme.typography.labelSmall,
        color = MaterialTheme.colorScheme.onSurfaceVariant,
        fontWeight = FontWeight.SemiBold,
    )
}
