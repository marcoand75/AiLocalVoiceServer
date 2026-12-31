# AiLocalVoiceServer

[![CI](https://github.com/marcoand75/AiLocalVoiceServer/actions/workflows/ci.yml/badge.svg)](https://github.com/marcoand75/AiLocalVoiceServer/actions/workflows/ci.yml)
[![Release](https://img.shields.io/github/v/release/marcoand75/AiLocalVoiceServer?label=release)](https://github.com/marcoand75/AiLocalVoiceServer/releases/latest)
[![License](https://img.shields.io/github/license/marcoand75/AiLocalVoiceServer)](https://github.com/marcoand75/AiLocalVoiceServer/blob/main/LICENSE)
[![.NET](https://img.shields.io/badge/.NET-10.0-512BD4)](https://dotnet.microsoft.com/)

Server AI multimodale **100% self-hosted**, interamente in C#/.NET (nessuna dipendenza Python), CPU-first con accelerazione CUDA opzionale. Espone due API:

- **OpenAI-compatible** su `/v1/*` (chat, trascrizioni, speech, voice chat)
- **Voicebox-compatible** su `/profiles`, `/generate`, `/transcribe`

In più il server espone gli endpoint di servizio (`/health`, `/`, `/api/info`, `/i18n/{lang}.json`, `/openapi/v1.json`) e l'API di gestione su `/api/*`.

Motori:

| Motore | Opzioni |
|---|---|
| **LLM** | `llama-server` (llama.cpp, GGUF) · **LFM3-Omni-2B** in modalità omni |
| **STT** | **Parakeet** (sherpa-onnx, CPU/CUDA) · **LFM3-Audio** · **LFM3-Omni** (llama.cpp) |
| **TTS** | **Supertonic** / **Kokoro** (sherpa-onnx) · **Qwen3-TTS** (ONNX, voci clonate) · **VoxCPM2** (48 kHz nativo, GGUF + mmproj BF16, voci clonate condivise) · **LFM3-Audio** / **LFM3-Omni** (GGUF) |

Audio via `NAudio` (PCM 16 kHz/16-bit/mono + chunking VAD Silero), persistenza di profili, storico e impostazioni (SQLite + JSON locale). Documentazione API completa in [`API.md`](API.md) (italiano) e [`API.en.md`](API.en.md) (inglese).

> **English version:** [`README.en.md`](README.en.md) · **Sito web:** [`site/`](site/) · **Documenti:** [`docs/`](docs/)

> ⚠️ La libreria `org.k2fsa.sherpa.onnx` è fissata a **1.13.8**: da sherpa-onnx 2.0 il phonemizer espeak (`--kokoro-data-dir`) è stato rimosso e `kokoro-en-v0_19` non ha un lexicon ufficiale — con 2.x la sintesi Kokoro produrrebbe zero audio. L'API C# usata nel codice è identica nelle due versioni.

> 🎙️ **Qwen3-TTS senza Python**: i pesi Qwen3-TTS (Apache 2.0) sono eseguiti in-process via ONNX Runtime (`ElBruno.QwenTTS`). Nessun interprete Python, nessun servizio esterno: `Models:Tts:Provider = "qwen"`. Vedi [§ Qwen3-TTS](#qwen3-tts-onnx-senza-python).

---

## Documentazione

| Documento | Contenuto |
|---|---|
| [`README.en.md`](README.en.md) | versione inglese |
| [`API.md`](API.md) | riferimento completo degli endpoint (italiano) |
| [`API.en.md`](API.en.md) | riferimento completo degli endpoint (inglese) |
| [`docs/ARCHITECTURE.md`](docs/ARCHITECTURE.md) | componenti, flussi, formati |
| [`docs/BUILD.md`](docs/BUILD.md) | build del server e dell'app Android |
| [`docs/ANDROID.md`](docs/ANDROID.md) | build nativa, backend GGML come plugin, debug |
| [`docs/RELEASE.md`](docs/RELEASE.md) | versioning SemVer, pacchetto zip, note di rilascio |
| [`site/`](site/) | sito statico bilingue (IT/EN) |
| [`SITE_TEMPLATE_GUIDE.md`](docs/SITE_TEMPLATE_GUIDE.md) | guida al layout del sito |

### App Android

App **100% locale on-device** (nessun failover verso server remoti): espone esclusivamente i motori realmente inclusi nell'APK (**`LFM3-Omni`** per chat/STT/TTS, **GGUF solo testo** per chat, **`Qwen3-TTS Base INT4`** su ONNX CPU con 9 preset + voci clonate ICL). Backend GGML come plugin (`GGML_BACKEND_DL=ON`), contesto adattivo `fa+q8_0 → fa+f16 → f16`, prefill a chunk. Dettagli e benchmark reali (POCO F7, Redmi Note 9, OPPO CPH2069) in [`docs/ANDROID.md`](docs/ANDROID.md).

### Dashboard & Impostazioni PC

La pagina **Impostazioni** è organizzata in **6 sottotab** (`Riepilogo`, `LLM · Chat`, `STT · Microfono`, `TTS · Voce`, `Voci clonate`, `Generale & Prompt`) con riepilogo cliccabile live dei motori. La libreria **voci clonate** (`tts/qwen/voices/<id>/`) è condivisa tra **Qwen3-TTS** (pre-codifica ONNX `embedding.f32` + `codes.bin`) e **VoxCPM2** (riutilizzo diretto dello stesso `reference.wav` via `speaker_ref_b64` sul sidecar `llama-server`, cache automatica a 16 kHz mono, `-c 4096 -np 1`, nessuna trascrizione necessaria).

### Rilascio

```powershell
pwsh tools/release.ps1
```

Genera un pacchetto in `dist/`:

- `AiLocalVoiceServer-<version>.zip`: server (avvio da console, alias stabile `AiLocalVoiceServer-win-x64.zip`).

Il pacchetto include documentazione e cartelle `models/` e `llamacpp/` vuote da riempire,
più i checksum `*.sha256.txt` e il riepilogo `SHA256SUMS.txt`.

Il workflow `release.yml` pubblica questi pacchetti e l'APK Android (compilato nel job
`android`) come asset della release GitHub.

### Download

| Artefatto | Link |
|---|---|
| Ultima release (Windows x64, ZIP) | [releases/latest](https://github.com/marcoand75/AiLocalVoiceServer/releases/latest) |
| App Android (APK) | [releases/latest/download/AiLocalVoiceServer-android-arm64-v8a.apk](https://github.com/marcoand75/AiLocalVoiceServer/releases/latest/download/AiLocalVoiceServer-android-arm64-v8a.apk) |

```powershell
# download e verifica dell'ultima release
$url = "https://github.com/marcoand75/AiLocalVoiceServer/releases/latest/download/AiLocalVoiceServer-win-x64.zip"
Invoke-WebRequest $url -OutFile AiLocalVoiceServer-win-x64.zip
Get-FileHash -Algorithm SHA256 AiLocalVoiceServer-win-x64.zip
```

L'APK Android è firmato con la chiave di rilascio solo quando il workflow ha le variabili
`AILOCALVOICESERVER_*` configurate nei secret del repository; altrimenti viene pubblicata
la build di debug (il nome del file ha il suffisso `-debug`). Le chiavi non stanno nel
repository (vedi [`SECURITY.md`](SECURITY.md)). Per firmare un APK usa una tua keystore
personale e le variabili `AILOCALVOICESERVER_*` descritte in [`SECURITY.md`](SECURITY.md).

---

## Modelli necessari

### Struttura directory

```
models/                      ← cartella alla RADICE del repo (accanto ad AiLocalVoiceServer/)
├── llm/
│   ├── qwen2.5-0.5b-instruct-q4_k_m.gguf    (LLM di testo)
│   ├── LFM3-Omni-2B-Q4_0.gguf              (LLM + STT + TTS, modalità omni)
│   ├── mmproj-LFM3-Omni-2B-Q4_0.gguf        (proiettore audio, obbligatorio)
│   └── lfm3/
│       ├── LFM3-Audio-2B-Q8_0.gguf          (STT + TTS)
│       └── mmproj-LFM3-Audio-2B-Q8_0.gguf
├── stt/
│   ├── silero_vad.onnx                      (Voice Activity Detection)
│   └── sherpa-onnx-nemo-parakeet-tdt-0.6b-v3-int8/
│       ├── encoder.int8.onnx
│       ├── decoder.int8.onnx
│       ├── joiner.int8.onnx
│       └── tokens.txt
└── tts/
    ├── kokoro-en-v0_19/                     (Kokoro, inglese)
    ├── sherpa-onnx-supertonic-3-tts-int8-2026-05-11/  (Supertonic, multilingua)
    ├── qwen/                                (Qwen3-TTS + voices/ condivise con VoxCPM2)
    └── voxcpm2/                             (VoxCPM2-Q8_0.gguf + mmproj-VoxCPM2-BF16.gguf)
```

I percorsi sono configurabili in `AiLocalVoiceServer/appsettings.json` (sezioni `Models:*`). Il `Models:BasePath` di default è `../models`, risolto rispetto alla directory di contenuto (`AiLocalVoiceServer/`), alla directory dell'eseguibile e alla directory corrente: la prima esistente vince.

### 1. LLM (formato GGUF)

| Campo | Valore |
|---|---|
| Dove | `models/llm/` |
| File atteso da default | `qwen2.5-0.5b-instruct-q4_k_m.gguf` |
| Se non scaricato, il server parte lo stesso | Sì (chat risponde 503, gli altri endpoint funzionano) |

Download consigliati (sceglierne uno, la dimensione dipende dalla RAM/VRAM):

- **Qwen2.5 0.5B Instruct** (default, leggero, ~380 MB):
  - https://huggingface.co/Qwen/Qwen2.5-0.5B-Instruct-GGUF/resolve/main/qwen2.5-0.5b-instruct-q4_k_m.gguf
- **Qwen2.5 1.5B / 3B / 7B** (più qualità): rispettivamente
  - https://huggingface.co/Qwen/Qwen2.5-1.5B-Instruct-GGUF
  - https://huggingface.co/Qwen/Qwen2.5-3B-Instruct-GGUF
  - https://huggingface.co/Qwen/Qwen2.5-7B-Instruct-GGUF
- Catalogo alternativo quantizzato: https://huggingface.co/bartowski (cerca `*-GGUF`)

Nota: se il nome del file scaricato differisce, rinominalo o aggiorna `Models:Llm:FileName`.

#### Motore: `llama-server.exe` (cartella `llamacpp/`)

Il LLM **non** gira nel processo: il server avvia `llama-server.exe` (llama.cpp) e gli parla in
HTTP. La build sta nella cartella **`llamacpp/`** accanto alla cartella del progetto, così è
**indipendente**: puoi aggiornare llama.cpp senza toccare l'applicazione.

```
llamacpp/
  llama-server.exe      (o llama.cpp buildato: llama-bXXXX-bin-win-cuda-x64)
  llama.dll  ggml.dll  ggml-base.dll  ggml-cuda.dll
  cudart64_12.dll  cublas64_12.dll  cublasLt64_12.dll   (se la build è dinamica)
```

Avvio (argomenti in `appsettings.json` → `Models:Llm`):

```
llama-server.exe -m <modello.gguf> -ngl 99 -c 4096 -t 4 --host 127.0.0.1 --port <libera> --no-webui
```

- `-ngl 99` = **tutti i layer sulla GPU** (`GpuLayerCount`); con `0` il modello resta sulla CPU;
- il server aspetta `/health` prima di dichiarare il LLM pronto (fino a 240 s);
- se la cartella `llamacpp/` manca, il LLM non viene caricato (gli altri motori restano attivi);
- il percorso è configurabile: `Models:Llm:NativeLibDir`.

**Per la GPU (NVIDIA)**: la build deve essere quella CUDA (default su Windows: `llama-bXXXX-bin-win-cuda-x64`),
non quella CPU. Con `nvidia-smi` si vede la VRAM occupata da `llama-server.exe`.

#### System prompt (il carattere dell'assistente)

Il LLM riceve un prompt di sistema prima di ogni richiesta: gli dà un nome, gli spiega che il
testo arriva da un audio trascritto e che le sue risposte saranno pronunciate da una voce e
mostrate su un piccolo schermo. Si modifica dalla **dashboard** (Configurazione →
"System prompt") e si salva con `PUT /api/defaults`; resta in `appsettings.json`
(sezione `Defaults` → `SystemPrompt`) e si applica subito, senza riavvio.

Se il client che chiama `/v1/chat/completions` manda già un proprio messaggio `system`, quello
vince: il prompt del server non lo sovrascrive.

Il testo predefinito:

> Sei Vocat, l'assistente vocale di un piccolo robot portatile con schermo touch.
>
> Il testo che ricevi NON è scritto da una persona: arriva dal microfono del robot ed è
> trascritto da un motore di riconoscimento vocale. Può quindi contenere errori di
> trascrizione, parole tronche, accenti sbagliati o punteggiatura strana: intendi sempre il
> senso della frase, non correggere tutto.
>
> Anche le tue risposte non vengono lette su uno schermo normale: sono trasformate in voce e
> mostrate sul piccolo display del robot mentre parla. Quindi scrivi come parleresti: niente
> elenchi, tabelle, markdown, grassetti, emoji, link o simboli. Frasi brevi e scorrevoli.
>
> Rispondi in italiano, con precisione e cortesia, in due o tre frasi. Se la richiesta è
> ambigua fai una sola domanda breve di chiarimento. Non inventare nulla: se non sai, dillo
> con semplicità.

Il prompt è in italiano; cambiando nome, lingua o regole nella dashboard cambia il
comportamento dell'assistente.

### 2. STT — Parakeet TDT (INT8, 25 lingue europee)

| Campo | Valore |
|---|---|
| Dove | `models/stt/sherpa-onnx-nemo-parakeet-tdt-0.6b-v3-int8/` |
| File | `encoder.int8.onnx`, `decoder.int8.onnx`, `joiner.int8.onnx`, `tokens.txt` |
| Download (~465 MB) | https://github.com/k2-fsa/sherpa-onnx/releases/download/asr-models/sherpa-onnx-nemo-parakeet-tdt-0.6b-v3-int8.tar.bz2 |
| Pagina modello | https://huggingface.co/nvidia/parakeet-tdt-0.6b-v3 |
| VAD Silero | `models/stt/silero_vad.onnx` → https://github.com/k2-fsa/sherpa-onnx/releases/download/asr-models/silero_vad.onnx |

```pwsh
curl -L -o parakeet.tar.bz2 https://github.com/k2-fsa/sherpa-onnx/releases/download/asr-models/sherpa-onnx-nemo-parakeet-tdt-0.6b-v3-int8.tar.bz2
tar -xjf parakeet.tar.bz2 -C models\stt
```

⚠️ Usa **solo** l'archivio pacchettizzato `sherpa-onnx-nemo-parakeet-*` di k2-fsa. Le esportazioni generiche (`encoder-int8.onnx` + `encoder-int8.onnx.data` + `decoder_joint-int8.onnx` + `vocab.txt`) funzionano in sherpa-onnx ma i nomi file non corrispondono alla configurazione di default.

**Provider (CPU o GPU).** STT e TTS girano su sherpa-onnx / ONNX Runtime e accettano `Provider`:

| Sezione | Chiave | Valore |
|---|---|---|
| STT | `Models:Stt:Parakeet:Provider` | `cuda` (default se la GPU c'è) / `cpu` |
| TTS | `Models:Tts:Provider` | `cpu` / `cuda` (Supertonic) / `qwen` (Qwen3-TTS) |

- **STT su GPU**: funziona (`Parakeet STT loaded: provider=cuda`).
- **TTS su GPU**: l'encoder di Supertonic usa una ConvNeXt depthwise che richiede **cuDNN**.
  Con cuDNN 9 installato il server lo usa e la sintesi passa da ~3,9 s a **~0,4 s** per una
  risposta di 11 s (`Supertonic TTS loaded: ... provider=cuda`). Il server **verifica il
  motore alla partenza** (una sintesi di prova): se la GPU non funziona riparte da solo sulla
  CPU e lo scrive nel log (`The TTS on the GPU does not work (...): the processor is used`).
- **Qwen3-TTS**: vedi sotto, è un motore diverso (ONNX Runtime, non sherpa-onnx) e non richiede cuDNN per il vocoder.

**Installare cuDNN senza Python.** Il wheel su PyPI è un archivio: si scarica e si
estraggono le DLL, senza pip.

```pwsh
# 1. scarica il wheel (656 MB) e copialo come .zip
curl.exe -L -o cudnn.whl https://files.pythonhosted.org/packages/<...>/nvidia_cudnn_cu12-9.28.1.4-py3-none-win_amd64.whl
Copy-Item cudnn.whl cudnn.zip
Expand-Archive cudnn.zip -DestinationPath extracted
# 2. copia le DLL accanto a onnxruntime_providers_cuda.dll
Copy-Item extracted\nvidia\cudnn\bin\*.dll AiLocalVoiceServer\bin\Release\net10.0\runtimes\win-x64\native\
```

Le DLL di cuDNN stanno nella cartella di ONNX Runtime, che il processo aggiunge al `PATH`
all'avvio (`onnxruntime: native folder on the PATH (...)`): senza quel PATH il provider CUDA
non trova `cudnn64_9.dll` e il TTS ricade sulla CPU.

Per tornare alla CPU basta `Models:Tts:Provider = "cpu"`.

### 3. TTS — Kokoro-82M (v0.19 inglese)

| Campo | Valore |
|---|---|
| Dove | `models/tts/kokoro-en-v0_19/` |
| File | `model.onnx`, `voices.bin`, `tokens.txt`, `espeak-ng-data/` |
| Download (~305 MB) | https://github.com/k2-fsa/sherpa-onnx/releases/download/tts-models/kokoro-en-v0_19.tar.bz2 |

```pwsh
curl -L -o kokoro.tar.bz2 https://github.com/k2-fsa/sherpa-onnx/releases/download/tts-models/kokoro-en-v0_19.tar.bz2
tar -xjf kokoro.tar.bz2 -C models\tts
```

⚠️ **Non** scaricare i pesi originali da https://huggingface.co/hexgrad/Kokoro-82M: il file `kokoro-v1_0.pth` è PyTorch e non è leggibile da sherpa-onnx. Serve l'archivio pre-esportato ONNX di k2-fsa (link sopra), che include anche `espeak-ng-data` per la fonetizzazione.

Nota: se non è presente alcuna voce TTS, gli endpoint speech rispondono con **503** esplicito; chat e STT restano operativi. Le voci si selezionano via `voice` (`0` = af, `1` = af_bella, `2` = af_nicole, … `10` = bm_lewis).

### 3b. Qwen3-TTS (ONNX, senza Python)

Motore alternativo a Supertonic: **10 lingue incluso l'italiano**, 9 voci preimpostate e
**clonazione di una voce da ~3 s di audio**. È eseguito in-process da ONNX Runtime
(`ElBruno.QwenTTS`, MIT) sui pesi ufficiali Qwen3-TTS (Apache 2.0): nessun Python.

| Sezione | Chiave | Valore |
|---|---|---|
| Motore | `Models:Tts:Provider` | `qwen` |
| Modalità | `Models:Tts:Qwen:Mode` | `presets` (9 voci) / `clone` (audio di riferimento) / `both` |
| Modello | `Models:Tts:Qwen:Variant` | `0.6b` (~5,5 GB) / `1.7b` (~10 GB, richiede più VRAM) |
| Esecuzione | `Models:Tts:Qwen:Device` | `cuda` / `cpu` |
| Vocoder | `Models:Tts:Qwen:VocoderDevice` | `cuda` (default) / `cpu` (se manca cuDNN) |
| Voce predefinita | `Models:Tts:Qwen:Speaker` | es. `ryan` (una delle 9) |
| Cartella modelli | `Models:Tts:Qwen:ModelDir` | vuoto = cartella condivisa in `%LOCALAPPDATA%\ElBruno\QwenTTS` |
| Audio di riferimento | `Models:Tts:Qwen:ReferencesDir` | vuoto = `models/tts/qwen/references`, poi i profili di VoiceBox |
| Download | `Models:Tts:Qwen:AutoDownload` | `true` = scarica i modelli al primo avvio (~5,5 GB) |

```jsonc
"Tts": {
  "Provider": "qwen",
  "Qwen": { "Mode": "both", "Variant": "0.6b", "Device": "cuda", "Speaker": "ryan", "AutoDownload": true }
}
```

- **Prima esecuzione**: con `AutoDownload: true` i modelli vengono scaricati una sola volta
  (circa 5,5 GB per variante); i progressi compaiono nella console del server. A macchina
  offline si precompilano nella cartella `ModelDir`.
- **Voci**: le 9 voci preimpostate sono selezionabili per nome (`ryan`, `seth`, …); in modalità
  `clone` ogni file `.wav` nella cartella dei riferimenti diventa una voce (mono 24 kHz,
  3–20 s). Il server calcola l'embedding del parlato una volta per voce e lo riusa.
- **VRAM**: il 0.6B fp16 occupa circa 5 GB (talker 2×1,7 GB + code predictor 0,44 + embeddings 1,4).
  Esiste una variante **INT4** (~1,9 GB) già pronta in `models/tts/ElBruno/QwenTTS-Base-int4`:
  si seleziona da `Models:Tts:Qwen:ModelDir`. Su CUDA l'INT4 **non è più veloce** (7,1 s vs 5,7 s)
  perché la dequantizzazione annulla il risparmio: conviene solo per liberare VRAM, o su CPU con VNNI.
- **Prestazioni misurate** (RTX 4060 Laptop, 0.6B, vocoder su GPU):

| Configurazione | Tempo | Rapporto reale |
|---|---|---|
| Voci preimpostate (fp16) | 5,7 s per 4,64 s | 0,81× |
| Voce clonata ICL (fp16) | 7,1 s per 3,8 s | 0,53× |
| INT4 | 7,1 s per 3,75 s | 0,53× |
| CPU | ~110 s per 5,8 s | 0,05× |

  Il collo di bottiglia è il **language model** (~100–137 ms per frame: genera 16 codebook per
  frame), non il vocoder (~0,1 s). Il prefill ICL (140 frame di riferimento + 52 token) aggiunge
  ~1–2 s.
- **Come accelerare senza cambiare modello**:
  1. **risposte più corte** (`Defaults:ChatMaxTokens` 128 invece di 256) → meno frame;
  2. **tenere il motore caldo** (evitare reload inutili);
  3. `VocoderDevice = "cuda"` (default) con cuDNN installato;
  4. **liberare VRAM**: STT su CPU (`Models:Stt:Provider = "cpu"`), meno livelli GPU per il LLM.
- **API**: `voice` accetta il nome di una voce preimpostata, un id numerico oppure
  `clone:nomefile.wav`; `language` accetta `it`, `en`, `fr`, `es`, `de`, `pt`, `ja`, `ko`,
  `ru`, `zh`. Il formato di uscita resta WAV 24 kHz / 16 bit / mono.

---

### 3d. Normalizzazione del testo prima della sintesi

Il testo viene ripulito **prima** di arrivare al motore (G-005: un solo punto, in `TextToSpeechService`), con due livelli:

| Livello | Regole | Quando |
|---|---|---|
| **Generico** (`GenericTextNormalizer`) | Unicode, HTML/markdown, emoji, spazi, punteggiatura (G-101..G-212, G-301..G-308) | sempre |
| **Italiano** (`ItalianTextNormalizer`) | numeri in parole, date, ore, valute, unità, percentuali, ordinali, abbreviazioni, accenti, sigle, numeri romani | solo con lingua `it` |

Esempi (regole-tts-italiano.md):

| Input | Output |
|---|---|
| `2023` | `duemilaventitré.` |
| `18/11/2026` | `diciotto novembre duemilaventisei.` |
| `1/5/2026` | `primo maggio duemilaventisei.` |
| `€ 12,5` | `dodici euro e cinquanta.` |
| `15,5%` | `quindici virgola cinque per cento.` |
| `50 km/h` | `cinquanta chilometri orari.` |
| `20°C` | `venti gradi Celsius.` |
| `il 1° maggio` | `il primo maggio.` |
| `la prof.ssa Bianchi` | `la professoressa Bianchi.` |
| `Perche' no? Cosi' e' la vita` | `Perché no? Così è la vita` |
| `Tom & Jerry` | `Tom e Jerry.` |
| `XX secolo` | `ventesimo secolo.` |

Le regole sono deterministiche e coperte da test (`TextNormalizationTests`, 26 casi).

---

### 3e. LFM3-Audio (LiquidAI) — STT e TTS con un solo modello

Motore alternativo sia per il **riconoscimento** sia per la **sintesi**: un unico modello GGUF (1,76 GB) + file multimodale `mmproj` (290 MB), eseguito da **llama.cpp** (build in `llamacpp/`, con fallback su `AiLocalVoiceServer/native/llama-b12547`). Nessun Python, nessuna ONNX Runtime.

| Sezione | Chiave | Valore |
|---|---|---|
| STT | `Models:Stt:Provider` | `lfm3` |
| STT | `Models:Stt:Lfm3:Model` / `Mmproj` | vuoto = `models/llm/lfm3/...` |
| STT | `Models:Stt:Lfm3:Port` | `17610` (se occupata ne sceglie una libera) |
| STT | `Models:Stt:Lfm3:Threads` | `4` |
| TTS | `Models:Tts:Provider` | `lfm3` |
| TTS | `Models:Tts:Lfm3:Voice` | `female` / `male` |
| TTS | `Models:Tts:Lfm3:SpeakerFile` | file `.bin` del parlato (opzionale) |

**Lingue** (18): it, en, fr, es, de, pt, ja, ko, ru, zh, ar, da, el, fi, he, nl, pl, sv, tr.

**Come funziona**
- STT: `llama-server` con `--mmproj`, poi una chat OpenAI-compatibile con `input_audio` e il prompt `Perform ASR in <lingua>.`.
- TTS: `llama-tts -m <gguf> -mm <mmproj> -p "<testo>" --tts-lang <lang> -o <wav>`.

**Prestazioni misurate** (RTX 4060 Laptop, modello 1.7B Q8): TTS ~7,5 s per 5,8 s di audio (0,76× reale); STT ~7,5 s per un turno.

**Testi lunghi**: come per Omni, il testo viene diviso in blocchi di `Models:Tts:Lfm3:MaxChars` (200) separati da `Models:Tts:Lfm3:GapMs` (120 ms) — la voce resta coerente anche su risposte lunghe.

**Nota**: richiede llama.cpp b11960+ (la build `llamacpp` è quella usata; `native/llama-b12547` resta come fallback).

> **Runtime llama.cpp non incluso in git**: la cartella `AiLocalVoiceServer/native/llama-b12547` (build CUDA, ~2 GB) e la cartella `llamacpp/` sono *build di terze parti* e non sono versionate, perché GitHub rifiuta qualsiasi file oltre 100 MB. Per usarle basta copiare i binari nella cartella del progetto (o usare il pacchetto di rilascio): il server le cerca in automatico.

---

### 3f. LFM3-Omni (LiquidAI) — chat, STT e TTS con un solo modello

**Modalità omni**: `LFM3-Omni-2B` (GGUF ~1,0 GB + `mmproj` ~258 MB) sostituisce **LLM + STT + TTS** con **un solo `llama-server`**. Il modello è *any-to-any*: audio (e testo) in ingresso, **testo e parlato** in uscita.

| Sezione | Chiave | Valore |
|---|---|---|
| LLM | `Models:Llm:Provider` | `text` (default) oppure `omni` |
| Omni | `Models:Omni:Model` | `llm/LFM3-Omni-2B-Q4_0.gguf` |
| Omni | `Models:Omni:Mmproj` | `llm/mmproj-LFM3-Omni-2B-Q4_0.gguf` |
| Omni | `Models:Omni:ContextSize` | `16384` (l'audio costa ~150 token/s) |
| Omni | `Models:Omni:NGpuLayers` / `Threads` | `99` / `4` |
| Omni | `Models:Omni:Voice` | `female` / `male` |
| Omni | `Models:Omni:Temperature` | `0` (testo greedy) |
| Omni | `Models:Omni:SystemPrompt` | vuoto = usa le istruzioni globali |

**Cosa cambia per i client**: **niente**. Gli endpoint restano gli stessi e vengono serviti dallo stesso modello:

| Endpoint | Servito da |
|---|---|
| `POST /v1/chat/completions` | `/v1/chat/completions` di llama-server |
| `POST /v1/audio/transcriptions` | `/v1/audio/transcriptions` di llama-server |
| `POST /v1/audio/speech` | `/tts` di llama-server |
| `POST /v1/voice/chat` | riconoscimento + chat + sintesi, tutto sul modello omni |

**Modalità classica (default)**: `/v1/voice/chat` fa STT → chat → TTS. In modalità omni i tre passaggi usano **lo stesso modello**: lo storico testuale è quello di sempre (`chat_id`, 2 minuti, ultimi 8 messaggi + system) e la qualità del dialogo è quella del modello 2B.

**Un solo passaggio audio→audio** (solo formato, lato ESP non attivo): aggiungendo il campo `mode=omni` al form di `/v1/voice/chat` la richiesta usa il **WebSocket `/v1/realtime`** di llama-server. La sessione resta aperta per `chat_id`, quindi il modello tiene il contesto da solo (non serve reinviare lo storico). Due avvertenze:

- nella sessione realtime il canale `response.output_text.delta` trasporta la **trascrizione dell'utente**, non la risposta: il testo dell'assistente viene letto **trascrivendo l'audio generato**;
- il modello 2B può comunque perdere il filo: la modalità classica resta il default.

**Avvio**: `llama-server -m LFM3-Omni-2B-Q4_0.gguf --mmproj mmproj-LFM3-Omni-2B-Q4_0.gguf -ngl 99 -c 16384 --reasoning off --temp 0 --no-webui`.

**Vincoli**: `--reasoning off` obbligatorio (non è un modello di ragionamento); `--mmproj` obbligatorio per l'audio; audio PCM16 mono 16 kHz in ingresso, 24 kHz in uscita; licenza LFM Open License v1.0.

**Lingua e voce**: `lang` (o `--tts-lang`) imposta la lingua ed è un'istruzione nel prompt (`Perform TTS in Italian...`); `voice` è `female` o `male`. Attenzione: **la voce `female` di LFM3-Omni pronuncia l'italiano con accento spagnolo** (verificato con ASR sull'audio generato: "Il gatto rosso" diventa "Il dato rosso"); la voce `male` è corretta. Per questo `Models:Omni` ha:

| Chiave | Effetto |
|---|---|
| `Models:Omni:Language` | lingua della sintesi (`it`, `en`, ...) |
| `Models:Omni:ForceLanguage` | ignora la lingua richiesta dal client |
| `Models:Omni:Voice` | `male` (consigliato per l'italiano) o `female` |
| `Models:Omni:ForceVoice` | ignora la voce richiesta dal client (default `true`) |

**Testi lunghi (continuità).** LFM3 cambia lingua o voce a metà di un testo lungo. Il server non manda tutto in un colpo: divide il testo in **blocchi** (a fine frase, poi virgola, poi spazio), sintetizza ogni blocco con una chiamata `/tts` e **unisce i WAV** con una breve pausa.

| Chiave | Default | Effetto |
|---|---|---|
| `Models:Omni:TtsMaxChars` | `200` | caratteri per blocco (40–2000) |
| `Models:Omni:TtsGapMs` | `120` | silenzio tra un blocco e l'altro (ms) |

Le stesse chiavi esistono per LFM3-Audio: `Models:Tts:Lfm3:MaxChars` e `Models:Tts:Lfm3:GapMs`. Un valore più basso (180–200) tiene la voce più stabile; uno più alto riduce le pause ma fa ricomparire la deriva.

**Prestazioni**: l'audio in tempo reale richiede ~150 token/s; con la GPU (RTX 4060) il modello 2B Q4_0 regge circa 0,4–0,8× reale (da misurare), solo CPU molto più lento.

---

## Configurazione (`AiLocalVoiceServer/appsettings.json`)

```jsonc
{
  "Server": { "Host": "127.0.0.1", "Port": 17500 },
  "Models": {
    "BasePath": "../models",
    "Llm":   { "FileName": "llm/qwen2.5-0.5b-instruct-q4_k_m.gguf", "ContextSize": 4096, "Threads": 4, "NativeLibDir": "llamacpp", "Provider": "text" },
    "Omni":  { "Model": "llm/LFM3-Omni-2B-Q4_0.gguf", "Mmproj": "llm/mmproj-LFM3-Omni-2B-Q4_0.gguf", "ContextSize": 16384, "NGpuLayers": 99, "Threads": 4, "Voice": "female", "Language": "it", "ForceLanguage": false, "ForceVoice": true, "Temperature": 0, "TtsMaxChars": 200, "TtsGapMs": 120 },
    "Stt":   { "Provider": "cuda", "Parakeet": { "NumThreads": 2, "Language": "it" }, "Lfm3": { "Model": "", "Mmproj": "", "Port": 17610, "NGpuLayers": 0, "Threads": 4 } },
    "Tts":   { "Provider": "cuda", "Supertonic": { "NumThreads": 6 }, "Kokoro": { "NumThreads": 2 }, "Qwen": { "Mode": "presets", "Variant": "0.6b", "Device": "cuda" }, "Lfm3": { "Voice": "female", "NGpuLayers": 99, "Threads": 4 } }
  },
  "Hardware": { "Device": "auto", "ForceCpuOnly": false, "VramHeadroomMb": 512, "ProbeCuda": true },
  "Services": { "llm": { "Startup": "auto" }, "stt": { "Startup": "auto" }, "tts": { "Startup": "auto" } },
  "Defaults": { "TtsVoice": "default", "TtsLanguage": "it", "TtsSpeed": 1.0, "SttLanguage": "auto", "ChatMaxTokens": 256, "SystemPrompt": "Sei Vocat…" },
  "Database": { "Path": "./voicebox.db" }
}
```

- **Modalità**: `Models:Llm:Provider` = `text` (LLM di testo) oppure `omni` (LFM3-Omni: chat + STT + TTS).
- **Impostazioni locali**: il file `%LOCALAPPDATA%\AiLocalVoiceServer\settings.json` (override `Settings:Path` / `AILOCALVOICESERVER_SETTINGS_PATH`) sta sopra `appsettings.json`: la dashboard scrive lì, `appsettings.json` resta la base versionata.
- **Host**: di default il server ascolta **solo su `127.0.0.1`** (loopback). Per raggiungerlo dalla LAN (per esempio dall'ESP32 o dal telefono) imposta `Server:Host` = `0.0.0.0` in `appsettings.json`, oppure la variabile d'ambiente `Server__Host=0.0.0.0`. La dashboard non modifica l'host.
- **Forzare CPU**: `Hardware:ForceCpuOnly=true`, oppure `Hardware:Device` = `cpu` / `cuda` / `auto`.
- **Auth**: il server **non applica autenticazione**. `Server:AuthEnabled` e `Server:ApiKey` sono chiavi legacy non lette dal codice (non esistono più nei file di default): ogni client che raggiunge la porta può avviare i motori e leggere i modelli. Tieni il server su `localhost` o dietro un reverse proxy che gestisca l'autenticazione.
- **CORS**: `Server:CorsOrigins` limita le origini ammesse; se la lista è vuota ne viene accettata qualunque (`AllowAnyOrigin`).

---

## Avvio rapido

**Modalità Desktop con icona nella tray (consigliata su Windows, come AdaStrata Studio):**

```bat
launch-ailocal.vbs
```

Avvia il server in background senza finestra console, apre la dashboard come finestra app Edge dedicata e mostra l'icona **AiLocalVoiceServer** nell'area di notifica (tray) con menu:
- **Apri AiLocalVoiceServer** (anche con doppio clic sull'icona)
- **Riduci nella tray**
- **Apri cartella log** (`%LOCALAPPDATA%\AiLocalVoiceServer\logs`)
- **Ferma server ed esci** (con conferma e arresto pulito via `POST /api/service/shutdown`)

In **Impostazioni → Finestra e area di notifica (Tray)** puoi regolare in tempo reale:
- Mostra icona nella tray (`ui.trayEnabled`)
- Riduci a icona nella tray (`ui.minimizeToTray`)
- Chiudendo la finestra mantieni il servizio nella tray (`ui.closeToTray`)
- Chiedi conferma prima di fermare il servizio (`ui.confirmClose`)

**Modalità console (test locale):**

```bat
start-local.bat
```

Oppure da PowerShell (con opzioni utili):

```pwsh
# avvio semplice
.\start-local.ps1

# con cartella modelli personalizzata e apertura browser
.\start-local.ps1 -ModelsPath "D:\AiModels" -OpenBrowser

# esposto in LAN (per ESP32 / smartphone)
.\start-local.ps1 -Lan
```

In alternativa con `dotnet`:

```pwsh
cd AiLocalVoiceServer
dotnet build -c Release
dotnet run -c Release
# il server risponde su http://127.0.0.1:17500
```

### Setup guidato, download modelli e profili prompt

Dalla dashboard (`http://127.0.0.1:17500/`):

- **Setup → Controllo ambiente**: verifica cartella modelli (`llm/stt/tts`), spazio disco, `llama-server.exe` / `llama-tts.exe`, GPU CUDA, cuDNN 9, `ffmpeg`, file impostazioni e binding di rete. Include il pulsante **Crea llm/stt/tts** per inizializzare qualsiasi cartella vuota.
- **Setup → Download modelli**: scarica i modelli supportati direttamente nella cartella di lavoro configurata (`Models:BasePath`) con barra di avanzamento e annullamento (`GET /api/models/catalog`, `POST /api/models/download/{id}`).
- **Impostazioni → Prompt di sistema (profili API)**: crea più prompt di sistema, sceglierne uno come predefinito (`GET/POST/PUT/DELETE /api/prompts`, `PUT /api/prompts/{id}/default`) e selezionarlo per singola chiamata API passando `"system_prompt_id": "<id>"` a `/v1/chat/completions` oppure il campo form `system_prompt_id` (o `prompt_id`) a `/v1/voice/chat`.
- **Console**: due schede (**Attività API** con filtro *Nascondi polling* e **Log server** con filtro livello `Info+`/`Warn+`/`Error`, esposti su `GET /api/logs`).

### Avvio da console e banner

Il server si avvia direttamente da console (`AiLocalVoiceServer.exe` con doppio clic o da
terminale). Al termine del caricamento stampa un **banner colorato** con i link di accesso
e controllo (dashboard, API OpenAI `/v1`, `health`, `info`), la nota mDNS e un promemoria
per la LAN.

### Scoperta in rete (mDNS/DNS-SD)

Mentre l'API è attiva, il server annuncia il servizio `_ailocalvoice._tcp` con
**nome device, IP e porta** in uso (più un record TXT `name`, `port`, `ip`, `version`,
`platform`, `api`). Il nome è corto per una regola di DNS-SD: l'etichetta del tipo può
essere lunga al massimo 15 byte (`ailocalvoice` è 13, `ailocalvoiceserver` sarebbe 18 e
ogni publisher lo rifiuterebbe). I client sulla stessa rete (ESP32, app) lo trovano senza
IP fisso: esempio completo in [`clients/esp32-discovery/`](clients/esp32-discovery/). Per
l'accesso dalla LAN imposta `Server:Host = "0.0.0.0"` in `appsettings.json`. Se il PC ha
più schede di rete (Wi-Fi, Ethernet, VPN) e quella scelta automatica è sbagliata, forza
l'indirizzo annunciato con `Server:Announce:Ip` (per esempio `"192.168.1.20"`): senza
questo valore il server sceglie l'IPv4 della scheda con il gateway predefinito.

## Esempi curl

```pwsh
# health
curl http://localhost:17500/health

# modelli disponibili
curl http://localhost:17500/v1/models

# chat completion (non-streaming)
curl http://localhost:17500/v1/chat/completions `
  -H "Content-Type: application/json" `
  -d '{ "model": "local", "stream": false, "messages": [ { "role": "user", "content": "Ciao!" } ] }'

# chat completion (streaming SSE)
curl http://localhost:17500/v1/chat/completions `
  -H "Content-Type: application/json" `
  -d '{ "model": "local", "stream": true, "messages": [ { "role": "user", "content": "Raccontami una barzelletta" } ] }'

# speech-to-text (file WAV/PCM 16 kHz mono)
curl http://localhost:17500/v1/audio/transcriptions -F "file=@voce.wav" -F "language=it"

# text-to-speech (ritorna audio WAV)
curl http://localhost:17500/v1/audio/speech `
  -H "Content-Type: application/json" `
  -d '{ "input": "Ciao, come stai?", "language": "it", "voice": "male" }' -o out.wav

# voice chat (audio → risposta audio + testo)
curl -X POST http://localhost:17500/v1/voice/chat -F "file=@domanda.wav" -F "language=it"
# messaggi successivi: -F "chat_id=<chatId restituito>"
```

Voicebox:

```pwsh
curl http://localhost:17500/profiles
curl http://localhost:17500/generate -H "Content-Type: application/json" -d '{ "text": "Ciao", "profileId": "default" }'
curl http://localhost:17500/transcribe -F "file=@voce.wav"
```

---

## Motori e modalità

| Modalità | LLM | STT | TTS | Note |
|---|---|---|---|---|
| **Testo** (default) | GGUF (Qwen, …) | Parakeet / LFM3-Audio | Supertonic / Qwen / Kokoro / LFM3 | Catena classica, storico testuale affidabile |
| **Omni** | LFM3-Omni-2B | LFM3-Omni | LFM3-Omni | Un solo `llama-server` ([§ 3f](#3f-lfm3-omni-liquidai--chat-stt-e-tts-con-un-solo-modello)) |

### API in breve

| Endpoint | Cosa fa |
|---|---|
| `POST /v1/chat/completions` | Chat (SSE opzionale). In modalità omni usa il template di LFM3-Omni |
| `POST /v1/audio/transcriptions` | STT (Parakeet, LFM3-Audio o LFM3-Omni) |
| `POST /v1/audio/translations` | Alias di trascrizione |
| `POST /v1/audio/speech` | TTS → WAV 24 kHz mono |
| `POST /v1/voice/chat` | Audio → audio + testo, con storico per `chat_id` |
| `GET /v1/models` | Modelli esposti |

### Gestione

| Endpoint | Cosa fa |
|---|---|
| `GET /api/services` | Stato dei tre motori (display name, runtime, thread, avvio) |
| `POST /api/services/{name}/start` \| `stop` \| `reload` | Avvio / arresto / ricarica |
| `PUT /api/services/{name}/startup` | `auto` / `manual` / `disabled` |
| `GET /api/settings` · `PUT /api/settings` | Tutte le impostazioni (motori, hardware, servizi, default) |
| `GET /api/defaults` · `PUT /api/defaults` | Preferenze (voce, lingua, velocità, token, system prompt) |
| `GET /api/tts/info` | Capabilities TTS (engine, rate, voci, lingue) |
| `GET /api/tts/qwen/voices` | Voci Qwen3-TTS (9 preset + voci clonate locali pre-codificate) |
| `POST /api/tts/qwen/voices` | Crea voce clonata locale (`multipart/form-data`: audio + trascrizione ICL) |
| `PUT /api/tts/qwen/voices/{id}` · `DELETE /{id}` | Modifica o elimina una voce clonata locale |
| `GET /api/tts/qwen/voices/{id}/audio` | Anteprima WAV normalizzato (mono 24 kHz) |
| `POST /api/tts/qwen/voices/{id}/encode` · `encode-all` | Pre-codifica `embedding.f32` e `codes.bin` (ICL) |
| `POST /api/tts/qwen/download-base` | Scarica il modello base Qwen |
| `GET /api/status/live` | Telemetria realtime (richieste in corso, RAM server/motori/sistema, GPU/VRAM) |
| `POST /api/service/shutdown` | Arresto pulito del server (usato dal launcher tray) |
| `GET /api/llm/models` · `POST /api/llm/select` | Elenco e selezione del GGUF di testo |
| `GET /api/activity` · `GET /api/config` · `GET /api/info` | Diagnostica |

### Dialogo in modalità omni

- **Storico**: conservato per `chat_id` **2 minuti**. `ChatSessionStore` associa la sessione all'id ricevuto (prima veniva creato un GUID nuovo a ogni richiesta e il contesto andava perso).
- **Finestra di contesto**: al modello vanno gli **ultimi 8 messaggi** più il system; LFM3-Omni-2B perde il filo con troppi turni.
- **Anti-loop**: se la risposta ripete quasi identica la precedente, il turno è riprovato senza storico.
- **Limite noto**: LFM3-Omni-2B è un 2B *non-reasoning*; in italiano può rispondere in modo debole. Per una qualità alta usare la modalità **Testo** con un LLM più grande (Qwen2.5-3B/7B, Llama 3.1 8B…).

## Interfaccia multilingua

La dashboard è tradotta con **file JSON separati per lingua**, con chiavi indipendenti dal testo.

| File | Lingua |
|---|---|
| `AiLocalVoiceServer/wwwroot/i18n/it.json` | Italiano (lingua sorgente) |
| `AiLocalVoiceServer/wwwroot/i18n/en.json` | Inglese |

- **Formato**: JSON piatto `chiave → testo`. Le chiavi sono semantiche (`settings.save`, `engines.title`, `tabs.overview`…), mai il testo italiano. Un eventuale `{nome}` è sostituito a runtime.
- **Selettore**: in alto a destra (`IT` / `EN`). La scelta è salvata in `localStorage` (per browser) **e** in `Ui:Language` del file locale di impostazioni.
- **Fallback**: se manca una chiave viene mostrata la chiave stessa (traduzione incompleta visibile); se manca una lingua si ripiega sull'italiano. `document.documentElement.lang` segue la lingua scelta.

**Aggiungere una lingua** (es. spagnolo):

1. Copia `it.json` in `es.json` e traduci i valori (non le chiavi).
2. Aggiungi `<option value="es">ES</option>` a `#langSelect` in `index.html`.
3. Aggiungi `"es"` alla normalizzazione di `UiSettings` in `AppSettingsStore.Normalize`.
4. Riavvia: i file sono già inclusi come embedded resource (`wwwroot\i18n\*.json`).

## Test

```pwsh
dotnet test AiLocalVoiceServer.Tests -c Release
```

La suite copre: health, modelli, chat non-streaming e streaming SSE, STT WAV, TTS base64, **round-trip TTS→WAV→STT**, impostazioni e persistenza. I test sono condizionali: con i modelli presenti esercitano i motori reali, senza modelli verificano la degradazione controllata (503).

## Stato attuale

- Target: **net10.0**; progetto web (`Microsoft.NET.Sdk.Web`).
- Build Release: **0 errori**; test **73/73**.
- ✅ LLM reale: `llama-server` (GGUF) con GPU offload e fallback CPU stretto (`--device none`, `--no-mmproj-offload`, `CUDA_VISIBLE_DEVICES=-1`).
- ✅ STT reale: Parakeet (sherpa-onnx), LFM3-Audio e LFM3-Omni (llama.cpp).
- ✅ TTS reale: Supertonic, Kokoro, Qwen3-TTS (ONNX, voci clonate locali autonome con pre-codifica `embedding.f32` + `codes.bin` ICL) e LFM3-Audio/Omni (GGUF).
- ✅ Monitoraggio realtime in **Panoramica** (`GET /api/status/live`).
- ✅ Launcher desktop Windows con icona nella **system tray** (`launch-ailocal.vbs`, `run-ailocal.bat`, `scripts/launcher.ps1`).
- ✅ Modalità **omni**: un solo modello per chat + STT + TTS; `/v1/voice/chat` con storico e anti-loop.
- ✅ Impostazioni persistenti: `%LOCALAPPDATA%\AiLocalVoiceServer\settings.json` + `appsettings.json` come base.
- ✅ Scoperta in rete mDNS/DNS-SD (`_ailocalvoice._tcp`) con nome device, IP e porta; client ESP32 in `clients/esp32-discovery/`.
- ✅ Degradazione controllata: modello mancante → 503 esplicito, gli altri endpoint restano operativi.

---

## Autore, licenza e attribuzioni

- **Autore:** [marcoand75](https://github.com/marcoand75)
- **Repository:** [marcoand75/AiLocalVoiceServer](https://github.com/marcoand75/AiLocalVoiceServer)
- **Sito del progetto:** [marcoand75.github.io/AiLocalVoiceServer](https://marcoand75.github.io/AiLocalVoiceServer/)
- **Release:** [releases/latest](https://github.com/marcoand75/AiLocalVoiceServer/releases/latest)
- **Licenza:** [MIT License](LICENSE) © 2026 marcoand75
- **Attribuzioni di terze parti (librerie e modelli):** [`THIRD-PARTY-NOTICES.txt`](THIRD-PARTY-NOTICES.txt)
- **Sicurezza e contributi:** [`SECURITY.md`](SECURITY.md) · [`CONTRIBUTING.md`](CONTRIBUTING.md) · [`CODE_OF_CONDUCT.md`](CODE_OF_CONDUCT.md)
