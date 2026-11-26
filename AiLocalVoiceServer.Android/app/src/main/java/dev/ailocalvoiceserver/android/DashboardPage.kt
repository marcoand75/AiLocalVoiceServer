package dev.ailocalvoiceserver.android

/**
 * The page served at http://<ip-del-telefono>:17500/ : a small status dashboard with the
 * same look as the desktop one (Segoe UI, cards, light/dark), plus the engine selection
 * and tunables, so the phone can be configured from any browser.
 *
 * It mirrors the desktop /api/settings + /api/services: three providers (LLM / STT / TTS),
 * their own parameters, and the voice list that follows the active TTS engine.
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
  .grid { display: grid; gap: 12px; grid-template-columns: repeat(auto-fit, minmax(240px, 1fr)); }
  .card {
    background: var(--surface); border: 1px solid var(--stroke); border-radius: 12px;
    padding: 14px 15px; box-shadow: 0 1px 2px rgba(0,0,0,.05);
  }
  .card h2 {
    display: flex; align-items: center; gap: 8px; margin: 0 0 10px;
    font-size: 13px; font-weight: 600;
  }
  .kv { display: grid; grid-template-columns: auto 1fr; gap: 5px 12px; font-size: 12.5px; margin: 0; }
  .kv dt { color: var(--muted); }
  .kv dd { margin: 0; font-weight: 500; word-break: break-word; }
  .badge {
    margin-left: auto; font-size: 11px; font-weight: 600; padding: 2px 8px;
    border-radius: 999px; background: var(--surface-alt); color: var(--muted);
  }
  .badge.ok { background: var(--ok-soft); color: var(--ok); }
  .badge.off { background: var(--surface-alt); color: var(--muted); }
  .field { display: grid; gap: 4px; margin-bottom: 10px; }
  .field label { font-size: 12px; color: var(--muted); font-weight: 500; }
  select, input[type=number] {
    width: 100%; padding: 7px 9px; border-radius: 8px; font: inherit; font-size: 13px;
    background: var(--surface-alt); color: var(--text); border: 1px solid var(--stroke);
  }
  .row { display: grid; grid-template-columns: 1fr 1fr; gap: 10px; }
  .actions { display: flex; gap: 8px; align-items: center; margin-top: 4px; }
  button {
    font: inherit; font-size: 13px; font-weight: 600; cursor: pointer;
    padding: 8px 14px; border-radius: 8px; border: 1px solid transparent;
    background: var(--accent); color: #fff;
  }
  button.ghost { background: transparent; color: var(--accent); border-color: var(--stroke); }
  button:disabled { opacity: .55; cursor: default; }
  .msg { font-size: 12px; color: var(--muted); }
  .msg.err { color: var(--err); }
  .msg.ok { color: var(--ok); }
  .endpoints { display: grid; gap: 6px; font-family: var(--mono); font-size: 11.5px; color: var(--muted); }
  .endpoints code { background: var(--surface-alt); padding: 1px 6px; border-radius: 5px; color: var(--text); }
  footer { margin-top: 18px; color: var(--muted); font-size: 11.5px; text-align: center; }
  .error {
    margin-top: 12px; background: var(--surface); border: 1px solid var(--stroke);
    border-left: 3px solid var(--err); border-radius: 10px; padding: 10px 13px; font-size: 12.5px;
  }
  .warn-note { color: var(--warn); font-size: 11.5px; margin-top: 6px; }
</style>
</head>
<body>
  <header>
    <span class="mark">▣</span>
    <div>
      <h1>AiLocalVoiceServer</h1>
      <div class="sub">motori selezionabili · parametri per servizio</div>
    </div>
    <div class="spacer"></div>
    <span class="dot" id="dot"></span>
    <span class="sub" id="status">connessione…</span>
  </header>

  <div class="grid">
    <div class="card" style="grid-column: 1 / -1">
      <h2>Motori</h2>
      <div class="row">
        <div class="field">
          <label for="llm">LLM</label>
          <select id="llm">
            <option value="omni">Omni (testo + voce + visione)</option>
            <option value="text">Solo testo</option>
          </select>
        </div>
        <div class="field">
          <label for="stt">Riconoscimento (STT)</label>
          <select id="stt">
            <option value="omni">Omni</option>
            <option value="sherpa">Sherpa-onnx (Parakeet)</option>
          </select>
        </div>
      </div>
      <div class="field">
        <label for="tts">Sintesi vocale (TTS)</label>
        <select id="tts">
          <option value="lfm3-omni">LFM3-Omni</option>
          <option value="supertonic">Supertonic (sherpa-onnx)</option>
          <option value="kokoro">Kokoro (sherpa-onnx)</option>
        </select>
      </div>
      <div class="row">
        <div class="field">
          <label for="voice">Voce</label>
          <select id="voice"></select>
        </div>
        <div class="field">
          <label for="lang">Lingua</label>
          <select id="lang">
            <option value="it">Italiano</option>
            <option value="en">English</option>
          </select>
        </div>
      </div>
      <div class="row">
        <div class="field">
          <label for="temp">LLM · temperatura</label>
          <input id="temp" type="number" min="0" max="2" step="0.05">
        </div>
        <div class="field">
          <label for="speed">TTS · velocità</label>
          <input id="speed" type="number" min="0.5" max="2" step="0.05">
        </div>
      </div>
      <div class="row">
        <div class="field">
          <label for="steps">Supertonic · step</label>
          <input id="steps" type="number" min="4" max="32" step="1">
        </div>
        <div class="field">
          <label for="translate">STT · traduci in inglese</label>
          <select id="translate">
            <option value="false">No</option>
            <option value="true">Sì</option>
          </select>
        </div>
      </div>
      <div class="actions">
        <button id="save">Salva</button>
        <button id="reload" class="ghost">Ricarica</button>
        <span class="msg" id="msg"></span>
      </div>
      <div class="warn-note" id="sherpaWarn" hidden>
        Il motore sherpa-onnx non è ancora incluso in questa build: la selezione viene
        salvata ma il servizio resta sull'Omni.
      </div>
    </div>
  </div>

  <div class="grid" id="cards" style="margin-top: 12px"></div>
  <div id="error"></div>

  <footer id="foot">—</footer>

<script>
const $ = (id) => document.getElementById(id);

function card(title, rows, badge, badgeClass) {
  const cells = rows.map((r) => '<dt>' + r[0] + '</dt><dd>' + r[1] + '</dd>').join('');
  const b = badge ? '<span class="badge ' + (badgeClass || '') + '">' + badge + '</span>' : '';
  return '<div class="card"><h2>' + title + b + '</h2><dl class="kv">' + cells + '</dl></div>';
}

function esc(v) {
  return String(v == null ? '' : v).replace(/[&<>"]/g, (c) => (
    { '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;' }[c]
  ));
}

let voicesCache = [];

async function getJSON(url) {
  const r = await fetch(url, { cache: 'no-store' });
  if (!r.ok) throw new Error('HTTP ' + r.status + ' su ' + url);
  return r.json();
}

function fillVoiceSelect(list, selected) {
  const sel = $('voice');
  sel.innerHTML = '';
  (list || []).forEach((v) => {
    const o = document.createElement('option');
    o.value = v.id;
    o.textContent = v.name || v.id;
    if (v.id === selected) o.selected = true;
    sel.appendChild(o);
  });
  if (!sel.options.length) {
    const o = document.createElement('option');
    o.value = ''; o.textContent = '— nessuna voce —';
    sel.appendChild(o);
  }
}

async function loadVoices(selected) {
  try {
    const v = await getJSON('api/voices');
    voicesCache = v || [];
    fillVoiceSelect(voicesCache, selected);
  } catch (e) {
    fillVoiceSelect([], selected);
  }
}

function applySettings(s) {
  $('llm').value = (s.llm && s.llm.provider) || 'omni';
  $('stt').value = (s.stt && s.stt.provider) || 'omni';
  $('tts').value = (s.tts && s.tts.provider) || 'lfm3-omni';
  $('lang').value = (s.tts && s.tts.language) || 'it';
  $('temp').value = (s.llm && s.llm.temperature != null) ? s.llm.temperature : 0;
  $('speed').value = (s.tts && s.tts.speed != null) ? s.tts.speed : 1;
  $('steps').value = (s.tts && s.tts.steps != null) ? s.tts.steps : 8;
  $('translate').value = String(!!(s.stt && s.stt.translate));
  loadVoices((s.tts && s.tts.voice) || '');
  updateSherpaNote();
}

function updateSherpaNote() {
  const p = $('tts').value;
  $('sherpaWarn').hidden = !(p === 'supertonic' || p === 'kokoro');
}

async function loadAll() {
  const s = await getJSON('api/settings');
  applySettings(s);
}

async function save() {
  const btn = $('save');
  const msg = $('msg');
  btn.disabled = true;
  msg.className = 'msg';
  msg.textContent = 'salvataggio…';
  try {
    const s = await getJSON('api/settings');
    s.llm.provider = $('llm').value;
    s.stt.provider = $('stt').value;
    s.tts.provider = $('tts').value;
    s.tts.voice = $('voice').value;
    s.tts.language = $('lang').value;
    s.stt.language = $('lang').value;
    s.llm.temperature = parseFloat($('temp').value) || 0;
    s.tts.speed = parseFloat($('speed').value) || 1;
    s.tts.steps = parseInt($('steps').value, 10) || 8;
    s.stt.translate = $('translate').value === 'true';

    const r = await fetch('api/settings', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify(s),
    });
    if (!r.ok) throw new Error('HTTP ' + r.status);
    msg.className = 'msg ok';
    msg.textContent = 'salvato';
    await refresh();
  } catch (e) {
    msg.className = 'msg err';
    msg.textContent = String(e);
  } finally {
    btn.disabled = false;
  }
}

async function refresh() {
  try {
    const h = await getJSON('health');
    const sv = await getJSON('api/services');
    const st = await getJSON('api/settings');

    const ok = h.omni === true;
    $('dot').className = 'dot ' + (ok ? 'ok' : 'off');
    $('status').textContent = ok ? 'online' : 'server attivo';

    const ttsProvider = (st.tts && st.tts.provider) || 'lfm3-omni';
    const sttProvider = (st.stt && st.stt.provider) || 'omni';
    const llmProvider = (st.llm && st.llm.provider) || 'omni';
    const voices = (h.voices || []).join(', ') || '—';

    const cards = [
      card('Chat (LLM)', [
        ['Provider', esc(llmProvider)],
        ['Stato', ok ? 'caricato' : 'non caricato'],
        ['Motore', 'llama.cpp · GGUF'],
        ['Temperatura', esc(st.llm && st.llm.temperature)],
      ], ok ? 'in uso' : 'fermo', ok ? 'ok' : 'off'),
      card('Riconoscimento (STT)', [
        ['Provider', esc(sttProvider)],
        ['Stato', ok ? 'caricato' : 'non caricato'],
        ['Lingua', esc(st.stt && st.stt.language)],
        ['Endpoint', '/v1/audio/transcriptions'],
      ], ok ? 'in uso' : 'fermo', ok ? 'ok' : 'off'),
      card('Sintesi vocale (TTS)', [
        ['Provider', esc(ttsProvider)],
        ['Stato', ok ? 'caricato' : 'non caricato'],
        ['Voci', voices],
        ['Velocità', esc(st.tts && st.tts.speed)],
        ['Endpoint', '/v1/audio/speech'],
      ], ok ? 'in uso' : 'fermo', ok ? 'ok' : 'off'),
      card('API', [
        ['Chat', '/v1/chat/completions'],
        ['Modelli', '/v1/models'],
        ['Impostazioni', '/api/settings'],
        ['Servizi', '/api/services'],
      ], null),
    ].join('');

    $('cards').innerHTML = cards;
    $('error').innerHTML = h.error ? '<div class="error">' + esc(h.error) + '</div>' : '';
    $('foot').textContent = 'aggiornato ' + new Date().toLocaleTimeString('it-IT') + ' · refresh ogni 5 s';
    $('status').title = location.href;
  } catch (e) {
    $('dot').className = 'dot off';
    $('status').textContent = 'non raggiungibile';
    $('cards').innerHTML = card('Motore', [['Stato', 'non caricato']], 'fermo', 'off');
    $('foot').textContent = String(e);
  }
}

$('tts').addEventListener('change', () => {
  updateSherpaNote();
  loadVoices($('voice').value);
});
$('save').addEventListener('click', save);
$('reload').addEventListener('click', () => loadAll().catch((e) => {
  $('msg').className = 'msg err';
  $('msg').textContent = String(e);
}));

loadAll().catch(() => {});
refresh();
setInterval(refresh, 5000);
</script>
</body>
</html>
""".trimIndent()
}