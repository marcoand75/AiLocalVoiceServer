# Architettura / Architecture

## IT

### Componenti

| Componente | Tecnologia | Ruolo |
|---|---|---|
| `AiLocalVoiceServer` | ASP.NET Core (.NET 10) | Server HTTP, motori, API |
| `AiLocalVoiceServer.Launcher` | WinForms + WebView2 | Avvio, barra di sistema, dashboard |
| `AiLocalVoiceServer.Android` | Kotlin + Compose + JNI | App nativa con gli stessi motori |
| `AiLocalVoiceServer.Tests` | xUnit | Test di regressione |

### Flusso

```
Browser / App Android / Launcher
              │ HTTP :17500
              ▼
        AiLocalVoiceServer
   ┌──────────┼──────────┐
   ▼          ▼          ▼
  LLM        STT        TTS
llama.cpp  sherpa-onnx  sherpa-onnx / ONNX
GGUF       ONNX         ONNX / GGUF
   └──────────┴──────────┘
              ▼
        LFM3-Omni (GGUF + mmproj)
        chat + ASR + TTS in un solo modello
```

### Formati

- **GGUF**: llama.cpp / llama-server, LFM3-Omni, LFM3-Audio.
- **ONNX**: sherpa-onnx (Parakeet, Supertonic, Kokoro), Qwen3-TTS.

### Contratto API

- OpenAI-compatible: `/v1/models`, `/v1/chat/completions`, `/v1/audio/*`, `/v1/voice/chat`.
- Voicebox-compatible: `/profiles`, `/generate`, `/transcribe`, `/health`.
- Gestione Android: `/api/settings`, `/api/services`, `/api/voices`, `/api/log`.

### Persistenza

- Desktop: `%LOCALAPPDATA%\AiLocalVoiceServer\settings.json` + SQLite per profili e storico.
- Android: `filesDir/settings.json` + `filesDir/models`.

### Osservabilità

- Log con timestamp, motore e tempi: `HH:mm:ss.SSS [engine] messaggio`.
- Endpoint `GET /api/log` per rileggere lo stesso file della dashboard.

---

## EN

### Components

| Component | Technology | Role |
|---|---|---|
| `AiLocalVoiceServer` | ASP.NET Core (.NET 10) | HTTP server, engines, API |
| `AiLocalVoiceServer.Launcher` | WinForms + WebView2 | Start, tray, dashboard |
| `AiLocalVoiceServer.Android` | Kotlin + Compose + JNI | Native app with the same engines |
| `AiLocalVoiceServer.Tests` | xUnit | Regression tests |

### Flow

```
Browser / Android app / Launcher
              │ HTTP :17500
              ▼
        AiLocalVoiceServer
   ┌──────────┼──────────┐
   ▼          ▼          ▼
  LLM        STT        TTS
llama.cpp  sherpa-onnx  sherpa-onnx / ONNX
GGUF       ONNX         ONNX / GGUF
   └──────────┴──────────┘
              ▼
        LFM3-Omni (GGUF + mmproj)
        chat + ASR + TTS in a single model
```

### Formats

- **GGUF**: llama.cpp / llama-server, LFM3-Omni, LFM3-Audio.
- **ONNX**: sherpa-onnx (Parakeet, Supertonic, Kokoro), Qwen3-TTS.

### API contract

- OpenAI-compatible: `/v1/models`, `/v1/chat/completions`, `/v1/audio/*`, `/v1/voice/chat`.
- Voicebox-compatible: `/profiles`, `/generate`, `/transcribe`, `/health`.
- Android management: `/api/settings`, `/api/services`, `/api/voices`, `/api/log`.

### Persistence

- Desktop: `%LOCALAPPDATA%\AiLocalVoiceServer\settings.json` + SQLite for profiles and history.
- Android: `filesDir/settings.json` + `filesDir/models`.

### Observability

- Logs with timestamp, engine and timings: `HH:mm:ss.SSS [engine] message`.
- `GET /api/log` endpoint to re-read the same file the dashboard shows.