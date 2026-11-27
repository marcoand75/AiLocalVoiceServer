# Contributing / Contribuzione

Thanks for taking the time to help **AiLocalVoiceServer**. / Grazie per il tempo che dedichi a **AiLocalVoiceServer**.

The project is bilingual: every user-facing change touches the Italian and the English version
(README, API reference, dashboard, site). / Il progetto è bilingue: ogni modifica che riguarda
l'utente finale tocca sia la versione italiana sia quella inglese.

---

## IT

### Ambiente

- **.NET SDK 10.0.4xx** (server, launcher, test)
- **Windows 10/11** per il launcher (WebView2 Runtime)
- **Android SDK + NDK 29** e **Gradle 8.14.3** per l'app Android
- I modelli (GGUF/ONNX) e i binari llama.cpp **non** stanno nel repository: si scaricano
  come indicato in [`README.md`](README.md).

### Prima di aprire una pull request

```powershell
dotnet build AiLocalVoiceServer.slnx -c Release
dotnet test AiLocalVoiceServer.Tests/AiLocalVoiceServer.Tests.csproj -c Release
```

- Nessun segreto nel codice, nella configurazione o nello storico Git: chiavi, token e
  password arrivano da variabili d'ambiente o da file locali ignorati (vedi [`SECURITY.md`](SECURITY.md)).
- Nessun file binario grande (oltre 100 MB GitHub li rifiuta) e nessun modello.
- Le modifiche al sito rispettano [`site/SITE_GOVERNANCE.md`](site/SITE_GOVERNANCE.md).
- Commenti e messaggi di commit in italiano o in inglese, mai entrambi nello stesso messaggio.

### Commits

Un messaggio per modifica, in stile Conventional Commits:

```
feat(android): log con timestamp
fix(server): non perdere il contesto dopo il riavvio
docs(api): chiarire il campo "voice"
```

### Rilasci

Versioning SemVer, versione in [`VERSION`](VERSION), note bilingui in
`docs/RELEASE_NOTES/<versione>.md`, pacchetto con [`tools/release.ps1`](tools/release.ps1).
Il tag `v<versione>` viene creato solo quando la CI è verde.

---

## EN

### Environment

- **.NET SDK 10.0.4xx** (server, launcher, tests)
- **Windows 10/11** for the launcher (WebView2 Runtime)
- **Android SDK + NDK 29** and **Gradle 8.14.3** for the Android app
- Models (GGUF/ONNX) and llama.cpp binaries are **not** in the repository: download them
  as described in [`README.md`](README.md).

### Before opening a pull request

```powershell
dotnet build AiLocalVoiceServer.slnx -c Release
dotnet test AiLocalVoiceServer.Tests/AiLocalVoiceServer.Tests.csproj -c Release
```

- No secrets in the code, in the configuration or in the Git history: keys, tokens and
  passwords come from environment variables or from ignored local files (see [`SECURITY.md`](SECURITY.md)).
- No large binary files (GitHub rejects anything over 100 MB) and no models.
- Site changes follow [`site/SITE_GOVERNANCE.md`](site/SITE_GOVERNANCE.md).
- Comments and commit messages in Italian or English, never both in the same message.

### Commits

One commit per change, Conventional Commits style:

```
feat(android): timestamped log
fix(server): do not lose the context after a restart
docs(api): clarify the "voice" field
```

### Releases

SemVer versioning, version in [`VERSION`](VERSION), bilingual notes in
`docs/RELEASE_NOTES/<version>.md`, package built with [`tools/release.ps1`](tools/release.ps1).
The `v<version>` tag is cut only when the CI is green.
