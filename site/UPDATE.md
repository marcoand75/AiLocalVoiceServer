# Aggiornamento del sito

1. Modifica le pagine in `site/`.
2. Aggiorna il dizionario `assets/i18n.js` se aggiungi chiavi.
3. Rigenera i contatori:

   ```powershell
   pwsh site/tools/site_update.ps1
   ```

4. Verifica con un server locale:

   ```powershell
   py -m http.server 8765 --directory site
   ```

5. Controlla IT/EN, tema, lightbox, responsive.
6. Commit.

## Dove mettere gli screenshot

`site/assets/img/`. Usa PNG, larghezza 1200–1600 px, compressi.
Rinomina in modo descrittivo (`dashboard-dark.png`, `app-motore.png`).