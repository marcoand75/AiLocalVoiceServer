# AiLocalVoiceServer

[![CI](https://github.com/marcoand75/AiLocalVoiceServer/actions/workflows/ci.yml/badge.svg)](https://github.com/marcoand75/AiLocalVoiceServer/actions/workflows/ci.yml)
[![Release](https://img.shields.io/github/v/release/marcoand75/AiLocalVoiceServer?label=release)](https://github.com/marcoand75/AiLocalVoiceServer/releases/latest)
[![License](https://img.shields.io/github/license/marcoand75/AiLocalVoiceServer)](https://github.com/marcoand75/AiLocalVoiceServer/blob/main/LICENSE)
[![.NET](https://img.shields.io/badge/.NET-10.0-512BD4)](https://dotnet.microsoft.com/)

**AiLocalVoiceServer** is a **100% self-hosted** multimodal AI server written entirely in C#/.NET
(no Python dependency), CPU-first with optional GPU acceleration. It exposes:

- an **OpenAI-compatible** API on `/v1/*` (chat, transcriptions, speech, voice chat)
- a **Voicebox-compatible** API on `/profiles`, `/generate`, `/transcribe`

plus the service endpoints (`/health`, `/`, `/api/info`, `/i18n/{lang}.json`, `/openapi/v1.json`)
and the management API on `/api/*`.

It also ships a web dashboard (with 6-tab **Settings**: Overview, LLM, STT, TTS, Cloned Voices, General & Prompts) and a **100% local on-device Android app** bundling only engines that genuinely run on the phone (`LFM3-Omni`, text-only GGUF LLM, and `Qwen3-TTS Base INT4` ONNX CPU — no remote server failover).

> **Italian version:** [`README.md`](README.md)

---

## Engines

| Engine | Options |
|---|---|
| **LLM** | `llama-server` (llama.cpp, GGUF) · **LFM3-Omni-2B** unified mode |
| **STT** | **Parakeet** (sherpa-onnx, CPU/CUDA) · **LFM3-Audio** · **LFM3-Omni** (llama.cpp) |
| **TTS** | **Supertonic** / **Kokoro** (sherpa-onnx) · **Qwen3-TTS** (ONNX, cloned voices) · **VoxCPM2** (48 kHz native, GGUF + BF16 mmproj, shared cloned voices) · **LFM3-Audio** / **LFM3-Omni** (GGUF) |

Audio uses `NAudio` (16 kHz / 16-bit / mono PCM + Silero VAD chunking), with SQLite + local
JSON persistence for profiles, history and settings. Full API reference in [`API.md`](API.md)
(Italian) and [`API.en.md`](API.en.md) (English).

---

## Requirements

- .NET SDK 10.0.4xx
- Windows 10/11 x64 (for the ready-made release package)
- Android SDK + NDK 29 for the Android app
- Models in `models/` (see below)

---

## Models

```
models/
├── llm/
│   ├── qwen2.5-0.5b-instruct-q4_k_m.gguf
│   ├── LFM3-Omni-2B-Q4_0.gguf
│   ├── mmproj-LFM3-Omni-2B-Q4_0.gguf
│   └── lfm3/
│       ├── LFM3-Audio-2B-Q8_0.gguf
│       └── mmproj-LFM3-Audio-2B-Q8_0.gguf
├── stt/
│   ├── silero_vad.onnx
│   └── sherpa-onnx-nemo-parakeet-tdt-0.6b-v3-int8/
└── tts/
    ├── kokoro-en-v0_19/
    ├── sherpa-onnx-supertonic-3-tts-int8-2026-05-11/
    └── qwen/
```

Models are **not** in the repository: download them from Hugging Face (see `README.md` for
links) and point `Models:*` in `appsettings.json` if needed.

---

## Quick start

```powershell
dotnet build AiLocalVoiceServer.slnx -c Release
dotnet test AiLocalVoiceServer.Tests/AiLocalVoiceServer.Tests.csproj
dotnet run --project AiLocalVoiceServer
```

Open <http://localhost:17500>.

### Console start and banner

Start the server directly from a console (`AiLocalVoiceServer.exe`). When loading
finishes it prints a coloured banner with the access/control links (dashboard,
OpenAI API `/v1`, `health`, `info`), the mDNS note and a LAN reminder.

### LAN discovery (mDNS/DNS-SD)

While the API is running, the server announces the `_ailocalvoice._tcp` service
with the **device name, IP and port** in use (plus a TXT record `name`, `port`, `ip`,
`version`, `platform`, `api`). The name is short on purpose: a DNS-SD type label can be
at most 15 bytes (`ailocalvoice` is 13, `ailocalvoiceserver` would be 18 and every
publisher refuses it). Clients on the same network (ESP32, apps) find it without
a fixed IP: see [`clients/esp32-discovery/`](clients/esp32-discovery/). For LAN access
set `Server:Host = "0.0.0.0"` in `appsettings.json`. If the PC has several network
adapters (Wi-Fi, Ethernet, VPN) and the automatic choice is the wrong one, force the
announced address with `Server:Announce:Ip` (for example `"192.168.1.20"`): without it
the server picks the IPv4 of the adapter that has the default gateway.

### Android

```powershell
cd AiLocalVoiceServer.Android
./gradlew :app:assembleRelease
```

Install `app/build/outputs/apk/release/app-release.apk`, put the GGUF in `Download/LFM3/`
(or pick the folder in the app) and open it. Auto-start loads the engine and the API
listens on `:17500`.

---

## API

Base URL: `http://localhost:17500`. No authentication at all (the server never reads
`Server:ApiKey` / `Server:AuthEnabled`, and those legacy keys are not in the default
configuration any more). CORS: only the origins listed in `Server:CorsOrigins`,
any origin when the list is empty.

By default the server binds to **127.0.0.1** (loopback only). To reach it from the LAN — for
example from an ESP32 or a phone — set `Server:Host` to `0.0.0.0` in `appsettings.json`, or the
environment variable `Server__Host=0.0.0.0`. Anything that reaches the port can drive the
engines: keep it on a trusted network or behind a reverse proxy that handles authentication.

| Method | Path | Purpose |
|---|---|---|
| GET | `/v1/models` | list models |
| POST | `/v1/chat/completions` | chat |
| POST | `/v1/audio/transcriptions` | ASR |
| POST | `/v1/audio/translations` | translation |
| POST | `/v1/audio/speech` | TTS |
| POST | `/v1/voice/chat` | ASR + chat + TTS |
| GET | `/health` | status |
| GET | `/` | web dashboard (HTML) |
| GET | `/api/settings` · `PUT /api/settings` | engine settings (the Android app uses `POST`) |
| GET | `/api/services` | providers |
| GET | `/api/voices` | voices (Android only) |
| GET | `/api/log` | engine log (Android only; the desktop uses `/api/activity`) |

See [`API.md`](API.md) (Italian) and [`API.en.md`](API.en.md) for every field and example.

---

## Architecture

```
Browser / Android app / ESP32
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
```

Details in [`docs/ARCHITECTURE.md`](docs/ARCHITECTURE.md).

---

## Documentation

| Document | Content |
|---|---|
| [`README.md`](README.md) | Italian overview |
| [`API.md`](API.md) | API reference (IT) |
| [`API.en.md`](API.en.md) | API reference (EN) |
| [`docs/ARCHITECTURE.md`](docs/ARCHITECTURE.md) | components and flows |
| [`docs/BUILD.md`](docs/BUILD.md) | build server and Android |
| [`docs/ANDROID.md`](docs/ANDROID.md) | native build, GGML plugins, debug |
| [`docs/RELEASE.md`](docs/RELEASE.md) | versioning and packaging |
| [`site/`](site/) | static bilingual website |

---

## Release

```powershell
pwsh tools/release.ps1
```

## Quick local launch & guided setup

On Windows, launch locally with:

```bat
start-local.bat
```

Or via PowerShell:

```pwsh
.\start-local.ps1                              # localhost only
.\start-local.ps1 -ModelsPath "D:\AiModels" -OpenBrowser
.\start-local.ps1 -Lan                         # expose on LAN (0.0.0.0)
```

From the dashboard (`http://127.0.0.1:17500/`):
- **Overview → Realtime monitor**: live `idle`/`busy` state, in-flight requests with elapsed time, active engines, server + child process RAM, system RAM, and GPU/VRAM usage (`GET /api/status/live`).
- **Desktop tray launcher (Windows)**: launch via `launch-ailocal.vbs` or `run-ailocal.bat` for a dedicated Edge app window with system tray icon, minimize/close-to-tray, confirmation dialog, and graceful shutdown (`POST /api/service/shutdown`).
- **Autonomous Qwen3-TTS cloned voices**: manage custom cloned voices directly inside **Settings → Qwen3-TTS** (no external VoiceBox app needed). Upload audio (3–15 s clean recommended, max 20 s) + transcript to normalize (24 kHz mono WAV) and pre-encode both `embedding.f32` (1024-dim ECAPA-TDNN) and `codes.bin` (`[1, T, 16]` ICL codec codes) under `<Models:BasePath>/tts/qwen/voices/<id>/`.
- **Strict CPU-only mode**: setting `Hardware:Device = "cpu"` sets `CUDA_VISIBLE_DEVICES=-1` and enforces `--device none` / `--no-mmproj-offload` across `llama.cpp` and ONNX Runtime (0 MB VRAM).
- **Setup → Environment check**: validates models folder (`llm/stt/tts`), disk space, `llama-server.exe` / `llama-tts.exe`, CUDA GPU, cuDNN 9, `ffmpeg`, settings file, and network binding. Includes **Create llm/stt/tts** for initializing any empty folder.
- **Setup → Download models**: downloads supported models directly into `Models:BasePath` with progress bars and cancellation (`GET /api/models/catalog`, `POST /api/models/download/{id}`).
- **Settings → System prompts (API profiles)**: create multiple system prompts, pick a default (`GET/POST/PUT/DELETE /api/prompts`, `PUT /api/prompts/{id}/default`), and select one per request via `"system_prompt_id": "<id>"` on `/v1/chat/completions` or the `system_prompt_id` / `prompt_id` form field on `/v1/voice/chat`.
- **Console**: dual tabs (**API activity** with *Hide polling* filter and **Server logs** with level filter, backed by `GET /api/logs`).

Produces a single package in `dist/`:

- `AiLocalVoiceServer-<version>.zip`: server (console start, stable alias `AiLocalVoiceServer-win-x64.zip`).

The package includes the docs and the empty `models/` and `llamacpp/` folders, plus the
`*.sha256.txt` checksums and the `SHA256SUMS.txt` summary.

The `release.yml` workflow publishes these packages and the Android APK (built by the
`android` job) as assets of the GitHub release.

## Download

| Artifact | Link |
|---|---|
| Latest release (Windows x64, ZIP) | [releases/latest](https://github.com/marcoand75/AiLocalVoiceServer/releases/latest) |
| Android app (APK) | [releases/latest/download/AiLocalVoiceServer-android-arm64-v8a.apk](https://github.com/marcoand75/AiLocalVoiceServer/releases/latest/download/AiLocalVoiceServer-android-arm64-v8a.apk) |

```powershell
# download and verify the latest release
$url = "https://github.com/marcoand75/AiLocalVoiceServer/releases/latest/download/AiLocalVoiceServer-win-x64.zip"
Invoke-WebRequest $url -OutFile AiLocalVoiceServer-win-x64.zip
Get-FileHash -Algorithm SHA256 AiLocalVoiceServer-win-x64.zip
```

The Android APK is signed with the release key only when the workflow has the
`AILOCALVOICESERVER_*` secrets configured; otherwise the debug build is published (the
file name gets the `-debug` suffix). Keys never live in the repository (see
[`SECURITY.md`](SECURITY.md)). To sign an APK, use your own keystore and the
`AILOCALVOICESERVER_*` environment variables described in [`SECURITY.md`](SECURITY.md).

> **The llama.cpp runtime is not versioned**: `AiLocalVoiceServer/native/llama-b12547` (CUDA build,
> ~2 GB) and `llamacpp/` are third-party builds and stay out of git, because GitHub rejects any
> file larger than 100 MB. Copy the binaries into the project folder (or use the release package):
> the server discovers them automatically.

---

## Privacy

The server is local: no data is sent to external services. Models are not redistributed.

## Author, License & Attributions

- **Author:** [marcoand75](https://github.com/marcoand75)
- **Repository:** [marcoand75/AiLocalVoiceServer](https://github.com/marcoand75/AiLocalVoiceServer)
- **Project site:** [marcoand75.github.io/AiLocalVoiceServer](https://marcoand75.github.io/AiLocalVoiceServer/)
- **Releases:** [releases/latest](https://github.com/marcoand75/AiLocalVoiceServer/releases/latest)
- **License:** [MIT License](LICENSE) © 2026 marcoand75
- **Third-party notices (libraries & models):** [`THIRD-PARTY-NOTICES.txt`](THIRD-PARTY-NOTICES.txt)
- **Security & contributing:** [`SECURITY.md`](SECURITY.md) · [`CONTRIBUTING.md`](CONTRIBUTING.md) · [`CODE_OF_CONDUCT.md`](CODE_OF_CONDUCT.md)