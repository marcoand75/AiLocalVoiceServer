# AiLocalVoiceServer — Riferimento tecnico dell'API

**Versione:** 1.1.0
**Base URL:** `http://localhost:17500`
**Protocollo:** HTTP/1.1
**Content-Type (JSON):** `application/json`
**Content-Type (multipart):** `multipart/form-data`
**Autenticazione:** **nessuna**. Il server non applica autenticazione: `Server:ApiKey` e `Server:AuthEnabled` sono chiavi di configurazione legacy, non lette dal codice. Tieni il server su `localhost` o dietro un reverse proxy.

> Documento in inglese: [API.en.md](API.en.md).

---

## Convenzioni generali

- Tutti gli endpoint JSON usano **camelCase** per i nomi dei campi (`JsonNamingPolicy.CamelCase`).
- Errori di modello non caricato → `503 Service Unavailable` con body `ProblemDetails`:
  ```json
  {"type":"https://tools.ietf.org/html/rfc9110#section-15.6.4","title":"Service Unavailable","status":503,"detail":"..."}
  ```
- Input invalido → `400 Bad Request` con body `{"error":"..."}`.
- **CORS:** se `Server:CorsOrigins` contiene almeno un'origine, il server accetta **solo** quelle origini (qualsiasi header e metodo); se l'elenco è vuoto accetta **qualsiasi origine** (`AllowAnyOrigin`). La configurazione di esempio ammette `http://localhost:5173` e `http://127.0.0.1:5173`.
- **Percorso dei modelli:** `Models:BasePath` (predefinito `../models`, risolto rispetto alla radice dell'applicazione). Sotto quel percorso ci sono le cartelle `llm/`, `stt/` e `tts/`.
- **`/v1/realtime` non è un endpoint di questo server:** è il WebSocket interno di `llama-server` che il server apre quando l'unico modello è LFM3-Omni (modalità omni, §1.6). Il client non lo chiama mai.

### Motori

| Modalità | LLM | STT | TTS |
|---|---|---|---|
| **Testo** (default) | GGUF via `llama-server` (Qwen, …) | Parakeet (sherpa-onnx) · LFM3-Audio (llama.cpp) | Supertonic · Kokoro · Qwen3-TTS · LFM3-Audio |
| **Omni** | LFM3-Omni-2B | LFM3-Omni | LFM3-Omni |

In modalità omni un solo `llama-server` serve chat, riconoscimento e sintesi. Il client **non cambia**: gli endpoint sono gli stessi.

---

## 1. Endpoint OpenAI-compatible (`/v1/*`)

### 1.1 `GET /v1/models`

Elenca i modelli esposti dal server.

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
data: {"id":"chatcmpl-...","created":1764000000,"model":"local-llm","choices":[{"index":0,"delta":{"role":"assistant","content":"token"},"finish_reason":null}]}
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
| `response_format` | string | no | `wav` | `wav` oppure `opus` (OGG/Opus 48 kHz via `ffmpeg` su PC) |
| `speed` | float | no | default server | 0.1–5.0 |
| `language` | string | no | default server | `en`, `it`, `fr`, `es`, `de`, `pt`, … |
| `effect` | string | no | `none` | `none`, `deep`, `radio`, `robotic`, `echo` |
| `flow_steps` | int | no | `10` | Solo `VoxCPM2` (`2–32`) |
| `cfg_scale` | float | no | `2.0` | Solo `VoxCPM2` (`0.5–10.0`) |

**Voci per motore:**

| Motore | `voice` |
|---|---|
| Supertonic / Kokoro | indice numerico `0`–`9` oppure `default` |
| Qwen3-TTS | nome preset (`ryan`, `serena`, `vivian`, …) oppure `clone:<id>` |
| VoxCPM2 *(solo PC)* | preset Voice Design (`design:radio_m`, `design:calda_f`, `design:narratore`, `design:brillante_f`, `design:neutro_m`), descrizione `(testo)` oppure voce clonata condivisa `clone:<id>` |
| LFM3-Audio / LFM3-Omni | `female` / `male` (se il client manda un valore di un altro motore viene usato quello configurato) |

**Default.** Quando `voice` / `language` / `speed` mancano (o valgono `"default"` / `"auto"`) il server usa le preferenze salvate con `PUT /api/defaults`.

**Formato dell'audio.** Output **WAV 24 kHz / 16 bit / mono** per tutti i motori tranne **`VoxCPM2`**, che genera **48 kHz nativo** (o **OGG/Opus 48 kHz** con `response_format: "opus"` se `ffmpeg` è disponibile). Su **Android** sono supportati esclusivamente i motori locali on-device (`LFM3-Omni` e `Qwen3-TTS Base INT4`, zero failover remoto).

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
| `mode` | string | no | — | `omni` = turno audio→audio sul modello omni (solo con LLM in modalità omni) |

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
- `mode=omni`: il server apre una sessione realtime **interna** verso `llama-server` (WebSocket `/v1/realtime` del processo llama-server, non di questa API) e la tiene aperta per `chat_id`; il testo dell'assistente viene letto dall'audio generato (nel canale `output_text` della sessione realtime passa la trascrizione dell'utente).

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

## 2. Endpoint di servizio

### 2.1 `GET /health`

Stato del server, hardware e modelli caricati.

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
Il campo `uptime` è in realtà l'ora di avvio del server (`DateTime.UtcNow`).

### 2.2 `GET /`

Restituisce la **dashboard web** (`text/html`), non un JSON: è la pagina con i motori, i parametri, il parco prove e la console degli eventi. Il file è incorporato nell'eseguibile, quindi la dashboard è disponibile indipendentemente dalla directory di lavoro.

### 2.3 `GET /i18n/{lang}.json`

Testi bilingui della dashboard, incorporati nell'eseguibile. `lang` = `en` restituisce il file inglese; qualunque altro valore restituisce il file italiano.

```bash
curl http://localhost:17500/i18n/en.json
```

### 2.4 `GET /openapi/v1.json`

Schema OpenAPI generato da ASP.NET Core (`app.MapOpenApi()`): descrive tutti gli endpoint mappati con i loro tipi di risposta.

---

## 3. Endpoint Voicebox-compatible (radice)

### 3.1 `GET /profiles`

Elenca i profili voce (Voicebox store, SQLite).

**Response 200:** `[{id, name, voiceFile, language, provider, createdAt}]`

### 3.2 `POST /generate`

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

### 3.3 `POST /transcribe`

Trascrizione da file (multipart, campo `file`).

**Response 200:**
```json
{ "success": true, "text": "...", "language": "", "durationMs": 534.84 }
```

---

## 4. Endpoint di gestione (`/api/*`)

### 4.1 `GET /api/services`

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

### 4.2 `POST /api/services/{name}/start`
Avvia un servizio. `{name}` = `llm` | `stt` | `tts`.
**Response 200:** `{"name":"tts","started":true}`

### 4.3 `POST /api/services/{name}/stop`
Arresta un servizio. **Response 200:** `{"name":"tts","stopped":true}`

### 4.4 `POST /api/services/{name}/reload`
Ricarica un servizio (stop + load). **Response 200:** `{"name":"tts","reloaded":true}`

### 4.5 `PUT /api/services/{name}/startup`
Imposta il tipo di avvio (persistito).

**Request body (JSON):** `{"type": "auto" | "manual" | "disabled"}`
**Response 200:** `{"name":"tts","startup":"manual"}`

### 4.6 `GET /api/settings` — `PUT /api/settings`

Tutte le impostazioni (motori, hardware, servizi, default, interfaccia). `PUT` accetta un **partial** (solo i campi da cambiare), valida e salva; i motori vengono ricaricati se serve.

**Response 200 (GET):** il body è incapsulato in `settings` e affiancato dal percorso del file su disco.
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
                  "sttLanguage": "auto", "chatMaxTokens": 256, "systemPrompt": "Sei Vocat…" }
  },
  "filePath": "C:\\Users\\<utente>\\AppData\\Local\\AiLocalVoiceServer\\settings.json"
}
```

Il percorso del file è `%LOCALAPPDATA%\AiLocalVoiceServer\settings.json`, salvo che la variabile d'ambiente `AILOCALVOICESERVER_SETTINGS_PATH` ne indichi un altro.

**Note:**
- `llm.provider` = `text` (default) oppure `omni`: in modalità omni LFM3-Omni-2B serve chat, STT e TTS.
- Cambiando `llm.provider`, oppure i campi `omni`, `hardware` o `basePath`, i motori interessati vengono ricaricati (`auto`) oppure ricaricati solo se già attivi (`manual`), mentre `disabled` li ferma.
- `hardware.device` = `cpu` forza la modalità CPU su tutti i motori (LLM, STT e TTS).
- I campi opzionali di override (`systemPrompt`, `llamaDir`, `modelDir`, `referencesDir`, `voiceBoxDir`, `speakerFile`, `nativeLibDir`) possono essere azzerati inviando `""`.

### 4.7 `GET /api/defaults` — `PUT /api/defaults`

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

### 4.8 `GET /api/tts/info`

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

### 4.9 `GET /api/tts/qwen/voices`

Voci Qwen3-TTS: **sempre** i 9 preset del modello più tutte le voci clonate gestite in locale dall'app (`<Models:BasePath>/tts/qwen/voices/<id>/`). L'elenco non dipende dal motore caricato; `/api/tts/info` (Playground) mostra invece le voci clonate solo quando il modello Base è effettivamente caricato.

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
      "referenceText": "Trascrizione di riferimento per ICL...",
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

Ogni voce clonata locale salva `profile.json`, `reference.wav` (normalizzato mono 24 kHz 16-bit PCM), `embedding.f32` (ECAPA-TDNN `dim=1024`) e `codes.bin` (codici codec ICL `[1, T, 16]` estratti da `tokenizer12hz_encode.onnx`).

Endpoint di gestione delle voci clonate:
- `POST /api/tts/qwen/voices` (`multipart/form-data`: `file`, `name`, `language`, `referenceText`, `effect`) — crea, normalizza e pre-codifica una nuova voce.
- `PUT /api/tts/qwen/voices/{id}` (JSON: `name`, `language`, `referenceText`, `effect`) — aggiorna metadati.
- `DELETE /api/tts/qwen/voices/{id}` — elimina voce e cartella locale.
- `GET /api/tts/qwen/voices/{id}/audio` — anteprima `reference.wav`.
- `POST /api/tts/qwen/voices/{id}/encode` — pre-codifica/ricodifica `embedding.f32` e `codes.bin`.
- `POST /api/tts/qwen/voices/encode-all` — pre-codifica tutte le voci incomplete.
- `GET /api/tts/qwen/voices/{id}/export` — esporta un pacchetto `.zip` portatile (`profile.json`, `reference.wav`, `embedding.f32`, `codes.bin`) condivisibile tra PC e Android.
- `POST /api/tts/qwen/voices/import` (`multipart/form-data`: `file`) — importa un pacchetto `.zip` di voce clonata.

> Le voci clonate in `<Models:BasePath>/tts/qwen/voices/<id>/` sono **condivise** automaticamente tra **Qwen3-TTS** (pre-codifica ONNX) e **VoxCPM2** (PC: stesso `reference.wav` ricampionato e in cache a 16 kHz mono via `speaker_ref_b64`, nessuna trascrizione richiesta).

### 4.10 `POST /api/tts/qwen/download-base`

Scarica in background il modello Base di Qwen3-TTS (~5,5 GB, `Models:Tts:Qwen:ModelDir`) per il voice cloning e ricarica il motore TTS. La risposta è immediata: il progresso si legge nella console del server.

**Response 202 Accepted:**
```json
{ "started": true, "message": "Download avviato: i progressi sono nella console del server" }
```

### 4.11 `GET /api/llm/models` — `POST /api/llm/select`

Elenco dei `.gguf` in `Models:BasePath/llm` e cambio del modello di testo.

**Response 200 (GET):**
```json
{ "current": "llm/qwen2.5-0.5b-instruct-q4_k_m.gguf", "models": ["qwen2.5-0.5b-instruct-q4_k_m.gguf"], "basePath": "C:\\...\\models" }
```

**Request body (POST, JSON):** `{"fileName":"llm/<file>.gguf"}`
**Response 200 (POST):** `{"selected":"llm/<file>.gguf","loaded":true}` — la scelta viene salvata in `Models:Llm:FileName`.

### 4.12 `GET /api/activity`

Attività recente delle richieste. Query: `take` (default 50, massimo 100 voci memorizzate).

**Response 200:** `[{id, method, path, startedAt, completedAt, statusCode, error}]`

### 4.13 `GET /api/config`

Configurazione effettiva del server: le impostazioni salvate, i percorsi dei modelli, i default e l'hardware. Utile per la dashboard.

**Response 200:**
```json
{
  "settings": { "...": "stesse impostazioni di GET /api/settings" },
  "filePath": "C:\\Users\\<utente>\\AppData\\Local\\AiLocalVoiceServer\\settings.json",
  "models": { "Models:BasePath": "C:\\...\\models", "Models:Llm:FileName": "llm/....gguf" },
  "defaults": { "Defaults:TtsVoice": "default", "Defaults:TtsLanguage": "it" },
  "hardware": { "Hardware:Device": "auto", "Hardware:CudaDeviceId": "0" },
  "services": { "Services:llm:Startup": "auto", "Services:stt:Startup": "auto", "Services:tts:Startup": "auto" },
  "server": { "host": "127.0.0.1", "port": "17500" }
}
```
Le sezioni `models`, `defaults`, `hardware` e `services` sono dizionari con chiavi `Sezione:Chiave` appiattite.

### 4.14 `GET /api/info`

Info essenziali del servizio.

**Response 200:**
```json
{ "service": "AiLocalVoiceServer", "version": "1.3.0", "docs": "/openapi/v1.json", "health": "/health", "dashboard": "/" }
```

---

## Note di compatibilità

- **OpenAI SDK:** `base_url=http://localhost:17500/v1`, `api_key` arbitraria (auth disabilitata).
- **Voicebox client:** puntare a `http://localhost:17500`. Le origini ammesse dipendono da `Server:CorsOrigins`.
- **Modelli mancanti:** gli endpoint che dipendono dal modello rispondono `503` esplicito; gli altri restano operativi.
- **Formati audio:** input in qualsiasi formato supportato da NAudio (wav, mp3, …); output TTS sempre WAV 24 kHz/16 bit/mono.
- **Storico:** `chat_id` con TTL 2 minuti; la sessione è associata all'id ricevuto.
- **Modalità omni:** il client parla sempre con gli stessi endpoint; la sessione realtime è interna al server e non va aperta dal client.
- **OpenAPI:** schema su `/openapi/v1.json`.

## Esempi rapidi (curl)

```bash
# Health
curl http://localhost:17500/health

# Info del servizio
curl http://localhost:17500/api/info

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

# Scarica il modello Base di Qwen3-TTS (voice cloning) → 202
curl -X POST http://localhost:17500/api/tts/qwen/download-base

# Modalità omni (una sola sessione audio↔audio)
curl -X POST http://localhost:17500/v1/voice/chat \
  -F "file=@speech.wav" -F "chat_id=robot-1" -F "mode=omni"
```

---

## Endpoint aggiunti (Setup, Log, Profili prompt)

| Metodo | Endpoint | Descrizione |
|---|---|---|
| `GET` | `/api/status/live` | Telemetria realtime: stato `idle/busy`, richieste attive, RAM server/motori/sistema e GPU/VRAM |
| `POST` | `/api/service/shutdown` | Arresto pulito del server (usato dal launcher Windows con tray) |
| `POST` | `/api/tts/qwen/voices` | Crea una voce clonata locale (`multipart/form-data`) con pre-codifica `embedding.f32` + `codes.bin` |
| `PUT` | `/api/tts/qwen/voices/{id}` | Aggiorna nome, lingua, trascrizione ICL ed effetto di una voce clonata |
| `DELETE` | `/api/tts/qwen/voices/{id}` | Elimina una voce clonata locale e la relativa cartella |
| `GET` | `/api/tts/qwen/voices/{id}/audio` | Restituisce il `reference.wav` normalizzato (24 kHz mono) |
| `POST` | `/api/tts/qwen/voices/{id}/encode` | Pre-codifica/ricodifica una voce clonata (`embedding.f32` + `codes.bin`) |
| `POST` | `/api/tts/qwen/voices/encode-all` | Pre-codifica tutte le voci clonate incomplete |
| `GET` | `/api/models/status` | Verifica percorso modelli configurato/risolto, sottocartelle `llm/stt/tts`, conteggio GGUF e binari `llama.cpp` |
| `POST` | `/api/models/folder/init` | Crea le sottocartelle `llm/`, `stt/`, `tts/` dentro `Models:BasePath` |
| `GET` | `/api/environment/check` | Diagnostica ambiente completa (modelli, disco, GPU, cuDNN, ffmpeg, settings, motori, rete) |
| `GET` | `/api/models/catalog` | Catalogo modelli con stato installazione e download attivo |
| `GET` | `/api/models/downloads` | Avanzamento dei download modelli in corso o completati |
| `POST` | `/api/models/download/{id}` | Avvia il download di un modello in `Models:BasePath` (`202 Accepted`) |
| `POST` | `/api/models/download/{id}/cancel` | Annulla un download in corso |
| `GET` | `/api/logs?take=150&level=info` | Ultime righe di log server in memoria |
| `DELETE` | `/api/logs` | Svuota il buffer dei log server |
| `GET` | `/api/prompts` | Elenco profili prompt di sistema e `defaultId` |
| `POST` | `/api/prompts` | Crea un nuovo profilo prompt (`id`, `name`, `description`, `prompt`, `setAsDefault`) |
| `PUT` | `/api/prompts/{id}` | Modifica un profilo esistente |
| `PUT` | `/api/prompts/{id}/default` | Imposta il profilo predefinito (sincronizzato con `Defaults:SystemPrompt`) |
| `DELETE` | `/api/prompts/{id}` | Elimina un profilo (non è possibile eliminare l'ultimo rimasto) |

Selezione profilo in chiamata API:
- `POST /v1/chat/completions`: campo JSON opzionale `"system_prompt_id": "<id>"`
- `POST /v1/voice/chat`: campo form opzionale `system_prompt_id` (alias `prompt_id`)
