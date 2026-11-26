# AiLocalVoiceServer — sito

Sito statico del progetto, bilingue IT/EN, senza build.

## Avvio locale

```powershell
py -m http.server 8765 --directory site
```

Poi apri <http://localhost:8765>.

> Con `file://` i moduli ES non si caricano: serve un server HTTP.

## Struttura

```
site/
├── index.html            home
├── device.html           app Android
├── webpage.html          dashboard web
├── api.html              endpoint
├── tech.html             architettura + diagrammi
├── docs.html             build e rilascio
├── README.md             questa pagina (IT)
├── README.en.md          English
├── SITE_GOVERNANCE.md    regole di manutenzione
├── UPDATE.md             procedura di aggiornamento
├── tools/site_update.ps1 rigenera assets/stats.js
└── assets/
    ├── style.css         design system
    ├── site.js           nav, i18n, tema, contatori, reveal, lightbox
    ├── i18n.js           dizionario IT/EN
    ├── stats.js          GENERATO
    ├── favicon.svg
    └── img/              screenshot
```

## Regole

- Pagine statiche, nessun build.
- Bilingue: `.it` / `.en` per il contenuto, `data-i18n` per i controlli.
- Tema chiaro/scuro persistito in `localStorage`.
- `stats.js` si rigenera con `tools/site_update.ps1`, non a mano.
- Niente dati sensibili in file o screenshot.