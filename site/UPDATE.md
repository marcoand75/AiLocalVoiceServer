# Aggiornamento del sito

1. Modifica le pagine in `site/`.
2. Aggiorna il dizionario `assets/i18n.js` se aggiungi chiavi (IT **ed** EN).
3. Rigenera i contatori e la versione mostrata:

   ```powershell
   pwsh site/tools/site_update.ps1
   ```

   Il tool scrive `site/assets/stats.js`: i numeri (commit, file, righe, endpoint) e la
   versione corrente, letta dal file `VERSION` nella radice del repository.

4. Verifica con un server locale:

   ```powershell
   py -m http.server 8765 --directory site
   ```

5. Controlla IT/EN, tema, lightbox, responsive.
6. Controlla la sintassi degli script:

   ```powershell
   node --check site/assets/site.js
   node --check site/assets/i18n.js
   node --check site/assets/stats.js
   ```

7. Commit.

## Release e link di download

Il sito non contiene numeri di versione scritti a mano: la versione viene iniettata in
`assets/stats.js` da `site/tools/site_update.ps1`.

I link di download puntano ai nomi stabili pubblicati da `tools/release.ps1`:

| Artefatto | URL |
|---|---|
| Release | `https://github.com/marcoand75/AiLocalVoiceServer/releases/latest` |
| ZIP (nome stabile) | `.../releases/latest/download/AiLocalVoiceServer-win-x64.zip` |
| Checksum | `.../releases/latest/download/SHA256SUMS.txt` |
| ZIP con versione | `.../releases/download/v<versione>/AiLocalVoiceServer-<versione>.zip` |

Quando esce una nuova release:

1. aggiorna `VERSION` nella radice;
2. scrivi le note in `docs/RELEASE_NOTES/<versione>.md`;
3. `pwsh tools/release.ps1` (genera ZIP, checksum e alias con nome stabile);
4. `pwsh site/tools/site_update.ps1` (aggiorna la versione mostrata sul sito);
5. pubblica il tag `v<versione>`: la workflow `release.yml` crea la release GitHub.

## Dove mettere gli screenshot

`site/assets/img/`. Usa PNG, larghezza 1200–1600 px, compressi.
Rinomina in modo descrittivo (`dashboard-dark.png`, `app-motore.png`).

Prima di committare uno screenshot: nessun IP, SSID, MAC, token, percorso utente o dato
personale deve essere leggibile nell'immagine.
