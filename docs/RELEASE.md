# Rilascio / Release

## IT

### Versioning

Seguiamo **SemVer** (`MAJOR.MINOR.PATCH`). La versione corrente è nel file `VERSION`
e viene letta da `tools/release.ps1`.

- **MAJOR**: cambi incompatibili dell'API o della configurazione.
- **MINOR**: nuove funzionalità retrocompatibili.
- **PATCH**: correzioni.

### Package

```powershell
pwsh tools/release.ps1
```

Genera `dist/AiLocalVoiceServer-<version>.zip` con:

```
AiLocalVoiceServer/
  AiLocalVoiceServer.exe            server
  AiLocalVoiceServer.Launcher.exe   launcher (Windows)
  appsettings.json
  wwwroot/
  VERSION
  README.md
  API.md
  LICENSE
  models/                      (vuoto: da riempire)
  llamacpp/                    (vuoto: da riempire)
```

I modelli e i binari llama.cpp **non** sono inclusi: pesano GB e non sono ridistribuibili.

### Note di rilascio

Ogni release ha note bilingui in `docs/RELEASE_NOTES/<version>.md`.
Formato:

```markdown
# v1.2.0

## IT
- ...

## EN
- ...
```

### Checklist

- [ ] `VERSION` aggiornato
- [ ] Test verdi (`dotnet test`)
- [ ] `tools/release.ps1` eseguito
- [ ] Note bilingui
- [ ] Tag `v<version>` e release GitHub

---

## EN

### Versioning

We follow **SemVer** (`MAJOR.MINOR.PATCH`). The current version is in `VERSION`
and is read by `tools/release.ps1`.

- **MAJOR**: incompatible API or configuration changes.
- **MINOR**: backward-compatible features.
- **PATCH**: fixes.

### Package

```powershell
pwsh tools/release.ps1
```

Produces `dist/AiLocalVoiceServer-<version>.zip` with:

```
AiLocalVoiceServer/
  AiLocalVoiceServer.exe            server
  AiLocalVoiceServer.Launcher.exe   launcher (Windows)
  appsettings.json
  wwwroot/
  VERSION
  README.md
  API.md
  LICENSE
  models/                      (empty: fill it)
  llamacpp/                    (empty: fill it)
```

Models and llama.cpp binaries are **not** included: they are gigabytes and not redistributable.

### Release notes

Every release has bilingual notes in `docs/RELEASE_NOTES/<version>.md`.

### Checklist

- [ ] `VERSION` bumped
- [ ] Tests green (`dotnet test`)
- [ ] `tools/release.ps1` run
- [ ] Bilingual notes
- [ ] Tag `v<version>` and GitHub release