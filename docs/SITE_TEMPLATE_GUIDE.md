# Guida al layout del sito statico (riutilizzabile in un altro progetto)

Questa guida descrive **come è costruito il sito in `site/`**, in modo che lo stesso layout,
la stessa struttura e gli stessi componenti possano essere replicati in un altro progetto senza
partire da zero.

Non è specifica di Sparky-ESP32: dove serve, il testo indica cosa cambiare.
Per le regole di governance del progetto corrente vedi [`SITE_GOVERNANCE.md`](SITE_GOVERNANCE.md).

---

## 0. Riepilogo in 30 secondi

| Scelta | Cosa significa |
|---|---|
| **Statico, nessun build** | solo HTML + CSS + JS via `<script type="module">`; si apre con un server HTTP, non con `file://` |
| **Una cartella per asset** | `assets/style.css`, `assets/site.js`, `assets/i18n.js`, `assets/stats.js`, `assets/favicon.svg`, `img/` |
| **Shell HTML vuota** | ogni pagina ha solo `<header id="site-header"></header>` e il contenuto; la nav è generata da JS |
| **Token CSS** | tutto il tema vive in `:root` + `[data-theme="light"]`; nessuna regola colore cablata |
| **Bilingue** | `<span class="it">…</span><span class="en">…</span>` per il contenuto, `data-i18n` per i controlli |
| **Tema chiaro/scuro** | `data-theme` su `<html>` + `localStorage` |
| **Motion controllata** | reveal allo scroll con `IntersectionObserver`, tutto disattivato da `prefers-reduced-motion` |
| **Immagine = lightbox** | ogni screenshot si apre ingrandito (modulo in `site.js`) |

---

## 1. Struttura delle cartelle

```
my-site/
├── index.html            home / overview
├── device.html           sezione A (hardware + schermate)
├── webpage.html          sezione B (interfaccia utente)
├── api.html              riferimento API
├── tech.html             approfondimento tecnico (+ diagrammi)
├── docs.html             documentazione / procedura
├── README.md             descrizione progetto (IT)
├── README.en.md          descrizione progetto (EN)
├── SITE_GOVERNANCE.md    regole di manutenzione del sito
├── tools/
│   └── site_update.ps1   rigenera assets/stats.js
└── assets/
    ├── style.css         design system completo
    ├── site.js           nav, i18n, tema, contatori, reveal, lightbox
    ├── i18n.js           dizionario IT/EN (DICT)
    ├── stats.js          GENERATO, non si modifica a mano
    ├── favicon.svg
    └── img/              screenshot e immagini
```

Regola d'oro: **le pagine sono statiche**. Nessun passaggio di build, nessun server-side.
Si caricano su GitHub Pages, Vercel o Netlify, oppure con un semplice server locale:

```powershell
py -m http.server 8765 --directory my-site     # Windows
python3 -m http.server 8765 --directory my-site # Linux/macOS
```

> Con `file://` i moduli ES non si caricano: serve sempre un server HTTP.

---

## 2. Design system: i token del tema

Tutto il tema è in testa a `assets/style.css`. Cambia qui i colori, non nelle regole.

```css
:root {
  color-scheme: dark;
  --bg: #070a10;
  --bg-2: #0b1018;
  --surface: #111820;
  --surface-2: #161e2a;
  --surface-3: #1c2536;
  --line: #1e2738;
  --line-2: #273347;
  --line-3: #314058;
  --ink: #e8eef6;
  --ink-2: #b8c4d6;
  --muted: #6b7f99;
  --faint: #4a5d76;
  --accent: #35e0ff;
  --accent-dim: #1fa8c4;
  --accent-ink: #031218;
  --accent-soft: rgba(53,224,255,.10);
  --accent-glow: rgba(53,224,255,.25);
  --teal: #37d4a0;
  --teal-soft: rgba(55,212,160,.12);
  --amber: #ffb020;
  --amber-soft: rgba(255,176,32,.12);
  --red: #ff4030;
  --red-soft: rgba(255,64,48,.12);
  --radius: 14px;
  --radius-sm: 10px;
  --radius-lg: 24px;
  --shadow: 0 2px 4px rgba(0,0,0,.4), 0 12px 40px rgba(0,0,0,.3);
  --shadow-sm: 0 1px 3px rgba(0,0,0,.35);
  --glow: 0 0 30px var(--accent-soft), inset 0 0 1px var(--accent-glow);
  --font: "Segoe UI Variable Text", "Segoe UI", system-ui, -apple-system, "Helvetica Neue", Arial, sans-serif;
  --mono: "Cascadia Mono", "JetBrains Mono", ui-monospace, "SF Mono", Consolas, monospace;
  --max: 1200px;
}

[data-theme="light"] {
  color-scheme: light;
  --bg: #eef2f8; --bg-2: #e5ebf4; --surface: #fff; --surface-2: #f0f4fb; --surface-3: #e6ecf5;
  --line: #c8d2e2; --line-2: #b8c4d6; --line-3: #a8b6ca;
  --ink: #0d1520; --ink-2: #2a3848; --muted: #5a6d84; --faint: #8a9ab0;
  --accent: #0ea5c9; --accent-ink: #f0fdfa; --accent-soft: rgba(14,165,201,.08); --accent-glow: rgba(14,165,201,.18);
  --teal: #0d9488; --teal-soft: rgba(13,148,136,.10);
  --amber: #d97706; --amber-soft: rgba(217,119,6,.10);
  --red: #dc2626; --red-soft: rgba(220,38,38,.10);
  --shadow: 0 1px 3px rgba(13,21,32,.08), 0 8px 24px rgba(13,21,32,.06);
  --shadow-sm: 0 1px 2px rgba(13,21,32,.06);
}
```

**Cosa cambiare in un altro progetto**

1. `--accent` (e `--accent-dim/-soft/-glow`): il colore del brand. Le varianti `*_soft`/`glow` sono la stessa tinta in RGBA.
2. `--bg`, `--surface`, `--line`: la scala di grigi/viola dello sfondo.
3. `--teal` / `--amber` / `--red`: colori di stato (ok / warning / errore).
4. `--font` e `--mono`: le due famiglie.
5. `--max`: la larghezza massima del contenuto (qui 1200 px).

**Sfondo ambientale** (opzionale, dà profondità):

```css
body { margin: 0; color: var(--ink); background: var(--bg);
  font: 16px/1.65 var(--font); -webkit-font-smoothing: antialiased;
  text-rendering: optimizeLegibility; overflow-x: hidden; min-height: 100vh; }
body::before {
  content: ""; position: fixed; inset: 0; pointer-events: none; z-index: 0;
  background: radial-gradient(ellipse 800px 500px at 80% -10%, rgba(53,224,255,.06) 0%, transparent 60%),
              radial-gradient(ellipse 600px 400px at 5% 30%, rgba(55,212,160,.04) 0%, transparent 55%),
              radial-gradient(ellipse 500px 300px at 90% 80%, rgba(176,124,255,.04) 0%, transparent 50%);
}
.wrap { max-width: var(--max); margin: 0 auto; padding: 0 24px; position: relative; z-index: 1; }
```

---

## 3. Struttura di una pagina

Ogni pagina segue lo stesso scheletro. È volutamente minimale: la nav è generata da `site.js`,
quindi l'HTML non contiene link di navigazione.

```html
<!doctype html>
<html lang="it">
<head>
  <meta charset="utf-8">
  <meta name="viewport" content="width=device-width, initial-scale=1">
  <title data-i18n-title="home.title">Titolo — Progetto</title>
  <meta name="description" data-i18n-description="home.meta" content="Descrizione breve della pagina.">
  <link rel="icon" href="assets/favicon.svg" type="image/svg+xml">
  <link rel="stylesheet" href="assets/style.css">
</head>
<body>
  <header class="top" id="site-header"></header>

  <main id="main-content">

    <!-- ===== HERO ===== -->
    <section class="hero wrap reveal">
      <div>
        <h1>Nome<span class="accent">-Progetto</span></h1>
        <p class="lead">
          <span class="it">Testo di apertura in italiano.</span>
          <span class="en">Opening text in English.</span>
        </p>
        <div class="cta">
          <a class="btn primary" href="sezione-a.html"><span data-i18n="home.cta.a">Vai alla sezione A</span></a>
          <a class="btn" href="sezione-b.html">Sezione B</a>
          <a class="btn ghost" href="tech.html">Come funziona</a>
        </div>
        <div class="badges">
          <span class="badge"><b>Stack</b> ESP32-S3</span>
          <span class="badge"><b>Licenza</b> MIT</span>
        </div>
      </div>
      <div class="hero-face-wrap reveal" style="transition-delay:.15s">
        <div class="hero-face-frame">
          <img src="img/hero.png" alt="Schermata principale" style="display:block;width:100%;border-radius:16px">
        </div>
      </div>
    </section>

    <!-- ===== SEZIONE ===== -->
    <section id="sezione" class="wrap">
      <div class="section-head reveal">
        <div><h2><span class="it">Titolo sezione</span><span class="en">Section title</span></h2></div>
        <p class="section-lead"><span class="it">Sottotitolo esplicativo.</span><span class="en">Explanatory subtitle.</span></p>
      </div>

      <div class="grid g3 reveal-stagger">
        <article class="card">
          <h3>Card 1</h3>
          <p>Testo della card.</p>
        </article>
      </div>
    </section>

  </main>

  <footer>
    <div class="row wrap">
      <span>Nome-Progetto — <span data-i18n="footer.site">Sito di progetto</span>.</span>
      <span><span class="pill">MIT</span></span>
    </div>
  </footer>

  <script src="assets/stats.js"></script>
  <script src="assets/i18n.js" type="module"></script>
  <script src="assets/site.js" type="module"></script>
</body>
</html>
```

**Punti da rispettare**

- `<html lang="it">` è il valore iniziale: `site.js` lo aggiorna in base alla lingua scelta.
- `data-i18n-title` / `data-i18n-description` traducono `<title>` e `meta description`.
- Il `<header>` è **vuoto**: non aggiungere link a mano, verrebbero duplicati.
- `<main id="main-content">` è il bersaglio dello skip-link.
- Le tre righe `<script>` finali sono sempre le stesse, nell'ordine: `stats.js` (generato),
  `i18n.js` (modulo), `site.js` (modulo).
- Le sezioni usano `.wrap` per essere centrate e larghe `--max`.

---

## 4. Layout: misure, griglie, breakpoint

| Elemento | Regola | Note |
|---|---|---|
| Contenitore | `.wrap { max-width: var(--max); padding: 0 24px }` | `--max` = 1200 px |
| Sezione | `section { padding: 52px 0 }` | `main > section` ha un bordo separatore |
| Hero | `grid-template-columns: 1.1fr .9fr; gap: 48px; padding: 80px 0 56px` | sotto 900 px → 1 colonna |
| Intestazione sezione | `grid-template-columns: minmax(0,1fr) minmax(220px,.55fr); gap: 28px; align-items: end` | titolo a sinistra, sottotitolo a destra |
| Testo + colonna | `.prose-grid { 1.4fr / .6fr; gap: 24px }` | sotto 860 px → 1 colonna |
| Griglia generica | `.g2` `.g3` `.g4` `.g5` | 2 col < 960 px, 1 col < 600 px |
| Galleria | `.gallery` = 3 col → 2 col < 860 px → 1 col < 560 px | `.gallery.g2` / `.g4` per 2 o 4 colonne |
| Tabella | `.table-wrap { overflow-x: auto }` + `table { min-width: 640px }` | scroll orizzontale interno, non della pagina |
| Statistiche | `.stats-row { repeat(auto-fit, minmax(140px,1fr)) }` | |
| KPI | `.kpis { repeat(auto-fill, minmax(140px,1fr)) }` | |
| Callout | `.callout-grid` 3 col → 1 col < 820 px | |

**Breakpoint usati**: 1180 (nav compatta), 980 (menu a tendina), 960 (griglie a 2 col),
860 (galleria/prose a 2 o 1 col), 820 (callout a 1 col), 760 (section-head a 1 col),
600 (griglie a 1 col), 560 (galleria a 1 col, brand compattato).

**Tipografia fluida** (evita media query per i titoli):

```css
h1 { font-size: clamp(34px, 5.5vw, 60px); line-height: 1.02; letter-spacing: -.035em; }
h2 { font-size: clamp(22px, 3.2vw, 32px); letter-spacing: -.02em; }
.lead { font-size: clamp(15px, 1.8vw, 18px); max-width: 600px; }
```

---

## 5. Header e navigazione

La nav è generata da `buildNav()` in `assets/site.js`. Basta elencare le voci in `NAV_ITEMS`:

```js
const NAV_ITEMS = [
  { id: 'home',   key: 'nav.home',   href: 'index.html' },
  { id: 'device', key: 'nav.device', href: 'device.html' },
  { id: 'repo',   key: 'nav.repo',   href: 'https://github.com/…', external: true },
];
```

- `id` serve a riconoscere la pagina corrente (mappa `PAGE_BY_FILE`).
- `key` è la chiave del dizionario i18n per l'etichetta.
- `external: true` aggiunge `target="_blank" rel="noopener noreferrer"`.

La voce attiva riceve `aria-current="page"` e la classe `.active` (colore accent + underline sfumato).

**Breakpoint del menu**

- ≥ 981 px: link in riga (`display: flex`).
- ≤ 980 px: i link diventano un pannello a tendina (`.nav-links.open`), aperto dal `.menu-toggle`.
- ≤ 560 px: brand compattato (solo il marchio), testo del toggle tema nascosto.

**Controlli in alto a destra**: selettore lingua (`#langBtn`) e toggle tema (`#themeBtn`),
entrambi con `aria-label` e `title` tradotti.

---

## 6. Componenti disponibili

| Classe | Uso |
|---|---|
| `.top`, `.nav`, `.brand`, `.brand-mark`, `.dot` | header sticky, marchio, punto pulsante |
| `.nav-links`, `.nav-link.active` | elenco voci di navigazione |
| `.ctrl-btn`, `.lang-btn`, `.theme-btn`, `.theme-icon`, `.menu-toggle` | pulsanti di controllo |
| `.skip-link` | salto al contenuto (visibile solo da tastiera) |
| `.hero`, `.hero h1 .accent`, `.lead`, `.cta`, `.badges`, `.badge` | blocco di apertura |
| `.hero-face-wrap`, `.hero-face-frame` | cornice per immagine animata o screenshot |
| `section`, `.section-head`, `.section-lead`, `.area h3` | ritmo delle sezioni |
| `.btn`, `.btn.primary`, `.btn.ghost`, `.btn.sm` | pulsanti |
| `.grid.g2/.g3/.g4/.g5`, `.card` | griglie e card |
| `.gallery`, `.gallery.g2`, `.gallery.g4`, `.shot` + `figcaption` | gallerie di screenshot |
| `.stats-row`, `.stat` | contatori animati |
| `.panel`, `.panel-h`, `.panel-b` | pannello con intestazione |
| `.kpis`, `.kpi.ok/.warn/.accent` | righe di indicatori |
| `.rows`, `.row`, `.r-label`, `.r-value.mono` | coppie etichetta/valore |
| `.chips`, `.chip`, `.method.get/.post/.del` | etichette e verbi HTTP |
| `code`, `pre`, `pre.ex`, `.mono`, `.small`, `.muted` | codice |
| `.api-grp` (`<details><summary>`) | gruppi di endpoint richiudibili |
| `.note`, `.note.warn`, `.note.err`, `.note.ok` | riquadri di nota |
| `.prose`, `.prose-grid`, `.feature-list`, `.table-wrap`, `.callout-grid` | testo lungo, tabelle, elenchi |
| `.link-grid`, `.link-card`, `.process`, `.process-step`, `.timeline` | link rapidi, passaggi, cronologia |
| `.reveal`, `.reveal-stagger` | animazione d'ingresso |
| `.lightbox*`, `.zoom-badge`, `.is-zoomable` | lightbox immagini |

---

## 7. Il modulo condiviso `assets/site.js`

Ordine di inizializzazione (in `init()`):

```js
async function init() {
  buildNav();          // genera header + nav, menu mobile, toggle lingua/tema
  initHeroFaces();     // avvia eventuali canvas [data-hero-face]
  await loadStats();   // carica assets/stats.js con cache-busting
  initCounters();      // anima i [data-key] quando entrano nel viewport
  initReveals();       // .reveal / .reveal-stagger
  initLightbox();      // immagini ingrandibili
  applyLang();         // applica la lingua salvata
  applyTheme();        // applica il tema salvato
}
```

Funzioni e responsabilità:

| Funzione | Cosa fa |
|---|---|
| `buildNav()` | scrive l'header (skip-link, brand, menu, toggle) e attacca gli handler |
| `applyLang()` / `toggleLang()` | traduce `[data-i18n]`, `[data-i18n-title]`, `[data-i18n-description]`, `[data-i18n-attr]`, aggiorna `html[lang]`, salva in `localStorage` |
| `applyTheme()` / `toggleTheme()` | imposta `documentElement.dataset.theme`, aggiorna etichette, salva in `localStorage` |
| `initCounters()` | legge `window.SITE_STATS` e anima i `[data-key]` con easing cubico |
| `initReveals()` | aggiunge `.visible` quando l'elemento entra nel viewport |
| `initLightbox()` | vedi §10 |
| `loadStats()` | inietta `assets/stats.js?v=<timestamp>` (evita la cache) |

Eventi emessi (utili per componenti extra, es. i diagrammi):

- `sparky:languagechange` con `detail.language`
- `sparky:themechange` con `detail.theme`

API pubblica per debug o integrazioni:

```js
window.SparkySite.language          // 'it' | 'en'
window.SparkySite.theme             // 'dark' | 'light'
window.SparkySite.toggleLanguage()
window.SparkySite.toggleTheme()
```

---

## 8. Bilingue IT/EN

Due meccanismi, da usare insieme.

**A. Controlli globali e testi brevi → `data-i18n`**

```html
<a class="nav-link" data-i18n="nav.home">Home</a>
<button data-i18n-attr="aria-label:nav.label">Menu</button>
<title data-i18n-title="home.title">Titolo</title>
<meta name="description" data-i18n-description="home.meta" content="…">
```

Nel dizionario:

```js
const DICT = {
  it: {
    "nav.home": "Home",
    "nav.label": "Navigazione principale",
    "home.title": "Titolo — Progetto",
    "home.meta": "Descrizione in italiano.",
  },
  en: {
    "nav.home": "Home",
    "nav.label": "Primary navigation",
    "home.title": "Title — Project",
    "home.meta": "Description in English.",
  },
};
export { DICT };
```

**B. Contenuto → coppie `.it` / `.en`**

```html
<h2>
  <span class="it">Titolo sezione</span>
  <span class="en">Section title</span>
</h2>
```

Il CSS mostra solo la coppia della lingua attiva:

```css
html[lang="en"] .it { display: none !important; }
html[lang="it"] .en { display: none !important; }
```

**Persistenza**: `localStorage` con chiave **`sparky_lang`**.
**Rilevamento iniziale**: lingua del browser (`navigator.language`), con fallback `en`.

> In un altro progetto rinomina la chiave (`myproj_lang`) per non interferire con altri siti
> serviti dallo stesso host.

---

## 9. Tema chiaro/scuro

- Il tema si applica con `document.documentElement.dataset.theme = 'dark' | 'light'`.
- Il CSS reagisce a `[data-theme="light"]` sovrascrivendo i token.
- Persistenza: `localStorage` con chiave **`sparky_theme`**.
- Il bottone `#themeBtn` mostra un pallino colorato (`--accent` in scuro, `--ink-2` in chiaro).

**Attenzione agli overlay**: modali e lightbox stanno su uno sfondo scuro fisso.
Se usano i token del tema, in modalità chiara il testo diventa scuro su scuro.
Soluzione: palette esplicita per i componenti modali (vedi §10).

---

## 10. Lightbox delle immagini

Ogni immagine dentro `<main>` (tranne quelle dentro un link o con `data-zoom="off"`) diventa
ingrandibile. Implementazione in `initLightbox()`.

**Comportamento**

- Click, `Invio` o `Spazio` sull'immagine → apre la modale.
- `←` / `→` → immagine precedente/successiva; `Esc` → chiude.
- La didascalia è il clone del `figcaption` della figura (quindi segue IT/EN).
- Contatore `n / totale`; focus sul bottone di chiusura, focus trap con `Tab`,
  ritorno del focus all'immagine alla chiusura.
- Scroll della pagina bloccato con `body.lightbox-open`.
- **Toggle 100%**: sulle immagini più grandi del viewport, un click sull'immagine
  passa da "adattata" a dimensioni reali (con scroll interno).

**Regole di robustezza (importanti)**

1. Seleziona `main img`, **escludendo** `image.closest('a')`: non hijackare i link.
2. Clona i **figli** del `figcaption`, non l'elemento `figcaption` (altrimenti ottieni
   un `figcaption` annidato, HTML non valido).
3. Per le immagini piccole ingrandite (es. screenshot 368×448) usa
   `image-rendering: pixelated` **solo quando la scala è > 1**: i pixel restano nitidi.
   Per le immagini ridimensionate verso il basso lascia `image-rendering: auto`.
4. Non usare un `::after` per il badge di zoom se il contenitore ha già `::before`/`::after`
   (es. cornici con effetti): useresti la stessa pseudo-routine e cancelleresti l'effetto.
   Usa un elemento reale `<span class="zoom-badge">`.
5. Palette fissa per la modale (non i token del tema):

```css
.lightbox-backdrop { background: rgba(3,7,13,.88); backdrop-filter: blur(10px); }
.lightbox-caption  { color: #d8e2ee; }          /* non var(--ink-2) */
.lightbox-caption b { color: #ffffff; }
.lightbox-btn       { background: rgba(10,17,27,.82); color: #e8eef6;
                      border: 1px solid rgba(255,255,255,.2); }
.lightbox-counter,
.lightbox-hint      { color: #93a6bb; }
```

6. Rispetta `prefers-reduced-motion` (disattiva le animazioni di apertura).

**CSS essenziale**

```css
.is-zoomable { cursor: zoom-in; transition: filter .2s, box-shadow .2s; }
.is-zoomable:hover, .is-zoomable:focus-visible { filter: brightness(1.08); }
.has-zoom { position: relative; }
.zoom-badge { position: absolute; top: 10px; right: 10px; width: 28px; height: 28px;
  display: grid; place-items: center; border-radius: 50%;
  border: 1px solid var(--line-3); background: rgba(4,10,16,.78);
  opacity: 0; transform: scale(.85); transition: opacity .18s, transform .18s;
  pointer-events: none; z-index: 3; }
.has-zoom:hover .zoom-badge, .has-zoom:focus-within .zoom-badge { opacity: 1; transform: scale(1); }

.lightbox { position: fixed; inset: 0; z-index: 200; display: grid; place-items: center; padding: 24px; }
.lightbox[hidden] { display: none; }
.lightbox-panel { position: relative; z-index: 1; margin: 0; display: flex; flex-direction: column;
  align-items: center; gap: 12px; max-width: 100%; }
.lightbox-image { max-width: 100%; border-radius: var(--radius); background: #000; cursor: zoom-in; }
.lightbox-image.is-upscaled { image-rendering: pixelated; }
.lightbox-panel.is-actual { max-height: 86vh; overflow: auto; }
.lightbox-panel.is-actual .lightbox-image { max-width: none; cursor: zoom-out; }
.lightbox-btn { position: absolute; z-index: 2; width: 42px; height: 42px; display: grid;
  place-items: center; border-radius: 50%; }
.lightbox-close { top: 16px; right: 16px; }
.lightbox-prev  { left: 16px;  top: 50%; transform: translateY(-50%); }
.lightbox-next  { right: 16px; top: 50%; transform: translateY(-50%); }
.lightbox-counter { position: absolute; bottom: 14px; left: 50%; transform: translateX(-50%); }
body.lightbox-open { overflow: hidden; }
@media (prefers-reduced-motion: reduce) {
  .lightbox-backdrop, .lightbox-panel { animation: none; }
}
```

Chiavi i18n da aggiungere: `zoom.open`, `zoom.close`, `zoom.prev`, `zoom.next`,
`zoom.dialog`, `zoom.actual` (IT + EN).

---

## 11. Contatori animati e `stats.js`

`assets/stats.js` è **generato** e non si modifica a mano:

```js
// Generato da tools/site_update.ps1 — non modificare a mano.
window.SITE_STATS = {
  commits: 210,
  files: 296,
  srcFiles: 178,
  webFiles: 39,
  loc: 49522,
  locSrc: 39535,
  locWeb: 9987
};
```

Nel markup:

```html
<div class="stat"><b data-count="0" data-key="commits">0</b><span>commit</span></div>
<div class="stat"><b data-key="loc" data-div="1000" data-suffix="k">0</b><span>righe di codice</span></div>
```

- `data-key` = chiave in `SITE_STATS`.
- `data-div` = divisore (es. 1000 → "49,5").
- `data-suffix` = suffisso (es. `k`).
- L'animazione parte quando l'elemento entra nel viewport (`IntersectionObserver`, soglia 0.3).

**Script di generazione** (adatta i comandi al tuo progetto):

```powershell
# tools/site_update.ps1
$commits = git rev-list --count HEAD
$files   = (git ls-files).Count
# … calcola srcFiles, webFiles, locSrc, locWeb …
$stats = @"
// Generato da tools/site_update.ps1 — non modificare a mano.
window.SITE_STATS = {
  commits: $commits,
  files: $files,
  srcFiles: $srcFiles,
  webFiles: $webFiles,
  loc: $($locSrc + $locWeb),
  locSrc: $locSrc,
  locWeb: $locWeb
};
"@
Set-Content -Path "assets/stats.js" -Value $stats -Encoding UTF8
```

`site.js` lo carica con cache-busting (`assets/stats.js?v=<timestamp>`), così i contatori
si aggiornano anche con asset in cache.

---

## 12. Diagrammi Mermaid (opzionale)

Solo nelle pagine che ne hanno bisogno. In fondo alla pagina:

```html
<script src="assets/stats.js"></script>
<script src="assets/i18n.js" type="module"></script>
<script src="assets/site.js" type="module"></script>
<script type="module">
  import mermaid from 'https://cdn.jsdelivr.net/npm/mermaid@10/dist/mermaid.esm.min.mjs';

  const blocks = Array.from(document.querySelectorAll('pre.mermaid'));
  blocks.forEach((block) => { block.dataset.source = block.textContent.trim(); });

  async function renderDiagrams() {
    const theme = document.documentElement.dataset.theme === 'light' ? 'default' : 'dark';
    mermaid.initialize({
      startOnLoad: false,
      theme,
      securityLevel: 'strict',
      fontFamily: 'Inter, system-ui, sans-serif',
      flowchart: { curve: 'basis', htmlLabels: true },
      sequence: { useMaxWidth: true },
    });
    for (const block of blocks) {
      block.removeAttribute('data-processed');
      block.innerHTML = block.dataset.source;
    }
    try {
      await mermaid.run({ nodes: blocks });
    } catch (error) {
      console.error('mermaid render failed', error);
      for (const block of blocks) {
        if (!block.querySelector('svg')) {
          block.classList.add('mermaid-error');
          block.textContent = block.dataset.source;
        }
      }
    }
  }

  await renderDiagrams();
  document.addEventListener('sparky:themechange', renderDiagrams);
</script>
```

Note:

- `pre.mermaid { display: none; }` nel CSS: se Mermaid non carica, il testo sorgente
  viene comunque mostrato dal fallback (`block.textContent = source`).
- I diagrammi si ridisegnano al cambio tema (`sparky:themechange`).

---

## 13. Accessibilità (già implementata)

- Skip-link "vai al contenuto" (`<a class="skip-link" href="#main-content">`).
- `:focus-visible { outline: 2px solid var(--accent); outline-offset: 3px }`.
- `aria-current="page"` sulla voce di nav attiva.
- Menu mobile con `aria-expanded` e `aria-controls`.
- Toggle lingua/tema con `aria-label` e `title` tradotti.
- Lightbox: `role="dialog"`, `aria-modal="true"`, focus trap, `Esc`, ritorno del focus.
- Immagini con `alt` significativo; canvas `role="img"` + `aria-label`.
- Rispetto di `prefers-reduced-motion` per reveal e lightbox.
- Tabelle larghe dentro `.table-wrap` con scroll interno (nessun overflow di pagina).

---

## 14. Checklist di creazione (in ordine)

1. Crea `assets/` con `style.css` (token + componenti), `site.js`, `i18n.js`, `stats.js`, `favicon.svg`, `img/`.
2. Scegli i token del tema (§2): accento, scala grigi, colori di stato, font.
3. Definisci le pagine e la loro mappa in `PAGE_BY_FILE` e `NAV_ITEMS` (§5, §7).
4. Scrivi il dizionario `DICT` con le chiavi `nav.*`, `lang.*`, `theme.*`, `footer.*` e le chiavi per pagina.
5. Crea `index.html` con lo scheletro (§3): hero + 2-3 sezioni.
6. Duplica lo scheletro per le altre pagine, cambiando `PAGE_BY_FILE`/titoli/contenuto.
7. Aggiungi `stats.js` e lo script di generazione (§11).
8. Aggiungi il lightbox se hai screenshot (§10) e le chiavi `zoom.*`.
9. Aggiungi Mermaid solo dove serve (§12).
10. Verifica con la checklist di revisione (§15).
11. (Opzionale) `README.md` + `README.en.md`, `SITE_GOVERNANCE.md`.
12. Pubblica su GitHub Pages / Vercel / Netlify, oppure servi con `py -m http.server`.

---

## 15. Checklist di revisione (prima di ogni commit)

- [ ] Nessun errore/warning in console su **tutte** le pagine.
- [ ] `node --check assets/site.js` e `node --check assets/i18n.js` → OK.
- [ ] Toggle lingua: IT/EN su tutte le pagine, anche su `<title>` e `meta description`.
- [ ] Toggle tema: chiaro/scuro, anche su lightbox/modali.
- [ ] Lightbox: click apre, `←`/`→` naviga, `Esc` chiude, focus torna all'immagine.
- [ ] Nessun overflow orizzontale a 390 px (tabelle in `.table-wrap`).
- [ ] Immagini tutte caricate (nessuna 404).
- [ ] Diagrammi Mermaid renderizzati senza errori.
- [ ] `stats.js` rigenerato con lo script (non a mano).
- [ ] Nessun dato sensibile (IP/SSID/MAC/token reali) nei file o negli screenshot.
- [ ] Link interni verificati.
- [ ] Commit locale; **niente push senza autorizzazione esplicita**.

---

## 16. Errori da evitare (visti sul campo)

1. **Pseudo-tag nel testo**: stringhe come `<title>`, `<file>`, `<id>`, `<titolo>` dentro il
   contenuto HTML aprono la modalità RCDATA del parser e **tutto il resto della pagina diventa
   testo**. Vanno scritte con entità: `&lt;title&gt;`, `&lt;file&gt;`, ecc.
2. **Strumenti che normalizzano le entità**: alcuni editor/tool di sostituzione trasformano
   `&lt;` in `<`. Per applicare l'escaping usa uno script (Python con `chr(38)`), non un
   banale find/replace.
3. **Pseudo-elementi in conflitto**: se un contenitore usa già `::before`/`::after` per
   effetti (cornici, scanline), non aggiungere un badge con lo stesso pseudo-elemento:
   sovrascriveresti l'effetto. Usa un elemento reale.
4. **Palette degli overlay**: modali e lightbox devono avere colori espliciti, altrimenti
   in tema chiaro il testo eredita il colore scuro e diventa illeggibile sullo sfondo scuro.
5. **`image-rendering: pixelated`**: solo per ingrandimenti (scala > 1) di immagini pixel-art;
   sulle riduzioni usa `auto` per evitare aliasing.
6. **Screenshot `fullPage`**: con animazioni `.reveal` le sezioni non ancora rivelate
   risultano vuote; non è un bug, scorri la pagina prima dello screenshot. Anche l'header
   sticky può lasciare un riquadro bianco: artefatto dello screenshot.
7. **Animazioni in headless**: `requestAnimationFrame` può girare a pochi fps; se il codice
   limita il delta (es. 0.05 s/frame) le animazioni sembrano ferme. Non è un bug del sito.
8. **Chiavi `localStorage` condivise**: usa un prefisso per progetto (`myproj_lang`) per non
   interferire con altri siti sullo stesso host.
9. **`file://`**: i moduli ES non si caricano; serve sempre un server HTTP.
10. **Cache di `stats.js`**: usa il cache-busting (`?v=<timestamp>`) o i contatori restano
    fermi ai valori precedenti.

---

## 17. Mappa di adattamento a un altro progetto

| Elemento | Cosa cambiare |
|---|---|
| `--accent`, `--bg`, `--surface`, `--line` | palette del nuovo brand |
| `--font`, `--mono` | famiglie tipografiche |
| `--max` | larghezza massima contenuto |
| `NAV_ITEMS` + `PAGE_BY_FILE` | pagine e voci di menu |
| `DICT` (IT/EN) | tutte le chiavi testuali |
| `localStorage` `sparky_lang` / `sparky_theme` | prefisso per progetto |
| `brand-name`, `brand-mark` | nome e marchio |
| `favicon.svg`, `img/` | risorse visive |
| `tools/site_update.ps1` | comandi di conteggio del nuovo repo |
| `meta description` / `title` | testi per pagina |
| `README.md` / `README.en.md` | descrizione progetto |

---

## 18. Riferimenti

- Regole di governance del progetto corrente: [`SITE_GOVERNANCE.md`](SITE_GOVERNANCE.md)
- Procedura operativa di aggiornamento: [`site/UPDATE.md`](site/UPDATE.md)
- Design system completo: `site/assets/style.css`
- Modulo condiviso: `site/assets/site.js`
- Dizionario bilingue: `site/assets/i18n.js`