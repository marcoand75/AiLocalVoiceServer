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
server HTTP è incorporato direttamente nell'app tramite Ktor — nessun servizio esterno
viene contattato dopo l'avvio.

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
but the HTTP server is embedded directly inside the app via Ktor — no external service is
contacted after startup.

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

### Debug

```powershell
adb install -r app/build/outputs/apk/release/app-release.apk
adb shell am start -n dev.ailocalvoiceserver.android/.MainActivity
adb shell curl -s http://127.0.0.1:17500/health
adb logcat -s ailocal_llama:V LlamaEngine:V
```

On MIUI/HyperOS adb install and input injection are blocked: install manually and enable
“Install via USB”.