package dev.ailocalserver.android

import android.Manifest
import android.content.pm.PackageManager
import android.media.AudioFormat
import android.media.AudioRecord
import android.media.MediaRecorder
import android.os.Bundle
import androidx.activity.ComponentActivity
import androidx.activity.compose.setContent
import androidx.activity.result.contract.ActivityResultContracts
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.compose.foundation.isSystemInDarkTheme
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import androidx.core.content.ContextCompat
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import java.io.File
import java.net.Inet4Address
import java.net.NetworkInterface

/**
 * The dashboard of the phone: it loads the omni model, starts the HTTP API and shows
 * the status of the three engines (chat, STT, TTS), all on the same model.
 */
class MainActivity : ComponentActivity() {

    private val permission = registerForActivityResult(ActivityResultContracts.RequestPermission()) { }

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)

        if (ContextCompat.checkSelfPermission(this, Manifest.permission.RECORD_AUDIO)
            != PackageManager.PERMISSION_GRANTED
        ) {
            permission.launch(Manifest.permission.RECORD_AUDIO)
        }

        setContent {
            // The palette of the desktop dashboard (Segoe/Win11): light by default, dark with the system.
            val colors = if (isSystemInDarkTheme()) DarkColors else LightColors
            MaterialTheme(colorScheme = colors) {
                Surface(modifier = Modifier.fillMaxSize(), color = colors.background) { Dashboard() }
            }
        }
    }
}

@Composable
private fun Dashboard() {
    var modelPath by remember { mutableStateOf(defaultModelPath()) }
    var mmprojPath by remember { mutableStateOf(defaultMmprojPath()) }
    var gpuLayers by remember { mutableFloatStateOf(99f) }
    var port by remember { mutableFloatStateOf(17500f) }
    var language by remember { mutableStateOf("it") }
    var voice by remember { mutableStateOf("female") }

    var status by remember { mutableStateOf("Pronto") }
    var loaded by remember { mutableStateOf(false) }
    var serverUp by remember { mutableStateOf(false) }

    var draft by remember { mutableStateOf("") }
    var chat by remember { mutableStateOf(listOf<Pair<String, String>>()) }
    var busy by remember { mutableStateOf(false) }
    var ips by remember { mutableStateOf(localIpv4Addresses()) }

    val context = LocalContext.current

    // The folder the user chose: the app lists the .gguf files and copies the selected ones
    // to its private storage (llama.cpp needs real paths).
    var ggufFiles by remember { mutableStateOf<List<ModelPicker.Entry>>(emptyList()) }
    var modelEntry by remember { mutableStateOf<ModelPicker.Entry?>(null) }
    var mmprojEntry by remember { mutableStateOf<ModelPicker.Entry?>(null) }

    val picker = rememberLauncherForActivityResult(ActivityResultContracts.OpenDocumentTree()) { uri ->
        if (uri != null) {
            ModelPicker.saveTree(context, uri)
            val files = ModelPicker.listGguf(context, uri)
            ggufFiles = files
            modelEntry = ModelPicker.guessModel(files)
            mmprojEntry = ModelPicker.guessMmproj(files)
            status = if (files.isEmpty()) "Nessun file .gguf nella cartella"
            else "Trovati ${files.size} file .gguf"
        }
    }

    val scope = rememberCoroutineScope()
    val scroll = rememberScrollState()

    // The folder is remembered between launches.
    LaunchedEffect(Unit) {
        // 1) the app's own external storage (files pushed with adb or copied earlier): no
    //    permission and a real path, which llama.cpp can open.
        var model: String? = null
        var mmproj: String? = null
        val ownDir = context.getExternalFilesDir(null)
        val ownModels = ownDir?.let { File(it, "models").apply { mkdirs() } }
        val ownModel = ownModels?.let { File(it, "LFM3-Omni-2B-Q4_0.gguf") }
        android.util.Log.d("AiLocal", "externalDir=$ownDir")
        android.util.Log.d("AiLocal", "model=$ownModel exists=${ownModel?.isFile}")
        if (ownModel != null && ownModel.isFile) {
            model = ownModel.absolutePath
            mmproj = ownModel.parentFile?.let { File(it, "mmproj-LFM3-Omni-2B-Q4_0.gguf") }
                ?.takeIf { it.isFile }?.absolutePath
        }

        // 2) the folder chosen with SAF.
        if (model == null) {
            val saved = ModelPicker.loadTree(context)
            if (saved != null) {
                val files = ModelPicker.listGguf(context, saved)
                if (files.isNotEmpty()) {
                    ggufFiles = files
                    modelEntry = ModelPicker.guessModel(files)
                    mmprojEntry = ModelPicker.guessMmproj(files)
                }
            }
        }

        if (model != null && !loaded) {
            modelPath = model
            mmprojPath = mmproj ?: ""
            status = "Caricamento del modello…"
            val ok = withContext(Dispatchers.Default) {
                LlamaEngine.load(model, mmproj ?: "", gpuLayers.toInt(), 4, 16384)
            }
            loaded = ok
            if (ok) {
                ApiServer.start(port.toInt())
                serverUp = true
                ips = localIpv4Addresses()
                status = "modello caricato · API :${port.toInt()}"
            } else {
                status = LlamaEngine.lastError ?: "errore di caricamento"
            }
        }
    }

    Column(
        modifier = Modifier
            .fillMaxSize()
            .padding(16.dp)
            .verticalScroll(scroll),
        verticalArrangement = Arrangement.spacedBy(12.dp),
    ) {
        Text("AiLocalVoiceServer · Android", style = MaterialTheme.typography.headlineSmall, fontWeight = FontWeight.Bold)
        Text("LFM3-Omni-2B · chat, STT e TTS con un solo modello", style = MaterialTheme.typography.bodySmall)

        Card {
            Column(Modifier.padding(14.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
                Text("Motore omni", fontWeight = FontWeight.SemiBold)
                Row(verticalAlignment = Alignment.CenterVertically) {
                    AssistChip(onClick = { }, label = { Text(if (loaded) "caricato" else "non caricato") })
                    Spacer(Modifier.width(8.dp))
                    Text(status, style = MaterialTheme.typography.bodySmall)
                }
                // ---- file del modello: si sceglie la cartella, non i permessi globali ----
                Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                    OutlinedButton(onClick = { picker.launch(null) }) { Text("Sfoglia cartella") }
                    if (ggufFiles.isNotEmpty()) {
                        AssistChip(onClick = { }, label = { Text("${ggufFiles.size} .gguf") })
                    }
                }

                if (ggufFiles.isNotEmpty()) {
                    ModelDropdown("Modello", ggufFiles, modelEntry) { modelEntry = it }
                    ModelDropdown("mmproj", ggufFiles, mmprojEntry) { mmprojEntry = it }
                }

                if (modelPath.isNotBlank()) Text("Modello: $modelPath", style = MaterialTheme.typography.labelSmall)
                if (mmprojPath.isNotBlank()) Text("mmproj: $mmprojPath", style = MaterialTheme.typography.labelSmall)

                Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                    Button(
                        enabled = !busy && modelEntry != null,
                        onClick = {
                            busy = true
                            status = "Copia dei file nell'archivio dell'app…"
                            scope.launch {
                                val chosenModel = modelEntry
                                val chosenMmproj = mmprojEntry
                                val paths = withContext(Dispatchers.IO) {
                                    val model = chosenModel?.let { ModelPicker.copyToApp(context, it) }
                                    val mmproj = chosenMmproj?.let { ModelPicker.copyToApp(context, it) }
                                    model to mmproj
                                }
                                val (model, mmproj) = paths
                                modelPath = model ?: ""
                                mmprojPath = mmproj ?: ""
                                if (model == null) {
                                    status = "Impossibile copiare il modello nella cartella dell'app"
                                    busy = false
                                    return@launch
                                }
                                val ok = withContext(Dispatchers.Default) {
                                    LlamaEngine.load(model, mmproj ?: "", gpuLayers.toInt(), 4, 16384)
                                }
                                loaded = ok
                                status = if (ok) "modello caricato" else (LlamaEngine.lastError ?: "errore")
                                busy = false
                            }
                        },
                    ) { Text("Carica modello") }

                    OutlinedButton(
                        enabled = loaded,
                        onClick = {
                            LlamaEngine.free()
                            loaded = false
                            status = "modello scaricato"
                        },
                    ) { Text("Scarica") }
                }
            }
        }

        Card {
            Column(Modifier.padding(14.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
                Text("API HTTP", fontWeight = FontWeight.SemiBold)
                if (serverUp) {
                    val shown = ips.map { "http://$it:${port.toInt()}" }
                    shown.forEach { Text(it, style = MaterialTheme.typography.bodySmall) }
                    if (shown.isEmpty()) {
                        Text("http://0.0.0.0:${port.toInt()}", style = MaterialTheme.typography.bodySmall)
                    }
                    Text(
                        "Stessa API del server Windows · /v1/chat/completions, /v1/audio/transcriptions, /v1/audio/speech, /v1/voice/chat",
                        style = MaterialTheme.typography.labelSmall,
                    )
                } else {
                    Text("server fermo", style = MaterialTheme.typography.bodySmall)
                }
                Slider(value = port, onValueChange = { port = it }, valueRange = 1024f..65535f)
                Text("Porta ${port.toInt()}", style = MaterialTheme.typography.labelSmall)
                Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                    Button(onClick = {
                        ApiServer.start(port.toInt())
                        serverUp = true
                        ips = localIpv4Addresses()
                        status = if (ips.isEmpty()) "API in ascolto sulla porta ${port.toInt()}"
                        else "API in ascolto su ${ips.joinToString(", ")}:${port.toInt()}"
                    }) { Text("Avvia API") }
                    OutlinedButton(onClick = {
                        ApiServer.stop()
                        serverUp = false
                        status = "API fermata"
                    }) { Text("Ferma API") }
                }
            }
        }

        Card {
            Column(Modifier.padding(14.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
                Text("Chat", fontWeight = FontWeight.SemiBold)
                chat.takeLast(6).forEach { (role, text) ->
                    Text(
                        if (role == "user") "Tu: $text" else "Omni: $text",
                        style = MaterialTheme.typography.bodyMedium,
                        fontWeight = if (role == "user") FontWeight.Normal else FontWeight.SemiBold,
                    )
                }
                OutlinedTextField(
                    value = draft,
                    onValueChange = { draft = it },
                    label = { Text("Messaggio") },
                    modifier = Modifier.fillMaxWidth(),
                )
                Button(
                    enabled = loaded && !busy && draft.isNotBlank(),
                    onClick = {
                        val text = draft.trim()
                        draft = ""
                        busy = true
                        chat = chat + ("user" to text)
                        scope.launch {
                            val answer = withContext(Dispatchers.Default) {
                                LlamaEngine.chat(chat.map { it.first to it.second }, 256, 0.7f)
                            }
                            chat = chat + ("assistant" to answer)
                            busy = false
                        }
                    },
                ) { Text(if (busy) "…" else "Invia") }
            }
        }

        Card {
            Column(Modifier.padding(14.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
                Text("Voce", fontWeight = FontWeight.SemiBold)
                Button(
                    enabled = loaded && !busy,
                    onClick = {
                        busy = true
                        scope.launch {
                            // The JNI calls are synchronous and take seconds: they must stay OFF the main
                // thread, otherwise the whole UI freezes while the model speaks.
                            val wav = withContext(Dispatchers.Default) { Recorder.record(4000) }
                            val pcm = Pcm.wavToPcm16(wav)
                            val text = withContext(Dispatchers.Default) { LlamaEngine.transcribe(pcm, language) }
                            val answer = withContext(Dispatchers.Default) {
                                LlamaEngine.chat(listOf("user" to text), 256, 0.7f)
                            }
                            val speech = withContext(Dispatchers.Default) {
                                LlamaEngine.speak(answer, voice, language)
                            }
                            chat = chat + ("user" to text) + ("assistant" to answer)
                            Player.play(speech)
                            busy = false
                        }
                    },
                ) { Text("Registra e rispondi") }
                Text(
                    "La registrazione usa il microfono e passa tutta la catena sul modello omni.",
                    style = MaterialTheme.typography.bodySmall,
                )
            }
        }

        if (LlamaEngine.lastError != null) {
            Text(LlamaEngine.lastError!!, style = MaterialTheme.typography.bodySmall)
        }
    }
}

/** A file of the chosen folder: the name is shown, the content URI stays in the entry. */
@Composable
private fun ModelDropdown(
    label: String,
    files: List<ModelPicker.Entry>,
    selected: ModelPicker.Entry?,
    onSelect: (ModelPicker.Entry) -> Unit,
) {
    var expanded by remember { mutableStateOf(false) }
    Box {
        OutlinedButton(
            onClick = { expanded = true },
            modifier = Modifier.fillMaxWidth(),
        ) {
            Text("$label: ${selected?.name ?: "nessuno"}")
        }
        DropdownMenu(expanded = expanded, onDismissRequest = { expanded = false }) {
            files.forEach { entry ->
                DropdownMenuItem(
                    text = { Text(entry.name) },
                    onClick = {
                        onSelect(entry)
                        expanded = false
                    },
                )
            }
        }
    }
}

/** The IPv4 addresses of the phone (Wi-Fi, hotspot, …), loopback excluded. */
private fun localIpv4Addresses(): List<String> {
    val result = LinkedHashSet<String>()
    try {
        val interfaces = NetworkInterface.getNetworkInterfaces() ?: return emptyList()
        for (iface in interfaces) {
            if (!iface.isUp || iface.isLoopback) continue
            for (address in iface.inetAddresses) {
                if (address is Inet4Address && !address.isLinkLocalAddress) {
                    address.hostAddress?.let { result.add(it) }
                }
            }
        }
    } catch (_: Throwable) {
        // A device with no network: the fallback (0.0.0.0) is shown instead.
    }
    return result.toList()
}

private val modelDirs = listOf("/sdcard/Download", "/storage/emulated/0/Download", "/sdcard")
private const val modelFile = "LFM3-Omni-2B-Q4_0.gguf"
private const val mmprojFile = "mmproj-LFM3-Omni-2B-Q4_0.gguf"

/** The first copy of the file in the usual Download folders, else the default path. */
private fun findFile(name: String): String {
    for (dir in modelDirs) {
        val candidate = File(dir, name)
        if (candidate.isFile) return candidate.absolutePath
    }
    return File(modelDirs.first(), name).absolutePath
}

private fun defaultModelPath() = findFile(modelFile)

private fun defaultMmprojPath() = findFile(mmprojFile)

/** A 16 kHz mono PCM16 recorder: enough for the omni audio encoder. */
private object Recorder {
    fun record(milliseconds: Int): ByteArray {
        val rate = 16000
        val min = AudioRecord.getMinBufferSize(rate, AudioFormat.CHANNEL_IN_MONO, AudioFormat.ENCODING_PCM_16BIT)
        val bufferSize = maxOf(min, rate * 2)
        val record = AudioRecord(
            MediaRecorder.AudioSource.MIC,
            rate,
            AudioFormat.CHANNEL_IN_MONO,
            AudioFormat.ENCODING_PCM_16BIT,
            bufferSize,
        )
        val out = java.io.ByteArrayOutputStream()
        val buffer = ShortArray(bufferSize / 2)
        record.startRecording()
        val until = System.currentTimeMillis() + milliseconds
        try {
            while (System.currentTimeMillis() < until) {
                val read = record.read(buffer, 0, buffer.size)
                if (read > 0) {
                    val bytes = ByteArray(read * 2)
                    for (i in 0 until read) {
                        bytes[i * 2] = (buffer[i].toInt() and 0xFF).toByte()
                        bytes[i * 2 + 1] = (buffer[i].toInt() shr 8).toByte()
                    }
                    out.write(bytes)
                }
            }
        } finally {
            record.stop()
            record.release()
        }

        val pcm = out.toByteArray()
        return Wav.wrap(pcm, rate, 1, 16)
    }
}

/** Plays a WAV with MediaPlayer. */
private object Player {
    fun play(wav: ByteArray) {
        try {
            val file = File.createTempFile("answer", ".wav")
            file.writeBytes(wav)
            val player = android.media.MediaPlayer.create(null, android.net.Uri.fromFile(file))
            player?.setOnCompletionListener { it.release() }
            player?.start()
        } catch (_: Throwable) {
        }
    }
}
/** Palette of the desktop dashboard (Win11/Segoe): light. */
private val LightColors = lightColorScheme(
    primary = Color(0xFF0067C0),
    onPrimary = Color.White,
    primaryContainer = Color(0x1A0067C0),
    onPrimaryContainer = Color(0xFF0067C0),
    secondary = Color(0xFF5D5D5D),
    background = Color(0xFFF3F3F3),
    onBackground = Color(0xFF1B1B1B),
    surface = Color(0xFFFFFFFF),
    onSurface = Color(0xFF1B1B1B),
    surfaceVariant = Color(0xFFF2F2F2),
    onSurfaceVariant = Color(0xFF5D5D5D),
    outline = Color(0x14000000),
    outlineVariant = Color(0x0F000000),
    error = Color(0xFFC42B1C),
    onError = Color.White,
)

/** The dark variant of the desktop dashboard. */
private val DarkColors = darkColorScheme(
    primary = Color(0xFF4F8CFF),
    onPrimary = Color.White,
    primaryContainer = Color(0x244F8CFF),
    onPrimaryContainer = Color(0xFFB7CDFF),
    secondary = Color(0xFFA0A0A0),
    background = Color(0xFF1F1F1F),
    onBackground = Color(0xFFF3F3F3),
    surface = Color(0xFF2A2A2A),
    onSurface = Color(0xFFF3F3F3),
    surfaceVariant = Color(0xFF333333),
    onSurfaceVariant = Color(0xFFA0A0A0),
    outline = Color(0x24FFFFFF),
    outlineVariant = Color(0x14FFFFFF),
    error = Color(0xFFFF6B5B),
    onError = Color.White,
)