# Security policy / Politica di sicurezza

## Reporting a vulnerability / Come segnalare una vulnerabilità

**Do not open a public issue for a security problem.**
**Non aprire una issue pubblica per un problema di sicurezza.**

Use GitHub's private reporting: **Security → Report a vulnerability** on
<https://github.com/marcoand75/AiLocalVoiceServer>, or write to the maintainer through the
repository's Security Advisory page. / Usa la segnalazione privata di GitHub:
**Security → Report a vulnerability**, oppure scrivi al maintainer tramite la pagina
Security Advisory del repository.

Please include: the affected component, the steps to reproduce, the impact, and the version or
commit you tested. / Includi: componente interessato, passi per riprodurre, impatto, versione o
commit testato.

You can expect an acknowledgement within a few days and a fix or a mitigation plan once the
report is confirmed. / Aspettati un riscontro entro pochi giorni e una correzione (o un piano di
mitigazione) appena il report è confermato.

---

## Security model of the server / Modello di sicurezza del server

- **The server applies no authentication.** `Server:ApiKey` and `Server:AuthEnabled` were
  legacy keys and are **not read by the code**: anything that reaches the port can start the
  engines, read the models and use the API.
- **The server binds to `127.0.0.1` by default.** To expose it on the LAN (for example to an
  ESP32), set `Server:Host` to `0.0.0.0` in `appsettings.json`, or the environment variable
  `Server__Host=0.0.0.0`. Do that only on a network you trust, or put the server behind a
  reverse proxy that handles authentication.
- **CORS** is limited to `Server:CorsOrigins`; an empty list accepts any origin.
- **No telemetry and no cloud calls**: models run locally, nothing is uploaded.
- **The Android app** listens on the local network by design (the robot talks to it over Wi-Fi):
  keep it on a trusted network.

## Secrets / Segreti

- Signing keys, API keys and tokens **must never** be committed. The repository ignores
  `*.keystore`, `*.jks`, `*.p12`, `*.pfx`, `*.pem`, `*.key`, `signing.properties`, `*.env`.
- The Android release signing credentials are read from the environment (or from an untracked
  `AiLocalVoiceServer.Android/signing.properties`):

  | Variable | Meaning |
  |---|---|
  | `AILOCALVOICESERVER_KEYSTORE_PATH` | path of the keystore |
  | `AILOCALVOICESERVER_KEYSTORE_PASSWORD` | keystore password |
  | `AILOCALVOICESERVER_KEY_ALIAS` | key alias |
  | `AILOCALVOICESERVER_KEY_PASSWORD` | key password |

- The Android keystore used by the historical development builds was exposed in the Git history
  and has been removed from it. It must be considered compromised: generate a new keystore and
  keep it outside the repository before publishing a signed APK.
- The release workflow signs the published APK only when these repository secrets are set
  (Settings → Secrets and variables → Actions). Without them the workflow publishes the debug
  build instead, whose file name carries the `-debug` suffix:

  | Secret | Meaning |
  |---|---|
  | `AILOCALVOICESERVER_KEYSTORE_BASE64` | the keystore, base64 encoded (`base64 -w0 release.keystore`) |
  | `AILOCALVOICESERVER_KEYSTORE_PASSWORD` | keystore password |
  | `AILOCALVOICESERVER_KEY_ALIAS` | key alias |
  | `AILOCALVOICESERVER_KEY_PASSWORD` | key password |

- If you ever commit a secret by mistake, rotate it first, then ask for a history rewrite:
  removing the file from the tip of the branch is not enough.

## Supported versions / Versioni supportate

Only the latest release receives fixes. / Solo l'ultima release riceve correzioni.

| Version | Supported |
|---|---|
| 1.0.x | ✅ |
| < 1.0 | ❌ |
