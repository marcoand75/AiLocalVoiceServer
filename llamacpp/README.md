# llamacpp — la libreria nativa di llama.cpp

Qui va la build di **llama.cpp con supporto CUDA** che il server usa per il modello LLM
(LLamaSharp non compila nulla: carica una libreria già pronta).

## Cosa mettere nella cartella

Esporta i file DLL di llama.cpp **con l'ADVANCED CUDA** nella cartella stessa (non in
sottocartelle):

```
llamacpp/
  llama.dll
  ggml.dll
  ggml-base.dll
  ggml-cuda.dll
  mtmd.dll                (se presente)
  cudart64_12.dll         (solo se la build è collegata dinamicamente al runtime CUDA)
  cublas64_12.dll
  cublasLt64_12.dll
```

Se la build è collegata **staticamente** al runtime CUDA (come i package LLamaSharp)
bastano `llama.dll` + `ggml*.dll`.

## Come viene scelta

Il server, all'avvio, cerca `llama.dll` in questa cartella:

1. se esiste → usa **questa** libreria (`NativeLibraryConfig.WithLibrary`) e la aggiunge
   al `PATH` del processo, così le dipendenze si risolvono;
2. se non esiste → usa il backend CUDA incluso in `LLamaSharp.Backend.Cuda12`
   (`runtimes/win-x64/native/cuda12`);
3. se nemmeno quello si carica → il modello LLM resta **non caricato** e il server
   parte in modalità degradata (il resto funziona: STT, TTS, dashboard).

Il percorso è configurabile: `Models:Llm:NativeLibDir` in `appsettings.json`
(percorso relativo = cercato accanto all'eseguibile e nelle cartelle superiori;
percorso assoluto = usato così com'è).

## Come si compila

```bash
git clone https://github.com/ggml-org/llama.cpp
cd llama.cpp
cmake -B build -DGGML_CUDA=ON -DCMAKE_CUDA_ARCHITECTURES=86 -DLLAMA_CURL=OFF -DCMAKE_BUILD_TYPE=Release
cmake --build build --config Release -j
```

Poi copia le DLL da `build\bin\Release` in questa cartella. `-DCMAKE_CUDA_ARCHITECTURES=86`
è per la RTX 4060 (compute capability 8.6); per altre GPU cambia il valore.

## Verifica

Nel log di avvio del server deve comparire:

```
llama.cpp: native library from ...\llamacpp
load_tensors: layer   0 assigned to device CUDA0
```

Se invece leggi `assigned to device CPU`, la libreria è quella senza CUDA (o non è stata
trovata): controlla che `ggml-cuda.dll` sia nella stessa cartella di `llama.dll`.