<!--
  Pull request template / Modello di pull request.
  Keep it short: the checklist is what matters.
-->

## What / Cosa

<!-- One or two sentences: what changes and why. / Una o due frasi: cosa cambia e perché. -->

## Type / Tipo

- [ ] Bug fix
- [ ] New feature / Nuova funzionalità
- [ ] Documentation / Documentazione
- [ ] Build, CI or packaging / Build, CI o packaging
- [ ] Refactoring
- [ ] Android app

## Checklist / Controlli

- [ ] `dotnet build AiLocalVoiceServer.slnx -c Release` succeeds / compila senza errori
- [ ] `dotnet test AiLocalVoiceServer.Tests/AiLocalVoiceServer.Tests.csproj -c Release` passes / i test passano
- [ ] Italian **and** English versions updated (README, API, dashboard, site) / versione italiana **ed** inglese aggiornate
- [ ] No secrets, tokens, personal data, IPs or model files in the diff / nessun segreto, token, dato personale, IP o modello nel diff
- [ ] New public behaviour documented in `docs/` / nuovo comportamento pubblico documentato in `docs/`
- [ ] Android changes: the keystore and its credentials are **not** included / modifiche Android: il keystore e le credenziali **non** sono inclusi

## Breaking changes / Cambiamenti incompatibili

<!-- "None" if there are none. / "Nessuno" se non ce ne sono. -->
