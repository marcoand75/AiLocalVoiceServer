# AiLocalVoiceServer — website

Static project website, bilingual IT/EN, no build step.

## Local run

```powershell
py -m http.server 8765 --directory site
```

Then open <http://localhost:8765>.

> With `file://` ES modules do not load: an HTTP server is required.

## Structure

```
site/
├── index.html            home
├── device.html           Android app
├── webpage.html          web dashboard
├── api.html              endpoints
├── tech.html             architecture + diagrams
├── docs.html             build and release
├── README.md             Italian
├── README.en.md          this page
├── SITE_GOVERNANCE.md    maintenance rules
├── UPDATE.md             update procedure
├── tools/site_update.ps1 regenerates assets/stats.js
└── assets/
    ├── style.css         design system
    ├── site.js           nav, i18n, theme, counters, reveal, lightbox
    ├── i18n.js           IT/EN dictionary
    ├── stats.js          GENERATED
    ├── favicon.svg
    └── img/              screenshots
```

## Rules

- Static pages, no build.
- Bilingual: `.it` / `.en` for content, `data-i18n` for controls.
- Light/dark theme persisted in `localStorage`.
- `stats.js` is regenerated with `tools/site_update.ps1`, never by hand.
- No sensitive data in files or screenshots.