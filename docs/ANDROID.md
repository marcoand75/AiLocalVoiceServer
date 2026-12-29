# Android / Android

---

## IT

### Schermate

Le immagini sotto sono screenshot reali dell'app **v1.1.0** sul dispositivo *Redmi Note 9*
(`100a2c200411`) dopo l'installazione dell'APK debug. L'app gira **in modo autonomo** sul
telefono: i motori LLM/STT/TTS sono caricati via JNI nativo e non richiedono il server
desktop Windows.

| Schermata | Descrizione |
|---|---|
| ![Motori](images/android/S2-engines.png) | Tab *Motori*: selezione backend (CPU/GPU Vulkan), percorso modello `.gguf`, livello mmproj, porta API e binding. |
| ![Chat](images/android/S3-chat.png) | Tab *Chat*: campo messaggio, pulsante invio, storico conversazionale e feedback token/ms/tok/s dall'ultima generazione. |
| ![Parametri](images/android/S4-settings.png) | Tab *Parametri*: contesto, top-k/top-p, temperatura, velocità TTS e traduttore inglese. |

L'app usa le stesse API OpenAI-compatible del server desktop (`localhost:17500`), ma il
server HTTP è incorporato direttamente nell'app tramite Ktor — **100% locale on-device**,
nessun failover o inoltro verso server remoti.

#### Motori supportati su Android (solo locali)

| Ruolo | Motori disponibili nell'APK | Note |
|---|---|---|
| **LLM / Chat** | `LFM3-Omni` (chat+STT+TTS) · `GGUF solo testo` | Caricati via `llama.cpp` JNI (Vulkan dove supportato, fallback CPU automatico) |
| **STT (Microfono)** | `LFM3-Omni` (`/v1/audio/transcriptions`) | On-device |
| **TTS (Voce)** | `LFM3-Omni` (`/tts`) · `Qwen3-TTS Base INT4` (ONNX CPU) | 9 preset integrati + voci clonate ICL condivisibili via `.zip` |

> I motori solo-desktop (`VoxCPM2`, `Supertonic`, `Kokoro`, `Parakeet / sherpa-onnx`) **non** sono inclusi nell'APK Android e sono stati rimossi dall'interfaccia e dal routing API. Eventuali impostazioni legacy salvate da versioni precedenti vengono migrate automaticamente ai motori locali validi (`EngineSettings.sanitize()`).

### Build nativa

Tutta la catena nativa (llama.cpp, mtmd, common, backend Vulkan, bridge JNI, strip e
copia in `app/src/main/jniLibs/arm64-v8a`) è in un solo script:

```powershell
cd AiLocalVoiceServer.Android
.\build-native.ps1 -Vulkan           # serve l'NDK 29 + il Vulkan SDK (glslc)
.\build-native.ps1 -Vulkan -OpenCL   # aggiunge anche libggml-opencl.so (Adreno)
.\gradlew.bat :app:assembleDebug
```

Senza `-Vulkan` la build è solo CPU (APK più piccolo). I comandi equivalenti, per chi
preferisce fare i passaggi a mano:

```powershell
cmake -S native/llama.cpp -B native/llama.cpp/build-android-vulkan `
  -DCMAKE_TOOLCHAIN_FILE=$env:ANDROID_NDK/build/cmake/android.toolchain.cmake `
  -DANDROID_ABI=arm64-v8a -DANDROID_PLATFORM=android-26 `
  -DCMAKE_BUILD_TYPE=Release -DBUILD_SHARED_LIBS=ON `
  -DGGML_BACKEND_DL=ON -DGGML_NATIVE=OFF -DGGML_OPENCL=OFF -DGGML_VULKAN=ON `
  -DLLAMA_BUILD_COMMON=ON -DLLAMA_BUILD_MTMD=ON `
  -DLLAMA_BUILD_EXAMPLES=OFF -DLLAMA_BUILD_SERVER=OFF -DLLAMA_BUILD_TESTS=OFF -DLLAMA_BUILD_TOOLS=OFF `
  -DSPIRV-Headers_DIR="$env:VULKAN_SDK/Lib/cmake/SPIRV-Headers" `
  -DVulkan_GLSLC_EXECUTABLE="$env:VULKAN_SDK/Bin/glslc.exe"
cmake --build native/llama.cpp/build-android-vulkan --target llama llama-common mtmd ggml-vulkan -j
```

Il bridge JNI si compila con l'NDK:

```powershell
$clang = "$env:ANDROID_HOME/ndk/29.0.13846066/toolchains/llvm/prebuilt/windows-x86_64/bin/aarch64-linux-android26-clang++.cmd"
& $clang --target=aarch64-linux-android26 -std=c++17 -shared -fPIC -O2 `
  -I native/llama.cpp -I native/llama.cpp/include `
  -I native/llama.cpp/ggml/include -I native/llama.cpp/tools/mtmd `
  app/src/main/cpp/llama_jni.cpp `
  -L native/llama.cpp/build-android-vulkan/bin -lllama -lllama-common -lmtmd -lggml -lggml-base `
  -llog -landroid -static-libstdc++ `
  -o app/src/main/jniLibs/arm64-v8a/libailocal_llama.so
```

> I simboli JNI sono derivati dal package Kotlin (`dev.ailocalvoiceserver.android`): se il
> package cambia, `libailocal_llama.so` va **ricompilata**, altrimenti le chiamate native
> falliscono con `UnsatisfiedLinkError`.

### Backend come plugin

`GGML_BACKEND_DL=ON` rende `libggml-cpu.so` un plugin caricato a runtime.
Richiede `useLegacyPackaging = true` in `build.gradle.kts`: senza estrazione le `.so`
non sono file reali e `dlopen` fallisce (`omni devices: 0`).

Anche `libggml-vulkan.so` (38 MB, 1651+ shader SPIR-V compilati dentro la libreria) è un
plugin: viene aperto dalla cartella nativa dell'app con
`ggml_backend_load_all_from_path(nativeLibraryDir)`. Se la build include `-OpenCL`, anche
`libggml-opencl.so` (~5 MB, ottimizzato per GPU Qualcomm Adreno) viene caricato allo stesso modo.

> `ggml-vulkan` richiede driver **Vulkan 1.2+** sul dispositivo; su GPU con solo Vulkan 1.1
> (ad es. MediaTek Mali-G52) o OpenCL non Adreno, il motore esegue automaticamente il fallback su CPU.

### GPU Vulkan e fallback CPU

Il backend scelto a runtime è deciso **dal codice nativo**, non dalla presenza del file:

1. se l'utente chiede N livelli su GPU, il JNI enumera i device ggml;
2. senza un device GPU (driver assente, plugin non caricato) il modello **non** viene
   caricato sulla GPU;
3. se il caricamento GPU fallisce, o se il **primo decode di prova** sul device fallisce
   (driver che carica il modello ma non calcola), il JNI rilascia tutto e **ricarica con
   `-ngl 0`**, cioè sul CPU;
4. il backend realmente in uso viene rimandato a Kotlin (`nativeBackendInfo()`) e
   mostrato nella dashboard, con la nota di fallback.

Log da controllare:

```powershell
adb logcat -s ailocal_llama:V LlamaEngine:V
# omni devices: 2 (Vulkan,CPU) lib_dir=/data/app/.../lib/arm64
# omni loaded on Vulkan (Adreno (TM) 825), ngl=99, ctx=8192, cfg=fa+q8_0
# oppure: omni: the GPU attempt failed (...), falling back to the CPU
```

### Modelli

I file ufficiali sono in `LiquidAI/LFM3-Omni-2B-GGUF`:

| File | SHA-256 |
|---|---|
| `LFM3-Omni-2B-Q4_0.gguf` | `6d2273a383b92dd7c5db0eb4c8dfeae13e805b485a6621c4b391ae179c2b5f28` |
| `LFM3-Omni-2B-Q4_K_M.gguf` | `9f8d30e9d4fd7a9349d586e077988229b3ca0a0e4ad730897563d1eccc9893e2` |
| `mmproj-LFM3-Omni-2B-Q4_0.gguf` | `c7341273f1757b33ccd9e6f8b17007eb81307d26c90d8c36c22efb45fd3d82eb` |
| `mmproj-LFM3-Omni-2B-Q8_0.gguf` | `8a25f9d1931244429de404fccacfb7fb933970a36aa5688d2f5069f29c6b27b1` |

L'app cerca il modello e il proiettore in `/sdcard/Download/LFM3`, `/sdcard/Download`,
`/storage/emulated/0/Download/LFM3`, `/storage/emulated/0/Download`, `/sdcard` e nella
cartella privata `files/models`; accetta i nomi ufficiali (`Q4_K_M`, `Q8_0`) e quelli
`Q4_0`.

### Contesto

Il contesto prova `fa+q8_0` → `fa+f16` → `f16`. La KV quantizzata richiede Flash Attention.
Il default è **8192 token** (la KV cresce con il contesto: 16k su un 2B è spesso un
colpo di grazia per il low-memory killer); si può cambiare con `AILOCAL_CTX` in
`/data/local/tmp/ggml_vk.env`.

### Sampling

Il bridge JNI usa la stessa catena di `llama-server` e del desktop:
`penalties (repeat 1.1) -> top-k 40 -> top-p 0.9 -> temp -> dist`, e **greedy** quando
`temperature <= 0`. Senza `top-k`/`top-p` il token verrebbe estratto da tutto il
vocabolario (~128k) e la risposta sarebbe spazzatura.

`usage` riporta i token reali: `prompt_tokens` dal tokenizer del prompt,
`completion_tokens` dai token effettivamente generati.

### Test su dispositivo

```powershell
cd AiLocalVoiceServer.Android
.\test-device.ps1 -ModelPath ..\models\llm\LFM3-Omni-2B-Q4_0.gguf `
                  -MmprojPath ..\models\llm\mmproj-LFM3-Omni-2B-Q8_0.gguf
```

Lo script installa l'APK, copia i modelli nella cartella privata dell'app, avvia
l'app, raccoglie il log del motore e chiama `/health` e `/v1/chat/completions`.

### Qwen3-TTS INT4 on-device (voci base + clonate)

L'app Android integra nativamente il motore **Qwen3-TTS Base INT4** via
`com.microsoft.onnxruntime:onnxruntime-android:1.32.0` (`QwenTtsEngine.kt`),
totalmente autonomo senza server PC:

- **9 voci base preset integrate nell'APK** (`assets/qwen_presets/*.f32`, **36 KB totali**):
  `ryan`, `serena`, `vivian`, `aiden`, `eric` (`sichuan_dialect`), `dylan` (`beijing_dialect`),
  `uncle_fu`, `ono_anna`, `sohee` — estratte da `elbruno/Qwen3-TTS-12Hz-0.6B-CustomVoice-ONNX`.
- **Voci clonate locali (`clone:<id>`)** con piena compatibilità ICL (`embedding.f32` +
  `codes.bin` + `referenceText`) e **import/export `.zip`** bidirezionale PC ↔ Android.
- **Effetti e velocità in puro Kotlin** (`VoiceEffects.kt`, senza `ffmpeg`):
  `none`, `deep`, `radio`, `robotic`, `echo` + time-stretch `speed` (`0.5–2.0`).
- **Ottimizzazioni memoria e velocità**:
  - `text_embedding.npy` (1,24 GB) mappato in `READ_ONLY` via `FileChannel` (~0 MB heap Java).
  - **KV-cache nativa zero-copy off-heap** sia in `talker_decode.onnx` sia in
    `code_predictor.onnx`: elimina ~85 MB/frame di copia su heap Java (risolvendo
    l'`OutOfMemoryError` oltre ~115 frame e rendendo la velocità piatta fino a 249+ frame).
- **Modalità standalone per dispositivi con ≤ 4 GB RAM**: il server HTTP API si avvia sempre
  all'apertura dell'app anche con `autoStart: false`, permettendo di usare Qwen3-TTS INT4
  senza tenere in RAM anche `LFM3-Omni`.

#### Stato accelerazione GPU su Android (evidenze tecniche)

| Motore | Runtime | Accelerazione GPU su POCO F7 (`SM8735` / Adreno 825) | Note |
|---|---|---|---|
| **LFM3-Omni** (chat + STT) | `llama.cpp` (`libggml-vulkan.so`) | **Attiva** — `Vulkan0 (Adreno (TM) 825)`, `gpuLayers: 99` | Su Redmi Note 9 (Vulkan 1.1) fallback automatico CPU |
| **Qwen3-TTS INT4** | `onnxruntime-android:1.32.0` | **CPU ONNX** (KV-cache nativa zero-copy) | `talker_prefill`/`decode` (197× `MatMulNBits`) e `code_predictor` (35× `MatMulNBits`): **non** supportati da XNNPACK, NNAPI (deprecato) né da `onnxruntime-android-qnn:1.29.0` (senza `libQnnGpu.so`); WebGPU EP non ha AAR Android su Maven Central (`404`). |

#### Benchmark comparativi reali (stessa frase italiana, 26 token)

Frase usata su entrambi i dispositivi:

> `"Ciao, questa è una prova comparativa della sintesi vocale locale su Android."`

| Dispositivo | SoC / RAM | Configurazione | Voce | Tempo totale | Sintesi pura | ms/frame | Prefill | Vocoder | Durata audio | Segnale | RAM app / libera |
|---|---|---|---|---|---|---|---|---|---|---|---|
| **POCO F7** (`25053PC47G`) | Snapdragon 8s Gen 4 (`SM8735`) · Adreno 825 · **11.2 GB** | `LFM3-Omni` (Vulkan GPU) + `Qwen3-TTS` (CPU) | Standard maschile (`ryan`) | **13.84 s** (warm) | 13.8 s | **118 ms/f** (76f) | 651 ms | 4.0 s | 6.08 s (291 KB) | `peak=0.892`, `rms=0.116` | 4,319 MB / 1,333 MB |
| **POCO F7** (`25053PC47G`) | Snapdragon 8s Gen 4 (`SM8735`) · Adreno 825 · **11.2 GB** | `LFM3-Omni` (Vulkan GPU) + `Qwen3-TTS` (CPU) | Clonata (`clone:sfera-ebbasta`, ICL 181f) | **18.51 s** (warm) | 18.4 s | **158 ms/f** (73f) | 2,459 ms | 4.4 s | 5.84 s (280 KB) | `peak=0.760`, `rms=0.126` | 4,319 MB / 1,333 MB |
| **Redmi Note 9** (`M2003J15SC`) | MediaTek Helio G85 (`MT6769Z`) · CPU · **3.7 GB** | Solo `Qwen3-TTS` standalone (`autoStart: false`) | Standard maschile (`ryan`) | **66.35 s** (load 14.3 s) | 52.0 s | **409 ms/f** (81f) | — | 17.9 s | 6.48 s (311 KB) | `peak=1.000`, `rms=0.098` | 2,288 MB / 319 MB |
| **Redmi Note 9** (`M2003J15SC`) | MediaTek Helio G85 (`MT6769Z`) · CPU · **3.7 GB** | Solo `Qwen3-TTS` standalone (`autoStart: false`) | Clonata (`clone:sfera-ebbasta`, ICL 181f) | **100.77 s** (load 14.6 s) | 85.7 s | **585 ms/f** (93f) | 7,151 ms | 23.9 s | 7.44 s (357 KB) | `peak=0.617`, `rms=0.069` | 2,030 MB / 367 MB |
| **OPPO CPH2069** (`b48cc1f1`) | Snapdragon (`trinket`) · Adreno 610 (Vulkan 1.1 → CPU) · **3.6 GB** | Solo `Qwen3-TTS` standalone (`autoStart: false`) | Standard maschile (`ryan`) | **85.03 s** (load 12.5 s) | 72.3 s | **863 ms/f** | — | — | 5.12 s | `peak=0.686`, `rms=0.106` | standalone |
| **OPPO CPH2069** (`b48cc1f1`) | Snapdragon (`trinket`) · Adreno 610 (Vulkan 1.1 → CPU) · **3.6 GB** | Solo `Qwen3-TTS` standalone (`autoStart: false`) | Clonata (`clone:sfera-ebbasta`, ICL 181f) | **148.23 s** | 147.7 s | **1,107 ms/f** | — | — | 7.60 s | `peak=0.974`, `rms=0.086` | standalone |

**Impatto della KV-cache nativa zero-copy (POCO F7, voce clonata `marco-andreacchio`, ICL 250f):**
- *Prima (copia JVM)*: `600 ms/f` → `1,790 ms/f`, crash `OutOfMemoryError` (`55 MB` alloc) intorno a ~115 frame.
- *Dopo (zero-copy nativa)*: **249 frame** (`19.92 s` audio) completati in **54.54 s** a velocità piatta (**148 → 156 ms/f**), **zero crash**.
- Su **Redmi Note 9 (3.7 GB RAM)** tenere caricati insieme `LFM3-Omni` (~2 GB) e `QwenTTS-Base-int4` (~2.1 GB) provoca la terminazione del processo da parte del Low Memory Killer Android: usare `autoStart: false` per eseguire `Qwen3-TTS` standalone.

#### Esempi rapidi API (identici tra PC e Android)

```bash
# Voce standard maschile preset (ryan)
curl -X POST http://<IP_TELEFONO>:17500/v1/audio/speech \
  -H "Content-Type: application/json" \
  -d '{"input":"Ciao, questa è una prova comparativa della sintesi vocale locale su Android.","voice":"ryan","language":"it"}' \
  --output ryan.wav

# Voce preset con effetto Kotlin e velocità aumentata
curl -X POST http://<IP_TELEFONO>:17500/v1/audio/speech \
  -H "Content-Type: application/json" \
  -d '{"input":"Attenzione, prova effetto radio.","voice":"serena","language":"it","effect":"radio","speed":1.15}' \
  --output serena_radio.wav

# Voce clonata locale (ICL completo)
curl -X POST http://<IP_TELEFONO>:17500/v1/audio/speech \
  -H "Content-Type: application/json" \
  -d '{"input":"Ciao, questa è una prova comparativa della sintesi vocale locale su Android.","voice":"clone:sfera-ebbasta","language":"it"}' \
  --output sfera.wav
```

### Debug

```powershell
adb install -r app/build/outputs/apk/release/app-release.apk
adb shell am start -n dev.ailocalvoiceserver.android/.MainActivity
adb shell curl -s http://127.0.0.1:17500/health
adb logcat -s ailocal_llama:V LlamaEngine:V
```

Su MIUI/HyperOS l'installazione via adb e l'iniezione di input sono bloccate:
installare manualmente e abilitare “Installa app tramite USB”.

---

## EN

### Screenshots

The images below are real screenshots of the **v1.1.0** app on a *Redmi Note 9*
(`100a2c200411`) after debug APK installation. The app runs **autonomously** on the
phone: LLM/STT/TTS engines are loaded via the native JNI bridge and require no Windows
desktop server.

| Screenshot | Description |
|---|---|
| ![Engines](images/android/S2-engines.png) | *Engines* tab: backend selection (CPU/GPU Vulkan), model path `.gguf`, mmproj level, API port and binding. |
| ![Chat](images/android/S3-chat.png) | *Chat* tab: message field, send button, conversation history, and token/ms/tok/s feedback from the last generation. |
| ![Settings](images/android/S4-settings.png) | *Parameters* tab: context size, top-k/top-p, temperature, TTS speed and English translation toggle. |

The app exposes the same OpenAI-compatible API as the desktop server (`localhost:17500`),
but the HTTP server is embedded directly inside the app via Ktor — **100% local on-device**,
with no remote server forwarding or failover.

#### Supported engines on Android (local-only)

| Role | Engines bundled in the APK | Notes |
|---|---|---|
| **LLM / Chat** | `LFM3-Omni` (chat+STT+TTS) · `Text-only GGUF` | Loaded via `llama.cpp` JNI (Vulkan where supported, automatic CPU fallback) |
| **STT (Mic)** | `LFM3-Omni` (`/v1/audio/transcriptions`) | On-device |
| **TTS (Voice)** | `LFM3-Omni` (`/tts`) · `Qwen3-TTS Base INT4` (ONNX CPU) | 9 bundled presets + ICL cloned voices portable via `.zip` |

> Desktop-only engines (`VoxCPM2`, `Supertonic`, `Kokoro`, `Parakeet / sherpa-onnx`) are **not** bundled in the Android APK and are excluded from both the UI and the API router. Any legacy saved provider value is automatically migrated to a valid local engine (`EngineSettings.sanitize()`).

### Native build

The whole native chain (llama.cpp, mtmd, common, Vulkan backend, JNI bridge, strip and
copy into `app/src/main/jniLibs/arm64-v8a`) is in a single script:

```powershell
cd AiLocalVoiceServer.Android
.\build-native.ps1 -Vulkan           # needs NDK 29 + the Vulkan SDK (glslc)
.\build-native.ps1 -Vulkan -OpenCL   # also compiles libggml-opencl.so (Adreno)
.\gradlew.bat :app:assembleDebug
```

Without `-Vulkan` the build is CPU only (smaller APK). The equivalent manual commands
are in the PowerShell snippet above.

> The JNI symbols are derived from the Kotlin package (`dev.ailocalvoiceserver.android`): if
> the package changes, `libailocal_llama.so` must be **rebuilt**, otherwise the native calls
> fail with `UnsatisfiedLinkError`.

### Backends as plugins

`GGML_BACKEND_DL=ON` makes `libggml-cpu.so` a runtime-loaded plugin.
It requires `useLegacyPackaging = true` in `build.gradle.kts`: without extraction the `.so`
files are not real files and `dlopen` fails (`omni devices: 0`).

`libggml-vulkan.so` (38 MB, 1651+ SPIR-V shaders compiled into the library) is a plugin
too: it is opened from the app native lib dir with
`ggml_backend_load_all_from_path(nativeLibraryDir)`. When built with `-OpenCL`,
`libggml-opencl.so` (~5 MB, optimized for Qualcomm Adreno GPUs) is loaded the same way.

> `ggml-vulkan` requires **Vulkan 1.2+** drivers on the device; on GPUs exposing Vulkan 1.1
> only (e.g. MediaTek Mali-G52) or non-Adreno OpenCL, the engine falls back automatically to CPU.

### GPU Vulkan and CPU fallback

The backend is chosen at runtime **by the native code**, not by the presence of the file:

1. when the user asks for N GPU layers, the JNI enumerates the ggml devices;
2. without a GPU device (no driver, plugin not loaded) the model is **not** loaded on
   the GPU;
3. if the GPU load fails, or if the **first probe decode** on the device fails (a driver
   that loads the model but cannot compute), the JNI releases everything and **reloads
   with `-ngl 0`**, i.e. on the CPU;
4. the backend really in use is sent back to Kotlin (`nativeBackendInfo()`) and shown in
   the dashboard, together with the fallback note.

### Models

The official files are in `LiquidAI/LFM3-Omni-2B-GGUF`; the app looks for the model and
the projector in `/sdcard/Download/LFM3`, `/sdcard/Download`,
`/storage/emulated/0/Download/LFM3`, `/storage/emulated/0/Download`, `/sdcard` and in the
private `files/models` folder, accepting the official names (`Q4_K_M`, `Q8_0`) and `Q4_0`.

### Context

The context tries `fa+q8_0` → `fa+f16` → `f16`. Quantized KV requires Flash Attention.
The default is **8192 tokens** (the KV cache grows with the context); `AILOCAL_CTX` in
`/data/local/tmp/ggml_vk.env` overrides it.

### Sampling

The JNI bridge uses the same chain as `llama-server` and the desktop:
`penalties (repeat 1.1) -> top-k 40 -> top-p 0.9 -> temp -> dist`, and **greedy** when
`temperature <= 0`. Without `top-k`/`top-p` the token would be drawn from the whole
vocabulary (~128k) and the answer would be garbage.

`usage` reports the real counts: `prompt_tokens` from the prompt tokenizer,
`completion_tokens` from the tokens actually generated.

### Device test

```powershell
cd AiLocalVoiceServer.Android
.\test-device.ps1 -ModelPath ..\models\llm\LFM3-Omni-2B-Q4_0.gguf `
                  -MmprojPath ..\models\llm\mmproj-LFM3-Omni-2B-Q8_0.gguf
```

### Qwen3-TTS INT4 on-device (preset + cloned voices)

The Android app runs **Qwen3-TTS Base INT4** natively via
`com.microsoft.onnxruntime:onnxruntime-android:1.32.0` (`QwenTtsEngine.kt`), fully
autonomous with no PC server required:

- **9 built-in preset voices bundled in the APK** (`assets/qwen_presets/*.f32`, **36 KB total**):
  `ryan`, `serena`, `vivian`, `aiden`, `eric` (`sichuan_dialect`), `dylan` (`beijing_dialect`),
  `uncle_fu`, `ono_anna`, `sohee` — extracted from `elbruno/Qwen3-TTS-12Hz-0.6B-CustomVoice-ONNX`.
- **Local cloned voices (`clone:<id>`)** with full ICL (`embedding.f32` + `codes.bin` +
  `referenceText`) and bidirectional **`.zip` export/import** (PC ↔ Android).
- **Pure-Kotlin audio effects & time-stretching** (`VoiceEffects.kt`, no `ffmpeg`):
  `none`, `deep`, `radio`, `robotic`, `echo` + pitch-preserving `speed` (`0.5–2.0`).
- **Low-memory & zero-copy optimizations**:
  - `text_embedding.npy` (1.24 GB) is memory-mapped `READ_ONLY` via `FileChannel` (~0 MB Java heap).
  - **Zero-copy native off-heap KV-cache** for both `talker_decode.onnx` and
    `code_predictor.onnx`, eliminating ~85 MB/frame of Java heap churn (fixing the
    `OutOfMemoryError` past ~115 frames and keeping decode speed flat past 249 frames).
- **Standalone mode for ≤ 4 GB RAM devices**: the HTTP API starts unconditionally at launch
  even with `autoStart: false`, allowing Qwen3-TTS INT4 to run without keeping `LFM3-Omni`
  resident in RAM.

#### Hardware acceleration status on Android (evidence-based)

| Engine | Runtime | GPU acceleration on POCO F7 (`SM8735` / Adreno 825) | Notes |
|---|---|---|---|
| **LFM3-Omni** (chat + STT) | `llama.cpp` (`libggml-vulkan.so`) | **Active** — `Vulkan0 (Adreno (TM) 825)`, `gpuLayers: 99` | Automatic CPU fallback on Redmi Note 9 (Vulkan 1.1) |
| **Qwen3-TTS INT4** | `onnxruntime-android:1.32.0` | **CPU ONNX** (zero-copy native KV-cache) | `talker_prefill`/`decode` (197× `MatMulNBits`) and `code_predictor` (35× `MatMulNBits`) are unsupported by XNNPACK, deprecated NNAPI, and `onnxruntime-android-qnn:1.29.0` (no bundled `libQnnGpu.so`); WebGPU EP has no Android Maven artifact (`404`). |

#### Real device benchmarks (identical Italian sentence, 26 tokens)

Test sentence on both devices:

> `"Ciao, questa è una prova comparativa della sintesi vocale locale su Android."`

| Device | SoC / RAM | Mode | Voice | Total time | Pure synth | ms/frame | Prefill | Vocoder | Audio dur | Signal | App RAM / free |
|---|---|---|---|---|---|---|---|---|---|---|---|
| **POCO F7** (`25053PC47G`) | Snapdragon 8s Gen 4 (`SM8735`) · Adreno 825 · **11.2 GB** | `LFM3-Omni` (Vulkan GPU) + `Qwen3-TTS` (CPU) | Preset male (`ryan`) | **13.84 s** (warm) | 13.8 s | **118 ms/f** (76f) | 651 ms | 4.0 s | 6.08 s (291 KB) | `peak=0.892`, `rms=0.116` | 4,319 MB / 1,333 MB |
| **POCO F7** (`25053PC47G`) | Snapdragon 8s Gen 4 (`SM8735`) · Adreno 825 · **11.2 GB** | `LFM3-Omni` (Vulkan GPU) + `Qwen3-TTS` (CPU) | Cloned (`clone:sfera-ebbasta`, ICL 181f) | **18.51 s** (warm) | 18.4 s | **158 ms/f** (73f) | 2,459 ms | 4.4 s | 5.84 s (280 KB) | `peak=0.760`, `rms=0.126` | 4,319 MB / 1,333 MB |
| **Redmi Note 9** (`M2003J15SC`) | MediaTek Helio G85 (`MT6769Z`) · CPU · **3.7 GB** | `Qwen3-TTS` standalone (`autoStart: false`) | Preset male (`ryan`) | **66.35 s** (14.3 s load) | 52.0 s | **409 ms/f** (81f) | — | 17.9 s | 6.48 s (311 KB) | `peak=1.000`, `rms=0.098` | 2,288 MB / 319 MB |
| **Redmi Note 9** (`M2003J15SC`) | MediaTek Helio G85 (`MT6769Z`) · CPU · **3.7 GB** | `Qwen3-TTS` standalone (`autoStart: false`) | Cloned (`clone:sfera-ebbasta`, ICL 181f) | **100.77 s** (14.6 s load) | 85.7 s | **585 ms/f** (93f) | 7,151 ms | 23.9 s | 7.44 s (357 KB) | `peak=0.617`, `rms=0.069` | 2,030 MB / 367 MB |
| **OPPO CPH2069** (`b48cc1f1`) | Snapdragon (`trinket`) · Adreno 610 (Vulkan 1.1 → CPU) · **3.6 GB** | `Qwen3-TTS` standalone (`autoStart: false`) | Preset male (`ryan`) | **85.03 s** (12.5 s load) | 72.3 s | **863 ms/f** | — | — | 5.12 s | `peak=0.686`, `rms=0.106` | standalone |
| **OPPO CPH2069** (`b48cc1f1`) | Snapdragon (`trinket`) · Adreno 610 (Vulkan 1.1 → CPU) · **3.6 GB** | `Qwen3-TTS` standalone (`autoStart: false`) | Cloned (`clone:sfera-ebbasta`, ICL 181f) | **148.23 s** | 147.7 s | **1,107 ms/f** | — | — | 7.60 s | `peak=0.974`, `rms=0.086` | standalone |

**Zero-copy native KV-cache impact (POCO F7, `clone:marco-andreacchio`, ICL 250f):**
- *Before (JVM copy)*: `600 ms/f` → `1,790 ms/f`, crashing with `OutOfMemoryError` (`55 MB` alloc) around ~115 frames.
- *After (native zero-copy)*: **249 frames** (`19.92 s` audio) in **54.54 s**, flat **148 → 156 ms/f**, **zero crashes**.
- On **Redmi Note 9 (3.7 GB RAM)**, loading `LFM3-Omni` (~2 GB) and `QwenTTS-Base-int4` (~2.1 GB) together triggers Android LMK: keep `autoStart: false` to run `Qwen3-TTS` standalone.

#### API examples (drop-in identical to PC)

```bash
# Built-in preset male voice (ryan)
curl -X POST http://<PHONE_IP>:17500/v1/audio/speech \
  -H "Content-Type: application/json" \
  -d '{"input":"Ciao, questa è una prova comparativa della sintesi vocale locale su Android.","voice":"ryan","language":"it"}' \
  --output ryan.wav

# Preset voice with Kotlin DSP effect and speed scaling
curl -X POST http://<PHONE_IP>:17500/v1/audio/speech \
  -H "Content-Type: application/json" \
  -d '{"input":"Attenzione, prova effetto radio.","voice":"serena","language":"it","effect":"radio","speed":1.15}' \
  --output serena_radio.wav

# Local cloned voice (full ICL)
curl -X POST http://<PHONE_IP>:17500/v1/audio/speech \
  -H "Content-Type: application/json" \
  -d '{"input":"Ciao, questa è una prova comparativa della sintesi vocale locale su Android.","voice":"clone:sfera-ebbasta","language":"it"}' \
  --output sfera.wav
```

### Debug

```powershell
adb install -r app/build/outputs/apk/release/app-release.apk
adb shell am start -n dev.ailocalvoiceserver.android/.MainActivity
adb shell curl -s http://127.0.0.1:17500/health
adb logcat -s ailocal_llama:V LlamaEngine:V
```

On MIUI/HyperOS adb install and input injection are blocked: install manually and enable
“Install via USB”.