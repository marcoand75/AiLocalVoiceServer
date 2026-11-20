# AiLocalVoiceServer — Technical API Reference

**Version:** 1.0.0
**Base URL:** `http://localhost:17500`
**Protocol:** HTTP/1.1
**Content-Type (JSON):** `application/json`
**Content-Type (multipart):** `multipart/form-data`
**Auth:** Disabilitata di default (`Server:AuthEnabled=false`). Se abilitata: `Authorization: Bearer <ApiKey>`.

---

## Convenzioni generali

- Tutti gli endpoint JSON usano **camelCase** per i nomi dei campi (`JsonNamingPolicy.CamelCase`).
- Errori di modello non caricato → `503 Service Unavailable` con body `ProblemDetails`:
  ```json
  {"type":"https://tools.ietf.org/html/rfc9110#section-15.6.4","title":"Service Unavailable","status":503,"detail":"..."}
  ```
- Input invalido → `400 Bad Request` con body `{"error":"..."}`.
- CORS: abilitato per qualsiasi origine (server self-hosted).

### Motori

| Modalità | LLM | STT | TTS |
|---|---|---|---|
| **Testo** (default) | GGUF via `llama-server` (Qwen, …) | Parakeet (sherpa-onnx) · LFM3-Audio (llama.cpp) | Supertonic · Kokoro · Qwen3-TTS · LFM3-Audio |
| **Omni** | LFM3-Omni-2B | LFM3-Omni | LFM3-Omni |

In modalità omni un solo `llama-server` serve `/v1/chat/completions`, `/v1/audio/transcriptions` e `/tts`. Il client **non cambia**: gli endpoint sono gli stessi.

---

## 1. OpenAI-compatible endpoints (`/v1/*`)

### 1.1 `GET /v1/models`

Elenca i modelli disponibili.

**Response 200:**
```json
{
  "object": "list",
  "data": [
    { "id": "local-llm", "object": "model", "created": 1731513600, "owned_by": "local-ai-server" },
    { "id": "parakeet-ultra", "object": "model", "created": 1731513600, "owned_by": "local-ai-server" },
    { "id": "kokoro-82m", "object": "model", "created": 1731513600, "owned_by": "local-ai-server" }
  ]
}
```

---

### 1.2 `POST /v1/chat/completions`

Chat completion con supporto streaming SSE.

**Request body (JSON):**

| Campo | Tipo | Obbligatorio | Default | Descrizione |
|---|---|---|---|---|
| `model` | string | no | `local-llm` | ID modello |
| `messages` | array | sì | — | Lista di `{role, content}` (role: system/user/assistant) |
| `max_tokens` | int | no | 256 | Token massimi in risposta |
| `temperature` | float | no | 0.7 | Temperatura sampling |
| `stream` | bool | no | false | Se true, risposta SSE |

**Modalità omni.** Il modello LFM3-Omni riceve i messaggi con il **suo** template (non ChatML). Per non fargli perdere il filo vengono inoltrati gli **ultimi 8 messaggi** più l'eventuale `system`; se il client non manda un `system` viene aggiunto quello configurato (`Models:Omni:SystemPrompt`, altrimenti `Defaults:SystemPrompt`).

**Nota — il ragionamento non esce.** I modelli che "pensano ad alta voce" scrivono il ragionamento in un blocco separato. Il server lo rimuove (ThinkFilter): la `content` contiene solo la chat vera.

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
data: {"id":"chatcmpl-...","created":1731513600,"model":"local-llm","choices":[{"index":0,"delta":{"role":"assistant","content":"token"},"finish_reason":null}]}
...
data: {"id":"...","choices":[{"index":0,"delta":{},"finish_reason":"stop"}]}
data: [DONE]
```

**Response 503:** LLM non caricato.

---

### 1.3 `POST /v1/audio/transcriptions`

Trascrizione audio (OpenAI-compatible).

**Request:** `multipart/form-data`

| Campo | Tipo | Obbligatorio | Default | Descrizione |
|---|---|---|---|---|
| `file` | file | sì | — | File audio (wav, mp3, …). Convertito a PCM 16 kHz/16 bit/mono |
| `model` | string | no | — | Ignorato (mono-modello) |
| `response_format` | string | no | `json` | `json` \| `text` \| `verbose_json` |
| `language` | string | no | default server | `auto` = rileva; un codice (`it`, `en`, …) forza la lingua. Se manca usa `Defaults:SttLanguage` |
| `prompt` | string | no | — | Ignorato |
| `temperature` | float | no | — | Ignorato |

**Response 200 (`response_format=json`):**
```json
{
  "text": "Hello world, this is a test.",
  "success": true,
  "language": "auto",
  "duration": 534.84
}
```

**Response 200 (`response_format=text`):** body testuale puro.
**Response 200 (`response_format=verbose_json`):** `{"text":...,"language":...,"duration":...}`

**Response 503:** STT non caricato.

**Motori**: Parakeet (sherpa-onnx), LFM3-Audio (`llama-server --mmproj`, prompt `Perform ASR in <lingua>.`), LFM3-Omni (stesso server della chat).

---

### 1.4 `POST /v1/audio/translations`

Alias di `/v1/audio/transcriptions`. Stesso formato request/response.

---

### 1.5 `POST /v1/audio/speech`

Sintesi vocale (OpenAI-compatible). Restituisce un file WAV.

**Request body (JSON):**

| Campo | Tipo | Obbligatorio | Default | Descrizione |
|---|---|---|---|---|
| `model` | string | no | — | Ignorato (mono-modello) |
| `input` | string | sì | — | Testo da sintetizzare |
| `voice` | string | no | default server | Vedi tabella sotto |
| `response_format` | string | no | `wav` | Solo `wav` |
| `speed` | float | no | default server | 0.1–5.0 |
| `language` | string | no | default server | `en`, `it`, `fr`, `es`, `de`, `pt`, … |

**Voci per motore:**

| Motore | `voice` |
|---|---|
| Supertonic / Kokoro | indice numerico `0`–`9` oppure `default` |
| Qwen3-TTS | nome preset (`ryan`, `seth`, …) oppure `clone:nomefile.wav` |
| LFM3-Audio / LFM3-Omni | `female` / `male` (se il client manda un valore di un altro motore viene usato quello configurato) |

**Default.** Quando `voice` / `language` / `speed` mancano (o valgono `"default"` / `"auto"`) il server usa le preferenze salvate con `PUT /api/defaults`.

**Formato dell'audio.** L'output è **sempre WAV 24 kHz / 16 bit / mono**, qualunque sia il rate nativo del motore (Supertonic a 44.1 kHz viene ricampionato; LFM3-Omni genera a 24 kHz).

**Response 200:** `Content-Type: audio/wav`, body = file WAV (`RIFF…WAVE`).
**Response 503:** TTS non caricato.
**Response 400:** testo vuoto o parametro invalido.

---

### 1.6 `POST /v1/voice/chat` (proprietaria)

Pipeline voce→voce con storico chat.

**Request:** `multipart/form-data`

| Campo | Tipo | Obbligatorio | Default | Descrizione |
|---|---|---|---|---|
| `file` | file | sì | — | Audio dell'utente |
| `chat_id` | string | no | — | ID chat da continuare. Se omesso o scaduto (>2 min) ne viene creata una nuova **con quell'id** |
| `language` | string | no | `auto` | `auto` = rileva; un codice (`it`, `en`, …) forza STT e TTS |
| `voice` | string | no | default server | Voce TTS (vedi §1.5) |
| `speed` | float | no | default server | Velocità TTS (0.1–5.0) |
| `mode` | string | no | — | `omni` = turno audio→audio sul WebSocket `/v1/realtime` (solo con LLM in modalità omni) |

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
`sampleRate` è il rate reale del WAV restituito (24 kHz) e `durationMs` la sua durata in millisecondi.

**Comportamento:**
- Lo storico è mantenuto per `chatId` per **2 minuti** dall'ultima attività. Il client deve conservare il `chatId` e reinviarlo.
- Al modello vanno gli **ultimi 8 messaggi** più il system: il modello 2B perde il filo con troppi turni.
- **Anti-loop**: se la risposta ripete quasi identica la precedente, il turno viene riprovato senza storico.
- `mode=omni`: la sessione realtime resta aperta per `chat_id`; il testo dell'assistente viene letto dall'audio generato (nella sessione realtime il canale `output_text` trasporta la trascrizione dell'utente).

**Esempio (curl):**
```bash
# Primo messaggio (nuova chat)
curl -X POST http://localhost:17500/v1/voice/chat \
  -F "file=@question.wav" -F "language=it"
# → {"chatId":"abc123","userText":"...","assistantText":"...","audioBase64":"..."}

# Messaggio successivo (stessa chat)
curl -X POST http://localhost:17500/v1/voice/chat \
  -F "file=@followup.wav" -F "chat_id=abc123" -F "language=it"
```

---

## 2. Voicebox-compatible endpoints (radice)

### 2.1 `GET /health`

Stato server, hardware e modelli.

**Response 200:**
```json
{
  "status": "ok",
  "version": "1.0.0",
  "uptime": "2026-11-16T21:59:01.3334346Z",
  "hardware": {
    "llmMode": "CUDA", "sttMode": "CUDA", "ttsMode": "CPU",
    "gpuAvailable": true, "gpuName": "NVIDIA GeForce RTX 4060 Laptop GPU",
    "vramTotalMb": 8188, "vramFreeMb": 5120, "cpuThreads": 16
  },
  "models": [
    { "name": "LLM (GGUF)", "type": "chat", "provider": "GGUF", "loaded": true, "status": "ready" },
    { "name": "Parakeet (STT)", "type": "stt", "provider": "CUDA", "loaded": true, "status": "ready" },
    { "name": "supertonic (TTS)", "type": "tts", "provider": "CUDA", "loaded": true, "status": "ready" }
  ]
}
```

### 2.2 `GET /profiles`

Elenca i profili voce (Voicebox store, SQLite).

**Response 200:** `[{id, name, voiceFile, language, provider, createdAt}]`

### 2.3 `POST /generate`

Generazione audio + persistenza in store.

**Request body (JSON):**

| Campo | Tipo | Obbligatorio | Default | Descrizione |
|---|---|---|---|---|
| `text` | string | sì | — | Testo |
| `profileId` | string | no | `default` | ID profilo/voce |
| `language` | string | no | — | Lingua (`it`, `en`, …) |
| `format` | string | no | `wav` | Formato output |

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

### 2.4 `POST /transcribe`

Trascrizione da file (multipart, campo `file`).

**Response 200:**
```json
{ "success": true, "text": "...", "language": "", "durationMs": 534.84 }
```

### 2.5 `GET /`

Info servizio: `{ "service": "AiLocalVoiceServer", "version": "1.0.0", "docs": "/openapi/v1.json", "health": "/health" }`.

---

## 3. Management endpoints (`/api/*`)

### 3.1 `GET /api/services`

Stato dei tre motori. Le etichette seguono il motore selezionato (non quello di default).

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

`engine` / `displayName` / `runtime` dipendono dal motore attivo:
- LLM: `llama.cpp`, `displayName = "LLM (GGUF)"` o `"LFM3-Omni (chat)"`, `runtime = CUDA|CPU`.
- STT: `sherpa-onnx` (Parakeet) oppure `llama.cpp` (LFM3-Audio/Omni, `runtime = llama-server`).
- TTS: `sherpa-onnx` (Supertonic/Kokoro), `ONNX` (Qwen3-TTS) oppure `llama.cpp` (`runtime = llama.cpp (/tts)` per LFM3).

### 3.2 `POST /api/services/{name}/start`
Avvia un servizio. `{name}` = `llm` | `stt` | `tts`.
**Response 200:** `{"name":"tts","started":true}`

### 3.3 `POST /api/services/{name}/stop`
Arresta un servizio. **Response 200:** `{"name":"tts","stopped":true}`

### 3.4 `POST /api/services/{name}/reload`
Ricarica un servizio (stop + load). **Response 200:** `{"name":"tts","reloaded":true}`

### 3.5 `PUT /api/services/{name}/startup`
Imposta il tipo di avvio (persistito).

**Request body (JSON):** `{"type": "auto" | "manual" | "disabled"}`
**Response 200:** `{"name":"tts","startup":"manual"}`

### 3.6 `GET /api/settings` — `PUT /api/settings`

Tutte le impostazioni (motori, hardware, servizi, default). `PUT` accetta un **partial** (solo i campi da cambiare), valida e salva; i motori vengono ricaricati se serve.

**Response 200 (GET):**
```json
{
  "hardware": { "device": "auto", "cudaDeviceId": 0, "vramHeadroomMb": 512, "probeCuda": true },
  "services": { "llm": "auto", "stt": "auto", "tts": "auto" },
  "engines": {
    "basePath": "../models",
    "llm": { "fileName": "llm/qwen2.5-0.5b-instruct-q4_k_m.gguf", "contextSize": 4096,
             "batchSize": 512, "gpuLayerCount": 99, "threads": 4, "nativeLibDir": "llamacpp",
      "provider": "text" },
    "sttProvider": "cuda", "sttThreads": 2,
    "ttsProvider": "cuda", "ttsThreads": 6,
    "qwen": { "mode": "presets", "variant": "0.6b", "device": "cuda", "speaker": "ryan",
              "modelDir": "", "effects": "auto", "referencesDir": "", "voiceBoxDir": "" },
    "lfm3": { "voice": "female", "model": "", "mmproj": "", "speakerFile": "",
              "nGpuLayers": 99, "threads": 4, "llamaDir": "" },
    "sttLfm3": { "model": "", "mmproj": "", "port": 17610, "nGpuLayers": 0, "threads": 4, "llamaDir": "" },
    "omni": { "model": "llm/LFM3-Omni-2B-Q4_0.gguf", "mmproj": "llm/mmproj-LFM3-Omni-2B-Q4_0.gguf",
              "contextSize": 16384, "nGpuLayers": 99, "threads": 4, "voice": "female",
              "language": "it", "forceLanguage": false, "forceVoice": true, "temperature": 0,
              "systemPrompt": "", "llamaDir": "" }
  },
  "defaults": { "ttsVoice": "default", "ttsLanguage": "it", "ttsSpeed": 1.0,
                "sttLanguage": "auto", "chatMaxTokens": 256, "systemPrompt": "Sei Vocat…" }
}
```

**Note:**
- `llm.provider` = `text` (default) oppure `omni`: in modalità omni LFM3-Omni-2B serve chat, STT e TTS.
- Cambiando `llm.provider`, oppure i campi `omni`, i tre motori vengono ricaricati.

### 3.7 `GET /api/defaults` — `PUT /api/defaults`

Preferenze del server (voce, lingua, velocità, token, system prompt). Sopravvivono al riavvio.

**Response 200:**
```json
{
  "ttsVoice": "default",
  "ttsLanguage": "it",
  "ttsSpeed": 1.0,
  "sttLanguage": "auto",
  "chatMaxTokens": 256,
  "systemPrompt": "Sei Vocat, l'assistente vocale di un piccolo robot portatile…"
}
```

| Campo | Tipo | Note |
|---|---|---|
| `ttsVoice` | string | `default`, un id `0`–`9`, un nome Qwen, `female`/`male` |
| `ttsLanguage` | string | `en`, `it`, `fr`, `es`, `de`, … |
| `ttsSpeed` | float | 0.1–5.0 |
| `sttLanguage` | string | `auto` oppure un codice |
| `chatMaxTokens` | int | 16–4096 |
| `systemPrompt` | string | Il carattere dell'assistente. Max 4000 caratteri. Se il client manda un proprio `system`, quello vince. |

### 3.8 `GET /api/tts/info`

Capabilities del motore TTS.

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

`engine` è uno tra `supertonic`, `kokoro`, `qwen3-tts`, `lfm3-audio`, `lfm3-omni`, `none`. `sampleRate` è il rate nativo, `outputSampleRate` quello restituito (24 kHz).

### 3.9 `GET /api/tts/qwen/voices`

Voci Qwen3-TTS disponibili (preset + clonate da VoiceBox).

```json
{ "voices": [ { "id": "ryan", "name": "Ryan", "kind": "preset" }, { "id": "clone:Marco.wav", "name": "Marco", "kind": "clone" } ] }
```

### 3.10 `POST /api/tts/qwen/download-base`

Scarica il modello base Qwen3-TTS (`Models:Tts:Qwen:ModelDir`). Risposta 200 con lo stato del download.

### 3.11 `GET /api/llm/models` — `POST /api/llm/select`

Elenco dei `.gguf` in `Models:BasePath/llm` e cambio del modello di testo (`{"fileName":"llm/<file>.gguf"}`). La scelta è salvata in `Models:Llm:FileName`.

### 3.12 `GET /api/activity`

Attività recente delle richieste. Query: `take` (default 50).
**Response 200:** `[{id, method, path, startedAt, completedAt, statusCode, error}]`

### 3.13 `GET /api/config`

Configurazione server (motori, hardware, servizi, server). Utile per la dashboard.

### 3.14 `GET /api/info`

Info servizio: `{ "service": "AiLocalVoiceServer", "version": "1.0.0", "docs": "/openapi/v1.json", "health": "/health", "dashboard": "/" }`.

---

## Note di compatibilità

- **OpenAI SDK:** `base_url=http://localhost:17500/v1`, `api_key` arbitraria (auth disabilitata di default).
- **Voicebox client:** puntare a `http://localhost:17500`. CORS abilitato per qualsiasi origine.
- **Modelli mancanti:** gli endpoint che dipendono dal modello rispondono `503` esplicito; gli altri restano operativi.
- **Formati audio:** input qualsiasi formato supportato da NAudio (wav, mp3, …); output TTS sempre WAV 24 kHz/16 bit/mono.
- **Storico:** `chat_id` con TTL 2 minuti; la sessione è associata all'id ricevuto.
- **OpenAPI:** schema su `/openapi/v1.json`.

## Esempi rapidi (curl)

```bash
# Health
curl http://localhost:17500/health

# Chat
curl -X POST http://localhost:17500/v1/chat/completions \
  -H "Content-Type: application/json" \
  -d '{"model":"local-llm","messages":[{"role":"user","content":"Hello"}],"max_tokens":32}'

# TTS (italiano)
curl -X POST http://localhost:17500/v1/audio/speech \
  -H "Content-Type: application/json" \
  -d '{"input":"Ciao, come stai?","language":"it","voice":"male"}' \
  -o speech.wav

# STT
curl -X POST http://localhost:17500/v1/audio/transcriptions \
  -F "file=@speech.wav" -F "language=it"

# Voice chat
curl -X POST http://localhost:17500/v1/voice/chat \
  -F "file=@speech.wav" -F "language=it"

# Management
curl http://localhost:17500/api/services
curl http://localhost:17500/api/settings
curl -X POST http://localhost:17500/api/services/tts/reload
curl -X PUT http://localhost:17500/api/services/tts/startup \
  -H "Content-Type: application/json" -d '{"type":"manual"}'

# Modalità omni (una sola sessione audio↔audio)
curl -X POST http://localhost:17500/v1/voice/chat \
  -F "file=@speech.wav" -F "chat_id=robot-1" -F "mode=omni"
```