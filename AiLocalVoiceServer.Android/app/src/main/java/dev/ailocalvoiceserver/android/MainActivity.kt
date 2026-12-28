package dev.ailocalvoiceserver.android

import android.Manifest
import android.content.Context
import android.content.Intent
import android.content.pm.PackageManager
import android.media.AudioFormat
import android.media.AudioRecord
import android.media.MediaRecorder
import android.net.Uri
import android.os.Build
import android.os.Bundle
import android.os.Environment
import android.provider.Settings
import androidx.activity.ComponentActivity
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.compose.setContent
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.horizontalScroll
import androidx.compose.foundation.isSystemInDarkTheme
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.automirrored.filled.Chat
import androidx.compose.material.icons.filled.Delete
import androidx.compose.material.icons.filled.Memory
import androidx.compose.material.icons.filled.Home
import androidx.compose.material.icons.filled.RecordVoiceOver
import androidx.compose.material.icons.filled.Refresh
import androidx.compose.material.icons.filled.Share
import androidx.compose.material.icons.filled.Terminal
import androidx.compose.material.icons.filled.Tune
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.LocalView
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.sp
import androidx.compose.ui.unit.dp
import androidx.core.content.ContextCompat
import androidx.core.splashscreen.SplashScreen.Companion.installSplashScreen
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import java.io.File

/**
 * The dashboard of the phone: one button starts the whole engine (model + HTTP API),
 * with an option to start automatically at launch. Three sections: Motore, Chat, Log.
 */
class MainActivity : ComponentActivity() {

    private val permission = registerForActivityResult(ActivityResultContracts.RequestPermission()) { }

    override fun onCreate(savedInstanceState: Bundle?) {
        installSplashScreen()
        super.onCreate(savedInstanceState)

        ApiServer.appVersion = runCatching {
            packageManager.getPackageInfo(packageName, 0).versionName ?: "1.3.0"
        }.getOrDefault("1.3.0")
        ApiServer.appContext = applicationContext
        ApiServer.onShutdown = { runOnUiThread { stopAllAndFinish() } }

        if (ContextCompat.checkSelfPermission(this, Manifest.permission.RECORD_AUDIO)
            != PackageManager.PERMISSION_GRANTED
        ) {
            permission.launch(Manifest.permission.RECORD_AUDIO)
        }

        LogFile.init(this)
        // The language is saved in the preferences (the chip in the top bar switches it).
        Lang.load(this, getSharedPreferences("ailocal_ui", MODE_PRIVATE).getString("lang", "it") ?: "it")
        // OpenCL (Adreno) is the preferred GPU path; Vulkan is kept for other devices.
        // Only used when the matching backend .so is bundled: otherwise CPU.
        LlamaEngine.nativeLibDir = applicationInfo.nativeLibraryDir
        val hasOpenCL = File(applicationInfo.nativeLibraryDir, "libggml-opencl.so").exists()
        val hasVulkan = File(applicationInfo.nativeLibraryDir, "libggml-vulkan.so").exists()
        LlamaEngine.setBackend(
            when {
                hasOpenCL -> "GPU · OpenCL"
                hasVulkan -> "GPU · Vulkan"
                else -> "CPU"
            },
        )
        // Compiled OpenCL kernels are cached here instead of being rebuilt each start.
        LlamaEngine.kernelCacheDir = File(cacheDir, "opencl-kernels").apply { mkdirs() }.absolutePath

        setContent {
            MaterialTheme(
                colorScheme = if (isSystemInDarkTheme()) DarkColors else LightColors,
                shapes = AppShapes,
            ) {
                Surface(modifier = Modifier.fillMaxSize(), color = MaterialTheme.colorScheme.background) {
                    Dashboard()
                }
            }
        }
    }

    private fun stopAllAndFinish() {
        ServiceDiscoveryAnnouncer.stop()
        ApiServer.stop()
        QwenTtsEngine.free()
        LlamaEngine.free()
        finish()
    }

    override fun onDestroy() {
        if (isFinishing) {
            ServiceDiscoveryAnnouncer.stop()
            ApiServer.stop()
            QwenTtsEngine.free()
            LlamaEngine.free()
        }
        super.onDestroy()
    }
}

private enum class Section(val key: String, val fallback: String) {
    HOME("android.tabHome", "Home"),
    VOCI("android.tabVoci", "Voci"),
    CHAT("android.tabChat", "Chat"),
    CONFIG("android.tabConfig", "Config"),
    LOG("android.tabLog", "Log"),
}

@OptIn(ExperimentalMaterial3Api::class)
@Composable
private fun Dashboard() {
    val context = LocalContext.current
    val scope = rememberCoroutineScope()
    val snackbar = remember { SnackbarHostState() }
    var langCode by remember { mutableStateOf(Lang.code) }
    // Reading the language makes the tree recompose when it changes.
    val _language = langCode
    var keepScreenOn by remember { mutableStateOf(false) }
    val view = LocalView.current
    LaunchedEffect(keepScreenOn) { view.keepScreenOn = keepScreenOn }

    var section by remember { mutableStateOf(Section.HOME) }

    val initialPaths = remember { defaultPaths(context) }
    var modelPath by remember { mutableStateOf(initialPaths.first) }
    var mmprojPath by remember { mutableStateOf(initialPaths.second) }

    // Engine selection, persisted (mirrors the desktop settings.json).
    val hasSettingsFile = remember { SettingsStore.exists(context) }
    val initialSettings = remember { SettingsStore.load(context) }
    val initialGpuSupported = remember {
        val info = GpuInfo.detect(context)
        val libDir = context.applicationInfo.nativeLibraryDir
        val hasVk = File(libDir, "libggml-vulkan.so").exists()
        val hasCl = File(libDir, "libggml-opencl.so").exists()
        (hasVk && info.vulkanSupported) || (hasCl && (info.gpu.contains("Adreno", true) || info.soc.contains("Qualcomm", true)))
    }
    var gpuLayers by remember {
        mutableFloatStateOf(
            (if (!hasSettingsFile && initialSettings.gpuLayers == 0 && initialGpuSupported) 99 else initialSettings.gpuLayers).toFloat(),
        )
    }
    var port by remember { mutableFloatStateOf(initialSettings.port.toFloat()) }
    var language by remember { mutableStateOf(initialSettings.stt.language) }
    var voice by remember { mutableStateOf(initialSettings.tts.voice) }
    var llmProvider by remember { mutableStateOf(initialSettings.llm.provider) }
    var sttProvider by remember { mutableStateOf(initialSettings.stt.provider) }
    var ttsProvider by remember { mutableStateOf(initialSettings.tts.provider) }
    var qwenMode by remember { mutableStateOf(initialSettings.tts.qwenMode) }
    var qwenEffect by remember { mutableStateOf(initialSettings.tts.qwenEffect) }
    var defaultPromptId by remember { mutableStateOf(initialSettings.llm.defaultPromptId) }
    var voices by remember { mutableStateOf(emptyList<TtsVoiceInfo>()) }
    var omniVoices by remember { mutableStateOf(emptyList<String>()) }
    var promptVersion by remember { mutableIntStateOf(0) }
    var voicesVersion by remember { mutableIntStateOf(0) }

    // Per-engine tunables, like the desktop Models:Llm/Stt/Tts sections.
    var temperature by remember { mutableFloatStateOf(initialSettings.llm.temperature) }
    var speed by remember { mutableFloatStateOf(initialSettings.tts.speed) }
    var steps by remember { mutableFloatStateOf(initialSettings.tts.steps.toFloat()) }
    var translate by remember { mutableStateOf(initialSettings.stt.translate) }
    val customSystemPrompt = remember { initialSettings.llm.systemPrompt }

    var loaded by remember { mutableStateOf(false) }
    var serverUp by remember { mutableStateOf(false) }
    var busy by remember { mutableStateOf(false) }
    var status by remember { mutableStateOf(Lang.s("android.ready", "Pronto")) }
    var bindAddress by remember { mutableStateOf(initialSettings.bindAddress) }

    var draft by remember { mutableStateOf("") }
    var chat by remember { mutableStateOf(listOf<PlaygroundMessage>()) }
    var logText by remember { mutableStateOf("") }
    var logAuto by remember { mutableStateOf(false) }

    // Auto start: on by default, stored in the preferences.
    val prefs = remember { context.getSharedPreferences("ailocal_ui", android.content.Context.MODE_PRIVATE) }
    var autoStart by remember { mutableStateOf(initialSettings.autoStart) }

    // The web dashboard reads the same log as the app's Log tab.
    LaunchedEffect(Unit) {
        ApiServer.logProvider = { LogFile.read(context) }
        ApiServer.onDataChanged = {
            promptVersion++
            voicesVersion++
        }
    }

    // The voice list depends on the selected TTS engine and Qwen mode (presets / clone / both).
    LaunchedEffect(loaded, ttsProvider, qwenMode, voicesVersion) {
        val omni = if (loaded) {
            withContext(Dispatchers.IO) {
                runCatching {
                    LlamaEngine.nativeVoices().split(",")
                        .map { it.trim() }
                        .filter { it.isNotEmpty() }
                }.getOrDefault(emptyList())
            }
        } else emptyList()
        val cloned = withContext(Dispatchers.IO) {
            QwenVoiceStore.list(context).map { TtsVoiceInfo("clone:${it.id}", it.name, "cloned") }
        }
        omniVoices = omni
        voices = VoiceCatalog.forProvider(ttsProvider, omni, qwenMode, cloned)
        ApiServer.omniVoices = omni
        if (voices.isNotEmpty() && voices.none { it.id == voice }) {
            voice = voices.first().id
        }
    }

    /** Snapshot of the current selection, used for both the API and persistence. */
    fun currentSettings() = EngineSettings(
        llm = LlmEngineSettings(
            provider = llmProvider,
            model = modelPath,
            temperature = temperature,
            systemPrompt = customSystemPrompt,
            defaultPromptId = defaultPromptId,
        ),
        stt = SttEngineSettings(
            provider = sttProvider,
            model = modelPath,
            language = language,
            translate = translate,
        ),
        tts = TtsEngineSettings(
            provider = ttsProvider,
            voice = voice,
            language = language,
            speed = speed,
            steps = steps.toInt(),
            qwenMode = qwenMode,
            qwenVariant = "0.6b_int4",
            qwenEffect = qwenEffect,
        ),
        gpuLayers = gpuLayers.toInt(),
        threads = 4,
        contextSize = LlamaEngine.contextSize,
        port = port.toInt(),
        bindAddress = bindAddress,
        autoStart = autoStart,
        keepScreenOn = keepScreenOn,
        modelPath = modelPath,
        mmprojPath = mmprojPath,
    )

    // Persist every setting change, like the desktop AppSettingsStore.
    LaunchedEffect(
        llmProvider, sttProvider, ttsProvider, qwenMode, qwenEffect, defaultPromptId,
        language, voice, gpuLayers, port, bindAddress, autoStart, keepScreenOn,
        temperature, speed, steps, translate,
    ) {
        val snap = currentSettings()
        ApiServer.settings = snap
        SettingsStore.save(context, snap)
    }

    // Auto-update the log page: poll the file while the flag is on, so a running
    // engine can be watched live without leaving the tab.
    LaunchedEffect(logAuto) {
        while (logAuto) {
            logText = withContext(Dispatchers.IO) { LogFile.read(context) }
            delay(1500)
        }
    }

    // Folder picker (SAF): the chosen GGUF are copied into the app storage, because
    // llama.cpp cannot open a content:// URI.
    val picker = rememberLauncherForActivityResult(ActivityResultContracts.OpenDocumentTree()) { uri ->
        if (uri != null) {
            ModelPicker.saveTree(context, uri)
            scope.launch {
                busy = true
                val files = withContext(Dispatchers.IO) { ModelPicker.listGguf(context, uri) }
                val paths = withContext(Dispatchers.IO) {
                    val model = ModelPicker.guessModel(files)?.let { ModelPicker.copyToApp(context, it) }
                    val mmproj = ModelPicker.guessMmproj(files)?.let { ModelPicker.copyToApp(context, it) }
                    model to mmproj
                }
                if (paths.first != null) modelPath = paths.first!!
                if (paths.second != null) mmprojPath = paths.second!!
                busy = false
                status = if (files.isEmpty()) {
                    Lang.s("android.noGgufFound", "Nessun file .gguf nella cartella")
                } else {
                    Lang.s("android.filesCopied", "File copiati nella cartella dell'app")
                }
            }
        }
    }

    fun refreshLog() {
        logText = LogFile.read(context)
    }

    fun ensureApiServer(port: Int, bind: String) {
        if (serverUp && ApiServer.running) return
        ApiServer.settings = currentSettings()
        ApiServer.settingsSaver = { SettingsStore.save(context, it) }
        ApiServer.start(port, bindAddress = bind)
        serverUp = true
        ServiceDiscoveryAnnouncer.start(context, port, android.os.Build.MODEL ?: "android")
    }

    fun startEngine(port: Int, bind: String) {
        if (busy) return
        busy = true
        status = Lang.s("android.loading", "Caricamento del modello…")
        // Apply the env overrides before contextSize is read.
        LlamaEngine.prepare()
        LlamaEngine.gpuLayers = gpuLayers.toInt()
        LlamaEngine.llmProvider = llmProvider
        LlamaEngine.sttProvider = sttProvider
        LlamaEngine.ttsProvider = ttsProvider
        scope.launch {
            try {
                // Always bring up the HTTP API first so Qwen3-TTS standalone, voices,
                // prompts and monitoring work even before LFM3-Omni finishes (or on low-RAM phones).
                ensureApiServer(port, bind)
                val ok = withContext(Dispatchers.Default) {
                    LlamaEngine.load(modelPath.trim(), mmprojPath.trim(), gpuLayers.toInt(), 4, LlamaEngine.contextSize)
                }
                loaded = ok
                if (ok) {
                    status = Lang.s("android.engineActive", "Motore attivo · API :{port}").replace("{port}", port.toString())
                } else {
                    status = LlamaEngine.lastError ?: Lang.s("android.loadError", "errore di caricamento")
                }
            } catch (t: Throwable) {
                LogFile.append("engine", "startEngine error: ${t.message}")
                status = t.message ?: Lang.s("android.loadError", "errore di caricamento")
            } finally {
                busy = false
            }
        }
    }

    fun stopEngine() {
        Player.stop()
        ServiceDiscoveryAnnouncer.stop()
        ApiServer.stop()
        QwenTtsEngine.free()
        LlamaEngine.free()
        serverUp = false
        loaded = false
        status = Lang.s("android.engineStopped", "motore fermo")
    }

    // Auto start, once per process.
    val started = remember { mutableStateOf(false) }
    var storageGranted by remember { mutableStateOf(hasStorageAccess(context)) }

    fun maybeAutoStart() {
        storageGranted = hasStorageAccess(context)
        if (!started.value && storageGranted) {
            started.value = true
            // Always expose the HTTP API (so Qwen3-TTS standalone & voice management work
            // even when autoStart=false on low-RAM devices).
            ensureApiServer(port.toInt(), bindAddress)
            if (autoStart) {
                startEngine(port.toInt(), bindAddress)
            } else {
                status = "API :${port.toInt()} attiva (LFM3-Omni fermo · Qwen3-TTS pronto)"
            }
        }
    }

    // Storage access: the model may live in the shared Download folder, which needs
    // "All files access" (API 30+). It is requested at startup because the SAF grant
    // used by the folder picker is dropped on every reinstall.
    val allFilesAccess = rememberLauncherForActivityResult(
        ActivityResultContracts.StartActivityForResult()
    ) { maybeAutoStart() }
    val legacyStorage = rememberLauncherForActivityResult(
        ActivityResultContracts.RequestPermission()
    ) { maybeAutoStart() }

    fun requestStorageAccess() {
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.R) {
            allFilesAccess.launch(
                Intent(
                    Settings.ACTION_MANAGE_APP_ALL_FILES_ACCESS_PERMISSION,
                    Uri.parse("package:${context.packageName}")
                )
            )
        } else {
            legacyStorage.launch(Manifest.permission.READ_EXTERNAL_STORAGE)
        }
    }

    LaunchedEffect(Unit) {
        if (hasStorageAccess(context)) maybeAutoStart() else requestStorageAccess()
    }

    Scaffold(
        topBar = {
            TopAppBar(
                title = {
                    Column {
                        Text("AiLocalVoiceServer", fontWeight = FontWeight.SemiBold)
                        Text(
                            if (loaded) "LFM3-Omni · ${LlamaEngine.backendLabel()}"
                            else Lang.s("android.engineStopped", "motore fermo"),
                            style = MaterialTheme.typography.labelSmall,
                            color = MaterialTheme.colorScheme.onSurfaceVariant,
                        )
                    }
                },
                actions = {
                    FilterChip(
                        selected = false,
                        onClick = {
                            langCode = if (langCode == "it") "en" else "it"
                            Lang.load(context, langCode)
                            prefs.edit().putString("lang", langCode).apply()
                        },
                        label = { Text(langCode.uppercase()) },
                    )
                    AssistChip(
                        onClick = { },
                        label = { Text(if (serverUp) "API" else Lang.s("android.apiOff", "off")) },
                        colors = AssistChipDefaults.assistChipColors(
                            containerColor = if (serverUp) MaterialTheme.colorScheme.primaryContainer
                            else MaterialTheme.colorScheme.surfaceVariant,
                        ),
                    )
                },
            )
        },
        bottomBar = {
            NavigationBar {
                Section.entries.forEach { item ->
                    val itemLabel = Lang.s(item.key, item.fallback)
                    NavigationBarItem(
                        selected = section == item,
                        onClick = { section = item },
                        icon = {
                            Icon(
                                imageVector = when (item) {
                                    Section.HOME -> Icons.Default.Home
                                    Section.VOCI -> Icons.Default.RecordVoiceOver
                                    Section.CHAT -> Icons.AutoMirrored.Filled.Chat
                                    Section.CONFIG -> Icons.Default.Tune
                                    Section.LOG -> Icons.Default.Terminal
                                },
                                contentDescription = itemLabel,
                            )
                        },
                        label = { Text(itemLabel) },
                    )
                }
            }
        },
        snackbarHost = { SnackbarHost(snackbar) },
    ) { padding ->
        when (section) {
            Section.HOME -> HomeScreen(
                modifier = Modifier.padding(padding),
                loaded = loaded,
                serverUp = serverUp,
                busy = busy,
                status = status,
                backend = LlamaEngine.backendLabel(),
                port = port.toInt(),
                ips = LocalIps.list(),
                autoStart = autoStart,
                onAutoStart = {
                    autoStart = it
                    prefs.edit().putBoolean("auto_start", it).apply()
                    if (it && !loaded) startEngine(port.toInt(), bindAddress)
                },
                keepScreenOn = keepScreenOn,
                onKeepScreenOn = { keepScreenOn = it },
                storageGranted = storageGranted,
                onGrantStorage = { requestStorageAccess() },
                onStart = { startEngine(port.toInt(), bindAddress) },
                onStop = { stopEngine() },
                onOpenSettings = { section = Section.CONFIG },
                onOpenVoices = { section = Section.VOCI },
            )

            Section.VOCI -> VoicesScreen(
                modifier = Modifier.padding(padding),
                ttsProvider = ttsProvider,
                onTtsProvider = { ttsProvider = it },
                qwenMode = qwenMode,
                onQwenMode = { qwenMode = it },
                qwenEffect = qwenEffect,
                onQwenEffect = { qwenEffect = it },
                voice = voice,
                onVoice = { voice = it },
                omniVoices = omniVoices,
                onVoicesChanged = { voicesVersion++ },
                onMessage = { msg -> scope.launch { snackbar.showSnackbar(msg) } },
            )

            Section.CONFIG -> EngineScreen(
                modifier = Modifier.padding(padding),
                modelPath = modelPath, onModelPath = { modelPath = it },
                mmprojPath = mmprojPath, onMmproj = { mmprojPath = it },
                gpuLayers = gpuLayers, onGpu = { gpuLayers = it },
                port = port, onPort = { port = it },
                language = language, onLanguage = { language = it },
                voice = voice, onVoice = { voice = it },
                llmProvider = llmProvider, onLlmProvider = { llmProvider = it },
                sttProvider = sttProvider, onSttProvider = { sttProvider = it },
                ttsProvider = ttsProvider, onTtsProvider = { ttsProvider = it },
                voices = voices,
                temperature = temperature, onTemperature = { temperature = it },
                speed = speed, onSpeed = { speed = it },
                steps = steps, onSteps = { steps = it },
                translate = translate, onTranslate = { translate = it },
                autoStart = autoStart, onAutoStart = {
                    autoStart = it
                    prefs.edit().putBoolean("auto_start", it).apply()
                    if (it && !loaded) startEngine(port.toInt(), bindAddress)
                },
                loaded = loaded, serverUp = serverUp, busy = busy, status = status,
                backend = LlamaEngine.backendLabel(),
                ips = LocalIps.list(),
                ifaces = NetworkInfo.interfaces(context),
                bindAddress = bindAddress,
                onBind = { bindAddress = it },
                storageGranted = storageGranted,
                onGrantStorage = { requestStorageAccess() },
                keepScreenOn = keepScreenOn,
                onKeepScreenOn = { keepScreenOn = it },
                onBrowse = { picker.launch(null) },
                onStart = { p, b -> startEngine(p, b) },
                onStop = { stopEngine() },
                onPromptsChanged = {
                    defaultPromptId = PromptStore.getDefault(context).id
                    promptVersion++
                },
                onMessage = { msg -> scope.launch { snackbar.showSnackbar(msg) } },
            )

            Section.CHAT -> PlaygroundChatScreen(
                modifier = Modifier.padding(padding),
                loaded = loaded,
                chat = chat,
                onChatChange = { chat = it },
                draft = draft,
                onDraft = { draft = it },
                busy = busy,
                onBusyChange = { busy = it },
                promptVersion = promptVersion,
                selectedPromptId = defaultPromptId,
                onSelectPrompt = { defaultPromptId = it },
                customSystemPrompt = customSystemPrompt,
                temperature = temperature,
                language = language,
                onLanguage = { language = it },
                ttsProvider = ttsProvider,
                onTtsProvider = { ttsProvider = it },
                qwenMode = qwenMode,
                onQwenMode = { qwenMode = it },
                qwenEffect = qwenEffect,
                onQwenEffect = { qwenEffect = it },
                voice = voice,
                onVoice = { voice = it },
                speed = speed,
                onSpeed = { speed = it },
                omniVoices = omniVoices,
                voicesVersion = voicesVersion,
                onClearChats = {
                    ApiServer.clearHistory()
                    chat = emptyList()
                },
                onMessage = { msg -> scope.launch { snackbar.showSnackbar(msg) } },
            )

            Section.LOG -> LogScreen(
                modifier = Modifier.padding(padding),
                text = logText,
                autoUpdate = logAuto,
                onAutoUpdate = { logAuto = it },
                onRefresh = { refreshLog() },
                onClear = { LogFile.clear(context); logText = "" },
                onShare = {
                    val intent = Intent(Intent.ACTION_SEND).apply {
                        type = "text/plain"
                        putExtra(Intent.EXTRA_TEXT, logText.take(20000))
                        putExtra(Intent.EXTRA_SUBJECT, "AiLocalVoiceServer log")
                    }
                    context.startActivity(Intent.createChooser(intent, "Condividi log"))
                },
            )
        }
    }
}

@OptIn(ExperimentalMaterial3Api::class)
@Composable
private fun EngineScreen(
    modifier: Modifier,
    modelPath: String, onModelPath: (String) -> Unit,
    mmprojPath: String, onMmproj: (String) -> Unit,
    gpuLayers: Float, onGpu: (Float) -> Unit,
    port: Float, onPort: (Float) -> Unit,
    language: String, onLanguage: (String) -> Unit,
    voice: String, onVoice: (String) -> Unit,
    llmProvider: String, onLlmProvider: (String) -> Unit,
    sttProvider: String, onSttProvider: (String) -> Unit,
    ttsProvider: String, onTtsProvider: (String) -> Unit,
    voices: List<TtsVoiceInfo>,
    temperature: Float, onTemperature: (Float) -> Unit,
    speed: Float, onSpeed: (Float) -> Unit,
    steps: Float, onSteps: (Float) -> Unit,
    translate: Boolean, onTranslate: (Boolean) -> Unit,
    autoStart: Boolean, onAutoStart: (Boolean) -> Unit,
    loaded: Boolean, serverUp: Boolean, busy: Boolean, status: String, backend: String,
    ips: List<String>,
    ifaces: List<NetworkInfo.Iface>,
    bindAddress: String, onBind: (String) -> Unit,
    storageGranted: Boolean, onGrantStorage: () -> Unit,
    keepScreenOn: Boolean, onKeepScreenOn: (Boolean) -> Unit,
    onBrowse: () -> Unit,
    onStart: (Int, String) -> Unit, onStop: () -> Unit,
    onPromptsChanged: () -> Unit,
    onMessage: (String) -> Unit,
) {
    val context = LocalContext.current
    Column(
        modifier = modifier.fillMaxSize().verticalScroll(rememberScrollState()).padding(16.dp),
        verticalArrangement = Arrangement.spacedBy(12.dp),
    ) {
        // The shared Download folder (where the model may live) is unreadable without
        // "All files access" — offer the grant here too, in case the startup dialog
        // was dismissed.
        if (!storageGranted) {
            Card(colors = CardDefaults.cardColors(containerColor = MaterialTheme.colorScheme.errorContainer)) {
                Column(Modifier.padding(16.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
                    Text(Lang.s("android.storageTitle", "Accesso ai file non consentito"), fontWeight = FontWeight.SemiBold)
                    Text(
                        Lang.s("android.storageDesc", "Il modello nella cartella Download non è leggibile. Concedi l'accesso per avviare il motore."),
                        style = MaterialTheme.typography.bodySmall,
                    )
                    Button(onClick = onGrantStorage) { Text(Lang.s("android.storageGrant", "Consenti accesso ai file")) }
                }
            }
        }

        // Engine routing, mirroring the desktop settings (Models:Llm/Stt/Tts:Provider).
        Card {
            Column(Modifier.padding(16.dp), verticalArrangement = Arrangement.spacedBy(6.dp)) {
                Text(Lang.s("android.engines", "Motori"), fontWeight = FontWeight.SemiBold)
                Text("LLM", style = MaterialTheme.typography.labelMedium)
                Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                    FilterChip(
                        selected = llmProvider == EngineSettings.PROVIDER_OMNI,
                        onClick = { onLlmProvider(EngineSettings.PROVIDER_OMNI) },
                        label = { Text("Omni") },
                    )
                    FilterChip(
                        selected = llmProvider == EngineSettings.PROVIDER_TEXT,
                        onClick = { onLlmProvider(EngineSettings.PROVIDER_TEXT) },
                        label = { Text(Lang.s("android.textOnly", "Solo testo")) },
                    )
                }
                Text("STT", style = MaterialTheme.typography.labelMedium)
                Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                    FilterChip(
                        selected = sttProvider == EngineSettings.PROVIDER_OMNI,
                        onClick = { onSttProvider(EngineSettings.PROVIDER_OMNI) },
                        label = { Text("Omni") },
                    )
                    FilterChip(
                        selected = sttProvider == EngineSettings.PROVIDER_SHERPA,
                        onClick = { onSttProvider(EngineSettings.PROVIDER_SHERPA) },
                        label = { Text("Sherpa-onnx") },
                    )
                }
                Text("TTS", style = MaterialTheme.typography.labelMedium)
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
                Text(Lang.s("android.languageName", "Lingua"), style = MaterialTheme.typography.labelMedium)
                Row(
                    modifier = Modifier.horizontalScroll(rememberScrollState()),
                    horizontalArrangement = Arrangement.spacedBy(6.dp),
                ) {
                    listOf("it", "en", "fr", "es", "de", "pt").forEach { code ->
                        FilterChip(
                            selected = language.equals(code, ignoreCase = true),
                            onClick = { onLanguage(code) },
                            label = { Text(code.uppercase()) },
                        )
                    }
                }
                if (voices.isNotEmpty()) {
                    Text(Lang.s("android.voice", "Voce"), style = MaterialTheme.typography.labelMedium)
                    Row(
                        modifier = Modifier.horizontalScroll(rememberScrollState()),
                        horizontalArrangement = Arrangement.spacedBy(8.dp),
                    ) {
                        for (v in voices) {
                            FilterChip(
                                selected = voice == v.id,
                                onClick = { onVoice(v.id) },
                                label = { Text(v.name) },
                            )
                        }
                    }
                }
            }
        }

        // Per-engine tunables, shown only for the providers that actually use them
        // (same idea as the desktop Models:Llm / Models:Stt / Models:Tts sections).
        Card {
            Column(Modifier.padding(16.dp), verticalArrangement = Arrangement.spacedBy(6.dp)) {
                Text(Lang.s("android.parameters", "Parametri"), fontWeight = FontWeight.SemiBold)
                Text(
                    "${Lang.s("android.llmTemp", "LLM · temperatura")} %.2f".format(temperature),
                    style = MaterialTheme.typography.labelMedium,
                )
                Slider(value = temperature, onValueChange = onTemperature, valueRange = 0f..2f)
                Row(verticalAlignment = Alignment.CenterVertically) {
                    Text(Lang.s("android.sttTranslate", "STT · traduci in inglese"), modifier = Modifier.weight(1f))
                    Switch(checked = translate, onCheckedChange = onTranslate)
                }
                Text(
                    "${Lang.s("android.ttsSpeed", "TTS · velocità")} %.2f".format(speed),
                    style = MaterialTheme.typography.labelMedium,
                )
                Slider(value = speed, onValueChange = onSpeed, valueRange = 0.5f..2f)
                if (ttsProvider == EngineSettings.TTS_SUPERTONIC) {
                    Text(
                        "${Lang.s("android.supertonicSteps", "Supertonic · step")} %d".format(steps.toInt()),
                        style = MaterialTheme.typography.labelMedium,
                    )
                    Slider(value = steps, onValueChange = onSteps, valueRange = 4f..32f)
                }
            }
        }

        Card {
            Column(Modifier.padding(16.dp), verticalArrangement = Arrangement.spacedBy(10.dp)) {
                Row(verticalAlignment = Alignment.CenterVertically) {
                    Column(Modifier.weight(1f)) {
                        Text(Lang.s("android.omniTitle", "Motore omni"), fontWeight = FontWeight.SemiBold)
                        Text(status, style = MaterialTheme.typography.bodySmall)
                    }
                    FilledTonalButton(onClick = { if (loaded) onStop() else onStart(port.toInt(), bindAddress) }, enabled = !busy) {
                        Text(if (loaded) Lang.s("action.stop", "Ferma") else Lang.s("action.start", "Avvia"))
                    }
                }
                Row(verticalAlignment = Alignment.CenterVertically) {
                    AssistChip(onClick = { }, label = { Text(backend) })
                    Spacer(Modifier.width(8.dp))
                    AssistChip(
                        onClick = { },
                        label = {
                            Text(
                                if (serverUp) "API :${port.toInt()}"
                                else Lang.s("android.apiStopped", "API ferma")
                            )
                        },
                    )
                }
                HorizontalDivider()
                Row(verticalAlignment = Alignment.CenterVertically) {
                    Column(Modifier.weight(1f)) {
                        Text(Lang.s("android.autoStart", "Avvio automatico"), style = MaterialTheme.typography.bodyMedium)
                        Text(Lang.s("android.autoStartDesc", "All'apertura dell'app"), style = MaterialTheme.typography.labelSmall)
                    }
                    Switch(checked = autoStart, onCheckedChange = onAutoStart)
                }
            }
        }

        Card {
            Column(Modifier.padding(16.dp), verticalArrangement = Arrangement.spacedBy(10.dp)) {
                Text(Lang.s("android.model", "Modello"), fontWeight = FontWeight.SemiBold)
                // The path is shown as a folder plus a chip with the file name (no extension).
                Text(
                    "${Lang.s("android.folder", "Cartella")}: ${modelPath.substringBeforeLast('/', "/sdcard")}",
                    style = MaterialTheme.typography.labelSmall,
                )
                AssistChip(
                    onClick = { },
                    label = { Text(modelPath.substringAfterLast('/').removeSuffix(".gguf")) },
                )
                Text(
                    "mmproj: ${mmprojPath.substringAfterLast('/')}",
                    style = MaterialTheme.typography.labelSmall,
                )
                Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                    OutlinedButton(
                        onClick = onBrowse,
                        modifier = Modifier.weight(1f),
                    ) { Text(Lang.s("android.browseFolder", "Sfoglia cartella")) }
                }
                Text(
                    Lang.s("android.folderHint", "I file restano nella cartella scelta; il motore li apre direttamente."),
                    style = MaterialTheme.typography.labelSmall,
                )
            }
        }

        Card {
            Column(Modifier.padding(16.dp), verticalArrangement = Arrangement.spacedBy(10.dp)) {
                val gpu = remember { GpuInfo.detect(context) }
                val vulkanLib = remember {
                    File(context.applicationInfo.nativeLibraryDir, "libggml-vulkan.so").exists()
                }
                val openclLib = remember {
                    File(context.applicationInfo.nativeLibraryDir, "libggml-opencl.so").exists()
                }
                val isAdreno = remember(gpu) {
                    gpu.gpu.contains("Adreno", ignoreCase = true) || gpu.soc.contains("Qualcomm", ignoreCase = true)
                }
                val hasGpuPlugin = vulkanLib || openclLib
                val gpuRunnable = (vulkanLib && gpu.vulkanSupported) || (openclLib && isAdreno)
                val gpuSelected = gpuLayers > 0f && gpuRunnable

                Text(Lang.s("android.computeTitle", "Calcolo"), fontWeight = FontWeight.SemiBold)
                Text(
                    when {
                        !gpuSelected -> "CPU"
                        LlamaEngine.loaded -> LlamaEngine.backendLabel()
                        openclLib && isAdreno -> "GPU · OpenCL"
                        vulkanLib && gpu.vulkanSupported -> "GPU · Vulkan"
                        else -> "CPU"
                    },
                    style = MaterialTheme.typography.labelSmall,
                )
                if (LlamaEngine.loaded && LlamaEngine.backendNote.isNotBlank()) {
                    Text(
                        LlamaEngine.backendNote,
                        style = MaterialTheme.typography.labelSmall,
                        color = MaterialTheme.colorScheme.error,
                    )
                }
                Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                    FilterChip(
                        selected = !gpuSelected,
                        onClick = { onGpu(0f) },
                        label = { Text("CPU") },
                    )
                    FilterChip(
                        selected = gpuSelected,
                        enabled = gpuRunnable,
                        onClick = { onGpu(99f) },
                        label = { Text("GPU") },
                    )
                }
                if (!hasGpuPlugin) {
                    Text(
                        Lang.s("android.noGpuBackend", "Build solo CPU: ricompila con -DGGML_VULKAN=ON per usare la GPU."),
                        style = MaterialTheme.typography.labelSmall,
                    )
                } else if (!gpuRunnable && gpu.vulkan && !gpu.vulkanSupported) {
                    Text(
                        Lang.s(
                            "android.vulkanRequires12",
                            "Questo dispositivo espone Vulkan {ver}: ggml-vulkan richiede Vulkan 1.2+, uso la CPU.",
                        ).replace("{ver}", gpu.vulkanVersionText),
                        style = MaterialTheme.typography.labelSmall,
                    )
                }

                HorizontalDivider()
                Text(Lang.s("android.detection", "Rilevamento"), fontWeight = FontWeight.SemiBold, style = MaterialTheme.typography.titleSmall)
                Text("GPU: ${gpu.gpu}", style = MaterialTheme.typography.bodySmall)
                Text(
                    "GLES ${gpu.gles} · Vulkan: ${gpu.vulkanLabel} · CPU ${gpu.cpuCores} core",
                    style = MaterialTheme.typography.bodySmall,
                )

                Slider(value = gpuLayers, onValueChange = onGpu, valueRange = 0f..99f)
                Text("${Lang.s("android.gpu", "Livelli su GPU")}: ${gpuLayers.toInt()}", style = MaterialTheme.typography.labelSmall)
            }
        }

        Card {
            Column(Modifier.padding(16.dp), verticalArrangement = Arrangement.spacedBy(10.dp)) {
                Text(Lang.s("android.apiTitle", "API HTTP"), fontWeight = FontWeight.SemiBold)
                Text("${Lang.s("android.binding", "Binding")}: $bindAddress", style = MaterialTheme.typography.labelSmall)
                BindingPicker(
                    options = listOf("0.0.0.0") + ifaces.map { it.ip },
                    labels = listOf(Lang.s("android.allInterfaces", "Tutte (0.0.0.0)")) + ifaces.map { it.label },
                    selected = bindAddress,
                    onSelect = onBind,
                )
                Slider(value = port, onValueChange = onPort, valueRange = 1024f..65535f)
                Text("${Lang.s("android.port", "Porta API")}: ${port.toInt()}", style = MaterialTheme.typography.labelSmall)
                if (serverUp) {
                    val shown = ips.map { "http://$it:${port.toInt()}" }
                    shown.forEach { Text(it, style = MaterialTheme.typography.bodyMedium) }
                    if (shown.isEmpty()) Text("http://0.0.0.0:${port.toInt()}", style = MaterialTheme.typography.bodyMedium)
                    Text(
                        Lang.s("android.sameApi", "Stessa API del desktop · /v1/chat/completions, /v1/audio/transcriptions, /v1/audio/speech, /v1/voice/chat"),
                        style = MaterialTheme.typography.labelSmall,
                    )
                } else {
                    Text(Lang.s("android.serverStopped", "Server fermo"), style = MaterialTheme.typography.bodySmall)
                }
                Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                    Button(onClick = { onStart(port.toInt(), bindAddress) }) { Text(Lang.s("android.start", "Avvia / Riavvia")) }
                    OutlinedButton(onClick = onStop) { Text(Lang.s("android.stop", "Ferma")) }
                }
            }
        }

        Card {
            Column(Modifier.padding(16.dp), verticalArrangement = Arrangement.spacedBy(10.dp)) {
                Text("SIM", fontWeight = FontWeight.SemiBold)
                val sims = NetworkInfo.subscriptions(context)
                if (sims.isEmpty()) {
                    Text(Lang.s("android.noSim", "Nessuna SIM rilevata (serve il permesso Telefono)"), style = MaterialTheme.typography.bodySmall)
                } else {
                    sims.forEach { sim ->
                        Text(
                            "Slot ${sim.slot + 1}: ${sim.carrier.ifBlank { Lang.s("android.unknownCarrier", "operatore sconosciuto") }}",
                            style = MaterialTheme.typography.bodySmall,
                        )
                    }
                }
            }
        }

        Card {
            Column(Modifier.padding(16.dp), verticalArrangement = Arrangement.spacedBy(10.dp)) {
                Text(Lang.s("android.system", "Sistema"), fontWeight = FontWeight.SemiBold)
                Text("${Lang.s("android.sistemaBackend", "Backend")}: ${LlamaEngine.backendLabel()}", style = MaterialTheme.typography.bodySmall)
                // The native core decides: the GPU may have been dropped after a failure.
                if (LlamaEngine.backendNote.isNotBlank()) {
                    Text(
                        LlamaEngine.backendNote,
                        style = MaterialTheme.typography.bodySmall,
                        color = MaterialTheme.colorScheme.error,
                    )
                }
                val info = LlamaEngine.backendInfo
                Text(
                    "${Lang.s("android.sistemaThread", "Thread")}: ${info.threads.takeIf { it > 0 } ?: 4} · ${Lang.s("android.sistemaContext", "Contesto")}: ${info.ctx.takeIf { it > 0 } ?: LlamaEngine.contextSize}",
                    style = MaterialTheme.typography.bodySmall,
                )
                if (info.cfg.isNotBlank()) {
                    Text("${info.cfg} · ${Lang.s("android.gpu", "Livelli su GPU")}: ${info.ngl}", style = MaterialTheme.typography.bodySmall)
                }
                Text("${Lang.s("android.sistemaModel", "Modello")}: LFM3-Omni-2B", style = MaterialTheme.typography.bodySmall)
            }
        }

        PromptsManagerCard(
            onPromptsChanged = onPromptsChanged,
            onMessage = onMessage,
        )

        EnvironmentCheckCard(triggerKey = loaded to storageGranted)
    }
}

@Composable
private fun LogScreen(
    modifier: Modifier,
    text: String,
    autoUpdate: Boolean,
    onAutoUpdate: (Boolean) -> Unit,
    onRefresh: () -> Unit,
    onClear: () -> Unit,
    onShare: () -> Unit,
) {
    val context = LocalContext.current
    val mono = androidx.compose.ui.text.font.FontFamily.Monospace

    // The file is chronological; the page shows the newest lines first, so the tail
    // of a long run is visible without scrolling to the bottom.
    val lines = text.lines().filter { it.isNotBlank() }.reversed()

    Column(
        modifier = modifier.fillMaxSize().padding(12.dp),
        verticalArrangement = Arrangement.spacedBy(8.dp),
    ) {
        Row(
            verticalAlignment = Alignment.CenterVertically,
            horizontalArrangement = Arrangement.spacedBy(2.dp),
        ) {
            Text(
                Lang.s("android.log", "Log"),
                style = MaterialTheme.typography.titleMedium,
                modifier = Modifier.weight(1f),
            )
            // Compact icon buttons: refresh / share / clear.
            IconButton(onClick = onRefresh) {
                Icon(Icons.Default.Refresh, contentDescription = Lang.s("android.refresh", "Aggiorna"))
            }
            IconButton(onClick = onShare) {
                Icon(Icons.Default.Share, contentDescription = Lang.s("android.exportLog", "Condividi"))
            }
            IconButton(onClick = onClear) {
                Icon(Icons.Default.Delete, contentDescription = Lang.s("android.clear", "Svuota"))
            }
        }
        Row(
            verticalAlignment = Alignment.CenterVertically,
            horizontalArrangement = Arrangement.spacedBy(8.dp),
        ) {
            Text(
                Lang.s("android.autoUpdate", "Auto-aggiornamento"),
                style = MaterialTheme.typography.labelMedium,
                modifier = Modifier.weight(1f),
            )
            Switch(checked = autoUpdate, onCheckedChange = onAutoUpdate)
        }
        Card(Modifier.weight(1f)) {
            if (lines.isEmpty()) {
                Box(Modifier.fillMaxSize().padding(16.dp)) {
                    Text(
                        Lang.s("android.noLog", "Nessun log: il file viene creato al primo avvio del motore."),
                        style = MaterialTheme.typography.bodySmall,
                    )
                }
            } else {
                LazyColumn(
                    Modifier.fillMaxSize(),
                    contentPadding = PaddingValues(8.dp),
                ) {
                    items(lines) { line -> LogLine(line, mono) }
                }
            }
        }
        Text(
            "${LogFile.path(context)} · ${Lang.s("android.linesCount", "{count} righe").replace("{count}", lines.size.toString())}",
            style = MaterialTheme.typography.labelSmall,
        )
    }
}

/**
 * One log row: `HH:mm:ss.SSS [engine] message`, with the timestamp and the engine
 * dimmed/coloured so the step and its owner are recognisable at a glance.
 */
@Composable
private fun LogLine(line: String, mono: androidx.compose.ui.text.font.FontFamily) {
    val match = Regex("""^(\d\d:\d\d:\d\d\.\d+) \[([^]]+)] (.*)$""").matchEntire(line)
    if (match == null) {
        Text(
            line,
            style = MaterialTheme.typography.bodySmall,
            fontFamily = mono,
            fontSize = 11.sp,
            modifier = Modifier.padding(vertical = 1.dp),
        )
        return
    }
    Row(modifier = Modifier.padding(vertical = 1.dp)) {
        Text(
            match.groupValues[1],
            style = MaterialTheme.typography.bodySmall,
            fontFamily = mono,
            fontSize = 10.sp,
            color = MaterialTheme.colorScheme.onSurfaceVariant,
        )
        Spacer(Modifier.width(6.dp))
        Text(
            "[${match.groupValues[2]}]",
            style = MaterialTheme.typography.bodySmall,
            fontFamily = mono,
            fontSize = 10.sp,
            color = MaterialTheme.colorScheme.primary,
            fontWeight = FontWeight.SemiBold,
        )
        Spacer(Modifier.width(6.dp))
        Text(
            match.groupValues[3],
            style = MaterialTheme.typography.bodySmall,
            fontFamily = mono,
            fontSize = 11.sp,
            color = MaterialTheme.colorScheme.onSurface,
            modifier = Modifier.weight(1f),
        )
    }
}

/** A dropdown to pick the interface the HTTP server binds to. */
@Composable
private fun BindingPicker(
    options: List<String>,
    labels: List<String>,
    selected: String,
    onSelect: (String) -> Unit,
) {
    var expanded by remember { mutableStateOf(false) }
    Box {
        OutlinedButton(
            onClick = { expanded = true },
            modifier = Modifier.fillMaxWidth(),
        ) {
            val index = options.indexOf(selected).coerceAtLeast(0)
            Text(labels.getOrElse(index) { selected })
        }
        DropdownMenu(expanded = expanded, onDismissRequest = { expanded = false }) {
            options.forEachIndexed { index, option ->
                DropdownMenuItem(
                    text = { Text(labels.getOrElse(index) { option }) },
                    onClick = {
                        onSelect(option)
                        expanded = false
                    },
                )
            }
        }
    }
}

/** The IPv4 addresses of the phone. */
private object LocalIps {
    fun list(): List<String> {
        val result = LinkedHashSet<String>()
        try {
            val interfaces = java.net.NetworkInterface.getNetworkInterfaces() ?: return emptyList()
            for (iface in interfaces) {
                if (!iface.isUp || iface.isLoopback) continue
                for (address in iface.inetAddresses) {
                    if (address is java.net.Inet4Address && !address.isLinkLocalAddress) {
                        address.hostAddress?.let { result.add(it) }
                    }
                }
            }
        } catch (_: Throwable) { }
        return result.toList()
    }
}

/** The log file of the engine (not logcat): the app writes it while it runs. */
internal object LogFile {
    @Volatile
    private var file: File? = null

    fun init(context: android.content.Context) {
        file = File(context.filesDir, "engine.log")
    }

    fun path(context: android.content.Context): String =
        File(context.filesDir, "engine.log").absolutePath

    fun read(context: android.content.Context): String {
        val target = file ?: File(context.filesDir, "engine.log")
        if (!target.isFile) return ""
        return target.readLines().takeLast(400).joinToString("\n")
    }

    fun clear(context: Context) {
        try {
            File(context.filesDir, "engine.log").delete()
        } catch (_: Throwable) {
        }
    }

    /** Backwards-compatible entry point: no engine tag. */
    fun append(line: String) = append("app", line)

    /**
     * Appends one line as `HH:mm:ss.SSS [engine] message`.
     *
     * The timestamp makes it possible to see where the time goes, and the engine tag
     * says which service produced the line (llm, stt/omni, tts/supertonic, api…),
     * so a line is attributable even when several services share the page.
     */
    fun append(engine: String, message: String) {
        val target = file ?: return
        try {
            if (target.isFile && target.length() > 2 * 1024 * 1024) {
                val tail = target.readLines().takeLast(2000)
                target.writeText(tail.joinToString("\n"))
            }
            val stamp = java.text.SimpleDateFormat("HH:mm:ss.SSS", java.util.Locale.US)
                .format(java.util.Date())
            target.appendText("$stamp [$engine] $message\n")
        } catch (_: Throwable) { }
    }
}

/** A 16 kHz mono PCM16 recorder. */
internal object Recorder {
    @Suppress("MissingPermission")
    fun record(milliseconds: Int): ByteArray {
        val rate = 16000
        val min = AudioRecord.getMinBufferSize(rate, AudioFormat.CHANNEL_IN_MONO, AudioFormat.ENCODING_PCM_16BIT)
        val bufferSize = maxOf(min, rate * 2)
        val record = AudioRecord(
            MediaRecorder.AudioSource.MIC, rate,
            AudioFormat.CHANNEL_IN_MONO, AudioFormat.ENCODING_PCM_16BIT, bufferSize,
        )
        if (record.state != AudioRecord.STATE_INITIALIZED) {
            record.release()
            return ByteArray(0)
        }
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
            runCatching { record.stop() }
            record.release()
        }
        return Wav.wrap(out.toByteArray(), rate, 1, 16)
    }
}

internal object Player {
    @Volatile
    private var current: android.media.MediaPlayer? = null
    @Volatile
    private var currentFile: File? = null

    fun stop() {
        runCatching {
            current?.let { mp ->
                if (mp.isPlaying) mp.stop()
                mp.release()
            }
        }
        current = null
        runCatching { currentFile?.delete() }
        currentFile = null
    }

    fun play(context: Context, wav: ByteArray, onComplete: (() -> Unit)? = null) {
        stop()
        try {
            val file = File.createTempFile("answer", ".wav", context.cacheDir)
            file.writeBytes(wav)
            val player = android.media.MediaPlayer.create(context, android.net.Uri.fromFile(file))
            if (player == null) {
                file.delete()
                onComplete?.invoke()
                return
            }
            current = player
            currentFile = file
            player.setOnCompletionListener {
                runCatching { it.release() }
                if (current === it) current = null
                runCatching { file.delete() }
                if (currentFile === file) currentFile = null
                onComplete?.invoke()
            }
            player.start()
        } catch (_: Throwable) {
            onComplete?.invoke()
        }
    }
}

private val modelDirs = listOf(
    "/sdcard/Download/LFM3",
    "/sdcard/Download",
    "/storage/emulated/0/Download/LFM3",
    "/storage/emulated/0/Download",
    "/sdcard",
)

// The official names of LiquidAI/LFM3-Omni-2B-GGUF come first; the Q4_0 files
// (the ones the app used before) are still accepted.
private val modelCandidates = listOf(
    "LFM3-Omni-2B-Q4_K_M.gguf",
    "LFM3-Omni-2B-Q4_0.gguf",
    "LFM3-Omni-2B-Q8_0.gguf",
)
private val mmprojCandidates = listOf(
    "mmproj-LFM3-Omni-2B-Q8_0.gguf",
    "mmproj-LFM3-Omni-2B-Q4_K_M.gguf",
    "mmproj-LFM3-Omni-2B-Q4_0.gguf",
)

/** The first candidate that exists in one of the known folders. */
private fun findFirst(candidates: List<String>): String {
    for (name in candidates) {
        for (dir in modelDirs) {
            val candidate = File(dir, name)
            if (candidate.isFile) return candidate.absolutePath
        }
    }
    return File(modelDirs.first(), candidates.first()).absolutePath
}

private fun defaultModelPath() = findFirst(modelCandidates)
private fun defaultMmprojPath() = findFirst(mmprojCandidates)

/**
 * The usual locations, in order: the app's own external files (writable without permission),
 * then the shared Download folder (only readable with SAF).
 */
private fun defaultPaths(context: Context): Pair<String, String> {
    val models = context.getExternalFilesDir(null)?.let { File(it, "models") }
    val model = models?.let { dir -> modelCandidates.firstNotNullOfOrNull { File(dir, it).takeIf { f -> f.isFile } } }
    val mmproj = models?.let { dir -> mmprojCandidates.firstNotNullOfOrNull { File(dir, it).takeIf { f -> f.isFile } } }
    if (model != null) {
        return model.absolutePath to (mmproj?.absolutePath ?: "")
    }
    return findFirst(modelCandidates) to findFirst(mmprojCandidates)
}

/**
 * True when the app can read the shared folders (Download) where the model may live.
 * On API 30+ that is the "All files access" grant; on older releases the legacy
 * READ_EXTERNAL_STORAGE permission. The app-private folder is always readable,
 * so a model copied there (folder picker) needs no permission at all.
 */
private fun hasStorageAccess(context: Context): Boolean {
    return if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.R) {
        Environment.isExternalStorageManager()
    } else {
        ContextCompat.checkSelfPermission(
            context, Manifest.permission.READ_EXTERNAL_STORAGE
        ) == PackageManager.PERMISSION_GRANTED
    }
}

/** Palette of the desktop dashboard (Win11/Segoe): light. */
private val AppShapes = Shapes(
    small = RoundedCornerShape(10.dp),
    medium = RoundedCornerShape(16.dp),
    large = RoundedCornerShape(22.dp),
)
private val LightColors = lightColorScheme(
    primary = Color(0xFF0067C0), onPrimary = Color.White,
    primaryContainer = Color(0xFFE0EEFF), onPrimaryContainer = Color(0xFF004585),
    secondary = Color(0xFF475569), onSecondary = Color.White,
    secondaryContainer = Color(0xFFE2E8F0), onSecondaryContainer = Color(0xFF1E293B),
    tertiary = Color(0xFF0D9488), onTertiary = Color.White,
    background = Color(0xFFF3F5F8), onBackground = Color(0xFF1B1B1B),
    surface = Color(0xFFFFFFFF), onSurface = Color(0xFF1B1B1B),
    surfaceVariant = Color(0xFFF1F4F9), onSurfaceVariant = Color(0xFF475569),
    surfaceContainerLow = Color(0xFFFAFBFD),
    surfaceContainer = Color(0xFFFFFFFF),
    surfaceContainerHigh = Color(0xFFF0F4FA),
    surfaceContainerHighest = Color(0xFFE6ECF5),
    outline = Color(0x1F000000), outlineVariant = Color(0x14000000),
    error = Color(0xFFC42B1C), onError = Color.White,
)

/** The dark variant of the desktop dashboard. */
private val DarkColors = darkColorScheme(
    primary = Color(0xFF4F8CFF), onPrimary = Color.White,
    primaryContainer = Color(0xFF1E3254), onPrimaryContainer = Color(0xFFC4DAFF),
    secondary = Color(0xFF94A3B8), onSecondary = Color(0xFF0F172A),
    secondaryContainer = Color(0xFF283548), onSecondaryContainer = Color(0xFFE2E8F0),
    tertiary = Color(0xFF37D4A0), onTertiary = Color(0xFF032318),
    background = Color(0xFF14181F), onBackground = Color(0xFFF1F5F9),
    surface = Color(0xFF1B212B), onSurface = Color(0xFFF1F5F9),
    surfaceVariant = Color(0xFF232B38), onSurfaceVariant = Color(0xFF94A3B8),
    surfaceContainerLow = Color(0xFF181D26),
    surfaceContainer = Color(0xFF1F2632),
    surfaceContainerHigh = Color(0xFF252D3B),
    surfaceContainerHighest = Color(0xFF2C3545),
    outline = Color(0x2EFFFFFF), outlineVariant = Color(0x1AFFFFFF),
    error = Color(0xFFFF6B5B), onError = Color.White,
)