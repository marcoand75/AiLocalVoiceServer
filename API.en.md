# AiLocalVoiceServer — Technical API Reference

**Version:** 1.1.0
**Base URL:** `http://localhost:17500`
**Protocol:** HTTP/1.1
**Content-Type (JSON):** `application/json`
**Content-Type (multipart):** `multipart/form-data`
**Auth:** **none**. The server applies no authentication: `Server:ApiKey` and `Server:AuthEnabled` are legacy configuration keys, they are not read by the code. Keep the server on `localhost` or behind a reverse proxy.

> Italian version: [API.md](API.md).

---

## General conventions

- Every JSON endpoint uses **camelCase** field names (`JsonNamingPolicy.CamelCase`).
- Model not loaded → `503 Service Unavailable` with a `ProblemDetails` body:
  ```json
  {"type":"https://tools.ietf.org/html/rfc9110#section-15.6.4","title":"Service Unavailable","status":503,"detail":"..."}
  ```
- Invalid input → `400 Bad Request` with the body `{"error":"..."}`.
- **CORS:** when `Server:CorsOrigins` contains at least one origin, the server accepts **only** those origins (any header and method); when the list is empty it accepts **any origin** (`AllowAnyOrigin`). The sample configuration allows `http://localhost:5173` and `http://127.0.0.1:5173`.
- **Models path:** `Models:BasePath` (default `../models`, resolved against the application root). The `llm/`, `stt/` and `tts/` folders live under that path.
- **`/v1/realtime` is not an endpoint of this server:** it is the internal WebSocket of `llama-server` that the server opens when the only model is LFM3-Omni (omni mode, §1.6). Clients never call it.

### Engines

| Mode | LLM | STT | TTS |
|---|---|---|---|
| **Text** (default) | GGUF through `llama-server` (Qwen, …) | Parakeet (sherpa-onnx) · LFM3-Audio (llama.cpp) | Supertonic · Kokoro · Qwen3-TTS · LFM3-Audio |
| **Omni** | LFM3-Omni-2B | LFM3-Omni | LFM3-Omni |

In omni mode a single `llama-server` serves chat, recognition and synthesis. The client **does not change**: the endpoints are the same.

---

## 1. OpenAI-compatible endpoints (`/v1/*`)

### 1.1 `GET /v1/models`

Lists the models exposed by the server.

**Response 200:**
```json
{
  "object": "list",
  "data": [
    { "id": "local-llm",      "object": "model", "created": 1764000000, "owned_by": "local-ai-server" },
    { "id": "parakeet-ultra", "object": "model", "created": 1764000000, "owned_by": "local-ai-server" },
    { "id": "kokoro-82m",     "object": "model", "created": 1764000000, "owned_by": "local-ai-server" }
  ]
}
```

---

### 1.2 `POST /v1/chat/completions`

Chat completion with SSE streaming support.

**Request body (JSON):**

| Field | Type | Required | Default | Description |
|---|---|---|---|---|
| `model` | string | no | `local-llm` | Model id |
| `messages` | array | yes | — | List of `{role, content}` (role: system/user/assistant) |
| `max_tokens` | int | no | 256 | Maximum tokens in the reply |
| `temperature` | float | no | 0.7 | Sampling temperature |
| `stream` | bool | no | false | When true, SSE reply |

**Omni mode.** The LFM3-Omni model receives the messages with **its own** template (not ChatML). To keep it on track only the **last 8 messages** are forwarded, plus the `system` message; when the client sends no `system` the configured one is added (`Models:Omni:SystemPrompt`, otherwise `Defaults:SystemPrompt`).

**Note — the reasoning does not leak.** Models that "think out loud" write the reasoning in a separate block. The server strips it (ThinkFilter): `content` only carries the actual answer.

**Response 200 (non-streaming):**
```json
{
  "model": "local-llm",
  "object": "chat.completion",
  "choices": [
    { "index": 0, "message": { "role": "assistant", "content": "..." }, "finish_reason": "stop" }
  ]
}
```

**Response 200 (streaming, `stream:true`):** `Content-Type: text/event-stream`
```
data: {"id":"chatcmpl-...","created":1764000000,"model":"local-llm","choices":[{"index":0,"delta":{"role":"assistant","content":"token"},"finish_reason":null}]}
...
data: {"id":"...","choices":[{"index":0,"delta":{},"finish_reason":"stop"}]}
data: [DONE]
```

**Response 503:** the LLM is not loaded.

---

### 1.3 `POST /v1/audio/transcriptions`

Audio transcription (OpenAI-compatible).

**Request:** `multipart/form-data`

| Field | Type | Required | Default | Description |
|---|---|---|---|---|
| `file` | file | yes | — | Audio file (wav, mp3, …). Converted to PCM 16 kHz/16 bit/mono |
| `model` | string | no | — | Ignored (single-model server) |
| `response_format` | string | no | `json` | `json` \| `text` \| `verbose_json` |
| `language` | string | no | server default | `auto` detects it; a code (`it`, `en`, …) forces it. When missing, `Defaults:SttLanguage` is used |
| `prompt` | string | no | — | Ignored |
| `temperature` | float | no | — | Ignored |

**Response 200 (`response_format=json`):**
```json
{
  "text": "Hello world, this is a test.",
  "success": true,
  "language": "auto",
  "duration": 534.84
}
```

**Response 200 (`response_format=text`):** plain text body.
**Response 200 (`response_format=verbose_json`):** `{"text":...,"language":...,"duration":...}`

**Response 503:** the STT is not loaded.

**Engines**: Parakeet (sherpa-onnx), LFM3-Audio (`llama-server --mmproj`, prompt `Perform ASR in <language>.`), LFM3-Omni (the same server as the chat).

---

### 1.4 `POST /v1/audio/translations`

Alias of `/v1/audio/transcriptions`. Same request/response format.

---

### 1.5 `POST /v1/audio/speech`

Speech synthesis (OpenAI-compatible). Returns a WAV file.

**Request body (JSON):**

| Field | Type | Required | Default | Description |
|---|---|---|---|---|
| `model` | string | no | — | Ignored (single-model server) |
| `input` | string | yes | — | Text to synthesize |
| `voice` | string | no | server default | See the table below |
| `response_format` | string | no | `wav` | `wav` or `opus` (48 kHz OGG/Opus via `ffmpeg` on PC) |
| `speed` | float | no | server default | 0.1–5.0 |
| `language` | string | no | server default | `en`, `it`, `fr`, `es`, `de`, `pt`, … |
| `effect` | string | no | `none` | `none`, `deep`, `radio`, `robotic`, `echo` |
| `flow_steps` | int | no | `10` | `VoxCPM2` only (`2–32`) |
| `cfg_scale` | float | no | `2.0` | `VoxCPM2` only (`0.5–10.0`) |

**Voices per engine:**

| Engine | `voice` |
|---|---|
| Supertonic / Kokoro | numeric index `0`–`9` or `default` |
| Qwen3-TTS | preset name (`ryan`, `serena`, `vivian`, …) or `clone:<id>` |
| VoxCPM2 *(PC only)* | Voice Design preset (`design:radio_m`, `design:calda_f`, `design:narratore`, `design:brillante_f`, `design:neutro_m`), inline `(description)`, or shared cloned voice `clone:<id>` |
| LFM3-Audio / LFM3-Omni | `female` / `male` (a value meant for another engine falls back to the configured one) |

**Defaults.** When `voice` / `language` / `speed` are missing (or are `"default"` / `"auto"`) the server uses the preferences saved with `PUT /api/defaults`.

**Audio format.** Output is **WAV 24 kHz / 16-bit / mono** for all engines except **`VoxCPM2`**, which outputs **native 48 kHz** (or **48 kHz OGG/Opus** with `response_format: "opus"` when `ffmpeg` is available). **Android** supports local on-device engines only (`LFM3-Omni` and `Qwen3-TTS Base INT4`, no remote server failover).

**Response 200:** `Content-Type: audio/wav`, body = WAV file (`RIFF…WAVE`).
**Response 503:** the TTS is not loaded.
**Response 400:** empty text or invalid parameter.

---

### 1.6 `POST /v1/voice/chat` (proprietary)

Voice-to-voice pipeline with chat history.

**Request:** `multipart/form-data`

| Field | Type | Required | Default | Description |
|---|---|---|---|---|
| `file` | file | yes | — | The user audio |
| `chat_id` | string | no | — | Id of the chat to continue. When missing or expired (>2 min) a new one is created **with that id** |
| `language` | string | no | `auto` | `auto` detects it; a code (`it`, `en`, …) forces both STT and TTS |
| `voice` | string | no | server default | TTS voice (see §1.5) |
| `speed` | float | no | server default | TTS speed (0.1–5.0) |
| `mode` | string | no | — | `omni` = audio→audio turn on the omni model (only when the LLM runs in omni mode) |

**Response 200:**
```json
{
  "success": true,
  "chatId": "a1b2c3d4e5f6...",
  "userText": "Hello, how are you?",
  "assistantText": "I'm doing great, thanks for asking!",
  "audioBase64": "<base64 WAV>",
  "mimeType": "audio/wav",
  "sampleRate": 24000,
  "durationMs": 3454
}
```
`sampleRate` is the real rate of the returned WAV (24 kHz) and `durationMs` its duration in milliseconds.

**Behaviour:**
- The history is kept per `chatId` for **2 minutes** after the last activity. The client must keep the `chatId` and send it again.
- The model receives the **last 8 messages** plus the system message: the 2B model loses the thread with too many turns.
- **Anti-loop**: when the answer repeats the previous one almost verbatim, the turn is retried without the history.
- `mode=omni`: the server opens an **internal** realtime session towards `llama-server` (the `/v1/realtime` WebSocket of the llama-server process, not of this API) and keeps it open for the `chat_id`; the assistant text is read from the generated audio (in the realtime session the `output_text` channel carries the user transcript).

**Example (curl):**
```bash
# First message (new chat)
curl -X POST http://localhost:17500/v1/voice/chat \
  -F "file=@question.wav" -F "language=en"
# → {"chatId":"abc123","userText":"...","assistantText":"...","audioBase64":"..."}

# Next message (same chat)
curl -X POST http://localhost:17500/v1/voice/chat \
  -F "file=@followup.wav" -F "chat_id=abc123" -F "language=en"
```

---

## 2. Service endpoints

### 2.1 `GET /health`

Server status, hardware and loaded models.

**Response 200:**
```json
{
  "status": "ok",
  "version": "1.3.0",
  "uptime": "2026-11-16T21:59:01.3334346Z",
  "hardware": {
    "llmMode": "CUDA", "sttMode": "CUDA", "ttsMode": "CPU",
    "gpuAvailable": true, "gpuName": "NVIDIA GeForce RTX 4060 Laptop GPU",
    "vramTotalMb": 8188, "vramFreeMb": 5120, "cpuThreads": 16
  },
  "models": [
    { "name": "LLM (GGUF)", "type": "chat", "provider": "CUDA", "loaded": true, "status": "ready" },
    { "name": "Parakeet Ultra", "type": "stt", "provider": "CUDA", "loaded": true, "status": "ready" },
    { "name": "Kokoro", "type": "tts", "provider": "cpu", "loaded": true, "status": "ready" }
  ]
}
```
The `uptime` field actually carries the server start time (`DateTime.UtcNow`).

### 2.2 `GET /`

Returns the **web dashboard** (`text/html`), not JSON: the page with the engines, the settings, the playground and the event console. The file is embedded in the executable, so the dashboard is available whatever the working directory is.

### 2.3 `GET /i18n/{lang}.json`

The bilingual dashboard texts, embedded in the executable. `lang` = `en` returns the English file; any other value returns the Italian file.

```bash
curl http://localhost:17500/i18n/en.json
```

### 2.4 `GET /openapi/v1.json`

The OpenAPI schema generated by ASP.NET Core (`app.MapOpenApi()`): it describes every mapped endpoint with its response types.

---

## 3. Voicebox-compatible endpoints (root)

### 3.1 `GET /profiles`

Lists the voice profiles (Voicebox store, SQLite).

**Response 200:** `[{id, name, voiceFile, language, provider, createdAt}]`

### 3.2 `POST /generate`

Audio generation and persistence in the store.

**Request body (JSON):**

| Field | Type | Required | Default | Description |
|---|---|---|---|---|
| `text` | string | yes | — | Text |
| `profileId` | string | no | `default` | Profile/voice id |
| `language` | string | no | — | Language (`it`, `en`, …) |
| `format` | string | no | `wav` | Output format |

**Response 200:**
```json
{
  "success": true,
  "audioBase64": "<base64 WAV>",
  "mimeType": "audio/wav",
  "sampleRate": 24000,
  "durationMs": 1234,
  "transcript": "Hello world"
}
```

### 3.3 `POST /transcribe`

File transcription (multipart, `file` field).

**Response 200:**
```json
{ "success": true, "text": "...", "language": "", "durationMs": 534.84 }
```

---

## 4. Management endpoints (`/api/*`)

### 4.1 `GET /api/services`

Status of the three engines. The labels follow the selected engine (not the default one).

**Response 200:**
```json
[
  { "name": "llm", "displayName": "LFM3-Omni (chat)", "engine": "llama.cpp", "loaded": true,
    "provider": "Omni", "runtime": "CUDA", "threads": 4, "startup": "auto", "disabled": false },
  { "name": "stt", "displayName": "LFM3-Omni (STT)", "engine": "llama.cpp", "loaded": true,
    "provider": "OMNI", "runtime": "llama-server", "threads": 4, "startup": "auto", "disabled": false },
  { "name": "tts", "displayName": "lfm3-omni (TTS)", "engine": "llama.cpp", "loaded": true,
    "provider": "OMNI", "runtime": "llama.cpp (/tts)", "threads": 4, "startup": "auto", "disabled": false }
]
```

`engine` / `displayName` / `runtime` depend on the active engine:
- LLM: `llama.cpp`, `displayName = "LLM (GGUF)"` or `"LFM3-Omni (chat)"`, `runtime = CUDA|CPU`.
- STT: `sherpa-onnx` (Parakeet) or `llama.cpp` (LFM3-Audio/Omni, `runtime = llama-server`).
- TTS: `sherpa-onnx` (Supertonic/Kokoro), `ONNX` (Qwen3-TTS) or `llama.cpp` (`runtime = llama.cpp (/tts)` for LFM3).

### 4.2 `POST /api/services/{name}/start`
Starts a service. `{name}` = `llm` | `stt` | `tts`.
**Response 200:** `{"name":"tts","started":true}`

### 4.3 `POST /api/services/{name}/stop`
Stops a service. **Response 200:** `{"name":"tts","stopped":true}`

### 4.4 `POST /api/services/{name}/reload`
Reloads a service (stop + load). **Response 200:** `{"name":"tts","reloaded":true}`

### 4.5 `PUT /api/services/{name}/startup`
Sets the startup mode (persisted).

**Request body (JSON):** `{"type": "auto" | "manual" | "disabled"}`
**Response 200:** `{"name":"tts","startup":"manual"}`

### 4.6 `GET /api/settings` — `PUT /api/settings`

All the settings (engines, hardware, services, defaults, interface). `PUT` accepts a **partial** body (only the fields to change), validates and saves it; the engines are reloaded when needed.

**Response 200 (GET):** the body wraps the snapshot in `settings` and adds the path of the file on disk.
```json
{
  "settings": {
    "hardware": { "device": "auto", "cudaDeviceId": 0, "vramHeadroomMb": 512, "probeCuda": true },
    "services": { "llm": "auto", "stt": "auto", "tts": "auto" },
    "engines": {
      "basePath": "../models",
      "llm": { "fileName": "llm/qwen2.5-0.5b-instruct-q4_k_m.gguf", "contextSize": 4096,
               "batchSize": 512, "gpuLayerCount": 99, "threads": 4, "nativeLibDir": "llamacpp",
               "provider": "text" },
      "sttProvider": "cuda", "sttThreads": 2,
      "ttsProvider": "cuda", "ttsThreads": 6,
      "qwen": { "mode": "presets", "variant": "0.6b_int4", "device": "cpu", "speaker": "ryan",
                "modelDir": "", "effects": "none", "referencesDir": "" },
      "lfm3": { "voice": "female", "model": "", "mmproj": "", "speakerFile": "",
                "nGpuLayers": 99, "threads": 4, "llamaDir": "" },
      "sttLfm3": { "model": "", "mmproj": "", "port": 17610, "nGpuLayers": 0, "threads": 4, "llamaDir": "" },
      "omni": { "model": "llm/LFM3-Omni-2B-Q4_0.gguf", "mmproj": "llm/mmproj-LFM3-Omni-2B-Q4_0.gguf",
                "contextSize": 16384, "nGpuLayers": 99, "threads": 4, "voice": "female",
                "language": "it", "forceLanguage": false, "forceVoice": true, "temperature": 0,
                "systemPrompt": "", "llamaDir": "", "ttsMaxChars": 200, "ttsGapMs": 120 }
    },
    "defaults": { "ttsVoice": "default", "ttsLanguage": "it", "ttsSpeed": 1.0,
                  "sttLanguage": "auto", "chatMaxTokens": 256, "systemPrompt": "You are Vocat…" }
  },
  "filePath": "C:\\Users\\<user>\\AppData\\Local\\AiLocalVoiceServer\\settings.json"
}
```

The file path is `%LOCALAPPDATA%\AiLocalVoiceServer\settings.json`, unless the `AILOCALVOICESERVER_SETTINGS_PATH` environment variable points somewhere else.

**Notes:**
- `llm.provider` = `text` (default) or `omni`: in omni mode LFM3-Omni-2B serves chat, STT and TTS.
- Changing `llm.provider`, `omni`, `hardware`, or `basePath` reloads affected engines in `auto` mode (or only if already loaded when set to `manual`), while `disabled` stops them.
- `hardware.device` = `cpu` enforces CPU execution across LLM, STT, and TTS engines.
- Optional override fields (`systemPrompt`, `llamaDir`, `modelDir`, `referencesDir`, `voiceBoxDir`, `speakerFile`, `nativeLibDir`) can be cleared by sending `""`.

### 4.7 `GET /api/defaults` — `PUT /api/defaults`

Server preferences (voice, language, speed, tokens, system prompt). They survive a restart.

**Response 200:**
```json
{
  "ttsVoice": "default",
  "ttsLanguage": "it",
  "ttsSpeed": 1.0,
  "sttLanguage": "auto",
  "chatMaxTokens": 256,
  "systemPrompt": "You are Vocat, the voice assistant of a small portable robot…"
}
```

| Field | Type | Notes |
|---|---|---|
| `ttsVoice` | string | `default`, an id `0`–`9`, a Qwen name, `female`/`male` |
| `ttsLanguage` | string | `en`, `it`, `fr`, `es`, `de`, … |
| `ttsSpeed` | float | 0.1–5.0 |
| `sttLanguage` | string | `auto` or a language code |
| `chatMaxTokens` | int | 16–4096 |
| `systemPrompt` | string | The personality of the assistant. Max 4000 characters. A `system` message sent by the client wins over it. |

### 4.8 `GET /api/tts/info`

Capabilities of the TTS engine.

```json
{
  "engine": "lfm3-omni",
  "sampleRate": 24000,
  "outputSampleRate": 24000,
  "speakers": 2,
  "voices": [
    { "id": "female", "name": "LFM3-Omni · Female", "kind": "preset" },
    { "id": "male", "name": "LFM3-Omni · Male", "kind": "preset" }
  ],
  "languages": ["it", "en", "fr", "es", "de", "pt", "ja", "ko", "ru", "zh", "ar", "da", "el", "fi", "he", "nl", "pl", "sv", "tr", "hi", "id", "th", "vi"],
  "provider": "llama.cpp",
  "loaded": true
}
```

`engine` is one of `supertonic`, `kokoro`, `qwen3-tts`, `lfm3-audio`, `lfm3-omni`, `none`. `sampleRate` is the native rate, `outputSampleRate` the returned one (24 kHz).

### 4.9 `GET /api/tts/qwen/voices`

The Qwen3-TTS voices: **always** the 9 model presets plus all cloned voices managed locally by the app (`<Models:BasePath>/tts/qwen/voices/<id>/`). Independent of the loaded engine; `/api/tts/info` (Playground) exposes cloned voices only when the Base model is actually loaded.

```json
{
  "referencesDir": "<Models:BasePath>/tts/qwen/voices",
  "modelDir": "<Models:BasePath>/tts/ElBruno/QwenTTS-Base-int4",
  "presets": ["ryan", "serena", "vivian", "..."],
  "cloned": [ { "id": "clone:marco", "name": "Marco", "kind": "cloned" } ],
  "customVoices": [
    {
      "id": "marco",
      "name": "Marco",
      "language": "it",
      "referenceText": "Reference transcript for ICL...",
      "effect": "none",
      "durationSec": 12.4,
      "audioAvailable": true,
      "encoded": true,
      "embeddingDim": 1024,
      "iclEncoded": true,
      "iclFrames": 155
    }
  ],
  "cloneLoaded": true,
  "baseAvailable": true
}
```

Each local cloned voice stores `profile.json`, `reference.wav` (normalized 24 kHz mono 16-bit PCM), `embedding.f32` (1024-dim ECAPA-TDNN), and `codes.bin` (`[1, T, 16]` quantized ICL codec codes from `tokenizer12hz_encode.onnx`).

Cloned voice management endpoints:
- `POST /api/tts/qwen/voices` (`multipart/form-data`: `file`, `name`, `language`, `referenceText`, `effect`) — creates, normalizes, and pre-encodes a new voice.
- `PUT /api/tts/qwen/voices/{id}` (JSON: `name`, `language`, `referenceText`, `effect`) — updates metadata.
- `DELETE /api/tts/qwen/voices/{id}` — deletes the voice and its local folder.
- `GET /api/tts/qwen/voices/{id}/audio` — streams the normalized `reference.wav`.
- `POST /api/tts/qwen/voices/{id}/encode` — pre-encodes/re-encodes `embedding.f32` and `codes.bin`.
- `POST /api/tts/qwen/voices/encode-all` — pre-encodes all incomplete voices.
- `GET /api/tts/qwen/voices/{id}/export` — exports a portable `.zip` voice pack (`profile.json`, `reference.wav`, `embedding.f32`, `codes.bin`) compatible between PC and Android.
- `POST /api/tts/qwen/voices/import` (`multipart/form-data`: `file`) — imports a cloned voice `.zip` archive.

> Cloned voices in `<Models:BasePath>/tts/qwen/voices/<id>/` are **shared** automatically between **Qwen3-TTS** (ONNX pre-encoding) and **VoxCPM2** (PC: same `reference.wav` resampled and cached at 16 kHz mono via `speaker_ref_b64`, no transcript required).

### 4.10 `POST /api/tts/qwen/download-base`

Downloads the Qwen3-TTS Base model in the background (~5.5 GB, `Models:Tts:Qwen:ModelDir`) for voice cloning and reloads the TTS engine. The answer is immediate: the progress is in the server console.

**Response 202 Accepted:**
```json
{ "started": true, "message": "Download avviato: i progressi sono nella console del server" }
```

### 4.11 `GET /api/llm/models` — `POST /api/llm/select`

Lists the `.gguf` files in `Models:BasePath/llm` and switches the text model.

**Response 200 (GET):**
```json
{ "current": "llm/qwen2.5-0.5b-instruct-q4_k_m.gguf", "models": ["qwen2.5-0.5b-instruct-q4_k_m.gguf"], "basePath": "C:\\...\\models" }
```

**Request body (POST, JSON):** `{"fileName":"llm/<file>.gguf"}`
**Response 200 (POST):** `{"selected":"llm/<file>.gguf","loaded":true}` — the choice is saved in `Models:Llm:FileName`.

### 4.12 `GET /api/activity`

Recent request activity. Query: `take` (default 50, at most 100 entries are kept).

**Response 200:** `[{id, method, path, startedAt, completedAt, statusCode, error}]`

### 4.13 `GET /api/config`

The effective server configuration: the saved settings, the model paths, the defaults and the hardware. Useful for the dashboard.

**Response 200:**
```json
{
  "settings": { "...": "same settings as GET /api/settings" },
  "filePath": "C:\\Users\\<user>\\AppData\\Local\\AiLocalVoiceServer\\settings.json",
  "models": { "Models:BasePath": "C:\\...\\models", "Models:Llm:FileName": "llm/....gguf" },
  "defaults": { "Defaults:TtsVoice": "default", "Defaults:TtsLanguage": "it" },
  "hardware": { "Hardware:Device": "auto", "Hardware:CudaDeviceId": "0" },
  "services": { "Services:llm:Startup": "auto", "Services:stt:Startup": "auto", "Services:tts:Startup": "auto" },
  "server": { "host": "127.0.0.1", "port": "17500" }
}
```
The `models`, `defaults`, `hardware` and `services` sections are dictionaries with flattened `Section:Key` keys.

### 4.14 `GET /api/info`

Essential service information.

**Response 200:**
```json
{ "service": "AiLocalVoiceServer", "version": "1.3.0", "docs": "/openapi/v1.json", "health": "/health", "dashboard": "/" }
```

---

## Compatibility notes

- **OpenAI SDK:** `base_url=http://localhost:17500/v1`, `api_key` can be anything (auth is disabled).
- **Voicebox client:** point it to `http://localhost:17500`. The allowed origins depend on `Server:CorsOrigins`.
- **Missing models:** the endpoints that need a model answer with an explicit `503`; the others keep working.
- **Audio formats:** input in any format supported by NAudio (wav, mp3, …); TTS output is always WAV 24 kHz/16 bit/mono.
- **History:** `chat_id` with a 2-minute TTL; the session is bound to the received id.
- **Omni mode:** the client always talks to the same endpoints; the realtime session is internal to the server and is never opened by the client.
- **OpenAPI:** schema on `/openapi/v1.json`.

## Quick examples (curl)

```bash
# Health
curl http://localhost:17500/health

# Service info
curl http://localhost:17500/api/info

# Chat
curl -X POST http://localhost:17500/v1/chat/completions \
  -H "Content-Type: application/json" \
  -d '{"model":"local-llm","messages":[{"role":"user","content":"Hello"}],"max_tokens":32}'

# TTS
curl -X POST http://localhost:17500/v1/audio/speech \
  -H "Content-Type: application/json" \
  -d '{"input":"Hello, how are you?","language":"en","voice":"male"}' \
  -o speech.wav

# STT
curl -X POST http://localhost:17500/v1/audio/transcriptions \
  -F "file=@speech.wav" -F "language=en"

# Voice chat
curl -X POST http://localhost:17500/v1/voice/chat \
  -F "file=@speech.wav" -F "language=en"

# Management
curl http://localhost:17500/api/services
curl http://localhost:17500/api/settings
curl -X POST http://localhost:17500/api/services/tts/reload
curl -X PUT http://localhost:17500/api/services/tts/startup \
  -H "Content-Type: application/json" -d '{"type":"manual"}'

# Download the Qwen3-TTS Base model (voice cloning) → 202
curl -X POST http://localhost:17500/api/tts/qwen/download-base

# Omni mode (one audio↔audio session)
curl -X POST http://localhost:17500/v1/voice/chat \
  -F "file=@speech.wav" -F "chat_id=robot-1" -F "mode=omni"
```

---

## Added endpoints (Setup, Logs, Prompt profiles)

| Method | Endpoint | Description |
|---|---|---|
| `GET` | `/api/status/live` | Realtime telemetry: `idle/busy` state, active requests, server/engine/system RAM, and GPU/VRAM |
| `POST` | `/api/service/shutdown` | Graceful server shutdown (used by the Windows tray launcher) |
| `POST` | `/api/tts/qwen/voices` | Creates a local cloned voice (`multipart/form-data`) with `embedding.f32` + `codes.bin` pre-encoding |
| `PUT` | `/api/tts/qwen/voices/{id}` | Updates name, language, ICL transcript, and effect of a cloned voice |
| `DELETE` | `/api/tts/qwen/voices/{id}` | Deletes a local cloned voice and its folder |
| `GET` | `/api/tts/qwen/voices/{id}/audio` | Streams the normalized `reference.wav` (24 kHz mono) |
| `POST` | `/api/tts/qwen/voices/{id}/encode` | Pre-encodes/re-encodes a cloned voice (`embedding.f32` + `codes.bin`) |
| `POST` | `/api/tts/qwen/voices/encode-all` | Pre-encodes all incomplete cloned voices |
| `GET` | `/api/models/status` | Checks configured/resolved models folder, `llm/stt/tts` subfolders, GGUF count and `llama.cpp` binaries |
| `POST` | `/api/models/folder/init` | Creates `llm/`, `stt/`, `tts/` subfolders inside `Models:BasePath` |
| `GET` | `/api/environment/check` | Full environment diagnostics (models, disk, GPU, cuDNN, ffmpeg, settings, engines, network) |
| `GET` | `/api/models/catalog` | Model catalog with installation status and active download state |
| `GET` | `/api/models/downloads` | Progress of running or completed model downloads |
| `POST` | `/api/models/download/{id}` | Starts downloading a model into `Models:BasePath` (`202 Accepted`) |
| `POST` | `/api/models/download/{id}/cancel` | Cancels an active download |
| `GET` | `/api/logs?take=150&level=info` | Recent in-memory server log entries |
| `DELETE` | `/api/logs` | Clears the in-memory server log buffer |
| `GET` | `/api/prompts` | Lists saved system prompt profiles and `defaultId` |
| `POST` | `/api/prompts` | Creates a new prompt profile (`id`, `name`, `description`, `prompt`, `setAsDefault`) |
| `PUT` | `/api/prompts/{id}` | Updates an existing profile |
| `PUT` | `/api/prompts/{id}/default` | Sets the default profile (synced with `Defaults:SystemPrompt`) |
| `DELETE` | `/api/prompts/{id}` | Deletes a profile (the last remaining profile cannot be deleted) |

Selecting a prompt profile per API call:
- `POST /v1/chat/completions`: optional JSON field `"system_prompt_id": "<id>"`
- `POST /v1/voice/chat`: optional form field `system_prompt_id` (alias `prompt_id`)
