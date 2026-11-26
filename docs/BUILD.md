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