# Build / Build

## IT

### Prerequisiti

- .NET SDK 10.0.4xx
- Per Android: Android Studio / SDK + NDK 29, CMake 3.22+, Ninja
- Per il launcher: Windows 10/11 con WebView2 Runtime

### Server

```powershell
dotnet build AiLocalVoiceServer.slnx -c Release
dotnet test AiLocalVoiceServer.Tests/AiLocalVoiceServer.Tests.csproj
dotnet run --project AiLocalVoiceServer
```

### Launcher

```powershell
dotnet build AiLocalVoiceServer.Launcher/AiLocalVoiceServer.Launcher.csproj -c Release
```

### Android

Il wrapper Gradle è versionato (`gradlew`, `gradlew.bat`, `gradle/wrapper/`): non serve
installare Gradle, basta avere l'Android SDK (platform 35, build-tools 35) e un JDK 21.

```powershell
cd AiLocalVoiceServer.Android
./gradlew :app:assembleDebug      # build di test, firmato con la chiave di debug
./gradlew :app:assembleRelease    # build di rilascio
```

Senza credenziali di firma l'APK di rilascio resta **unsigned**. Per firmarlo, fornisci la
tua keystore con le variabili d'ambiente `AILOCALVOICESERVER_KEYSTORE_PATH`,
`AILOCALVOICESERVER_KEYSTORE_PASSWORD`, `AILOCALVOICESERVER_KEY_ALIAS` e
`AILOCALVOICESERVER_KEY_PASSWORD` (oppure un file `signing.properties` non tracciato nella
cartella `AiLocalVoiceServer.Android/`): i dettagli sono in [`SECURITY.md`](../SECURITY.md).

L'APK firmato è in `app/build/outputs/apk/release/app-release.apk`.

### Modelli

Vedi `README.md`: i GGUF/ONNX non sono nel repository e vanno scaricati in `models/`.

### Runtime llama.cpp

La build CUDA di llama.cpp (`AiLocalVoiceServer/native/llama-b12547`, ~2 GB) e la cartella
`llamacpp/` **non sono versionate**: GitHub rifiuta i file oltre 100 MB. Copia i binari
(`llama-server.exe`, `llama-tts.exe` e le DLL) nella cartella del progetto, il server li trova
in automatico; in alternativa usa i binari inclusi nel pacchetto di rilascio.

---

## EN

### Prerequisites

- .NET SDK 10.0.4xx
- For Android: Android Studio / SDK + NDK 29, CMake 3.22+, Ninja
- For the launcher: Windows 10/11 with WebView2 Runtime

### Server

```powershell
dotnet build AiLocalVoiceServer.slnx -c Release
dotnet test AiLocalVoiceServer.Tests/AiLocalVoiceServer.Tests.csproj
dotnet run --project AiLocalVoiceServer
```

### Launcher

```powershell
dotnet build AiLocalVoiceServer.Launcher/AiLocalVoiceServer.Launcher.csproj -c Release
```

### Android

The Gradle wrapper is versioned (`gradlew`, `gradlew.bat`, `gradle/wrapper/`): there is no
need to install Gradle, only the Android SDK (platform 35, build-tools 35) and a JDK 21.

```powershell
cd AiLocalVoiceServer.Android
./gradlew :app:assembleDebug      # test build, signed with the debug key
./gradlew :app:assembleRelease    # release build
```

Without signing credentials the release APK stays **unsigned**. To sign it, provide your own
keystore through the `AILOCALVOICESERVER_KEYSTORE_PATH`,
`AILOCALVOICESERVER_KEYSTORE_PASSWORD`, `AILOCALVOICESERVER_KEY_ALIAS` and
`AILOCALVOICESERVER_KEY_PASSWORD` environment variables (or an untracked `signing.properties`
file in the `AiLocalVoiceServer.Android/` folder): see [`SECURITY.md`](../SECURITY.md).

The signed APK is in `app/build/outputs/apk/release/app-release.apk`.

### Models

See `README.md`: GGUF/ONNX models are not in the repository and must be downloaded into `models/`.

### llama.cpp runtime

The CUDA build of llama.cpp (`AiLocalVoiceServer/native/llama-b12547`, ~2 GB) and the `llamacpp/`
folder are **not versioned**: GitHub rejects files over 100 MB. Copy the binaries
(`llama-server.exe`, `llama-tts.exe` and the DLLs) into the project folder and the server finds
them automatically; alternatively use the binaries shipped in the release package.