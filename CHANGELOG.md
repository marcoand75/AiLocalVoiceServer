# Changelog

Tutte le modifiche principali del progetto seguono **SemVer** (`MAJOR.MINOR.PATCH`).
Le note di rilascio complete bilingue si trovano in [`docs/RELEASE_NOTES/`](docs/RELEASE_NOTES/).

## [1.2.0] - 2026-12-28

### Aggiunto
- **Setup guidato** (scheda `Setup` nella dashboard):
  - **Controllo ambiente** (`GET /api/environment/check`) con verifica cartella modelli, spazio disco, `llama.cpp`, GPU CUDA, cuDNN 9, `ffmpeg`, file impostazioni, stato motori e rete.
  - **Download modelli** (`GET /api/models/catalog`, `POST /api/models/download/{id}`, `POST /api/models/download/{id}/cancel`, `POST /api/models/folder/init`) direttamente in `Models:BasePath`, con barra di avanzamento e auto-estrazione `.tar.bz2`.
- **Profili di prompt di sistema multipli** (`IPromptStore`, `prompts.json`):
  - API CRUD `/api/prompts` (`GET`, `POST`, `PUT /{id}`, `PUT /{id}/default`, `DELETE /{id}`).
  - Selezione per chiamata API via `system_prompt_id` su `/v1/chat/completions` e `system_prompt_id` / `prompt_id` su `/v1/voice/chat`.
  - Gestore visivo in Impostazioni e selettore rapido in Playground → Chat.
- **Console a 2 schede**: `Attività API` (con filtro **Nascondi polling**) e `Log server` (`GET/DELETE /api/logs`).
- **Stato percorsi live**: `GET /api/models/status` con badge per `llm`, `stt`, `tts`, `llama-server`, `llama-tts`.
- **Script di avvio locale**: `start-local.bat`, `start-local.ps1` e `START.bat` nel pacchetto di rilascio.

### Migliorato
- Risoluzione flessibile di `Models:BasePath` su qualsiasi disco (supporto virgolette e auto-rilevamento sottocartella `models/`).
- Scansione ricorsiva di `llm/` con esclusione automatica di `mmproj-*.gguf`.
- Impostazioni riorganizzate: tile visivi anche per LLM, **Opzioni avanzate** richiudibili, barra di salvataggio sticky, protezione da sovrascrittura del polling.
- Probe CUDA ottimizzato con singola chiamata `nvidia-smi -i <CudaDeviceId>` e timeout.
- `/health` e `/api/services` coerenti con i motori realmente attivi.
- Pulizia repository da file temporanei, vecchie build di test e archivi duplicati.

### Corretto
- TTS senza modello caricato restituisce `503` invece di usare silenziosamente Windows SAPI.
- Preservati `Lfm3.MaxChars` e `Lfm3.GapMs` nei salvataggi parziali `PUT /api/settings`.
- Invalidata cache `_qwenReferencesDir` / `_voiceBoxDir` in `StopAsync`.
- Completati i confronti in `EngineSettingsComparer` per il reload automatico dei motori.
- Streaming SSE reale su `/v1/chat/completions` (`stream: true`).
- Corretto calcolo RMS in `VadSplitAsync`, leak NAudio, durata WAV reale e parsing `InvariantCulture`.
- Android: corretta durata WAV (`durationMs`) in `/v1/voice/chat` e `/generate`.

## [1.1.0] - 2026-12-01

### Aggiunto
- Scoperta in rete **mDNS/DNS-SD** (`_ailocalvoice._tcp`) su desktop e Android.
- Banner colorato di avvio con link dashboard, API OpenAI, `health` e `info`.
- Rimozione del launcher Windows separato (avvio diretto da console).
- Risoluzione `llamacpp` più robusta contro cartelle vuote placeholder.

## [1.0.0]

- Prima release pubblica: server multimodale .NET (LLM, STT, TTS), API OpenAI-compatible e Voicebox-compatible, dashboard web e app Android.
