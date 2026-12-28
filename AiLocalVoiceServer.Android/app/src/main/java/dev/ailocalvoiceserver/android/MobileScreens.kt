package dev.ailocalvoiceserver.android

import android.Manifest
import android.content.Context
import android.content.pm.PackageManager
import android.net.Uri
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.horizontalScroll
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.filled.CheckCircle
import androidx.compose.material.icons.filled.Delete
import androidx.compose.material.icons.filled.Edit
import androidx.compose.material.icons.filled.Error
import androidx.compose.material.icons.filled.Mic
import androidx.compose.material.icons.filled.PlayArrow
import androidx.compose.material.icons.filled.Refresh
import androidx.compose.material.icons.filled.Star
import androidx.compose.material.icons.filled.UploadFile
import androidx.compose.material.icons.filled.Warning
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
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
import java.io.File

@Composable
internal fun HomeScreen(
    modifier: Modifier,
    loaded: Boolean,
    serverUp: Boolean,
    busy: Boolean,
    status: String,
    backend: String,
    port: Int,
    ips: List<String>,
    autoStart: Boolean,
    onAutoStart: (Boolean) -> Unit,
    keepScreenOn: Boolean,
    onKeepScreenOn: (Boolean) -> Unit,
    storageGranted: Boolean,
    onGrantStorage: () -> Unit,
    onStart: () -> Unit,
    onStop: () -> Unit,
    onOpenSettings: () -> Unit,
    onOpenVoices: () -> Unit,
) {
    val context = LocalContext.current
    var live by remember { mutableStateOf(LiveStatus.snapshot(context)) }
    var env by remember { mutableStateOf(EnvironmentChecker.run(context)) }
    var livePaused by remember { mutableStateOf(false) }

    LaunchedEffect(livePaused) {
        while (!livePaused) {
            live = withContext(Dispatchers.Default) { LiveStatus.snapshot(context) }
            delay(1500)
        }
    }
    LaunchedEffect(loaded, storageGranted) {
        env = withContext(Dispatchers.IO) { EnvironmentChecker.run(context) }
    }

    Column(
        modifier = modifier
            .fillMaxSize()
            .verticalScroll(rememberScrollState())
            .padding(16.dp),
        verticalArrangement = Arrangement.spacedBy(12.dp),
    ) {
        if (!storageGranted) {
            Card(colors = CardDefaults.cardColors(containerColor = MaterialTheme.colorScheme.errorContainer)) {
                Column(Modifier.padding(14.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
                    Text(Lang.s("android.storageTitle", "Accesso ai file non consentito"), fontWeight = FontWeight.SemiBold)
                    Text(
                        Lang.s("android.storageDesc", "Il modello nella cartella Download non è leggibile. Concedi l'accesso per avviare il motore."),
                        style = MaterialTheme.typography.bodySmall,
                    )
                    Button(onClick = onGrantStorage) {
                        Text(Lang.s("android.storageGrant", "Consenti accesso ai file"))
                    }
                }
            }
        }

        // Realtime monitor card (mirrors desktop Panoramica #liveMonitorCard).
        Card {
            Column(Modifier.padding(16.dp), verticalArrangement = Arrangement.spacedBy(10.dp)) {
                Row(verticalAlignment = Alignment.CenterVertically) {
                    Column(Modifier.weight(1f)) {
                        Text(
                            Lang.s("android.liveTitle", "Monitoraggio realtime"),
                            fontWeight = FontWeight.SemiBold,
                            style = MaterialTheme.typography.titleMedium,
                        )
                        Text(
                            if (live.activeCount > 0) {
                                Lang.s("android.liveBusy", "{count} richieste in corso").replace("{count}", live.activeCount.toString())
                            } else {
                                Lang.s("android.liveIdle", "In attesa di richieste")
                            },
                            style = MaterialTheme.typography.bodySmall,
                            color = if (live.activeCount > 0) MaterialTheme.colorScheme.primary else MaterialTheme.colorScheme.onSurfaceVariant,
                        )
                    }
                    FilterChip(
                        selected = !livePaused,
                        onClick = { livePaused = !livePaused },
                        label = { Text(if (livePaused) Lang.s("android.paused", "Pausa") else "Live") },
                    )
                }

                if (live.active.isNotEmpty()) {
                    Column(verticalArrangement = Arrangement.spacedBy(4.dp)) {
                        live.active.forEach { op ->
                            Surface(
                                color = MaterialTheme.colorScheme.primaryContainer,
                                shape = RoundedCornerShape(8.dp),
                                modifier = Modifier.fillMaxWidth(),
                            ) {
                                Row(
                                    Modifier.padding(horizontal = 10.dp, vertical = 6.dp),
                                    verticalAlignment = Alignment.CenterVertically,
                                ) {
                                    Text(
                                        "${op.kind.uppercase()} · ${op.path}",
                                        style = MaterialTheme.typography.labelSmall,
                                        modifier = Modifier.weight(1f),
                                        fontWeight = FontWeight.Medium,
                                    )
                                    Text(
                                        "%.1f s".format(op.elapsedMs / 1000.0),
                                        style = MaterialTheme.typography.labelSmall,
                                        fontFamily = FontFamily.Monospace,
                                    )
                                }
                            }
                        }
                    }
                }

                Row(horizontalArrangement = Arrangement.spacedBy(8.dp), modifier = Modifier.fillMaxWidth()) {
                    MetricTile(
                        label = Lang.s("android.ramApp", "RAM App"),
                        value = "${live.memory.totalAppRamMb} MB",
                        sub = backend,
                        modifier = Modifier.weight(1f),
                    )
                    MetricTile(
                        label = Lang.s("android.ramFree", "RAM Libera"),
                        value = "%.1f GB".format(live.memory.systemFreeMb / 1024.0),
                        sub = "/ %.1f GB".format(live.memory.systemTotalMb / 1024.0),
                        modifier = Modifier.weight(1f),
                    )
                }
                Row(horizontalArrangement = Arrangement.spacedBy(8.dp), modifier = Modifier.fillMaxWidth()) {
                    MetricTile(
                        label = Lang.s("android.engineState", "Motore Omni"),
                        value = if (loaded) Lang.s("android.active", "Attivo") else Lang.s("android.stopped", "Fermo"),
                        sub = status,
                        modifier = Modifier.weight(1f),
                    )
                    MetricTile(
                        label = Lang.s("android.httpApi", "API Locale"),
                        value = if (serverUp) ":$port" else "OFF",
                        sub = if (live.gpu.cpuOnlyMode) "Solo CPU" else "GPU · ${LlamaEngine.gpuLayers}L",
                        modifier = Modifier.weight(1f),
                    )
                }
            }
        }

        // Control card
        Card {
            Column(Modifier.padding(16.dp), verticalArrangement = Arrangement.spacedBy(10.dp)) {
                Row(horizontalArrangement = Arrangement.spacedBy(8.dp), modifier = Modifier.fillMaxWidth()) {
                    Button(
                        onClick = { if (loaded) onStop() else onStart() },
                        enabled = !busy,
                        modifier = Modifier.weight(1f),
                    ) {
                        Text(
                            if (busy) Lang.s("android.loading", "Caricamento…")
                            else if (loaded) Lang.s("action.stop", "Ferma motore")
                            else Lang.s("action.start", "Avvia motore")
                        )
                    }
                    OutlinedButton(onClick = onOpenVoices) {
                        Text(Lang.s("android.tabVoci", "Voci"))
                    }
                }
                if (serverUp) {
                    HorizontalDivider()
                    val urls = ips.map { "http://$it:$port" }.ifEmpty { listOf("http://127.0.0.1:$port") }
                    Text(Lang.s("android.reachAt", "Raggiungibile su:"), style = MaterialTheme.typography.labelSmall)
                    urls.forEach {
                        Text(it, style = MaterialTheme.typography.bodySmall, fontFamily = FontFamily.Monospace)
                    }
                }
                HorizontalDivider()
                Row(verticalAlignment = Alignment.CenterVertically) {
                    Column(Modifier.weight(1f)) {
                        Text(Lang.s("android.autoStart", "Avvio automatico"), style = MaterialTheme.typography.bodyMedium)
                        Text(Lang.s("android.autoStartDesc", "All'apertura dell'app"), style = MaterialTheme.typography.labelSmall)
                    }
                    Switch(checked = autoStart, onCheckedChange = onAutoStart)
                }
                Row(verticalAlignment = Alignment.CenterVertically) {
                    Column(Modifier.weight(1f)) {
                        Text(Lang.s("android.keepScreenOn", "Schermo sempre attivo"), style = MaterialTheme.typography.bodyMedium)
                        Text(Lang.s("android.keepScreenOnDesc", "Utile quando usato come server LAN"), style = MaterialTheme.typography.labelSmall)
                    }
                    Switch(checked = keepScreenOn, onCheckedChange = onKeepScreenOn)
                }
            }
        }

        // Quick environment summary
        Card {
            Row(
                Modifier.padding(16.dp).fillMaxWidth(),
                verticalAlignment = Alignment.CenterVertically,
                horizontalArrangement = Arrangement.spacedBy(10.dp),
            ) {
                Icon(
                    imageVector = when {
                        env.errorCount > 0 -> Icons.Default.Error
                        env.warnCount > 0 -> Icons.Default.Warning
                        else -> Icons.Default.CheckCircle
                    },
                    contentDescription = null,
                    tint = when {
                        env.errorCount > 0 -> MaterialTheme.colorScheme.error
                        env.warnCount > 0 -> MaterialTheme.colorScheme.tertiary
                        else -> MaterialTheme.colorScheme.primary
                    },
                )
                Column(Modifier.weight(1f)) {
                    Text(Lang.s("android.envSummary", "Controllo ambiente"), fontWeight = FontWeight.SemiBold)
                    Text(
                        "${env.okCount} OK · ${env.warnCount} avvisi · ${env.errorCount} errori",
                        style = MaterialTheme.typography.labelSmall,
                    )
                }
                TextButton(onClick = onOpenSettings) {
                    Text(Lang.s("android.tabConfig", "Config"))
                }
            }
        }
    }
}

@Composable
private fun MetricTile(label: String, value: String, sub: String, modifier: Modifier = Modifier) {
    Surface(
        color = MaterialTheme.colorScheme.surfaceVariant,
        shape = RoundedCornerShape(12.dp),
        modifier = modifier,
    ) {
        Column(Modifier.padding(12.dp), verticalArrangement = Arrangement.spacedBy(2.dp)) {
            Text(label, style = MaterialTheme.typography.labelSmall, color = MaterialTheme.colorScheme.onSurfaceVariant)
            Text(value, style = MaterialTheme.typography.titleMedium, fontWeight = FontWeight.Bold)
            Text(sub, style = MaterialTheme.typography.labelSmall, color = MaterialTheme.colorScheme.onSurfaceVariant, maxLines = 1)
        }
    }
}

@OptIn(ExperimentalMaterial3Api::class)
@Composable
internal fun VoicesScreen(
    modifier: Modifier,
    ttsProvider: String,
    onTtsProvider: (String) -> Unit,
    qwenMode: String,
    onQwenMode: (String) -> Unit,
    qwenEffect: String,
    onQwenEffect: (String) -> Unit,
    voice: String,
    onVoice: (String) -> Unit,
    omniVoices: List<String>,
    onVoicesChanged: () -> Unit,
    onMessage: (String) -> Unit,
) {
    val context = LocalContext.current
    val scope = rememberCoroutineScope()
    var info by remember { mutableStateOf(QwenVoiceStore.getInfo(context, qwenMode)) }
    var editingId by remember { mutableStateOf<String?>(null) }
    var formName by remember { mutableStateOf("") }
    var formLang by remember { mutableStateOf("it") }
    var formEffect by remember { mutableStateOf("none") }
    var formRefText by remember { mutableStateOf("") }
    var pendingWav by remember { mutableStateOf<ByteArray?>(null) }
    var pendingEmb by remember { mutableStateOf<ByteArray?>(null) }
    var pendingCodes by remember { mutableStateOf<ByteArray?>(null) }
    var recording by remember { mutableStateOf(false) }
    var exportingVoiceId by remember { mutableStateOf<String?>(null) }

    fun reload() {
        info = QwenVoiceStore.getInfo(context, qwenMode)
        onVoicesChanged()
    }

    fun resetForm() {
        editingId = null
        formName = ""
        formLang = "it"
        formEffect = "none"
        formRefText = ""
        pendingWav = null
        pendingEmb = null
        pendingCodes = null
    }

    val wavPicker = rememberLauncherForActivityResult(ActivityResultContracts.OpenDocument()) { uri: Uri? ->
        if (uri != null) {
            scope.launch {
                val bytes = withContext(Dispatchers.IO) {
                    runCatching { context.contentResolver.openInputStream(uri)?.use { it.readBytes() } }.getOrNull()
                }
                if (bytes != null && bytes.isNotEmpty()) {
                    pendingWav = bytes
                    onMessage(Lang.s("android.wavSelected", "Audio selezionato ({kb} KB)").replace("{kb}", (bytes.size / 1024).toString()))
                }
            }
        }
    }

    val embPicker = rememberLauncherForActivityResult(ActivityResultContracts.OpenDocument()) { uri: Uri? ->
        if (uri != null) {
            scope.launch {
                val bytes = withContext(Dispatchers.IO) {
                    runCatching { context.contentResolver.openInputStream(uri)?.use { it.readBytes() } }.getOrNull()
                }
                if (bytes != null && bytes.isNotEmpty()) {
                    pendingEmb = bytes
                    onMessage("embedding.f32 caricato (${bytes.size / 4} dim)")
                }
            }
        }
    }

    val codesPicker = rememberLauncherForActivityResult(ActivityResultContracts.OpenDocument()) { uri: Uri? ->
        if (uri != null) {
            scope.launch {
                val bytes = withContext(Dispatchers.IO) {
                    runCatching { context.contentResolver.openInputStream(uri)?.use { it.readBytes() } }.getOrNull()
                }
                if (bytes != null && bytes.isNotEmpty()) {
                    pendingCodes = bytes
                    onMessage("codes.bin caricato (${bytes.size / 1024} KB)")
                }
            }
        }
    }

    val zipImportPicker = rememberLauncherForActivityResult(ActivityResultContracts.OpenDocument()) { uri: Uri? ->
        if (uri != null) {
            scope.launch {
                try {
                    val bytes = withContext(Dispatchers.IO) {
                        context.contentResolver.openInputStream(uri)?.use { it.readBytes() }
                    } ?: return@launch
                    val imported = withContext(Dispatchers.IO) { QwenVoiceStore.importZip(context, bytes) }
                    reload()
                    onMessage("Importata voce '${imported.name}'" + if (imported.encoded) " (emb ${imported.embeddingDim})" else "")
                } catch (ex: Throwable) {
                    onMessage(ex.message ?: "Errore importazione ZIP")
                }
            }
        }
    }

    val zipExportPicker = rememberLauncherForActivityResult(ActivityResultContracts.CreateDocument("application/zip")) { uri: Uri? ->
        val id = exportingVoiceId
        exportingVoiceId = null
        if (uri != null && id != null) {
            scope.launch {
                try {
                    val bytes = withContext(Dispatchers.IO) { QwenVoiceStore.exportZip(context, id) }
                    if (bytes != null) {
                        withContext(Dispatchers.IO) {
                            context.contentResolver.openOutputStream(uri)?.use { it.write(bytes) }
                        }
                        onMessage("Esportata voce '$id' (${bytes.size / 1024} KB)")
                    }
                } catch (ex: Throwable) {
                    onMessage(ex.message ?: "Errore esportazione ZIP")
                }
            }
        }
    }

    val filteredVoices = remember(ttsProvider, qwenMode, omniVoices, info.cloned) {
        VoiceCatalog.forProvider(ttsProvider, omniVoices, qwenMode, info.cloned)
    }

    Column(
        modifier = modifier
            .fillMaxSize()
            .verticalScroll(rememberScrollState())
            .padding(16.dp),
        verticalArrangement = Arrangement.spacedBy(12.dp),
    ) {
        // TTS engine + mode selector
        Card {
            Column(Modifier.padding(16.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
                Text(Lang.s("android.voicesTitle", "Voci & Qwen3-TTS"), fontWeight = FontWeight.SemiBold, style = MaterialTheme.typography.titleMedium)
                Row(
                    modifier = Modifier.horizontalScroll(rememberScrollState()),
                    horizontalArrangement = Arrangement.spacedBy(8.dp),
                ) {
                    FilterChip(
                        selected = ttsProvider == EngineSettings.TTS_OMNI,
                        onClick = { onTtsProvider(EngineSettings.TTS_OMNI) },
                        label = { Text("LFM3-Omni") },
                    )
                    FilterChip(
                        selected = ttsProvider == EngineSettings.TTS_QWEN,
                        onClick = { onTtsProvider(EngineSettings.TTS_QWEN) },
                        label = { Text("Qwen3-TTS INT4") },
                    )
                    FilterChip(
                        selected = ttsProvider == EngineSettings.TTS_SUPERTONIC,
                        onClick = { onTtsProvider(EngineSettings.TTS_SUPERTONIC) },
                        label = { Text("Supertonic") },
                    )
                    FilterChip(
                        selected = ttsProvider == EngineSettings.TTS_KOKORO,
                        onClick = { onTtsProvider(EngineSettings.TTS_KOKORO) },
                        label = { Text("Kokoro") },
                    )
                }

                if (ttsProvider == EngineSettings.TTS_QWEN) {
                    Text(Lang.s("android.qwenMode", "Modalità Qwen3-TTS"), style = MaterialTheme.typography.labelMedium)
                    Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                        listOf(
                            "presets" to "Preset (9)",
                            "clone" to "Clonate",
                            "both" to "Entrambe",
                        ).forEach { (id, lbl) ->
                            FilterChip(
                                selected = qwenMode == id,
                                onClick = { onQwenMode(id) },
                                label = { Text(lbl) },
                            )
                        }
                    }

                    Surface(
                        color = MaterialTheme.colorScheme.secondaryContainer,
                        shape = RoundedCornerShape(10.dp),
                        modifier = Modifier.fillMaxWidth(),
                    ) {
                        Column(Modifier.padding(10.dp), verticalArrangement = Arrangement.spacedBy(3.dp)) {
                            Text(
                                if (info.baseAvailable) "QwenTTS-Base-int4 rilevato su disco"
                                else "QwenTTS-Base-int4 non rilevato",
                                style = MaterialTheme.typography.labelMedium,
                                fontWeight = FontWeight.SemiBold,
                            )
                            Text(
                                info.runtimeNote,
                                style = MaterialTheme.typography.labelSmall,
                            )
                        }
                    }
                }

                Text(Lang.s("android.defaultVoice", "Voce predefinita"), style = MaterialTheme.typography.labelMedium)
                if (filteredVoices.isEmpty()) {
                    Text("Nessuna voce disponibile per questa modalità.", style = MaterialTheme.typography.bodySmall)
                } else {
                    Row(
                        modifier = Modifier.horizontalScroll(rememberScrollState()),
                        horizontalArrangement = Arrangement.spacedBy(8.dp),
                    ) {
                        filteredVoices.forEach { v ->
                            FilterChip(
                                selected = voice == v.id,
                                onClick = { onVoice(v.id) },
                                label = { Text(if (v.kind == "cloned") "★ ${v.name}" else v.name) },
                            )
                        }
                    }
                }
                if (ttsProvider == EngineSettings.TTS_QWEN) {
                    Text("Effetto predefinito", style = MaterialTheme.typography.labelMedium)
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
                }
            }
        }

        // Local cloned voices list
        Card {
            Column(Modifier.padding(16.dp), verticalArrangement = Arrangement.spacedBy(10.dp)) {
                Row(verticalAlignment = Alignment.CenterVertically) {
                    Column(Modifier.weight(1f)) {
                        Text(
                            Lang.s("android.clonedVoicesTitle", "Voci clonate locali ({count})")
                                .replace("{count}", info.customVoices.size.toString()),
                            fontWeight = FontWeight.SemiBold,
                        )
                        Text(
                            info.referencesDir,
                            style = MaterialTheme.typography.labelSmall,
                            fontFamily = FontFamily.Monospace,
                            maxLines = 1,
                        )
                    }
                    OutlinedButton(onClick = { zipImportPicker.launch(arrayOf("application/zip", "*/*")) }) {
                        Text("Importa ZIP", fontSize = 12.sp)
                    }
                    IconButton(onClick = { reload() }) {
                        Icon(Icons.Default.Refresh, contentDescription = "Aggiorna")
                    }
                }

                if (info.customVoices.isEmpty()) {
                    Text(
                        Lang.s("android.noClonedVoices", "Nessuna voce clonata locale. Registrane una o carica un WAV PCM 16-bit qui sotto."),
                        style = MaterialTheme.typography.bodySmall,
                    )
                } else {
                    info.customVoices.forEach { v ->
                        Surface(
                            color = MaterialTheme.colorScheme.surfaceVariant,
                            shape = RoundedCornerShape(10.dp),
                            modifier = Modifier.fillMaxWidth(),
                        ) {
                            Column(Modifier.padding(10.dp), verticalArrangement = Arrangement.spacedBy(6.dp)) {
                                Row(verticalAlignment = Alignment.CenterVertically) {
                                    Column(Modifier.weight(1f)) {
                                        Text(v.name, fontWeight = FontWeight.SemiBold)
                                        Text(
                                            "clone:${v.id} · ${v.language.uppercase()} · %.1fs · %s".format(
                                                v.durationSec,
                                                if (v.encoded) "emb ${v.embeddingDim}" + (if (v.iclEncoded) " · ICL ${v.iclFrames}" else "") else "solo WAV",
                                            ),
                                            style = MaterialTheme.typography.labelSmall,
                                            fontFamily = FontFamily.Monospace,
                                        )
                                    }
                                    if (v.audioAvailable) {
                                        IconButton(onClick = {
                                            QwenVoiceStore.getReferenceAudioFile(context, v.id)?.let { file ->
                                                Player.play(context, file.readBytes())
                                            }
                                        }) {
                                            Icon(Icons.Default.PlayArrow, contentDescription = "Ascolta")
                                        }
                                    }
                                    IconButton(onClick = {
                                        exportingVoiceId = v.id
                                        zipExportPicker.launch("${v.id}-qwen-voice.zip")
                                    }) {
                                        Icon(Icons.Default.UploadFile, contentDescription = "Esporta ZIP")
                                    }
                                    IconButton(onClick = {
                                        editingId = v.id
                                        formName = v.name
                                        formLang = v.language
                                        formEffect = v.effect
                                        formRefText = v.referenceText
                                        pendingWav = null
                                        pendingEmb = null
                                        pendingCodes = null
                                    }) {
                                        Icon(Icons.Default.Edit, contentDescription = "Modifica")
                                    }
                                    IconButton(onClick = {
                                        QwenVoiceStore.delete(context, v.id)
                                        if (editingId == v.id) resetForm()
                                        reload()
                                        onMessage("Voce '${v.name}' eliminata")
                                    }) {
                                        Icon(Icons.Default.Delete, contentDescription = "Elimina")
                                    }
                                }
                                if (v.referenceText.isNotBlank()) {
                                    Text(
                                        "“${v.referenceText.take(120)}${if (v.referenceText.length > 120) "…" else ""}”",
                                        style = MaterialTheme.typography.labelSmall,
                                        color = MaterialTheme.colorScheme.onSurfaceVariant,
                                    )
                                }
                            }
                        }
                    }
                }
            }
        }

        // Create / Edit voice form
        Card {
            Column(Modifier.padding(16.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
                Text(
                    if (editingId == null) Lang.s("android.newVoice", "Nuova voce clonata")
                    else "${Lang.s("android.editVoice", "Modifica voce")}: $formName",
                    fontWeight = FontWeight.SemiBold,
                )
                OutlinedTextField(
                    value = formName,
                    onValueChange = { formName = it },
                    label = { Text("Nome voce") },
                    singleLine = true,
                    modifier = Modifier.fillMaxWidth(),
                )
                Row(horizontalArrangement = Arrangement.spacedBy(8.dp), verticalAlignment = Alignment.CenterVertically) {
                    OutlinedTextField(
                        value = formLang,
                        onValueChange = { formLang = it.take(5) },
                        label = { Text("Lingua") },
                        singleLine = true,
                        modifier = Modifier.weight(1f),
                    )
                    Row(
                        modifier = Modifier.weight(2f).horizontalScroll(rememberScrollState()),
                        horizontalArrangement = Arrangement.spacedBy(4.dp),
                    ) {
                        listOf("none", "deep", "radio", "robotic", "echo").forEach { fx ->
                            FilterChip(
                                selected = formEffect == fx,
                                onClick = { formEffect = fx },
                                label = { Text(fx, fontSize = 11.sp) },
                            )
                        }
                    }
                }
                OutlinedTextField(
                    value = formRefText,
                    onValueChange = { formRefText = it },
                    label = { Text("Trascrizione esatta (ICL)") },
                    minLines = 2,
                    modifier = Modifier.fillMaxWidth(),
                )

                if (editingId == null) {
                    Row(horizontalArrangement = Arrangement.spacedBy(8.dp), modifier = Modifier.fillMaxWidth()) {
                        OutlinedButton(
                            onClick = {
                                if (ContextCompat.checkSelfPermission(context, Manifest.permission.RECORD_AUDIO)
                                    != PackageManager.PERMISSION_GRANTED
                                ) {
                                    onMessage(Lang.s("android.micPermissionRequired", "Concedi il permesso microfono."))
                                    return@OutlinedButton
                                }
                                recording = true
                                scope.launch {
                                    val wav = withContext(Dispatchers.Default) { Recorder.record(6000) }
                                    recording = false
                                    if (wav.size > 44) {
                                        pendingWav = wav
                                        onMessage("Registrazione completata (6 s)")
                                    } else {
                                        onMessage(Lang.s("android.micUnavailable", "Microfono non disponibile."))
                                    }
                                }
                            },
                            enabled = !recording,
                            modifier = Modifier.weight(1f),
                        ) {
                            Icon(Icons.Default.Mic, contentDescription = null, modifier = Modifier.size(16.dp))
                            Spacer(Modifier.width(4.dp))
                            Text(if (recording) "REC 6s…" else "Registra 6 s")
                        }
                        OutlinedButton(
                            onClick = { wavPicker.launch(arrayOf("audio/wav", "audio/x-wav", "audio/*")) },
                            modifier = Modifier.weight(1f),
                        ) {
                            Icon(Icons.Default.UploadFile, contentDescription = null, modifier = Modifier.size(16.dp))
                            Spacer(Modifier.width(4.dp))
                            Text(if (pendingWav != null) "WAV pronto ✓" else "File WAV")
                        }
                    }
                    Row(horizontalArrangement = Arrangement.spacedBy(8.dp), modifier = Modifier.fillMaxWidth()) {
                        TextButton(onClick = { embPicker.launch(arrayOf("*/*")) }, modifier = Modifier.weight(1f)) {
                            Text(if (pendingEmb != null) "embedding.f32 ✓" else "+ embedding.f32", fontSize = 11.sp)
                        }
                        TextButton(onClick = { codesPicker.launch(arrayOf("*/*")) }, modifier = Modifier.weight(1f)) {
                            Text(if (pendingCodes != null) "codes.bin ✓" else "+ codes.bin", fontSize = 11.sp)
                        }
                    }
                }

                Row(horizontalArrangement = Arrangement.spacedBy(8.dp), modifier = Modifier.fillMaxWidth()) {
                    Button(
                        onClick = {
                            scope.launch {
                                try {
                                    val eid = editingId
                                    if (eid != null) {
                                        withContext(Dispatchers.IO) {
                                            QwenVoiceStore.update(context, eid, formName, formLang, formRefText, formEffect)
                                        }
                                        onMessage("Voce aggiornata")
                                    } else {
                                        val wav = pendingWav
                                        if (wav == null) {
                                            onMessage("Registra o scegli prima un file WAV.")
                                            return@launch
                                        }
                                        withContext(Dispatchers.IO) {
                                            QwenVoiceStore.create(
                                                context, formName, formLang, formRefText, formEffect,
                                                wav, pendingEmb, pendingCodes,
                                            )
                                        }
                                        onMessage("Voce clonata creata (24 kHz mono)")
                                    }
                                    resetForm()
                                    reload()
                                } catch (ex: Throwable) {
                                    onMessage(ex.message ?: "Errore")
                                }
                            }
                        },
                        enabled = formName.isNotBlank() && (editingId != null || pendingWav != null),
                        modifier = Modifier.weight(1f),
                    ) {
                        Text(if (editingId == null) "Crea voce" else "Salva modifiche")
                    }
                    if (editingId != null) {
                        OutlinedButton(onClick = { resetForm() }) { Text("Annulla") }
                    }
                }
            }
        }
    }
}

@Composable
internal fun PromptsManagerCard(
    onPromptsChanged: () -> Unit,
    onMessage: (String) -> Unit,
) {
    val context = LocalContext.current
    var state by remember { mutableStateOf(PromptStore.load(context)) }
    var editingId by remember { mutableStateOf<String?>(null) }
    var name by remember { mutableStateOf("") }
    var desc by remember { mutableStateOf("") }
    var promptText by remember { mutableStateOf("") }

    fun reload() {
        state = PromptStore.load(context)
        onPromptsChanged()
    }

    fun reset() {
        editingId = null
        name = ""
        desc = ""
        promptText = ""
    }

    Card {
        Column(Modifier.padding(16.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
            Text(Lang.s("android.promptsTitle", "Prompt di sistema (profili API)"), fontWeight = FontWeight.SemiBold)
            state.prompts.forEach { p ->
                val isDef = p.id.equals(state.defaultId, ignoreCase = true)
                Surface(
                    color = if (isDef) MaterialTheme.colorScheme.primaryContainer else MaterialTheme.colorScheme.surfaceVariant,
                    shape = RoundedCornerShape(10.dp),
                    modifier = Modifier.fillMaxWidth(),
                ) {
                    Row(Modifier.padding(10.dp), verticalAlignment = Alignment.CenterVertically) {
                        Column(Modifier.weight(1f)) {
                            Text(
                                p.name + (if (isDef) " ★" else ""),
                                fontWeight = FontWeight.SemiBold,
                                style = MaterialTheme.typography.bodyMedium,
                            )
                            Text("id: ${p.id}", style = MaterialTheme.typography.labelSmall, fontFamily = FontFamily.Monospace)
                        }
                        if (!isDef) {
                            IconButton(onClick = {
                                PromptStore.setDefault(context, p.id)
                                reload()
                                onMessage("Profilo predefinito: ${p.name}")
                            }) {
                                Icon(Icons.Default.Star, contentDescription = "Imposta predefinito")
                            }
                        }
                        IconButton(onClick = {
                            editingId = p.id
                            name = p.name
                            desc = p.description
                            promptText = p.prompt
                        }) {
                            Icon(Icons.Default.Edit, contentDescription = "Modifica")
                        }
                        if (state.prompts.size > 1) {
                            IconButton(onClick = {
                                PromptStore.delete(context, p.id)
                                if (editingId == p.id) reset()
                                reload()
                                onMessage("Profilo eliminato")
                            }) {
                                Icon(Icons.Default.Delete, contentDescription = "Elimina")
                            }
                        }
                    }
                }
            }
            HorizontalDivider()
            OutlinedTextField(
                value = name,
                onValueChange = { name = it },
                label = { Text(if (editingId == null) "Nuovo profilo — Nome" else "Modifica — Nome") },
                singleLine = true,
                modifier = Modifier.fillMaxWidth(),
            )
            OutlinedTextField(
                value = promptText,
                onValueChange = { promptText = it },
                label = { Text("Istruzioni di sistema") },
                minLines = 2,
                modifier = Modifier.fillMaxWidth(),
            )
            Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                Button(
                    onClick = {
                        try {
                            val eid = editingId
                            if (eid == null) {
                                PromptStore.create(context, SystemPromptProfile("", name, desc, promptText))
                                onMessage("Profilo creato")
                            } else {
                                PromptStore.update(context, eid, SystemPromptProfile(eid, name, desc, promptText))
                                onMessage("Profilo aggiornato")
                            }
                            reset()
                            reload()
                        } catch (ex: Throwable) {
                            onMessage(ex.message ?: "Errore")
                        }
                    },
                    enabled = name.isNotBlank() && promptText.isNotBlank(),
                    modifier = Modifier.weight(1f),
                ) {
                    Text(if (editingId == null) "Aggiungi profilo" else "Salva profilo")
                }
                if (editingId != null) {
                    OutlinedButton(onClick = { reset() }) { Text("Annulla") }
                }
            }
        }
    }
}

@Composable
internal fun EnvironmentCheckCard(triggerKey: Any) {
    val context = LocalContext.current
    var report by remember(triggerKey) { mutableStateOf(EnvironmentChecker.run(context)) }
    Card {
        Column(Modifier.padding(16.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
            Row(verticalAlignment = Alignment.CenterVertically) {
                Text(Lang.s("android.envSummary", "Controllo ambiente"), fontWeight = FontWeight.SemiBold, modifier = Modifier.weight(1f))
                IconButton(onClick = { report = EnvironmentChecker.run(context) }) {
                    Icon(Icons.Default.Refresh, contentDescription = "Ricontrolla")
                }
            }
            report.checks.forEach { item ->
                Row(
                    verticalAlignment = Alignment.Top,
                    horizontalArrangement = Arrangement.spacedBy(8.dp),
                    modifier = Modifier.fillMaxWidth(),
                ) {
                    Icon(
                        imageVector = when (item.status) {
                            "ok" -> Icons.Default.CheckCircle
                            "warn" -> Icons.Default.Warning
                            else -> Icons.Default.Error
                        },
                        contentDescription = item.status,
                        modifier = Modifier.size(18.dp).padding(top = 2.dp),
                        tint = when (item.status) {
                            "ok" -> MaterialTheme.colorScheme.primary
                            "warn" -> MaterialTheme.colorScheme.tertiary
                            else -> MaterialTheme.colorScheme.error
                        },
                    )
                    Column(Modifier.weight(1f)) {
                        Text("${item.label}: ${item.value}", style = MaterialTheme.typography.bodySmall, fontWeight = FontWeight.Medium)
                        if (item.detail.isNotBlank()) {
                            Text(item.detail, style = MaterialTheme.typography.labelSmall, color = MaterialTheme.colorScheme.onSurfaceVariant)
                        }
                    }
                }
            }
        }
    }
}
