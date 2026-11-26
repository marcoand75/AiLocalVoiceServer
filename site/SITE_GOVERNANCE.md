# Governance del sito

## Principi

1. **Statico**: solo HTML + CSS + JS. Nessun framework, nessun build.
2. **Bilingue**: ogni pagina ha contenuto IT e EN. Nessun testo solo in una lingua.
3. **Token**: i colori vivono in `:root` e `[data-theme="light"]`. Non cablare colori nelle regole.
4. **Accessibilità**: skip-link, focus-visible, `aria-current`, focus trap nel lightbox.
5. **Privacy**: nessuno screenshot o file deve contenere IP, SSID, MAC, token o dati reali.

## Prima di ogni commit

- [ ] `node --check assets/site.js` e `node --check assets/i18n.js`
- [ ] IT/EN su tutte le pagine, anche `<title>` e `meta description`
- [ ] Tema chiaro/scuro, anche su lightbox
- [ ] Nessun overflow orizzontale a 390 px
- [ ] Immagini caricate (nessun 404)
- [ ] Diagrammi Mermaid renderizzati
- [ ] `stats.js` rigenerato con lo script
- [ ] Link interni verificati

## Publishing

Il sito è servibile da GitHub Pages, Vercel, Netlify o da un server locale.
Non richiede dipendenze.