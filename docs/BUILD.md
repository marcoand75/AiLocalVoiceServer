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

```powershell
cd AiLocalVoiceServer.Android
./gradlew :app:assembleRelease
```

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

```powershell
cd AiLocalVoiceServer.Android
./gradlew :app:assembleRelease
```

The signed APK is in `app/build/outputs/apk/release/app-release.apk`.

### Models

See `README.md`: GGUF/ONNX models are not in the repository and must be downloaded into `models/`.

### llama.cpp runtime

The CUDA build of llama.cpp (`AiLocalVoiceServer/native/llama-b12547`, ~2 GB) and the `llamacpp/`
folder are **not versioned**: GitHub rejects files over 100 MB. Copy the binaries
(`llama-server.exe`, `llama-tts.exe` and the DLLs) into the project folder and the server finds
them automatically; alternatively use the binaries shipped in the release package.