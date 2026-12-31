/* ==========================================================================
   AiLocalVoiceServer — modulo condiviso del sito
   Menu unificato (header + indice di pagina + footer), i18n, tema,
   contatori, reveal, lightbox.
   ========================================================================== */

const LANG_KEY = 'ailocal_lang';
const THEME_KEY = 'ailocal_theme';

const NAV_ITEMS = [
  { id: 'home',   key: 'nav.home',    href: 'index.html' },
  { id: 'device', key: 'nav.device',  href: 'device.html' },
  { id: 'web',    key: 'nav.web',     href: 'webpage.html' },
  { id: 'api',    key: 'nav.api',     href: 'api.html' },
  { id: 'tech',   key: 'nav.tech',    href: 'tech.html' },
  { id: 'docs',   key: 'nav.docs',    href: 'docs.html' },
  { id: 'repo',   key: 'nav.repo',    href: 'https://github.com/marcoand75/AiLocalVoiceServer', external: true },
];

const PAGE_BY_FILE = {
  'index.html': 'home',
  'device.html': 'device',
  'webpage.html': 'web',
  'api.html': 'api',
  'tech.html': 'tech',
  'docs.html': 'docs',
};

/* Below this width the header links become a drop-down panel (see style.css). */
const MOBILE_BREAKPOINT = 980;

const state = { language: 'it', theme: 'dark' };

/* The sections of the current page: filled by buildPageMenu(). */
const pageMenuEntries = [];

/* ---------- helpers ---------- */

function currentPageId() {
  const file = location.pathname.split('/').pop() || 'index.html';
  return PAGE_BY_FILE[file] || '';
}

function t(key, fallback = '') {
  return DICT[state.language]?.[key] ?? fallback;
}

/* ---------- i18n ---------- */

function applyLang(lang) {
  state.language = lang;
  document.documentElement.lang = lang;

  document.querySelectorAll('[data-i18n]').forEach((el) => {
    const value = DICT[lang]?.[el.dataset.i18n];
    if (value == null) return;
    // Alcune traduzioni contengono markup (per esempio <span class="accent">).
    // Il contenuto arriva dal dizionario statico del sito, quindi è attendibile:
    // con textContent i tag comparirebbero come testo letterale.
    if (value.includes('<')) el.innerHTML = value;
    else el.textContent = value;
  });

  document.querySelectorAll('[data-i18n-title]').forEach((el) => {
    const value = DICT[lang]?.[el.dataset.i18nTitle];
    if (value != null) el.textContent = value;
  });

  document.querySelectorAll('[data-i18n-description]').forEach((el) => {
    const value = DICT[lang]?.[el.dataset.i18nDescription];
    if (value != null) el.setAttribute('content', value);
  });

  document.querySelectorAll('[data-i18n-attr]').forEach((el) => {
    // formato: "attr:value,attr2:value2"
    el.dataset.i18nAttr.split(',').forEach((pair) => {
      const [attr, key] = pair.split(':');
      const value = DICT[lang]?.[key?.trim()];
      if (attr && value != null) el.setAttribute(attr.trim(), value);
    });
  });

  const langBtn = document.getElementById('langBtn');
  if (langBtn) {
    langBtn.textContent = lang === 'it' ? 'EN' : 'IT';
    langBtn.setAttribute('aria-label', t('lang.label', 'Language'));
    langBtn.title = t('lang.label', 'Language');
  }

  updatePageMenuLabels();
  updateFooterNav();
  refreshLightboxLabels();

  const themeBtn = document.getElementById('themeBtn');
  if (themeBtn) {
    const label = state.theme === 'dark'
      ? t('theme.toLight', 'Light theme')
      : t('theme.toDark', 'Dark theme');
    themeBtn.setAttribute('aria-label', label);
    themeBtn.title = label;
  }

  try { localStorage.setItem(LANG_KEY, lang); } catch { /* storage off */ }
  document.dispatchEvent(new CustomEvent('ailocal:languagechange', { detail: { language: lang } }));
}

function toggleLang() {
  applyLang(state.language === 'it' ? 'en' : 'it');
}

/* ---------- tema ---------- */

function applyTheme(theme) {
  state.theme = theme;
  document.documentElement.dataset.theme = theme;

  const btn = document.getElementById('themeBtn');
  if (btn) {
    const label = theme === 'dark'
      ? t('theme.toLight', 'Light theme')
      : t('theme.toDark', 'Dark theme');
    btn.setAttribute('aria-label', label);
    btn.title = label;
  }

  try { localStorage.setItem(THEME_KEY, theme); } catch { /* storage off */ }
  document.dispatchEvent(new CustomEvent('ailocal:themechange', { detail: { theme } }));
}

function toggleTheme() {
  applyTheme(state.theme === 'dark' ? 'light' : 'dark');
}

/* ---------- header: menu unificato ---------- */

function navLinksMarkup(current) {
  return NAV_ITEMS.map((item) => {
    const isActive = item.id === current;
    const active = isActive ? ' active' : '';
    const currentAttr = isActive ? ' aria-current="page"' : '';
    const external = item.external ? ' target="_blank" rel="noopener noreferrer"' : '';
    const label = t(item.key, item.id);
    return `<a class="nav-link${active}" href="${item.href}"${external}${currentAttr} data-i18n="${item.key}">${label}</a>`;
  }).join('');
}

function buildNav() {
  const header = document.getElementById('site-header');
  if (!header) return;

  const current = currentPageId();

  header.innerHTML = `
    <a class="skip-link" href="#main-content" data-i18n="nav.skip">Vai al contenuto</a>
    <div class="nav wrap">
      <a class="brand" href="index.html">
        <span class="brand-mark">AI</span>
        <span class="brand-name">AiLocalVoiceServer</span>
        <span class="dot" aria-hidden="true"></span>
      </a>
      <nav class="nav-links" id="navLinks" data-i18n-attr="aria-label:nav.label"
           aria-label="${t('nav.label', 'Main navigation')}">
        ${navLinksMarkup(current)}
      </nav>
      <div class="nav-actions">
        <button class="ctrl-btn lang-btn" id="langBtn" type="button" aria-label="Language">EN</button>
        <button class="ctrl-btn theme-btn" id="themeBtn" type="button" aria-label="Theme">
          <span class="theme-icon" aria-hidden="true"></span>
        </button>
        <button class="ctrl-btn menu-toggle" id="menuToggle" type="button"
                data-i18n-attr="aria-label:nav.menu"
                aria-label="${t('nav.menu', 'Menu')}"
                aria-expanded="false" aria-controls="navLinks">
          <span class="menu-icon" aria-hidden="true">&#9776;</span>
        </button>
      </div>
    </div>`;

  document.getElementById('langBtn')?.addEventListener('click', toggleLang);
  document.getElementById('themeBtn')?.addEventListener('click', toggleTheme);

  const toggle = document.getElementById('menuToggle');
  const navLinks = document.getElementById('navLinks');
  const nav = header.querySelector('.nav');
  if (!toggle || !navLinks) return;

  const setOpen = (open) => {
    navLinks.classList.toggle('open', open);
    toggle.setAttribute('aria-expanded', String(open));
    const icon = toggle.querySelector('.menu-icon');
    if (icon) icon.innerHTML = open ? '&#10005;' : '&#9776;';
  };

  toggle.addEventListener('click', () => {
    setOpen(!navLinks.classList.contains('open'));
  });

  // A link closes the panel: on mobile the target page must not stay covered.
  navLinks.addEventListener('click', (e) => {
    if (e.target.closest('a')) setOpen(false);
  });

  document.addEventListener('keydown', (e) => {
    if (e.key === 'Escape' && navLinks.classList.contains('open')) {
      setOpen(false);
      toggle.focus();
    }
  });

  document.addEventListener('click', (e) => {
    if (!navLinks.classList.contains('open')) return;
    if (nav && !nav.contains(e.target)) setOpen(false);
  });

  window.addEventListener('resize', () => {
    if (window.innerWidth > MOBILE_BREAKPOINT) setOpen(false);
  });
}

/* ---------- indice della pagina (menu comune a tutte le pagine) ---------- */

function sectionLabel(section) {
  const heading = section.querySelector('h1, h2');
  if (!heading) return { key: null, it: '', en: '', text: '' };
  return {
    key: heading.dataset.i18n || null,
    it: heading.querySelector('.it')?.textContent?.trim() || '',
    en: heading.querySelector('.en')?.textContent?.trim() || '',
    text: heading.textContent.trim(),
  };
}

function buildPageMenu() {
  const main = document.getElementById('main-content');
  const header = document.getElementById('site-header');
  if (!main || !header) return;

  // Only the sections with an id take part in the index; the hero (the first one)
  // is the page title and is not listed.
  const sections = Array.from(main.querySelectorAll(':scope > section[id]'));
  if (sections.length < 2) return;

  const list = sections.map((section) => {
    const label = sectionLabel(section);
    return `<li><a href="#${section.id}" data-page-section="${section.id}">${label.text}</a></li>`;
  }).join('');

  const nav = document.createElement('nav');
  nav.className = 'page-menu';
  nav.id = 'pageMenu';
  nav.setAttribute('aria-label', t('pageMenu.label', 'Sections of this page'));
  nav.innerHTML = `
    <div class="wrap page-menu-inner">
      <span class="page-menu-title" data-i18n="pageMenu.title">Indice</span>
      <ul class="page-menu-list">${list}</ul>
    </div>`;

  header.after(nav);

  pageMenuEntries.length = 0;
  sections.forEach((section) => {
    const link = nav.querySelector(`[data-page-section="${section.id}"]`);
    if (!link) return;
    pageMenuEntries.push({ id: section.id, link, ...sectionLabel(section) });
  });

  updatePageMenuLabels();
  initPageMenuSpy();
}

function updatePageMenuLabels() {
  const nav = document.getElementById('pageMenu');
  if (nav) nav.setAttribute('aria-label', t('pageMenu.label', 'Sections of this page'));

  for (const entry of pageMenuEntries) {
    let label = entry.text;
    if (entry.key) label = t(entry.key, entry.text);
    else if (state.language === 'en' && entry.en) label = entry.en;
    else if (entry.it) label = entry.it;
    entry.link.textContent = label;
  }
}

/* Scroll spy: the link of the section in view is marked as current. */
function initPageMenuSpy() {
  if (!pageMenuEntries.length) return;

  let ticking = false;
  const update = () => {
    ticking = false;

    const offset = 140; // header (62) + page menu (52) + a little room
    let currentId = pageMenuEntries[0].id;
    for (const entry of pageMenuEntries) {
      const el = document.getElementById(entry.id);
      if (!el) continue;
      if (el.getBoundingClientRect().top - offset <= 0) currentId = entry.id;
    }

    // At the bottom of the page the last section is the current one.
    if (window.innerHeight + window.scrollY >= document.documentElement.scrollHeight - 4) {
      currentId = pageMenuEntries[pageMenuEntries.length - 1].id;
    }

    for (const entry of pageMenuEntries) {
      const active = entry.id === currentId;
      entry.link.classList.toggle('active', active);
      if (active) entry.link.setAttribute('aria-current', 'true');
      else entry.link.removeAttribute('aria-current');
    }
  };

  const onScroll = () => {
    if (ticking) return;
    ticking = true;
    requestAnimationFrame(update);
  };

  window.addEventListener('scroll', onScroll, { passive: true });
  window.addEventListener('resize', update);
  update();
}

/* ---------- footer: stessa navigazione del header ---------- */

function updateFooterNav() {
  const nav = document.getElementById('footerNav');
  if (!nav) return;

  nav.setAttribute('aria-label', t('footer.label', 'Footer navigation'));
  nav.innerHTML = navLinksMarkup(currentPageId());
}

function buildFooter() {
  const nav = document.getElementById('footerNav');
  if (nav) updateFooterNav();
  const meta = document.querySelector('footer .footer-meta');
  if (meta && !meta.dataset.enriched) {
    meta.dataset.enriched = '1';
    meta.innerHTML = `
      <span><strong>AiLocalVoiceServer</strong> — © 2026 <a href="https://github.com/marcoand75" target="_blank" rel="noopener noreferrer">marcoand75</a> · <span data-i18n="footer.site">${t('footer.site', 'Sito del progetto')}</span></span>
      <span>
        <a class="pill" href="https://github.com/marcoand75/AiLocalVoiceServer/blob/main/LICENSE" target="_blank" rel="noopener noreferrer">MIT</a> ·
        <a href="https://github.com/marcoand75/AiLocalVoiceServer/blob/main/THIRD-PARTY-NOTICES.txt" target="_blank" rel="noopener noreferrer" data-i18n="footer.notices">${t('footer.notices', 'Attribuzioni')}</a> ·
        <a href="https://github.com/marcoand75/AiLocalVoiceServer/releases/latest" target="_blank" rel="noopener noreferrer" data-i18n="footer.releases">${t('footer.releases', 'Release')}</a> ·
        <a href="https://github.com/marcoand75/AiLocalVoiceServer" target="_blank" rel="noopener noreferrer">GitHub</a> ·
        <span class="muted" data-i18n="footer.built">${t('footer.built', 'Costruito con HTML, CSS e JS. Nessun build.')}</span>
      </span>`;
  }
}

/* ---------- stats ---------- */

async function loadStats() {
  if (window.SITE_STATS) return;
  await new Promise((resolve) => {
    const script = document.createElement('script');
    script.src = `assets/stats.js?v=${Date.now()}`;
    script.onload = resolve;
    script.onerror = resolve;
    document.head.appendChild(script);
  });
}

function initCounters() {
  const stats = window.SITE_STATS || {};

  // Versione corrente: letta da stats.js (generato da tools/site_update.ps1).
  const versionNode = document.getElementById('siteVersion');
  if (versionNode && stats.version) versionNode.textContent = stats.version;

  const nodes = document.querySelectorAll('[data-key]');
  if (!nodes.length) return;

  const animate = (el) => {
    const key = el.dataset.key;
    const target = Number(stats[key] || 0);
    const div = Number(el.dataset.div || 1);
    const suffix = el.dataset.suffix || '';
    const duration = 900;
    const start = performance.now();

    const frame = (now) => {
      const t = Math.min(1, (now - start) / duration);
      const eased = 1 - Math.pow(1 - t, 3);
      const value = (target * eased) / div;
      el.textContent = (div === 1 ? Math.round(value).toString() : value.toFixed(1)) + suffix;
      if (t < 1) requestAnimationFrame(frame);
    };
    requestAnimationFrame(frame);
  };

  const io = new IntersectionObserver((entries) => {
    entries.forEach((entry) => {
      if (entry.isIntersecting) {
        animate(entry.target);
        io.unobserve(entry.target);
      }
    });
  }, { threshold: 0.3 });

  nodes.forEach((n) => io.observe(n));
}

/* ---------- reveal ---------- */

function initReveals() {
  const nodes = document.querySelectorAll('.reveal, .reveal-stagger');
  if (!nodes.length) return;

  if (matchMedia('(prefers-reduced-motion: reduce)').matches) {
    nodes.forEach((n) => n.classList.add('visible'));
    return;
  }

  const io = new IntersectionObserver((entries) => {
    entries.forEach((entry) => {
      if (entry.isIntersecting) {
        entry.target.classList.add('visible');
        io.unobserve(entry.target);
      }
    });
  }, { threshold: 0.12 });

  nodes.forEach((n) => io.observe(n));
}

/* ---------- lightbox ---------- */

let lightboxModal = null;

function refreshLightboxLabels() {
  document.querySelectorAll('main img.is-zoomable').forEach((img) => {
    img.setAttribute('aria-label', t('zoom.open', 'Enlarge image'));
  });
  if (!lightboxModal) return;
  lightboxModal.setAttribute('aria-label', t('zoom.dialog', 'Image gallery'));
  lightboxModal.querySelector('.lightbox-close')?.setAttribute('aria-label', t('zoom.close', 'Close'));
  lightboxModal.querySelector('.lightbox-prev')?.setAttribute('aria-label', t('zoom.prev', 'Previous'));
  lightboxModal.querySelector('.lightbox-next')?.setAttribute('aria-label', t('zoom.next', 'Next'));
}

function initLightbox() {
  const images = Array.from(document.querySelectorAll('main img')).filter((img) => !img.closest('a'));
  if (!images.length) return;

  const modal = document.createElement('div');
  modal.className = 'lightbox';
  modal.hidden = true;
  modal.setAttribute('role', 'dialog');
  modal.setAttribute('aria-modal', 'true');
  modal.setAttribute('aria-label', t('zoom.dialog', 'Image gallery'));
  modal.innerHTML = `
    <div class="lightbox-backdrop" data-close></div>
    <figure class="lightbox-panel">
      <button class="lightbox-btn lightbox-close" data-close aria-label="Close">&#10005;</button>
      <button class="lightbox-btn lightbox-prev" data-nav="-1" aria-label="Previous">&#8249;</button>
      <img class="lightbox-image" alt="">
      <button class="lightbox-btn lightbox-next" data-nav="1" aria-label="Next">&#8250;</button>
      <figcaption class="lightbox-caption"></figcaption>
      <div class="lightbox-counter"></div>
      <div class="lightbox-hint">&#8592; &#8594; · Esc</div>
    </figure>`;
  document.body.appendChild(modal);
  lightboxModal = modal;

  const panel = modal.querySelector('.lightbox-panel');
  const image = modal.querySelector('.lightbox-image');
  const caption = modal.querySelector('.lightbox-caption');
  const counter = modal.querySelector('.lightbox-counter');

  let index = 0;
  let lastFocus = null;

  const render = () => {
    const source = images[index];
    image.src = source.currentSrc || source.src;
    image.alt = source.alt || '';
    caption.innerHTML = '';
    const fig = source.closest('figure')?.querySelector('figcaption');
    if (fig) Array.from(fig.childNodes).forEach((n) => caption.appendChild(n.cloneNode(true)));
    counter.textContent = `${index + 1} / ${images.length}`;
    panel.classList.remove('is-actual');
    image.classList.remove('is-upscaled');
    refreshLightboxLabels();
  };

  const open = (i) => {
    index = i;
    lastFocus = document.activeElement;
    render();
    modal.hidden = false;
    document.body.classList.add('lightbox-open');
    modal.querySelector('.lightbox-close').focus();
  };

  const close = () => {
    modal.hidden = true;
    document.body.classList.remove('lightbox-open');
    if (lastFocus instanceof HTMLElement) lastFocus.focus();
  };

  const step = (delta) => {
    index = (index + delta + images.length) % images.length;
    render();
  };

  images.forEach((img, i) => {
    img.classList.add('is-zoomable');
    img.tabIndex = 0;
    img.setAttribute('role', 'button');
    img.setAttribute('aria-label', t('zoom.open', 'Enlarge image'));
    const wrap = document.createElement('span');
    wrap.className = 'has-zoom';
    img.parentNode.insertBefore(wrap, img);
    wrap.appendChild(img);
    const badge = document.createElement('span');
    badge.className = 'zoom-badge';
    badge.textContent = '⤢';
    badge.setAttribute('aria-hidden', 'true');
    wrap.appendChild(badge);

    img.addEventListener('click', () => open(i));
    img.addEventListener('keydown', (e) => {
      if (e.key === 'Enter' || e.key === ' ') { e.preventDefault(); open(i); }
    });
  });

  modal.addEventListener('click', (e) => {
    if (e.target.closest('[data-close]')) close();
    const nav = e.target.closest('[data-nav]');
    if (nav) step(Number(nav.dataset.nav));
  });

  image.addEventListener('click', () => {
    if (panel.classList.contains('is-actual')) {
      panel.classList.remove('is-actual');
      image.classList.remove('is-upscaled');
    } else if (image.naturalWidth > image.clientWidth) {
      panel.classList.add('is-actual');
      image.classList.add('is-upscaled');
    }
  });

  document.addEventListener('keydown', (e) => {
    if (modal.hidden) return;
    if (e.key === 'Escape') close();
    if (e.key === 'ArrowLeft') step(-1);
    if (e.key === 'ArrowRight') step(1);
    if (e.key === 'Tab') {
      const focusables = Array.from(modal.querySelectorAll('button'));
      const first = focusables[0];
      const last = focusables[focusables.length - 1];
      if (e.shiftKey && document.activeElement === first) { e.preventDefault(); last.focus(); }
      else if (!e.shiftKey && document.activeElement === last) { e.preventDefault(); first.focus(); }
    }
  });
}

/* ---------- init ---------- */

async function init() {
  let savedLang = null;
  let savedTheme = null;
  try {
    savedLang = localStorage.getItem(LANG_KEY);
    savedTheme = localStorage.getItem(THEME_KEY);
  } catch { /* storage off */ }

  state.language = savedLang || (navigator.language?.startsWith('it') ? 'it' : 'en');
  state.theme = savedTheme || 'dark';
  document.documentElement.dataset.theme = state.theme;

  buildNav();
  buildPageMenu();
  buildFooter();
  await loadStats();
  initCounters();
  initReveals();
  initLightbox();
  applyLang(state.language);
  applyTheme(state.theme);
}

window.AiLocalSite = {
  get language() { return state.language; },
  get theme() { return state.theme; },
  get page() { return currentPageId(); },
  toggleLanguage: toggleLang,
  toggleTheme,
};

if (document.readyState === 'loading') {
  document.addEventListener('DOMContentLoaded', init);
} else {
  init();
}
