# AiLocalVoiceServer — Technical API Reference

**Version:** 1.0.0
**Base URL:** `http://localhost:17500`
**Protocol:** HTTP/1.1
**Content-Type (JSON):** `application/json`
**Content-Type (multipart):** `multipart/form-data`
**Auth:** Disabilitata di default (`Server:AuthEnabled=false`). Se abilitata: header `Authorization: Bearer <ApiKey>`.

---

## Convenzioni generali

- Tutti gli endpoint JSON usano **camelCase** per i nomi dei campi (`JsonNamingPolicy.CamelCase`).
- Errori di modello non caricato → `503 Service Unavailable` con body `ProblemDetails`:
  ```json
  {"type":"https://tools.ietf.org/html/rfc9110#section-15.6.4","title":"Service Unavailable","status":503,"detail":"..."}
  ```
- Input invalido → `400 Bad Request` con body `{"error":"..."}`.
- CORS: abilitato per qualsiasi origine (server self-hosted).

---

## 1. OpenAI-compatible endpoints (`/v1/*`)

### 1.1 `GET /v1/models`

Elenca i modelli disponibili.

**Request:** nessun body.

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

**Uso:** compatibilità OpenAI SDK (`client.models.list()`).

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

**Nota — il ragionamento non esce.** I modelli che "pensano ad alta voce" scrivono il
ragionamento in un blocco separato prima della risposta reale. Il server lo
**rimuove** (Recognize/ThinkFilter): la `content` contiene **solo la chat vera**, sia in
non-streaming sia in streaming, e la stessa cosa vale per `/v1/voice/chat` (che quel
testo lo legge). Se il modello non chiude il blocco, tutto quello che segue viene
scartato; se la risposta è vuota dopo la rimozione, la `content` è vuota.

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

**Uso (Python OpenAI SDK):**
```python
from openai import OpenAI
client = OpenAI(base_url="http://localhost:17500/v1", api_key="local")
resp = client.chat.completions.create(model="local-llm", messages=[{"role":"user","content":"Hello"}])
print(resp.choices[0].message.content)
```

---

### 1.3 `POST /v1/audio/transcriptions`

Trascrizione audio (OpenAI-compatible).

**Request:** `multipart/form-data`
| Campo | Tipo | Obbligatorio | Default | Descrizione |
|---|---|---|---|---|
| `file` | file | sì | — | File audio (wav, mp3, …). Convertito internamente a PCM 16kHz/16bit/mono |
| `model` | string | no | `parakeet-ultra` | Modello STT |
| `response_format` | string | no | `json` | `json` \| `text` \| `verbose_json` |
| `language` | string | no | default server | `auto` = rileva la lingua; un codice (`it`, `en`, …) la forza. Se manca usa la preferenza `sttLanguage` |
| `prompt` | string | no | — | Ignorato (compatibilità) |
| `temperature` | float | no | — | Ignorato (compatibilità) |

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

---

### 1.4 `POST /v1/audio/translations`

Alias di `/v1/audio/transcriptions` (OpenAI-compatible, traduzione in inglese). Stesso formato request/response.

---

### 1.5 `POST /v1/audio/speech`

Sintesi vocale (OpenAI-compatible). Restituisce byte audio raw.

**Request body (JSON):**
| Campo | Tipo | Obbligatorio | Default | Descrizione |
|---|---|---|---|---|
| `model` | string | no | `kokoro-82m` | Modello TTS (ignorato) |
| `input` | string | sì | — | Testo da sintetizzare |
| `voice` | string | no | default server | ID voce: `0`–`9` (Supertonic) o `"default"` |
| `response_format` | string | no | `wav` | Solo `wav` supportato |
| `speed` | float | no | default server | Fattore velocità (0.1–5.0) |
| `language` | string | no | default server | Lingua TTS: `en`, `it`, `fr`, `es`, `de`, `auto` |

**Default.** Quando `voice` / `language` / `speed` mancano (o valgono `"default"` / `"auto"`)
il server usa le **preferenze** salvate con `PUT /api/defaults`: è così che la pagina web
sceglie la voce, la lingua e la velocità del dispositivo.

**Formato dell'audio.** L'output è **sempre WAV 24 kHz / 16 bit / mono**, qualunque sia il
rate nativo del motore (Supertonic lavora a 44.1 kHz e viene ricampionato a 24 kHz).

**Response 200:** `Content-Type: audio/wav`, body = file WAV (`RIFF…WAVE`).

**Response 503:** TTS non caricato.
**Response 400:** testo vuoto o parametro invalido.

**Uso (Python OpenAI SDK):**
```python
from openai import OpenAI
client = OpenAI(base_url="http://localhost:17500/v1", api_key="local")
resp = client.audio.speech.create(model="kokoro-82m", voice="0", input="Hello world")
resp.stream_to_file("speech.wav")
```

---

### 1.6 `POST /v1/voice/chat` (proprietaria)

Pipeline completa voce→voce con storico chat.

**Request:** `multipart/form-data`
| Campo | Tipo | Obbligatorio | Default | Descrizione |
|---|---|---|---|---|
| `file` | file | sì | — | Audio dell'utente |
| `chat_id` | string | no | — | ID chat da continuare. Se omesso o scaduto (>2 min), viene creata una nuova chat |
| `language` | string | no | `auto` | `auto` = rileva la lingua del parlato e **risponde nella lingua TTS predefinita**; un codice (`it`, `en`, …) forza sia STT che TTS |
| `voice` | string | no | default server | Voce TTS: `0`–`9`, `default` |
| `speed` | float | no | default server | Velocità TTS (0.1–5.0) |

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
`sampleRate` è il rate reale del WAV restituito (24 kHz) e `durationMs` la sua durata in
millisecondi, letta nel chunk `data`: il client li usa per sincronizzare il testo con la voce.

**Comportamento:**
- Lo storico è mantenuto per `chatId` per **2 minuti** dall'ultima attività. Dopo, la chat è considerata chiusa e un nuovo ID viene generato.
- Il client deve conservare il `chatId` dalla prima risposta e reinviarlo nei messaggi successivi.
- Se `chat_id` è scaduto o non valido, viene creata automaticamente una nuova sessione.

**Esempio (curl):**
```bash
# Primo messaggio (nuova chat)
curl -X POST http://localhost:17500/v1/voice/chat \
  -F "file=@question.wav" -F "language=en"
# → {"chatId":"abc123","userText":"...","assistantText":"...","audioBase64":"..."}

# Messaggio successivo (stessa chat)
curl -X POST http://localhost:17500/v1/voice/chat \
  -F "file=@followup.wav" -F "chat_id=abc123" -F "language=en"
```

---

## 2. Voicebox-compatible endpoints (radice)

### 2.1 `GET /health`

Stato server e modelli.

**Response 200:**
```json
{
  "status": "ok",
  "version": "1.0.0",
  "uptime": "2026-11-16T21:59:01.3334346Z",
  "hardware": {
    "llmMode": "CPU", "sttMode": "CPU", "ttsMode": "CPU",
    "gpuAvailable": false, "gpuName": "NVIDIA GPU",
    "vramTotalMb": 0, "vramFreeMb": 0, "cpuThreads": 16
  },
  "models": [
    { "name": "LLM (GGUF)", "type": "chat", "provider": "CPU", "loaded": true, "status": "ready" },
    { "name": "Parakeet Ultra", "type": "stt", "provider": "CPU", "loaded": true, "status": "ready" },
    { "name": "Kokoro/Piper", "type": "tts", "provider": "CPU", "loaded": true, "status": "ready" }
  ]
}
```

### 2.2 `GET /profiles`

Elenca i profili voce (Voicebox store, SQLite).

**Response 200:** `List<VoiceboxProfile>` = `[{id, name, voiceFile, language, provider, createdAt}]`

### 2.3 `POST /generate`

Generazione audio + persistenza in store.

**Request body (JSON):**
| Campo | Tipo | Obbligatorio | Default | Descrizione |
|---|---|---|---|---|
| `text` | string | sì | — | Testo da sintetizzare |
| `profileId` | string | no | `default` | ID profilo/voce |
| `language` | string | no | — | Lingua (es. `it`, `en`) |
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

Trascrizione da file (multipart).

**Request:** `multipart/form-data`, campo `file` (audio).

**Response 200:**
```json
{
  "success": true,
  "text": "...",
  "language": "",
  "durationMs": 534.84
}
```

### 2.5 `GET /`

Info servizio: `{ "service": "AiLocalVoiceServer", "version": "1.0.0", "docs": "/openapi/v1.json", "health": "/health" }`.

---

## 3. Management endpoints (`/api/*`)

### 3.1 `GET /api/services`

Stato servizi con tipo di avvio.

**Response 200:**
```json
[
  { "name": "llm", "displayName": "LLM (GGUF)", "loaded": true, "provider": "CPU", "threads": 4, "startup": "auto" },
  { "name": "stt", "displayName": "Parakeet (STT)", "loaded": true, "provider": "CPU", "threads": 2, "startup": "auto" },
  { "name": "tts", "displayName": "Kokoro (TTS)", "loaded": true, "provider": "CPU", "threads": 2, "startup": "auto" }
]
```

### 3.2 `POST /api/services/{name}/start`

Avvia un servizio. `{name}` = `llm` | `stt` | `tts`.

**Response 200:** `{"name":"tts","started":true}`

### 3.3 `POST /api/services/{name}/stop`

Arresta un servizio.

**Response 200:** `{"name":"tts","stopped":true}`

### 3.4 `POST /api/services/{name}/reload`

Ricarica un servizio (stop + load).

**Response 200:** `{"name":"tts","reloaded":true}`

### 3.5 `PUT /api/services/{name}/startup`

Imposta il tipo di avvio (persistito in `appsettings.json`).

**Request body (JSON):** `{"type": "auto" | "manual" | "disabled"}`

**Response 200:** `{"name":"tts","startup":"manual"}`

**Comportamento:**
- `auto`: il servizio viene caricato automaticamente all'avvio del server.
- `manual`: non viene caricato all'avvio; l'utente lo avvia manualmente dalla dashboard o via API.
- `disabled`: mai caricato; il pulsante Start è disabilitato.

### 3.6 `GET /api/activity`

Attività recente delle richieste.

**Query params:** `take` (int, default 50).

**Response 200:** `[{id, method, path, startedAt, completedAt, statusCode, error}]`

### 3.7 `GET /api/config`

Configurazione server (modelli, hardware, servizi).

**Response 200:**
```json
{
  "basePath": "E:/Projects/AiLocalVoiceServer/.../models",
  "llm": { "FileName": "llm/qwen2.5-0.5b-instruct-q4_k_m.gguf", "ContextSize": "4096", ... },
  "stt": { ... },
  "tts": { ... },
  "hardware": { "Device": "auto", "ForceCpuOnly": "true", ... },
  "services": { "llm": { "Startup": "auto" }, ... },
  "server": { "host": "0.0.0.0", "port": "17500" }
}
```

### 3.8 `GET /api/info`

Info servizio: `{ "service": "AiLocalVoiceServer", "version": "1.0.0", "docs": "/openapi/v1.json", "health": "/health", "dashboard": "/" }`.

### 3.9 `GET /api/defaults` — `PUT /api/defaults`

Le **preferenze del server**: la pagina web le scrive, le API le usano quando il client non
chiede una voce/una lingua/una velocità. Sopravvivono al riavvio (sezione `Defaults` di
`appsettings.json`).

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
| `systemPrompt` | string | Il carattere dell'assistente: nome, regole, lingua. Viene messo davanti a ogni richiesta; se il client manda già un proprio `system`, quello vince. Vuoto = nessun prompt di sistema. Max 4000 caratteri. |

| Campo | Tipo | Note |
|---|---|---|
| `ttsVoice` | string | `default` o un id `0`–`9` |
| `ttsLanguage` | string | `en`, `it`, `fr`, `es`, `de` |
| `ttsSpeed` | float | 0.1–5.0 |
| `sttLanguage` | string | `auto` oppure un codice |
| `chatMaxTokens` | int | 16–4096 (usato da `/v1/voice/chat` e `/v1/chat/completions` quando il client non lo indica) |

`PUT` valida e salva: i valori non validi tornano il default del campo. Risposta 200 con le
preferenze salvate; 500 se il file non è scrivibile.

### 3.10 `GET /api/tts/info`

Cosa sa fare il motore TTS: la pagina web costruisce da qui l'elenco delle voci.

```json
{
  "engine": "supertonic",
  "sampleRate": 44100,
  "outputSampleRate": 24000,
  "speakers": 10,
  "languages": ["en", "it", "fr", "es", "de"],
  "loaded": true
}
```

`sampleRate` è il rate nativo del motore, `outputSampleRate` quello dell'audio restituito
(24 kHz); `engine` è `supertonic`, `kokoro` oppure `none`.

### 3.11 `GET /api/llm/models` — `POST /api/llm/select`

Elenco dei modelli `.gguf` in `Models:BasePath/llm` e cambio del modello LLM
(`{"fileName":"llm/<file>.gguf"}`). La scelta viene **salvata in `appsettings.json`**
(chiave `Models:Llm:FileName`), quindi resta dopo un riavvio.

---

## Note di compatibilità

- **OpenAI SDK:** impostare `base_url=http://localhost:17500/v1` e `api_key` arbitraria (auth disabilitata di default).
- **Voicebox client:** puntare a `http://localhost:17500`. CORS abilitato per qualsiasi origine.
- **Modelli mancanti:** gli endpoint che dipendono dal modello rispondono `503` esplicito; gli altri restano operativi.
- **Formati audio:** input qualsiasi formato supportato da NAudio (wav, mp3, …); output TTS sempre WAV 24kHz/16bit/mono (Supertonic a 44.1 kHz viene ricampionato).
- **OpenAPI:** schema su `/openapi/v1.json`.

## Esempi rapidi (curl)

```bash
# Health
curl http://localhost:17500/health

# Chat
curl -X POST http://localhost:17500/v1/chat/completions \
  -H "Content-Type: application/json" \
  -d '{"model":"local-llm","messages":[{"role":"user","content":"Hello"}],"max_tokens":32}'

# TTS (italiano via Supertonic)
curl -X POST http://localhost:17500/v1/audio/speech \
  -H "Content-Type: application/json" \
  -d '{"model":"kokoro-82m","input":"Ciao, come stai?","language":"it"}' \
  -o speech.wav

# STT
curl -X POST http://localhost:17500/v1/audio/transcriptions \
  -F "file=@speech.wav" -F "model=parakeet-ultra"

# Voice chat (audio → STT → LLM → TTS)
curl -X POST http://localhost:17500/v1/voice/chat \
  -F "file=@speech.wav" -F "language=it"

# Voicebox generate
curl -X POST http://localhost:17500/generate \
  -H "Content-Type: application/json" \
  -d '{"text":"Ciao mondo","profileId":"default","language":"it"}'

# Management
curl http://localhost:17500/api/services
curl -X POST http://localhost:17500/api/services/tts/reload
curl -X PUT http://localhost:17500/api/services/tts/startup \
  -H "Content-Type: application/json" \
  -d '{"type":"manual"}'
```
