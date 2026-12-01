# AiLocalVoiceServer.Android

App Android **nativa** (Kotlin + Jetpack Compose) che esegue **LFM3-Omni-2B** sul telefono e
serve la **stessa API HTTP** del server Windows. L'ESP32 continua a usare le sue chiamate:
sul telefono non cambia nulla, cambia solo l'indirizzo IP.

```
ESP32 ──HTTP──► telefono (AiLocalVoiceServer.Android)
                 ├── llama-server (JNI)  LFM3-Omni-2B-Q4_0.gguf + mmproj
                 ├── /v1/chat/completions
                 ├── /v1/audio/transcriptions
                 ├── /v1/audio/speech
                 └── /v1/voice/chat
```

---

## 1. Fattibilità

| Esito | Dettaglio |
|---|---|
| **Fattibile** | Sì. llama.cpp compila per `arm64-v8a` con NDK; il modello Q4_0 (~1,0 GB) + mmproj (~258 MB) stanno in 8 GB di RAM |
| **Build verificata** | `app-debug.apk` **~24,5 MB** compilato con Gradle 8.14.3 + AGP 8.9.2 + Kotlin 2.1.20; include llama.cpp Android (`libllama.so`, `libmtmd.so`, `libggml*.so`) e `libailocal_llama.so` |
| **API** | Ktor CIO embedded server: nessuna porta esposta se non la si avvia |
| **Audio** | `mtmd` (proiettore audio) per ASR e TTS; `llama` per il chat |
| **Manca** | solo la parte audio del JNI (`nativeTranscribe` / `nativeSpeak`): il resto è completo |

### Perché non Tauri

Tauri v2 porterebbe l'SDK Rust + NDK + `cargo-ndk` per **riutilizzare la dashboard HTML**.
Ma l'inferenza **comunque** passa da JNI/`.so` (llama.cpp non gira come binario su Android),
quindi il lavoro nativo è lo stesso. In più `mtmd` non è ancora in `llama-cpp-2`. **Tauri non è
più semplice**: è native + Rust + WebView.

| Framework | Kokoro/STT/TTS audio | Sforzo | Verdetto |
|---|---|---|---|
| **Kotlin + Compose + llama.cpp JNI** | ✅ mtmd completo | medio | **scelto** |
| Tauri v2 (Rust + WebView) | ⚠️ mtmd da integrare | alto | non più semplice |
| Capacitor + plugin nativo | ✅ (plugin Kotlin) | medio | utile solo per riusare l'HTML |
| Flutter (`fllama`) | ❌ solo testo | basso | **escluso** (niente audio) |
| React Native (`llama.rn`) | ❌ solo testo | medio | **escluso** (niente audio) |

---

## 2. Cosa c'è già (compila)

| File | Contenuto |
|---|---|
| `app/src/main/java/.../MainActivity.kt` | Dashboard Compose: stato motore, carica/scarica modello, avvio API, chat, voce (registra → rispondi) |
| `.../LlamaEngine.kt` | Bridge JNI: `load/free/transcribe/chat/speak/voices` + fallback se la `.so` manca |
| `.../ApiServer.kt` | Ktor CIO: `/health`, `/v1/models`, `/v1/chat/completions`, `/v1/audio/transcriptions`, `/v1/audio/speech`, `/v1/voice/chat` + storico 2 min per `chat_id` |
| `.../Pcm.kt` | WAV → PCM16 mono 16 kHz (con ricampionamento) e PCM → WAV |
| `app/src/main/cpp/llama_jni.cpp` | JNI: load/chat **completi**; transcribe/speak con i punti di integrazione `mtmd` documentati |
| `app/src/main/cpp/CMakeLists.txt` | CMake per compilare la `.so` con llama.cpp |

### Build dell'app (senza modello)
```powershell
cd AiLocalVoiceServer.Android
# con ANDROID_HOME già impostato:
./gradlew :app:assembleDebug
# APK: app/build/outputs/apk/debug/app-debug.apk
```

Il wrapper Gradle è versionato nel repository (Gradle 8.14.3, checksum SHA-256 fissato in
`gradle/wrapper/gradle-wrapper.properties`): non serve installare Gradle, basta un JDK 21 e
l'Android SDK (platform 35, build-tools 35).

La build di rilascio (`./gradlew :app:assembleRelease`) resta **unsigned** se non fornisci le
credenziali di firma (`AILOCALVOICESERVER_KEYSTORE_PATH`,
`AILOCALVOICESERVER_KEYSTORE_PASSWORD`, `AILOCALVOICESERVER_KEY_ALIAS`,
`AILOCALVOICESERVER_KEY_PASSWORD`, oppure un `signing.properties` non tracciato): i dettagli
sono in [`SECURITY.md`](../SECURITY.md).

L'app parte e mostra la dashboard; senza la `.so` il motore resta "non caricato" e lo dice in
piano, senza crash.

### 2.1 Scelta dei file del modello

**Un solo pulsante “Sfoglia cartella”** (Storage Access Framework, nessun permesso globale):

1. L'utente sceglie la **cartella** che contiene i GGUF.
2. L'app elenca i `.gguf` e propone automaticamente:
   - **modello**: il file con “omni” (non `mmproj`)
   - **mmproj**: il file con “mmproj”
3. Due menu a tendina permettono di correggere la scelta.
4. Alla pressione di **Carica modello** i file scelti vengono **copiati** in
   `filesDir/models/` (llama.cpp vuole path reali, non `content://`) e il motore parte.

La cartella è memorizzata e ricaricata alla riapertura.

> Perché una cartella e non due file: con la cartella basta **un** permesso e l'app riconosce
> da sola quale file è il modello e quale il proiettore; se i nomi cambiano, restano i menu a
> tendina. È la stessa logica di “una cartella = un modello” dei GGUF LFM3.

---

## 3. API (identica al server Windows)

| Endpoint | Note |
|---|---|
| `GET /` | **Dashboard di stato** (HTML, stile desktop, light/dark, refresh 5 s) |
| `GET /health` | stato, modello, voci |
| `GET /v1/models` | `local-omni` |
| `POST /v1/chat/completions` | messaggi `{role, content}`; **non** in streaming |
| `POST /v1/audio/transcriptions` | multipart `file` (WAV 16 kHz), `language` → `{text, duration}` |
| `POST /v1/audio/speech` | `{input, voice, language}` → **WAV 24 kHz** |
| `POST /v1/voice/chat` | multipart `file`, `chat_id`, `language`, `voice` → `{userText, assistantText, audioBase64, sampleRate}` |

Lo storico è per `chat_id` con **TTL 2 minuti**, come su Windows.

**Aspetto.** La UI Compose usa la palette della dashboard desktop (Segoe/Win11): accento `#0067C0`,
sfondo `#F3F3F3`, card bianche, tema scuro automatico con il sistema. La pagina `GET /` serve la
stessa dashboard in HTML: aprila da un browser su `http://<ip-telefono>:17500/` per vedere lo stato
senza aprire l'app.

---

## 4. La libreria nativa (già compilata)

Le `.so` sono in `app/src/main/jniLibs/arm64-v8a/` e **sono già nel repository**: non serve
compilare llama.cpp per usare l'app.

| File | Dimensione |
|---|---|
| `libailocal_llama.so` | 80 KB (JNI) |
| `libllama.so` | 4,1 MB |
| `libmtmd.so` | 2,2 MB |
| `libllama-common.so` | 4,7 MB |
| `libggml.so` + `libggml-base.so` + `libggml-cpu.so` | 2,6 MB |
| `libggml-vulkan.so` | 36,1 MB (backend GPU, plugin) |

> Le librerie sono pubblicate **senza simboli di debug** (`llvm-strip --strip-unneeded`): non
> contengono percorsi locali di compilazione e l'APK pesa ~36,6 MB invece di ~110 MB.
> `libggml-vulkan.so` è il grosso del pacchetto: contiene i 1651 shader SPIR-V del backend
> Vulkan, compilati dentro la libreria (non servono file `.spv` esterni).

Ricompilarle dopo una modifica al JNI (serve l'NDK 29, il Vulkan SDK per la GPU):

```powershell
# build completo: llama.cpp + mtmd + common + Vulkan + bridge JNI + copia in jniLibs
.\build-native.ps1 -Vulkan
.\gradlew.bat :app:assembleDebug
```

Lo script fa tutto: configure CMake (cross-compile NDK), build, strip con `llvm-strip`,
compilazione del bridge JNI e copia delle `.so` in `app/src/main/jniLibs/arm64-v8a`.
Senza `-Vulkan` produce la build solo CPU (backend Vulkan escluso, APK più piccolo).

<details>
<summary>Comandi equivalenti a mano</summary>

```powershell
# 1) llama.cpp (clone in AiLocalVoiceServer.Android/native/llama.cpp)
cmake -S native/llama.cpp -B native/llama.cpp/build-android-vulkan -G Ninja `
  -DCMAKE_TOOLCHAIN_FILE=$env:ANDROID_NDK/build/cmake/android.toolchain.cmake `
  -DANDROID_ABI=arm64-v8a -DANDROID_PLATFORM=android-26 `
  -DCMAKE_BUILD_TYPE=Release -DBUILD_SHARED_LIBS=ON `
  -DGGML_BACKEND_DL=ON -DGGML_NATIVE=OFF -DGGML_OPENCL=OFF -DGGML_VULKAN=ON `
  -DLLAMA_BUILD_COMMON=ON -DLLAMA_BUILD_MTMD=ON `
  -DLLAMA_BUILD_EXAMPLES=OFF -DLLAMA_BUILD_SERVER=OFF -DLLAMA_BUILD_TESTS=OFF -DLLAMA_BUILD_TOOLS=OFF `
  -DSPIRV-Headers_DIR="$env:VULKAN_SDK/Lib/cmake/SPIRV-Headers" `
  -DVulkan_GLSLC_EXECUTABLE="$env:VULKAN_SDK/Bin/glslc.exe"
cmake --build native/llama.cpp/build-android-vulkan --target llama llama-common mtmd ggml-vulkan -j

# 2) il bridge JNI
$ANDROID_NDK/toolchains/llvm/prebuilt/windows-x86_64/bin/aarch64-linux-android26-clang++.cmd `
  --target=aarch64-linux-android26 -std=c++17 -shared -fPIC -O2 `
  -I native/llama.cpp -I native/llama.cpp/include -I native/llama.cpp/ggml/include -I native/llama.cpp/tools/mtmd `
  app/src/main/cpp/llama_jni.cpp `
  -L native/llama.cpp/build-android-vulkan/bin -lllama -lllama-common -lmtmd -lggml -lggml-base `
  -llog -landroid -static-libstdc++ `
  -o app/src/main/jniLibs/arm64-v8a/libailocal_llama.so
```

</details>

### Come viene scelto il backend (e il fallback)

Il backend GPU è un **plugin**: `libggml-vulkan.so` viene aperto a runtime con
`ggml_backend_load_all_from_path(nativeLibraryDir)`. La catena è:

1. l'app chiede N livelli su GPU (`-ngl`);
2. il JNI enumera i device ggml: se non esiste un device GPU (driver assente, plugin
   non caricato, Vulkan non supportato) **non si carica il modello sulla GPU**;
3. se il caricamento GPU fallisce, o se il **primo decode di prova** sul device
   fallisce (driver che carica il modello ma non calcola), il JNI **rilascia tutto e
   ricarica il modello con `-ngl 0`**, cioè sul CPU;
4. il backend realmente in uso viene rimandato a Kotlin (`nativeBackendInfo()`) e
   mostrato nella UI: la dashboard dice quello che gira, non quello che è stato chiesto.

Il fallback è quindi **deciso dal codice nativo**, non da un controllo sul nome del
file: il fatto che `libggml-vulkan.so` sia nell'APK non implica che la GPU funzioni.

> Il proiettore audio (`mmproj`) resta **sempre su CPU**: su alcuni driver Adreno il
> percorso GPU del proiettore fa fallire il caricamento dell'intero modello.

---

## 5. Gestione chat e memoria

Stesso modello del server desktop:

- **Storico per `chat_id`**, TTL **2 minuti** (`ChatHistory`).
- A ogni turno il client manda l'audio; il server trascrive, aggiunge il messaggio **user** allo storico, interroga il modello con **tutti** i turni (max 8) e aggiunge la risposta **assistant**.
- **System prompt**: se il client non manda un messaggio `system`, viene anteposto `ApiServer.DEFAULT_SYSTEM_PROMPT` (lo stesso "Sei Sparky…" del desktop).
- **Template**: il prompt è costruito con il **template Jinja del modello** (`common_chat_templates_apply`, `enable_thinking=false`, `add_generation_prompt=true`) — **non** con un ChatML scritto a mano. La differenza era visibile: con il ChatML manuale il modello ripeteva il system prompt; con il template del modello risponde correttamente.

## 6. UI (Material 3)

- **Un solo pulsante** *Avvia / Ferma* per motore + API.
- **Switch "Avvio automatico"** (default ON): all'apertura l'app carica il modello e avvia l'API; con OFF si avvia a mano.
- **Backend** mostrato nella top bar: `CPU` oppure `GPU · Vulkan` (dipende da `libggml-vulkan.so`).
- **Log**: sezione dedicata con il file `engine.log` (max 2 MB), pulsanti *Aggiorna* e *Condividi*.
- **Contatori di performance**: dopo ogni risposta la chat mostra **token generati, millisecondi e tok/s** (misurati dal JNI); durante la generazione compare una barra di avanzamento.
- **Sistema**: card con backend (`CPU`), thread, contesto e modello.
- **Sfoglia cartella** (SAF): i GGUF scelti vengono copiati in `files/models` (llama.cpp non apre `content://`).
- Layout: `Scaffold` + `TopAppBar` + `NavigationBar` (Motore / Chat / Log), palette Win11 (accento `#0067C0`), tema scuro automatico.

## 7. Limiti e rischi

| Limite | Note |
|---|---|
| **RAM** | ~1,5 GB (Q4_0 + mmproj) + ~80 MB di librerie: telefoni con 4 GB possono chiudere il modello in background. `android:largeHeap="true"` è attivo |
| **Tempo reale** | ~150 token/s di parlato: su CPU servono ~8–10 s per 1 s di audio |
| **GPU** | **attiva** (build Vulkan): `libggml-vulkan.so` è un plugin caricato a runtime. Il fallback al CPU è automatico e deciso dal codice nativo (nessun device GPU, caricamento fallito, primo decode fallito). Su Adreno le feature cooperative-matrix sono disattivate via env (`GGML_VK_DISABLE_COOPMAT*`): i driver le dichiarano ma le implementano male e producono testo corrotto |
| **Batteria/termici** | inferenza 2B continua: usare con giudizio |
| **Solo arm64** | gli altri ABI non sono supportati |
| **Licenza** | LFM Open License v1.0 |

---

## 8. Stato

- [x] Progetto Gradle + Compose (APK compilato)
- [x] Dashboard: stato, modello, API, chat, voce
- [x] API HTTP completa (Ktor)
- [x] Bridge JNI + CMake
- [x] Chat testuale via `llama` (con system prompt e storico)
- [x] Libreria nativa compilata (`libailocal_llama.so` + llama/mtmd/common/ggml)
- [x] `nativeTranscribe` (mtmd audio) — **verificato**
- [x] `nativeSpeak` (mtmd gen audio) — **verificato**
- [x] `/v1/audio/speech`, `/v1/audio/transcriptions`, `/v1/audio/translations`, `/v1/voice/chat`, `/generate`, `/transcribe` — **verificati**
- [x] Test su dispositivo con LFM3-Omni-2B-Q4_0.gguf
- [x] Backend GPU **Vulkan** compilato (`libggml-vulkan.so`, 1651 shader SPIR-V) e
      selezione runtime con fallback automatico al CPU
- [x] Nomi modello ufficiali riconosciuti (`Q4_K_M`, `Q8_0`, oltre a `Q4_0`)
- [ ] Streaming SSE su `/v1/chat/completions`