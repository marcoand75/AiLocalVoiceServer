# AiLocalVoiceServer

Server AI multimodale **100% self-hosted**, interamente in C#/.NET (nessuna dipendenza Python), CPU-first con accelerazione CUDA opzionale. Espone due API:

- **OpenAI-compatible** su `/v1/*` (chat, transcrizioni, speech)
- **Voicebox-compatible** su `/profiles`, `/generate`, `/transcribe`, `/health`

Componenti: LLM via `LLamaSharp` (GGUF), STT via `sherpa-onnx` con **Parakeet** (non Whisper), TTS via **Supertonic** / `Kokoro` (sherpa-onnx, CPU) oppure **Qwen3-TTS** (ONNX, anche su GPU, 10 lingue incl. l'italiano e voci clonate), audio via `NAudio` (PCM 16 kHz/16-bit/mono + chunking VAD Silero), persistenza profili/storico via SQLite. Documentazione API completa in [`API.md`](API.md).

> ⚠️ La libreria `org.k2fsa.sherpa.onnx` è fissata a **1.13.8**: da sherpa-onnx 2.0 il phonemizer espeak (`--kokoro-data-dir`) è stato rimosso e `kokoro-en-v0_19` non ha un lexicon ufficiale — con 2.x la sintesi Kokoro produrrebbe zero audio. L'API C# usata nel codice è identica nelle due versioni.

> 🎙️ **Qwen3-TTS senza Python**: i pesi Qwen3-TTS (Apache 2.0) sono eseguiti in-process via ONNX Runtime (`ElBruno.QwenTTS`). Nessun interprete Python, nessun servizio esterno: `Models:Tts:Provider = "qwen"`. Vedi [§ Qwen3-TTS](#qwen3-tts-onnx-senza-python).

---

## Modelli necessari

### Struttura directory

```
models/                      ← cartella alla RADICE del repo (accanto ad AiLocalVoiceServer/)
├── llm/
│   └── qwen2.5-0.5b-instruct-q4_k_m.gguf    (o un altro GGUF compatibile LLama)
├── stt/
│   ├── silero_vad.onnx                      (Voice Activity Detection)
│   └── sherpa-onnx-nemo-parakeet-tdt-0.6b-v3-int8/
│       ├── encoder.int8.onnx
│       ├── decoder.int8.onnx
│       ├── joiner.int8.onnx
│       └── tokens.txt
└── tts/
    └── kokoro-en-v0_19/
        ├── model.onnx
        ├── voices.bin
        ├── tokens.txt
        └── espeak-ng-data/                  (incluse nell'archivio)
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

Motore alternativo sia per il **riconoscimento** sia per la **sintesi**: un unico modello GGUF (1,76 GB) + file multimodale `mmproj` (290 MB), eseguito da **llama.cpp b12547** (build in `AiLocalVoiceServer/native/llama-b12547`). Nessun Python, nessuna ONNX Runtime.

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

**Nota**: richiede llama.cpp b11960+ (la build b12547 è già nella cartella `native`).

---

## Configurazione (`AiLocalVoiceServer/appsettings.json`)

```json
{
  "Server": { "Host": "0.0.0.0", "Port": 17493, "AuthEnabled": false, "ApiKey": "local-dev-key-change-me" },
  "Models": {
    "BasePath": "../models",
    "Llm":   { "FileName": "llm/qwen2.5-0.5b-instruct-q4_k_m.gguf", "ContextSize": 4096, "Threads": 4 },
    "Stt":   { "Parakeet": { "Language": "it", "NumThreads": 2, "Provider": "cpu" }, "Vad": { "Model": "silero_vad.onnx" } },
    "Tts":   { "Kokoro": { "Model": "tts/kokoro-en-v0_19/model.onnx", "DataDir": "tts/kokoro-en-v0_19/espeak-ng-data", "NumThreads": 2 } }
  },
  "Hardware": { "ForceCpuOnly": true, "VramHeadroomMb": 512, "ProbeCuda": true },
  "Database": { "Path": "./voicebox.db" }
}
```

- **Forzare CPU**: `Hardware:ForceCpuOnly=true` (default). Con `false`, il server sonda CUDA via `nvcuda` e assegna automaticamente i layer GPU lasciando ≥512 MB di VRAM libera.
- **Auth**: `Server:AuthEnabled=true` richiede `Authorization: Bearer <ApiKey>` su `/v1/*` e `X-API-Key` sulle rotte Voicebox. Disattivarla solo per uso esclusivamente locale.

---

## Avvio rapido

```pwsh
cd AiLocalVoiceServer
dotnet build -c Release
dotnet run -c Release
# il server risponde su http://0.0.0.0:17493
```

## Esempi curl

```pwsh
# health
curl http://localhost:17493/health

# modelli disponibili
curl http://localhost:17493/v1/models

# chat completion (non-streaming)
curl http://localhost:17493/v1/chat/completions `
  -H "Content-Type: application/json" `
  -d '{ "model": "local", "stream": false, "messages": [ { "role": "user", "content": "Ciao!" } ] }'

# chat completion (streaming SSE)
curl http://localhost:17493/v1/chat/completions `
  -H "Content-Type: application/json" `
  -d '{ "model": "local", "stream": true, "messages": [ { "role": "user", "content": "Raccontami una barzelletta" } ] }'

# speech-to-text (file WAV/PCM 16 kHz mono)
curl http://localhost:17493/v1/audio/transcriptions -F "file=@voce.wav"

# text-to-speech (ritorna audio WAV)
curl http://localhost:17493/v1/audio/speech `
  -H "Content-Type: application/json" `
  -d '{ "input": "Ciao, come stai?", "voice": "kokoro-82m" }' -o out.wav
```

Voicebox:

```pwsh
curl http://localhost:17493/profiles
curl http://localhost:17493/generate -H "Content-Type: application/json" -d '{ "text": "Ciao", "profile": "default" }'
curl http://localhost:17493/transcribe -F "file=@voce.wav"
```

---

## Sintesi vocale multilingua

- **Inglese**: Kokoro (sherpa-onnx, CPU) — voci `0`–`10`.
- **Italiano e altre lingue**: Windows SAPI (`System.Speech.Synthesis`). Richiede una voce installata per la lingua (Impostazioni Windows → Ora e lingua → Voce → Aggiungi voci). Se nessuna voce è installata, l'endpoint TTS risponde `503` con messaggio guida.
- La selezione avviene tramite il campo `language` (`/v1/audio/speech`, `/generate`) o il selettore in dashboard.

### Roadmap TTS (voce clonata / modelli Qwen)

- **Qwen3-TTS** e **CosyVoice2** supportano il voice cloning da audio di riferimento e il multilinguismo (italiano incluso), ma sono attualmente distribuiti come modelli PyTorch/transformers. L'integrazione in questo server (puro C#/.NET, senza Python) richiede l'esportazione ONNX del modello, del tokenizer e del codec audio, non ancora disponibile in modo stabile. La base LLM (LLamaSharp) è già presente e pronta per ospitare un modello TTS basato su LLM una volta disponibile l'export ONNX.

```pwsh
dotnet test AiLocalVoiceServer.Tests -c Release
```

La suite copre: health, elenco modelli, chat non-streaming e streaming SSE, STT WAV, TTS base64 e **round-trip TTS→WAV→STT**. I test sono condizionali: con i modelli presenti esercitano i motori reali (sherpa-onnx + LLamaSharp), senza modelli verificano la degradazione controllata (503).

## Stato attuale

- Target: **net10.0** (retarget da net9: `LLamaSharp 0.30` dipende da `Microsoft.Extensions.*` 10.x, incompatibile con la DI del framework 9).
- Build Release: 0 errori.
- ✅ STT reale: `OfflineRecognizer` (Parakeet TDT int8 via sherpa-onnx), PCM→float, greedy decoding.
- ✅ TTS reale: `OfflineTts` + Kokoro v0.19 (CPU, espeak-ng-data per la fonetizzazione), float→PCM16→WAV.
- ✅ LLM reale: `LLamaSharp` StatelessExecutor + `DefaultSamplingPipeline` (temperature/top-p/top-k/repeat-penalty), prompt chat Qwen.
- ✅ Degradazione controllata: modelli mancanti → risposta 503 esplicita, gli altri endpoint restano operativi.
- ✅ Endpoints `/v1` + Voicebox, SSE streaming, SQLite, VAD/chunking, hardware probing con fallback CPU silenzioso.
