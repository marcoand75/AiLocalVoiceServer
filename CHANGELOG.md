# Changelog

Tutte le modifiche principali del progetto seguono **SemVer** (`MAJOR.MINOR.PATCH`).
Le note di rilascio complete bilingue si trovano in [`docs/RELEASE_NOTES/`](docs/RELEASE_NOTES/).

## [1.3.4] - 2026-12-31

### Migliorato
- **Dashboard PC — parità i18n 100% IT/EN (475 / 475 chiavi)**: localizzati tutti i 6 sottotab Impostazioni, le 3 card riepilogo live (`renderSettingsSummary()` con aggiornamento istantaneo al cambio lingua), la strip di compatibilità `Qwen3-TTS`/`VoxCPM2`, i pulsanti rapidi e la nota `VoxCPM2` (rimosso riferimento obsoleto a client Android).
- **Dashboard PC — UX e accessibilità**: rimosso fallback colore hardcoded su `.stab-count` (ora `var(--accent-soft)`), aggiunti anelli `:focus-visible`, `aria-live="polite"` su `#settingsMsg`/`#qvMsg` e **copia con 1 click** sui box comando API (`.copyable-cmd` + toast).

### Corretto
- **Thread-safety `VoxCPM2` (`VoxCpm2Engine.cs`)**: aggiunto `SemaphoreSlim(1, 1)` attorno a `EnsureHealthyAsync` e alle richieste `/tts` per serializzare l'accesso al sidecar single-slot (`-np 1`) ed evitare race condition o doppi riavvii sotto richieste concorrenti.
- **Override API `flow_steps` e `cfg_scale` (`TextToSpeechService.cs`, `OpenAiEndpoints.cs`)**: `POST /v1/audio/speech` applica ora realmente i parametri per-richiesta su `VoxCPM2` (mantenendo invariata l'interfaccia pubblica `ITextToSpeechService`).
- Rigenerato `site/assets/stats.js` per `v1.3.4`.

## [1.3.3] - 2026-12-31

### Aggiunto
- **`THIRD-PARTY-NOTICES.txt`** (incluso anche nel pacchetto ZIP di rilascio via `tools/release.ps1`) con licenze e URL verificati per tutte le librerie .NET, Android, strumenti nativi e modelli supportati.
- **Crediti autore, licenza e link visibili** (`marcoand75`, `MIT License`, `GitHub`, `Release`, `THIRD-PARTY-NOTICES.txt`) nel footer di tutte le pagine di `site/` (IT/EN), nella dashboard web PC (`wwwroot/index.html`) e nella schermata Impostazioni dell'app Android (`MainActivity.kt`).

### Migliorato
- **Sito del progetto (`site/`) completamente allineato** (bilingue IT/EN, `stats.js` rigenerato):
  - `site/index.html` e `site/assets/i18n.js`: inclusi `VoxCPM2 (48 kHz)`, voci clonate condivise, Impostazioni a 6 sottotab, tray launcher e Android 100% locale.
  - `site/device.html`: rimossi riferimenti obsoleti a `sherpa-onnx`/`Supertonic`/`Kokoro`; aggiunti `Qwen3-TTS Base INT4`, stato GPU reale (`Vulkan0` su Adreno 825) e benchmark **POCO F7**, **Redmi Note 9** e **OPPO `CPH2069`**.
  - `site/webpage.html`: aggiornato con `VoxCPM2`, libreria voci clonate condivise e Impostazioni a 6 sottotab.
  - `site/tech.html`: aggiornato diagramma Mermaid con `VoxCPM2 (48 kHz)` e sezione **Android 100% locale**.
  - `site/api.html`: documentati `response_format: "opus"`, `effect`, `flow_steps`, `cfg_scale` e voci `clone:<id>` / `design:*`.
  - `site/docs.html`: aggiunti link a `THIRD-PARTY-NOTICES.txt`, `LICENSE`, `SECURITY.md`, `CONTRIBUTING.md`, `CODE_OF_CONDUCT.md`.
- Aggiornati `README.md`, `README.en.md` e `docs/RELEASE.md` con sezioni complete di autore, licenza e attribuzioni.

### Corretto
- **Launcher desktop Windows (`scripts/launcher.ps1`, commit `44343a4`)**: icona tray PNG-in-ICO nitida, `EnumWindows` su finestre nascoste (mai `MainWindowHandle`), mutex + `EventWaitHandle` con attesa pulizia, `PostMessage(WM_CLOSE)` in uscita e **solo clic singolo** sulla tray (elimina aperture duplicate).

## [1.3.2] - 2026-12-29

### Aggiunto (Desktop PC)
- **Motore TTS `VoxCPM2` (48 kHz nativo)** (`VoxCpm2Engine.cs`, `ggml-org/VoxCPM2-GGUF`: `VoxCPM2-Q8_0.gguf` + `mmproj-VoxCPM2-BF16.gguf`):
  - Sidecar gestito `llama-server.exe` sotto Job Object (`ProcessGuard.Assign`) con healthcheck e auto-restart.
  - **5 preset Voice Design** (`design:radio_m`, `design:calda_f`, `design:narratore`, `design:brillante_f`, `design:neutro_m`) più descrizioni libere `(descrizione)`.
  - **Condivisione trasparente delle voci clonate** con `Qwen3-TTS` (`QwenVoiceStore` `reference.wav`, nessuna trascrizione necessaria e nessuna rigenerazione richiesta).
  - Chunker italiano (140–220 char), stitching con crossfade 15 ms, guardia anti-loop con retry su `seed`, post-fx audio e transcodifica **`response_format: "opus"`** (48 kHz via `ffmpeg`).
  - Nuove voci nel catalogo download (`voxcpm2-q8`, `voxcpm2-mmproj-bf16`).
- **Impostazioni PC riorganizzate in 6 sottotab** (`#settingsTabs`): `Riepilogo` (3 card live cliccabili + percorsi), `LLM · Chat`, `STT · Microfono`, `TTS · Voce`, `Voci clonate` (sempre accessibile con contatore live e strip compatibilità Qwen/VoxCPM2) e `Generale & Prompt`.

### Ottimizzato
- **Clonazione `VoxCPM2` zero-reload via HTTP `/tts` (`speaker_ref_b64`)** sul `llama-server` già attivo (con fallback automatico a `llama-tts.exe` solo se non supportato):
  - Elimina il secondo processo `llama-tts.exe` (~4,9 GB RAM duplicata) e il ricaricamento da disco ad ogni chunk.
  - Cache in memoria `16 kHz mono` (max 30 s) → base64 invalidata su dimensione/timestamp del file.
  - Benchmark CPU strict (`clone:sfera-ebbasta`, 48 kHz): da **93,26 s** (+ ~4,9 GB CLI) a **47,60 s** (`llama_tts_spawned=False`, ~**2× più veloce**, **~5,7 GB picco RAM in meno**).
- **Riduzione KV cache sui sidecar audio** (`-c 4096 -np 1` su `VoxCPM2` e `LFM3-Audio STT`): RAM sidecar `VoxCPM2` da `5.864 MB WS / 5.989 MB Priv` a `3.752 MB WS` all'avvio (`5.065 MB WS` post-sintesi).
- **Fast-path `Qwen3-TTS`**: evita copia e ricampionamento di `reference.wav` quando `embedding.f32`, `codes.bin` e `refText` sono già presenti.
- **Timeout interni estesi** per sintesi lunghe su GPU/CPU: `VoxCPM2` HTTP/CLI **20 min** (startup **5 min**, transcodifica Opus **2 min**), `LFM3-Audio` CLI **20 min**, `VoiceEffects` **3 min**, `OmniRealtimeService` **10 min**.

### Modificato (Android — 100% locale)
- Rimossi completamente inoltro/failover remoto `VoxCPM2` (`voxRemoteUrl`, `voxFallback`, `tryRemoteVoxCpm2`) e opzioni dei motori non inclusi nell'APK (`Supertonic`, `Kokoro`, `Parakeet / sherpa-onnx`) da UI, API e dashboard integrata (`EngineSettings.kt`, `ApiServer.kt`, `MainActivity.kt`, `MobileScreens.kt`, `PlaygroundChatScreen.kt`, `DashboardPage.kt`).
- Aggiunto `EngineSettings.sanitize()` in `SettingsStore.kt` e `POST/PUT /api/settings` per migrare automaticamente impostazioni legacy salvate verso motori locali validi (`LFM3-Omni` / `Qwen3-TTS Base INT4`).
- Aggiunti benchmark reali **OPPO `CPH2069`** (`3.6 GB` RAM, standalone `Qwen3-TTS`) in `docs/ANDROID.md`.

### Corretto
- Fix typo `state.qwenVoices?.cloned` → `state.qwenVoicesData?.cloned` in `syncVoxVoiceOptions()` e visibilità permanente della libreria voci clonate condivise.
- Fix etichetta `/health` per `VoxCPM2 (48 kHz)`.
- Fix launcher Windows system tray (`run-ailocal.bat`, `scripts/launcher.ps1`): `-STA` senza `/b`, auto-attach a server già attivo e wakeup via `EventWaitHandle`.

## [1.3.1] - 2026-12-28

### Aggiunto
- **Qwen3-TTS Base INT4 reale on-device su Android** (`QwenTtsEngine.kt`, `QwenEmbeddings.kt`, `QwenTokenizer.kt`, `onnxruntime-android:1.32.0`):
  - Pipeline completa `talker_prefill.onnx` + `talker_decode.onnx` + 15-group `code_predictor.onnx` + `vocoder.onnx` con supporto ICL completo (`embedding.f32` + `codes.bin` + `referenceText`).
  - **9 voci base preset integrate nell'APK** (`assets/qwen_presets/*.f32`, 36 KB totali): `ryan`, `serena`, `vivian`, `aiden`, `eric` (`sichuan_dialect`), `dylan` (`beijing_dialect`), `uncle_fu`, `ono_anna`, `sohee` — estratte da `elbruno/Qwen3-TTS-12Hz-0.6B-CustomVoice-ONNX`.
  - **Effetti audio e velocità in puro Kotlin** (`VoiceEffects.kt`, senza `ffmpeg`): `none`, `deep`, `radio`, `robotic`, `echo` + time-stretch `speed` (`0.5–2.0`) con preservazione pitch.
- **Export / Import portatile `.zip` voci clonate PC ↔ Android**:
  - PC: `GET /api/tts/qwen/voices/{id}/export` e `POST /api/tts/qwen/voices/import` + pulsanti **Esporta ZIP** / **Importa ZIP** nella dashboard.
  - Android: `QwenVoiceStore.exportZip()` / `importZip()` + pulsanti **Importa ZIP** ed **Esporta ZIP** (SAF) nella scheda **Voci**.
- **Allineamento completo App Android a `v1.3.x` e parità API PC ↔ Android**:
  - Nuovi moduli: `PromptStore.kt`, `LiveStatus.kt`, `EnvironmentChecker.kt`, `QwenVoiceStore.kt`, `MobileScreens.kt`.
  - Parità completa endpoint REST (`/health`, `/api/services`, `/api/defaults`, `/api/models/status`, `/api/activity`, `/api/logs`, `/api/tts/info`, `/api/prompts*`, `/api/tts/qwen/voices*`, `/profiles`, `/v1/models`, `/v1/chat/completions` SSE, `/v1/audio/speech`, `/v1/audio/transcriptions`, `/v1/audio/translations`).
  - Nuovo **Playground mobile** (`PlaygroundChatScreen.kt`) al posto della vecchia `ChatScreen`: barra riepilogo compatta espandibile (modalità `Chat LLM` / `Solo Voce TTS`, `Auto-voce`, prompt, lingua, motore TTS, modalità Qwen, voce, effetto, velocità), bolle con metadati, Copia, Ascolta/Stop per messaggio e **Push-To-Talk potenziato (`PttRecorder`)** con timer live, barra livello audio RMS, stop manuale e annulla.
- **Benchmark reali POCO F7 vs Redmi Note 9** e stato accelerazione GPU documentati in `docs/ANDROID.md` (IT + EN).

### Ottimizzato
- **KV-cache nativa zero-copy off-heap su Android** (`QwenTtsEngine.kt`): elimina ~85 MB/frame di copia su heap Java (`tensorToFloatArray`) sia in `talker_decode.onnx` sia in `code_predictor.onnx`, più memory-mapping `READ_ONLY` di `text_embedding.npy` (1,24 GB).
  - Su POCO F7 (`SM8735`): velocità decode da `600 → 1,790 ms/f` (crash OOM ~115f) a **`148 → 156 ms/f` piatti su 249 frame** (`19.92 s` audio in `54.54 s`, zero crash).
  - Velocità comparativa stessa frase (`26 token`): POCO F7 `13.84 s` (`ryan`) / `18.51 s` (`clone:sfera-ebbasta`) vs Redmi Note 9 `66.35 s` (`ryan`) / `100.77 s` (`clone:sfera-ebbasta`).

### Corretto
- **OutOfMemoryError su Android** durante la sintesi Qwen3-TTS di frasi lunghe (`55 MB` alloc in `tensorToFloatArray`).
- **Modalità standalone low-RAM su Android** (`MainActivity.kt`): il server HTTP API si avvia sempre anche con `autoStart: false`, permettendo di eseguire Qwen3-TTS INT4 su telefoni da ≤ 4 GB RAM (es. Redmi Note 9) senza tenere in RAM anche `LFM3-Omni`.
- `/api/tts/info` riporta correttamente `"provider": "ONNX (CPU)"` per Qwen3-TTS (invece della stringa Vulkan di Llama).
- Aggiornati messaggi residui in `EnvironmentChecker.kt` e `EngineSettings.kt`; aggiunto `Player.stop()` e callback fine riproduzione.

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
