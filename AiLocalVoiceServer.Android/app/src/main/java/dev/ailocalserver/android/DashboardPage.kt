package dev.ailocalserver.android

/**
 * The page served at http://<ip-del-telefono>:17500/ : a small status dashboard with the
 * same look as the desktop one (Segoe UI, cards, light/dark), so the phone can be checked
    /// from any browser without opening the app.
 */
internal object DashboardPage {

    val HTML: String = """
<!doctype html>
<html lang="it">
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width, initial-scale=1">
<title>AiLocalVoiceServer · Android</title>
<style>
  :root {
    --bg: #f3f3f3; --surface: #ffffff; --surface-alt: rgba(0,0,0,.028);
    --stroke: rgba(0,0,0,.075); --text: #1b1b1b; --muted: #5d5d5d;
    --accent: #0067c0; --accent-soft: rgba(0,103,192,.10);
    --ok: #0f7b0f; --ok-soft: rgba(15,123,15,.12);
    --warn: #9d5d00; --err: #c42b1c;
    --font: "Segoe UI Variable Text","Segoe UI",system-ui,-apple-system,sans-serif;
    --mono: "Cascadia Mono",Consolas,"Segoe UI Mono",monospace;
  }
  @media (prefers-color-scheme: dark) {
    :root {
      --bg: #1f1f1f; --surface: #2a2a2a; --surface-alt: rgba(255,255,255,.04);
      --stroke: rgba(255,255,255,.09); --text: #f3f3f3; --muted: #a0a0a0;
      --accent: #4f8cff; --accent-soft: rgba(79,140,255,.14);
      --ok: #6ccb6c; --ok-soft: rgba(108,203,108,.16);
      --warn: #e0a64a; --err: #ff6b5b;
    }
  }
  * { box-sizing: border-box; }
  body {
    margin: 0; padding: 22px 18px 40px; background: var(--bg); color: var(--text);
    font-family: var(--font); font-size: 14px; line-height: 1.45;
    -webkit-font-smoothing: antialiased;
  }
  header { display: flex; align-items: center; gap: 10px; margin-bottom: 18px; }
  .mark {
    width: 34px; height: 34px; border-radius: 9px; display: grid; place-items: center;
    background: var(--accent-soft); color: var(--accent); font-size: 18px;
  }
  h1 { font-size: 17px; margin: 0; font-weight: 600; letter-spacing: -.01em; }
  .sub { color: var(--muted); font-size: 12px; margin-top: 1px; }
  .spacer { flex: 1; }
  .dot { width: 9px; height: 9px; border-radius: 50%; background: var(--muted); display: inline-block; }
  .dot.ok { background: var(--ok); box-shadow: 0 0 0 4px var(--ok-soft); }
  .dot.off { background: var(--err); }
  .grid { display: grid; gap: 12px; grid-template-columns: repeat(auto-fit, minmax(230px, 1fr)); }
  .card {
    background: var(--surface); border: 1px solid var(--stroke); border-radius: 12px;
    padding: 14px 15px; box-shadow: 0 1px 2px rgba(0,0,0,.05);
  }
  .card h2 {
    display: flex; align-items: center; gap: 8px; margin: 0 0 10px;
    font-size: 13px; font-weight: 600;
  }
  .kv { display: grid; grid-template-columns: auto 1fr; gap: 5px 12px; font-size: 12.5px; }
  .kv dt { color: var(--muted); }
  .kv dd { margin: 0; font-weight: 500; word-break: break-word; }
  .badge {
    margin-left: auto; font-size: 11px; font-weight: 600; padding: 2px 8px;
    border-radius: 999px; background: var(--surface-alt); color: var(--muted);
  }
  .badge.ok { background: var(--ok-soft); color: var(--ok); }
  .badge.off { background: var(--surface-alt); color: var(--muted); }
  .endpoints { display: grid; gap: 6px; font-family: var(--mono); font-size: 11.5px; color: var(--muted); }
  .endpoints code { background: var(--surface-alt); padding: 1px 6px; border-radius: 5px; color: var(--text); }
  footer { margin-top: 18px; color: var(--muted); font-size: 11.5px; text-align: center; }
  .error {
    margin-top: 12px; background: var(--surface); border: 1px solid var(--stroke);
    border-left: 3px solid var(--err); border-radius: 10px; padding: 10px 13px; font-size: 12.5px;
  }
</style>
</head>
<body>
  <header>
    <span class="mark">▣</span>
    <div>
      <h1>AiLocalVoiceServer</h1>
      <div class="sub">LFM3-Omni · chat, STT e TTS con un solo modello</div>
    </div>
    <div class="spacer"></div>
    <span class="dot" id="dot"></span>
    <span class="sub" id="status">connessione…</span>
  </header>

  <div class="grid" id="cards"></div>
  <div id="error"></div>

  <footer id="foot">—</footer>

<script>
const $ = (id) => document.getElementById(id);

function card(title, rows, badge, badgeClass) {
  const cells = rows.map(([k, v]) => `<dt>${'$'}{k}</dt><dd>${'$'}{v}</dd>`).join('');
  const b = badge ? `<span class="badge ${'$'}{badgeClass || ''}">${'$'}{badge}</span>` : '';
  return `<div class="card"><h2>${'$'}{title}${'$'}{b}</h2><dl class="kv">${'$'}{cells}</dl></div>`;
}

async function refresh() {
  try {
    const res = await fetch('health', { cache: 'no-store' });
    if (!res.ok) throw new Error('HTTP ' + res.status);
    const h = await res.json();

    const ok = h.omni === true;
    $('dot').className = 'dot ' + (ok ? 'ok' : 'off');
            $('status').textContent = ok ? 'online' : 'server attivo';

    const voices = (h.voices || []).join(', ') || '—';
    const cards = [
      card('Chat (Omni)', [
        ['Modello', 'LFM3-Omni-2B'],
        ['Stato', ok ? 'caricato' : 'non caricato'],
        ['Motore', 'llama.cpp · GGUF'],
        ['Versione', h.version || '—'],
      ], ok ? 'in uso' : 'fermo', ok ? 'ok' : 'off'),
      card('Riconoscimento (STT)', [
        ['Motore', 'LFM3-Omni'],
        ['Stato', ok ? 'caricato' : 'non caricato'],
        ['Endpoint', '/v1/audio/transcriptions'],
      ], ok ? 'in uso' : 'fermo', ok ? 'ok' : 'off'),
      card('Sintesi vocale (TTS)', [
        ['Motore', 'LFM3-Omni'],
        ['Stato', ok ? 'caricato' : 'non caricato'],
        ['Voci', voices],
        ['Endpoint', '/v1/audio/speech'],
      ], ok ? 'in uso' : 'fermo', ok ? 'ok' : 'off'),
      card('API', [
        ['Chat', '/v1/chat/completions'],
        ['Modelli', '/v1/models'],
        ['Voice chat', '/v1/voice/chat'],
      ], null),
    ].join('');

    $('cards').innerHTML = cards;
    $('error').innerHTML = h.error ? `<div class="error">${'$'}{h.error}</div>` : '';
    $('foot').textContent = 'aggiornato ' + new Date().toLocaleTimeString('it-IT') + ' · refresh ogni 5 s';
    $('status').title = location.href;
  } catch (e) {
    $('dot').className = 'dot off';
    $('status').textContent = 'non raggiungibile';
    $('cards').innerHTML = card('Motore omni', [['Stato', 'non caricato']], 'fermo', 'off');
    $('foot').textContent = String(e);
  }
}

refresh();
setInterval(refresh, 5000);
</script>
</body>
</html>
""".trimIndent()
}