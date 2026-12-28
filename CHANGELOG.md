# Changelog

Tutte le modifiche principali del progetto seguono **SemVer** (`MAJOR.MINOR.PATCH`).
Le note di rilascio complete bilingue si trovano in [`docs/RELEASE_NOTES/`](docs/RELEASE_NOTES/).

## [1.3.0] - 2026-12-28

### Aggiunto
- **Gestione autonoma voci clonate Qwen3-TTS** (`QwenVoiceStore`, `VoiceEffects`, nessuna dipendenza da VoiceBox esterno):
  - Archivio locale in `<Models:BasePath>/tts/qwen/voices/<id>/` con `profile.json`, `reference.wav` normalizzato (mono 24 kHz 16-bit PCM, rimozione silenzi, max 20 s), `embedding.f32` (ECAPA-TDNN `dim=1024`) e **`codes.bin`** (`[1, T, 16]` codici ICL estratti da `tokenizer12hz_encode.onnx`).
  - Pre-codifica completa offline/online e sintesi rapida via `SynthesizeWithEmbeddingAsync(..., refText, refAudioCodes, ...)` senza ricodifica per richiesta.
  - Endpoint REST completi: `POST /api/tts/qwen/voices`, `PUT /api/tts/qwen/voices/{id}`, `DELETE /api/tts/qwen/voices/{id}`, `GET /api/tts/qwen/voices/{id}/audio`, `POST /api/tts/qwen/voices/{id}/encode`, `POST /api/tts/qwen/voices/encode-all`.
  - Pannello integrato nella dashboard (**Impostazioni → Qwen3-TTS**) con elenco, anteprima audio, creazione, modifica, eliminazione, ricodifica e badge stato ICL.
  - Effetti audio locali (`none`, `deep`, `radio`, `robotic`, `echo`) via `ffmpeg` (`VoiceEffects.cs`, rimosso `VoiceBoxEffects.cs`).
- **Monitoraggio realtime in Panoramica** (`LiveTelemetryService`, `GET /api/status/live`):
  - Stato live (`idle` / `busy`), richieste in corso con durata, motori attivi, RAM server + processi figli (`llama-server`/`llama-tts`), RAM sistema e GPU/VRAM per processo (con toggle *Live / In pausa*).
- **Launcher desktop Windows con system tray** (`launch-ailocal.vbs`, `run-ailocal.bat`, `scripts/launcher.ps1`, `assets/ailocal.ico`):
  - Finestra Edge in modalità app dedicata, icona nella tray con menu contestuale (*Apri*, *Riduci nella tray*, *Apri cartella log*, *Ferma server ed esci*), impostazioni `UiSettings` (`trayEnabled`, `minimizeToTray`, `closeToTray`, `confirmClose`) e arresto pulito via `POST /api/service/shutdown`.

### Migliorato
- **Modalità CPU stretta** (0 MB VRAM garantiti): impostazione `CUDA_VISIBLE_DEVICES=-1` sul processo server, `--device none` e `--no-mmproj-offload` sui processi `llama-server.exe`, isolamento esplicito su `llama-tts.exe` e su tutte le pipeline ONNX di Qwen3-TTS (`TtsPipeline`, `VoiceClonePipeline`, vocoder).
- **Selettore voci Qwen3-TTS dinamico**: `GetQwenVoices()` espone sempre sia i 9 preset sia le voci clonate locali; `#sQwenSpeaker` si filtra istantaneamente al cambio di modalità (`presets` / `clone` / `both`), mentre `/api/tts/info` (Playground) espone solo le voci realmente utilizzabili dal modello carico.
- Warning esplicito quando viene richiesta la variante `0.6b_int4` ma `QwenTTS-Base-int4` manca di `embeddings/` o `tokenizer/`.

### Corretto
- **LFM3-Omni TTS `speed` 400→503**: omesso il parametro non supportato `speed` verso `llama-server /tts`, restituito `400` reale (non mascherato da `503`), corretto `GetInfo().Loaded` per Omni e auto-avvio `llm` su `POST /api/services/tts|stt/start`.
- Risolto case-folding su Windows NTFS in `QwenVoiceStore.Get()` per preservare l'ID canonico della cartella voce.
- Rimossi riferimenti residui a `VoiceBoxDir` nella UI e in `EnvironmentCheckService` (proprietà mantenuta ignorata in `AppSettings` per retrocompatibilità dei file `settings.json`).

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
