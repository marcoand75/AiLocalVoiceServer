/* ==========================================================================
   AiLocalVoiceServer — modulo condiviso del sito
   Nav, i18n, tema, contatori, reveal, lightbox.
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

const state = { language: 'it', theme: 'dark' };

/* ---------- i18n ---------- */

function applyLang(lang) {
  state.language = lang;
  document.documentElement.lang = lang;

  document.querySelectorAll('[data-i18n]').forEach((el) => {
    const value = DICT[lang]?.[el.dataset.i18n];
    if (value != null) el.textContent = value;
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
    langBtn.setAttribute('aria-label', DICT[lang]?.['lang.label'] || 'Language');
    langBtn.title = DICT[lang]?.['lang.label'] || 'Language';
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
      ? (DICT[state.language]?.['theme.toLight'] || 'Light theme')
      : (DICT[state.language]?.['theme.toDark'] || 'Dark theme');
    btn.setAttribute('aria-label', label);
    btn.title = label;
  }

  try { localStorage.setItem(THEME_KEY, theme); } catch { /* storage off */ }
  document.dispatchEvent(new CustomEvent('ailocal:themechange', { detail: { theme } }));
}

function toggleTheme() {
  applyTheme(state.theme === 'dark' ? 'light' : 'dark');
}

/* ---------- header ---------- */

function buildNav() {
  const header = document.getElementById('site-header');
  if (!header) return;

  const current = PAGE_BY_FILE[location.pathname.split('/').pop()] || '';
  const links = NAV_ITEMS.map((item) => {
    const active = item.id === current ? ' active' : '';
    const external = item.external ? ' target="_blank" rel="noopener noreferrer"' : '';
    const label = DICT[state.language]?.[item.key] || item.id;
    return `<a class="nav-link${active}" href="${item.href}"${external} data-i18n="${item.key}">${label}</a>`;
  }).join('');

  header.innerHTML = `
    <a class="skip-link" href="#main-content" data-i18n="nav.skip">Vai al contenuto</a>
    <div class="nav wrap">
      <a class="brand" href="index.html">
        <span class="brand-mark">AI</span>
        <span class="brand-name">AiLocalVoiceServer</span>
        <span class="dot" aria-hidden="true"></span>
      </a>
      <nav class="nav-links" id="navLinks" aria-label="${DICT[state.language]?.['nav.label'] || 'Main navigation'}">
        ${links}
      </nav>
      <button class="ctrl-btn lang-btn" id="langBtn" type="button" aria-label="Language">EN</button>
      <button class="ctrl-btn theme-btn" id="themeBtn" type="button" aria-label="Theme">
        <span class="theme-icon" aria-hidden="true"></span>
      </button>
      <button class="ctrl-btn menu-toggle" id="menuToggle" type="button"
              aria-label="${DICT[state.language]?.['nav.menu'] || 'Menu'}"
              aria-expanded="false" aria-controls="navLinks">☰</button>
    </div>`;

  document.getElementById('langBtn')?.addEventListener('click', toggleLang);
  document.getElementById('themeBtn')?.addEventListener('click', toggleTheme);

  const toggle = document.getElementById('menuToggle');
  const navLinks = document.getElementById('navLinks');
  toggle?.addEventListener('click', () => {
    const open = navLinks.classList.toggle('open');
    toggle.setAttribute('aria-expanded', String(open));
  });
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

function initLightbox() {
  const images = Array.from(document.querySelectorAll('main img')).filter((img) => !img.closest('a'));
  if (!images.length) return;

  const modal = document.createElement('div');
  modal.className = 'lightbox';
  modal.hidden = true;
  modal.setAttribute('role', 'dialog');
  modal.setAttribute('aria-modal', 'true');
  modal.innerHTML = `
    <div class="lightbox-backdrop" data-close></div>
    <figure class="lightbox-panel">
      <button class="lightbox-btn lightbox-close" data-close aria-label="Close">✕</button>
      <button class="lightbox-btn lightbox-prev" data-nav="-1" aria-label="Previous">‹</button>
      <img class="lightbox-image" alt="">
      <button class="lightbox-btn lightbox-next" data-nav="1" aria-label="Next">›</button>
      <figcaption class="lightbox-caption"></figcaption>
      <div class="lightbox-counter"></div>
      <div class="lightbox-hint">← → · Esc</div>
    </figure>`;
  document.body.appendChild(modal);

  const panel = modal.querySelector('.lightbox-panel');
  const image = modal.querySelector('.lightbox-image');
  const caption = modal.querySelector('.lightbox-caption');
  const counter = modal.querySelector('.lightbox-counter');

  let index = 0;
  let lastFocus = null;

  const label = (key, fallback) => DICT[state.language]?.[key] || fallback;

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
    modal.querySelector('.lightbox-close').setAttribute('aria-label', label('zoom.close', 'Close'));
    modal.querySelector('.lightbox-prev').setAttribute('aria-label', label('zoom.prev', 'Previous'));
    modal.querySelector('.lightbox-next').setAttribute('aria-label', label('zoom.next', 'Next'));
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
    img.setAttribute('aria-label', label('zoom.open', 'Enlarge image'));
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
  toggleLanguage: toggleLang,
  toggleTheme,
};

if (document.readyState === 'loading') {
  document.addEventListener('DOMContentLoaded', init);
} else {
  init();
}