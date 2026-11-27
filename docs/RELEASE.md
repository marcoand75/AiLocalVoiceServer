# Rilascio / Release

## IT

### Versioning

Seguiamo **SemVer** (`MAJOR.MINOR.PATCH`). La versione corrente è nel file `VERSION`
e viene letta da `tools/release.ps1`, dai `.csproj` e da `site/tools/site_update.ps1`
(è l'unica fonte di verità: non scrivere il numero a mano altrove).

- **MAJOR**: cambi incompatibili dell'API o della configurazione.
- **MINOR**: nuove funzionalità retrocompatibili.
- **PATCH**: correzioni.

### Package

```powershell
pwsh tools/release.ps1
```

Genera in `dist/`:

```
AiLocalVoiceServer-1.0.0.zip            pacchetto con la versione
AiLocalVoiceServer-1.0.0.zip.sha256.txt checksum SHA-256
AiLocalVoiceServer-win-x64.zip          copia con nome stabile (link "latest")
AiLocalVoiceServer-win-x64.zip.sha256.txt
SHA256SUMS.txt                          checksum di tutti gli ZIP in dist/
```

Contenuto del pacchetto:

```
AiLocalVoiceServer-1.0.0/
  AiLocalVoiceServer.exe            server
  AiLocalVoiceServer.Launcher.exe   launcher (Windows)
  appsettings.json
  wwwroot/
  VERSION
  README.md
  README.en.md
  API.md
  API.en.md
  LICENSE
  SECURITY.md
  RELEASE_NOTES.md
  models/                      (vuoto: da riempire)
  llamacpp/                    (vuoto: da riempire)
```

I modelli e i binari llama.cpp **non** sono inclusi: pesano GB e non sono ridistribuibili.

### Pubblicazione (CI)

La release si pubblica dal tag: la workflow `.github/workflows/release.yml` esegue
build, test, `tools/release.ps1` e crea la release GitHub con ZIP e checksum.

```powershell
git tag v1.0.0
git push origin v1.0.0
```

La workflow verifica che `VERSION` coincida con il tag: se i due valori differiscono il
rilascio si ferma.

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
- [ ] Build pulita (`dotnet build -c Release`) senza NU1903
- [ ] `tools/release.ps1` eseguito e checksum verificato
- [ ] Note bilingui in `docs/RELEASE_NOTES/<version>.md`
- [ ] `pwsh site/tools/site_update.ps1` eseguito (versione e contatori del sito)
- [ ] Nessun segreto nel diff (`gitleaks detect`)
- [ ] Tag `v<version>` e release GitHub pubblicata
- [ ] Download verificato: ZIP + checksum dal link "latest"

---

## EN

### Versioning

We follow **SemVer** (`MAJOR.MINOR.PATCH`). The current version is in `VERSION`
and is read by `tools/release.ps1`, by the `.csproj` files and by
`site/tools/site_update.ps1` (it is the single source of truth: never hardcode the
number anywhere else).

- **MAJOR**: incompatible API or configuration changes.
- **MINOR**: backward-compatible features.
- **PATCH**: fixes.

### Package

```powershell
pwsh tools/release.ps1
```

Produces in `dist/`:

```
AiLocalVoiceServer-1.0.0.zip            versioned package
AiLocalVoiceServer-1.0.0.zip.sha256.txt SHA-256 checksum
AiLocalVoiceServer-win-x64.zip          stable-name copy (the "latest" link)
AiLocalVoiceServer-win-x64.zip.sha256.txt
SHA256SUMS.txt                          checksums of every ZIP in dist/
```

Package content:

```
AiLocalVoiceServer-1.0.0/
  AiLocalVoiceServer.exe            server
  AiLocalVoiceServer.Launcher.exe   launcher (Windows)
  appsettings.json
  wwwroot/
  VERSION
  README.md
  README.en.md
  API.md
  API.en.md
  LICENSE
  SECURITY.md
  RELEASE_NOTES.md
  models/                      (empty: fill it)
  llamacpp/                    (empty: fill it)
```

Models and llama.cpp binaries are **not** included: they are gigabytes and not redistributable.

### Publishing (CI)

Releases are published from the tag: the `.github/workflows/release.yml` workflow runs the
build, the tests and `tools/release.ps1`, then creates the GitHub release with the ZIP and
its checksums.

```powershell
git tag v1.0.0
git push origin v1.0.0
```

The workflow checks that `VERSION` matches the tag: if they differ, the release stops.

### Release notes

Every release has bilingual notes in `docs/RELEASE_NOTES/<version>.md`.

### Checklist

- [ ] `VERSION` bumped
- [ ] Tests green (`dotnet test`)
- [ ] Clean build (`dotnet build -c Release`) without NU1903
- [ ] `tools/release.ps1` run and the checksum verified
- [ ] Bilingual notes in `docs/RELEASE_NOTES/<version>.md`
- [ ] `pwsh site/tools/site_update.ps1` run (site version and counters)
- [ ] No secrets in the diff (`gitleaks detect`)
- [ ] Tag `v<version>` and GitHub release published
- [ ] Download verified: ZIP + checksum from the "latest" link
