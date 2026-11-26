# Android / Android

## IT

### Build nativa

llama.cpp è compilato fuori da Gradle nella cartella `native/llama.cpp/build-android`:

```powershell
cmake -S native/llama.cpp -B native/llama.cpp/build-android `
  -DGGML_BACKEND_DL=ON -DGGML_NATIVE=OFF -DBUILD_SHARED_LIBS=ON
cmake --build native/llama.cpp/build-android --target llama mtmd -j
```

Le `.so` vanno copiate in `app/src/main/jniLibs/arm64-v8a/`.

Il bridge JNI si compila con l'NDK:

```powershell
$clang = "$env:ANDROID_HOME/ndk/29.0.13846066/toolchains/llvm/prebuilt/windows-x86_64/bin/aarch64-linux-android26-clang++.cmd"
& $clang --target=aarch64-linux-android26 -std=c++17 -shared -fPIC `
  -I native/llama.cpp -I native/llama.cpp/include `
  -I native/llama.cpp/ggml/include -I native/llama.cpp/tools/mtmd `
  app/src/main/cpp/llama_jni.cpp `
  -L native/llama.cpp/build-android/bin -lllama -lllama-common -lmtmd -lggml -lggml-base `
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

### Contesto

Il contesto prova `fa+q8_0` → `fa+f16` → `f16`. La KV quantizzata richiede Flash Attention.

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

### Native build

llama.cpp is built outside Gradle in `native/llama.cpp/build-android`:

```powershell
cmake -S native/llama.cpp -B native/llama.cpp/build-android `
  -DGGML_BACKEND_DL=ON -DGGML_NATIVE=OFF -DBUILD_SHARED_LIBS=ON
cmake --build native/llama.cpp/build-android --target llama mtmd -j
```

Copy the `.so` files to `app/src/main/jniLibs/arm64-v8a/`.

The JNI bridge is built with the NDK (see the PowerShell snippet above).

> The JNI symbols are derived from the Kotlin package (`dev.ailocalvoiceserver.android`): if
> the package changes, `libailocal_llama.so` must be **rebuilt**, otherwise the native calls
> fail with `UnsatisfiedLinkError`.

### Backends as plugins

`GGML_BACKEND_DL=ON` makes `libggml-cpu.so` a runtime-loaded plugin.
It requires `useLegacyPackaging = true` in `build.gradle.kts`: without extraction the `.so`
files are not real files and `dlopen` fails (`omni devices: 0`).

### Context

The context tries `fa+q8_0` → `fa+f16` → `f16`. Quantized KV requires Flash Attention.

### Debug

```powershell
adb install -r app/build/outputs/apk/release/app-release.apk
adb shell am start -n dev.ailocalvoiceserver.android/.MainActivity
adb shell curl -s http://127.0.0.1:17500/health
adb logcat -s ailocal_llama:V LlamaEngine:V
```

On MIUI/HyperOS adb install and input injection are blocked: install manually and enable
“Install via USB”.