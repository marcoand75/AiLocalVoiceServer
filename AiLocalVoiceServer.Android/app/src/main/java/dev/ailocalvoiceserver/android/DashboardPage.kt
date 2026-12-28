package dev.ailocalvoiceserver.android

/**
 * The page served at http://<ip-del-telefono>:17500/ : a status dashboard + interactive
 * Playground matching the desktop dashboard (Chat, TTS, STT, Voice Chat, Log), with
 * light/dark theme support and IT/EN language switching.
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
    color-scheme: light dark;
    --bg: #f3f3f3; --surface: #ffffff; --surface-alt: rgba(0,0,0,.032);
    --stroke: rgba(0,0,0,.085); --text: #1b1b1b; --muted: #5d5d5d;
    --accent: #0067c0; --accent-soft: rgba(0,103,192,.10);
    --ok: #0f7b0f; --ok-soft: rgba(15,123,15,.12);
    --warn: #9d5d00; --err: #c42b1c;
    --font: "Segoe UI Variable Text","Segoe UI",system-ui,-apple-system,sans-serif;
    --mono: "Cascadia Mono",Consolas,"Segoe UI Mono",monospace;
  }
  @media (prefers-color-scheme: dark) {
    :root {
      --bg: #181a1f; --surface: #23262e; --surface-alt: rgba(255,255,255,.045);
      --stroke: rgba(255,255,255,.10); --text: #f3f3f3; --muted: #a5adbb;
      --accent: #4f8cff; --accent-soft: rgba(79,140,255,.15);
      --ok: #6ccb6c; --ok-soft: rgba(108,203,108,.16);
      --warn: #e0a64a; --err: #ff6b5b;
    }
  }
  * { box-sizing: border-box; }
  body {
    margin: 0; padding: 20px 18px 40px; background: var(--bg); color: var(--text);
    font-family: var(--font); font-size: 14px; line-height: 1.45;
    -webkit-font-smoothing: antialiased;
    max-width: 1080px; margin-inline: auto;
  }
  header { display: flex; align-items: center; gap: 10px; margin-bottom: 14px; flex-wrap: wrap; }
  .mark {
    width: 34px; height: 34px; border-radius: 9px; display: grid; place-items: center;
    background: var(--accent-soft); color: var(--accent); font-size: 18px; flex: 0 0 auto;
  }
  h1 { font-size: 17px; margin: 0; font-weight: 600; letter-spacing: -.01em; }
  .sub { color: var(--muted); font-size: 12px; margin-top: 1px; }
  .spacer { flex: 1; }
  .header-right { display: flex; align-items: center; gap: 8px; flex-wrap: wrap; }
  .dot { width: 9px; height: 9px; border-radius: 50%; background: var(--muted); display: inline-block; }
  .dot.ok { background: var(--ok); box-shadow: 0 0 0 4px var(--ok-soft); }
  .dot.off { background: var(--err); }
  .tabs { display: flex; gap: 6px; margin-bottom: 14px; flex-wrap: wrap; }
  .tab-btn {
    background: var(--surface); color: var(--muted); border: 1px solid var(--stroke);
    padding: 7px 13px; border-radius: 9px; font-weight: 600; font-size: 13px; cursor: pointer;
  }
  .tab-btn.active {
    background: var(--accent-soft); color: var(--accent); border-color: var(--accent);
  }
  .view { display: none; }
  .view.active { display: block; }
  .grid { display: grid; gap: 12px; grid-template-columns: repeat(auto-fit, minmax(min(240px, 100%), 1fr)); }
  .grid > *, .row > * { min-width: 0; }
  .card {
    background: var(--surface); border: 1px solid var(--stroke); border-radius: 12px;
    padding: 15px 16px; box-shadow: 0 1px 2px rgba(0,0,0,.05);
  }
  .card + .card { margin-top: 12px; }
  .card h2 {
    display: flex; align-items: center; gap: 8px; margin: 0 0 10px;
    font-size: 13.5px; font-weight: 600;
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
  select, input[type=number], input[type=text], input[type=file], textarea {
    width: 100%; padding: 8px 10px; border-radius: 8px; font: inherit; font-size: 13px;
    background: var(--surface); color: var(--text); border: 1px solid var(--stroke);
    max-width: 100%;
  }
  textarea { min-height: 76px; resize: vertical; }
  .row { display: grid; grid-template-columns: 1fr 1fr; gap: 10px; }
  @media (max-width: 520px) {
    body { padding: 14px 12px 30px; }
    .row { grid-template-columns: 1fr; }
  }
  .actions { display: flex; gap: 8px; align-items: center; margin-top: 6px; flex-wrap: wrap; }
  button {
    font: inherit; font-size: 13px; font-weight: 600; cursor: pointer;
    padding: 8px 14px; border-radius: 8px; border: 1px solid transparent;
    background: var(--accent); color: #fff;
  }
  button.ghost { background: transparent; color: var(--text); border-color: var(--stroke); }
  button.pill { padding: 5px 10px; font-size: 12px; border-radius: 999px; }
  button:disabled { opacity: .55; cursor: default; }
  .msg { font-size: 12px; color: var(--muted); }
  .msg.err { color: var(--err); }
  .msg.ok { color: var(--ok); }
  .out {
    margin: 12px 0 0; padding: 11px 12px; border-radius: 9px;
    background: var(--surface-alt); border: 1px solid var(--stroke);
    font-family: var(--mono); font-size: 12px; white-space: pre-wrap; word-break: break-word;
    min-height: 44px; max-height: 360px; overflow: auto;
  }
  .out.err { color: var(--err); border-color: var(--err); }
  audio { width: 100%; margin-top: 12px; }
  .pane { display: none; }
  .pane.active { display: block; }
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
    <span class="mark">AI</span>
    <div>
      <h1>AiLocalVoiceServer</h1>
      <div class="sub" data-i18n="header.sub">Android · motori selezionabili e test locale</div>
    </div>
    <div class="spacer"></div>
    <div class="header-right">
      <button type="button" id="uiLangBtn" class="ghost pill">EN</button>
      <span class="dot" id="dot"></span>
      <span class="sub" id="status">connessione…</span>
    </div>
  </header>

  <nav class="tabs" id="mainTabs" role="tablist">
    <button type="button" class="tab-btn active" data-view="engines" data-i18n="tab.engines">Motori &amp; Stato</button>
    <button type="button" class="tab-btn" data-view="playground" data-i18n="tab.playground">Playground</button>
    <button type="button" class="tab-btn" data-view="log" data-i18n="tab.log">Log</button>
  </nav>

  <section class="view active" id="view-engines">
    <div class="card" id="liveCard">
      <h2>
        <span data-i18n="live.title">Monitoraggio realtime</span>
        <span class="badge" id="liveBadge">In attesa</span>
      </h2>
      <div class="grid" id="liveGrid" style="grid-template-columns: repeat(auto-fit, minmax(130px, 1fr));"></div>
      <div id="liveActive" class="sub" style="margin-top:8px"></div>
    </div>

    <div class="card">
      <h2 data-i18n="engines.title">Motori e parametri</h2>
      <div class="row">
        <div class="field">
          <label for="llm">LLM</label>
          <select id="llm">
            <option value="omni" data-i18n="opt.llmOmni">Omni (testo + voce + visione)</option>
            <option value="text" data-i18n="opt.llmText">Solo testo</option>
          </select>
        </div>
        <div class="field">
          <label for="stt" data-i18n="lbl.stt">Riconoscimento (STT)</label>
          <select id="stt">
            <option value="omni">Omni</option>
            <option value="sherpa">Sherpa-onnx (Parakeet)</option>
          </select>
        </div>
      </div>
      <div class="row">
        <div class="field">
          <label for="tts" data-i18n="lbl.tts">Sintesi vocale (TTS)</label>
          <select id="tts">
            <option value="lfm3-omni">LFM3-Omni</option>
            <option value="qwen">Qwen3-TTS Base INT4 (locale)</option>
            <option value="supertonic">Supertonic (sherpa-onnx)</option>
            <option value="kokoro">Kokoro (sherpa-onnx)</option>
          </select>
        </div>
        <div class="field" id="qwenModeWrap" hidden>
          <label for="qwenMode" data-i18n="lbl.qwenMode">Modalità Qwen3-TTS</label>
          <select id="qwenMode">
            <option value="presets">Preset (9)</option>
            <option value="clone">Clonate locali</option>
            <option value="both">Entrambe</option>
          </select>
        </div>
      </div>
      <div class="row">
        <div class="field">
          <label for="voice" data-i18n="lbl.voice">Voce</label>
          <select id="voice"></select>
        </div>
        <div class="field">
          <label for="lang" data-i18n="lbl.lang">Lingua</label>
          <select id="lang">
            <option value="it">Italiano</option>
            <option value="en">English</option>
          </select>
        </div>
      </div>
      <div class="row">
        <div class="field">
          <label for="temp" data-i18n="lbl.temp">LLM · temperatura</label>
          <input id="temp" type="number" min="0" max="2" step="0.05">
        </div>
        <div class="field">
          <label for="speed" data-i18n="lbl.speed">TTS · velocità</label>
          <input id="speed" type="number" min="0.5" max="2" step="0.05">
        </div>
      </div>
      <div class="row">
        <div class="field">
          <label for="steps" data-i18n="lbl.steps">Supertonic · step</label>
          <input id="steps" type="number" min="4" max="32" step="1">
        </div>
        <div class="field">
          <label for="translate" data-i18n="lbl.translate">STT · traduci in inglese</label>
          <select id="translate">
            <option value="false" data-i18n="opt.no">No</option>
            <option value="true" data-i18n="opt.yes">Sì</option>
          </select>
        </div>
      </div>
      <div class="field">
        <label for="sysPrompt" data-i18n="lbl.sysPrompt">Prompt di sistema (vuoto = predefinito Sparky)</label>
        <textarea id="sysPrompt" rows="2" placeholder="Sei Sparky…"></textarea>
      </div>
      <div class="actions">
        <button type="button" id="save" data-i18n="btn.save">Salva</button>
        <button type="button" id="reload" class="ghost" data-i18n="btn.reload">Ricarica</button>
        <span class="msg" id="msg"></span>
      </div>
      <div class="warn-note" id="sherpaWarn" hidden data-i18n="warn.sherpa">
        Il motore sherpa-onnx non è ancora incluso in questa build: la selezione viene
        salvata ma il servizio resta sull'Omni.
      </div>
      <div class="warn-note" id="qwenWarn" hidden data-i18n="warn.qwen">
        Qwen3-TTS Base INT4 gira on-device su CPU tramite ONNX Runtime (caricamento automatico alla prima sintesi, più lento di LFM3-Omni).
      </div>
    </div>

    <div class="card" style="margin-top: 12px">
      <h2>
        <span data-i18n="qv.title">Voci clonate Qwen3-TTS (locali)</span>
        <span class="spacer"></span>
        <button type="button" id="qvRefresh" class="ghost pill" data-i18n="btn.refresh">Aggiorna</button>
      </h2>
      <div id="qvList" style="display:grid;gap:8px;margin-bottom:12px;"></div>
      <form id="qvForm">
        <input type="hidden" id="qvEditId" value="">
        <div class="row">
          <div class="field"><label for="qvName" data-i18n="qv.name">Nome voce</label><input id="qvName" type="text" placeholder="Es. Marco"></div>
          <div class="field"><label for="qvLang" data-i18n="lbl.lang">Lingua</label><select id="qvLang"><option value="it">it</option><option value="en">en</option><option value="fr">fr</option><option value="es">es</option><option value="de">de</option></select></div>
        </div>
        <div class="field" id="qvFileWrap"><label for="qvFile" data-i18n="qv.file">Audio WAV PCM 16-bit (3–15 s puliti)</label><input id="qvFile" type="file" accept=".wav,audio/wav"></div>
        <div class="field"><label for="qvRefText" data-i18n="qv.refText">Trascrizione esatta (ICL)</label><textarea id="qvRefText" rows="2"></textarea></div>
        <div class="actions">
          <button type="submit" id="qvSave" data-i18n="qv.create">Crea voce</button>
          <button type="button" id="qvCancel" class="ghost" hidden data-i18n="qv.cancel">Annulla</button>
          <span class="msg" id="qvMsg"></span>
        </div>
      </form>
    </div>

    <div class="card" style="margin-top: 12px">
      <h2 data-i18n="prompts.title">Prompt di sistema (profili API)</h2>
      <div id="promptsList" style="display:grid;gap:6px;margin-bottom:10px;"></div>
      <div class="row">
        <div class="field"><label for="prName" data-i18n="qv.name">Nome</label><input id="prName" type="text" placeholder="Es. Tecnico"></div>
        <div class="field"><label for="prText" data-i18n="lbl.sysPrompt">Testo</label><input id="prText" type="text" placeholder="Sei un assistente…"></div>
      </div>
      <div class="actions">
        <button type="button" id="prSave" data-i18n="prompts.add">Aggiungi profilo</button>
        <span class="msg" id="prMsg"></span>
      </div>
    </div>

    <div class="grid" id="cards" style="margin-top: 12px"></div>
    <div id="error"></div>
  </section>

  <section class="view" id="view-playground">
    <div class="card">
      <h2 data-i18n="pg.title">Playground · test impostazioni attive</h2>
      <div class="tabs" id="pgTabs">
        <button type="button" class="tab-btn active" data-pane="chat">Chat</button>
        <button type="button" class="tab-btn" data-pane="tts">TTS</button>
        <button type="button" class="tab-btn" data-pane="stt">STT</button>
        <button type="button" class="tab-btn" data-pane="voice">Voice Chat</button>
      </div>

      <div class="pane active" id="pane-chat">
        <div class="field">
          <label for="pgChatInput" data-i18n="pg.chatPrompt">Messaggio</label>
          <textarea id="pgChatInput">Ciao, chi sei? Rispondi in breve.</textarea>
        </div>
        <div class="row">
          <div class="field">
            <label for="pgChatTokens" data-i18n="pg.maxTokens">Max token</label>
            <input id="pgChatTokens" type="number" min="16" max="2048" step="16" value="160">
          </div>
          <div class="field">
            <label for="pgChatTemp" data-i18n="pg.tempOverride">Temperatura (vuoto = usa salvata)</label>
            <input id="pgChatTemp" type="number" min="0" max="2" step="0.05" placeholder="auto">
          </div>
        </div>
        <div class="actions">
          <button type="button" id="pgChatSend" data-i18n="pg.send">Invia</button>
          <span class="msg" id="pgChatStatus"></span>
        </div>
        <pre class="out" id="pgChatOut">—</pre>
      </div>

      <div class="pane" id="pane-tts">
        <div class="field">
          <label for="pgTtsInput" data-i18n="pg.ttsText">Testo da sintetizzare</label>
          <textarea id="pgTtsInput">Ciao, questo è il server vocale locale su Android.</textarea>
        </div>
        <div class="row">
          <div class="field">
            <label for="pgTtsVoice" data-i18n="lbl.voice">Voce</label>
            <select id="pgTtsVoice"></select>
          </div>
          <div class="field">
            <label for="pgTtsLang" data-i18n="lbl.lang">Lingua</label>
            <select id="pgTtsLang">
              <option value="it">Italiano</option>
              <option value="en">English</option>
              <option value="fr">Français</option>
              <option value="es">Español</option>
              <option value="de">Deutsch</option>
            </select>
          </div>
        </div>
        <div class="actions">
          <button type="button" id="pgTtsRun" data-i18n="pg.synthesize">Sintetizza</button>
          <span class="msg" id="pgTtsStatus"></span>
        </div>
        <audio id="pgTtsAudio" controls></audio>
      </div>

      <div class="pane" id="pane-stt">
        <div class="field">
          <label for="pgSttFile" data-i18n="pg.audioFile">File audio (WAV / MP3 / M4A)</label>
          <input id="pgSttFile" type="file" accept="audio/*">
        </div>
        <div class="field">
          <label for="pgSttLang" data-i18n="lbl.lang">Lingua</label>
          <select id="pgSttLang">
            <option value="auto" data-i18n="pg.langAuto">Rilevamento automatico</option>
            <option value="it">Italiano</option>
            <option value="en">English</option>
            <option value="fr">Français</option>
            <option value="es">Español</option>
            <option value="de">Deutsch</option>
          </select>
        </div>
        <div class="actions">
          <button type="button" id="pgSttRun" data-i18n="pg.transcribe">Trascrivi</button>
          <button type="button" id="pgSttRec" class="ghost" hidden data-i18n="pg.record4s">Registra 4 s</button>
          <span class="msg" id="pgSttStatus"></span>
        </div>
        <div class="sub" id="pgMicNote" style="margin-top:6px"></div>
        <pre class="out" id="pgSttOut">—</pre>
      </div>

      <div class="pane" id="pane-voice">
        <div class="field">
          <label for="pgVcFile" data-i18n="pg.audioFile">File audio (WAV / MP3 / M4A)</label>
          <input id="pgVcFile" type="file" accept="audio/*">
        </div>
        <div class="row">
          <div class="field">
            <label for="pgVcChatId" data-i18n="pg.chatId">ID sessione (chat_id)</label>
            <input id="pgVcChatId" type="text" value="android-playground">
          </div>
          <div class="field">
            <label for="pgVcLang" data-i18n="lbl.lang">Lingua</label>
            <select id="pgVcLang">
              <option value="it">Italiano</option>
              <option value="en">English</option>
              <option value="auto" data-i18n="pg.langAuto">Auto</option>
            </select>
          </div>
        </div>
        <div class="actions">
          <button type="button" id="pgVcRun" data-i18n="pg.voiceSend">Invia audio</button>
          <button type="button" id="pgVcRec" class="ghost" hidden data-i18n="pg.record4s">Registra 4 s</button>
          <span class="msg" id="pgVcStatus"></span>
        </div>
        <pre class="out" id="pgVcOut">—</pre>
        <audio id="pgVcAudio" controls></audio>
      </div>
    </div>
  </section>

  <section class="view" id="view-log">
    <div class="card">
      <h2>
        <span data-i18n="log.title">Log del motore</span>
        <span class="spacer"></span>
        <button type="button" id="logRefresh" class="ghost pill" data-i18n="btn.refresh">Aggiorna</button>
      </h2>
      <pre class="out" id="logOut" style="max-height: 460px">—</pre>
    </div>
  </section>

  <footer id="foot">—</footer>

<script>
function el(id) { return document.getElementById(id); }

var DICT = {
  it: {
    'header.sub': 'Android · motori selezionabili e test locale',
    'tab.engines': 'Motori & Stato',
    'tab.playground': 'Playground',
    'tab.log': 'Log',
    'engines.title': 'Motori e parametri',
    'opt.llmOmni': 'Omni (testo + voce + visione)',
    'opt.llmText': 'Solo testo',
    'lbl.stt': 'Riconoscimento (STT)',
    'lbl.tts': 'Sintesi vocale (TTS)',
    'lbl.voice': 'Voce',
    'lbl.lang': 'Lingua',
    'lbl.temp': 'LLM · temperatura',
    'lbl.speed': 'TTS · velocità',
    'lbl.steps': 'Supertonic · step',
    'lbl.translate': 'STT · traduci in inglese',
    'lbl.sysPrompt': 'Prompt di sistema (vuoto = predefinito Sparky)',
    'opt.no': 'No',
    'opt.yes': 'Sì',
    'btn.save': 'Salva',
    'btn.reload': 'Ricarica',
    'btn.refresh': 'Aggiorna',
    'warn.sherpa': 'Il motore sherpa-onnx non è ancora incluso in questa build: la selezione viene salvata ma il servizio resta sull’Omni.',
    'warn.qwen': 'Qwen3-TTS Base INT4 gira on-device su CPU tramite ONNX Runtime (caricamento automatico alla prima sintesi, più lento di LFM3-Omni).',
    'live.title': 'Monitoraggio realtime',
    'lbl.qwenMode': 'Modalità Qwen3-TTS',
    'qv.title': 'Voci clonate Qwen3-TTS (locali)',
    'qv.name': 'Nome voce',
    'qv.file': 'Audio WAV PCM 16-bit (3–15 s puliti)',
    'qv.refText': 'Trascrizione esatta (ICL)',
    'qv.create': 'Crea voce',
    'qv.cancel': 'Annulla',
    'prompts.title': 'Prompt di sistema (profili API)',
    'prompts.add': 'Aggiungi profilo',
    'pg.title': 'Playground · test impostazioni attive',
    'pg.chatPrompt': 'Messaggio',
    'pg.maxTokens': 'Max token',
    'pg.tempOverride': 'Temperatura (vuoto = usa salvata)',
    'pg.send': 'Invia',
    'pg.ttsText': 'Testo da sintetizzare',
    'pg.synthesize': 'Sintetizza',
    'pg.audioFile': 'File audio (WAV / MP3 / M4A)',
    'pg.langAuto': 'Rilevamento automatico',
    'pg.transcribe': 'Trascrivi',
    'pg.record4s': 'Registra 4 s',
    'pg.chatId': 'ID sessione (chat_id)',
    'pg.voiceSend': 'Invia audio',
    'pg.micNeedHttps': 'Microfono browser disponibile solo su localhost/HTTPS; su HTTP LAN usa il caricamento file.',
    'pg.needFile': 'Seleziona un file audio o registra prima.',
    'pg.working': 'elaborazione…',
    'log.title': 'Log del motore',
    'status.online': 'online',
    'status.active': 'server attivo',
    'status.offline': 'non raggiungibile',
    'status.saving': 'salvataggio…',
    'status.saved': 'salvato',
    'card.loaded': 'caricato',
    'card.unloaded': 'non caricato',
    'card.inUse': 'in uso',
    'card.stopped': 'fermo',
  },
  en: {
    'header.sub': 'Android · selectable engines and local test',
    'tab.engines': 'Engines & Status',
    'tab.playground': 'Playground',
    'tab.log': 'Log',
    'engines.title': 'Engines and parameters',
    'opt.llmOmni': 'Omni (text + voice + vision)',
    'opt.llmText': 'Text only',
    'lbl.stt': 'Speech recognition (STT)',
    'lbl.tts': 'Speech synthesis (TTS)',
    'lbl.voice': 'Voice',
    'lbl.lang': 'Language',
    'lbl.temp': 'LLM · temperature',
    'lbl.speed': 'TTS · speed',
    'lbl.steps': 'Supertonic · steps',
    'lbl.translate': 'STT · translate to English',
    'lbl.sysPrompt': 'System prompt (empty = default Sparky)',
    'opt.no': 'No',
    'opt.yes': 'Yes',
    'btn.save': 'Save',
    'btn.reload': 'Reload',
    'btn.refresh': 'Refresh',
    'warn.sherpa': 'sherpa-onnx is not bundled in this build yet: the choice is saved while the service stays on Omni.',
    'warn.qwen': 'Qwen3-TTS Base INT4 runs on-device on CPU via ONNX Runtime (lazy-loaded on first synthesis, slower than LFM3-Omni).',
    'live.title': 'Realtime monitor',
    'lbl.qwenMode': 'Qwen3-TTS mode',
    'qv.title': 'Qwen3-TTS cloned voices (local)',
    'qv.name': 'Voice name',
    'qv.file': 'WAV PCM 16-bit audio (3–15 s clean)',
    'qv.refText': 'Exact transcript (ICL)',
    'qv.create': 'Create voice',
    'qv.cancel': 'Cancel',
    'prompts.title': 'System prompts (API profiles)',
    'prompts.add': 'Add profile',
    'pg.title': 'Playground · test active settings',
    'pg.chatPrompt': 'Message',
    'pg.maxTokens': 'Max tokens',
    'pg.tempOverride': 'Temperature (empty = saved value)',
    'pg.send': 'Send',
    'pg.ttsText': 'Text to synthesize',
    'pg.synthesize': 'Synthesize',
    'pg.audioFile': 'Audio file (WAV / MP3 / M4A)',
    'pg.langAuto': 'Auto-detect',
    'pg.transcribe': 'Transcribe',
    'pg.record4s': 'Record 4 s',
    'pg.chatId': 'Session ID (chat_id)',
    'pg.voiceSend': 'Send audio',
    'pg.micNeedHttps': 'Browser microphone requires localhost/HTTPS; over plain LAN HTTP use file upload.',
    'pg.needFile': 'Select an audio file or record first.',
    'pg.working': 'processing…',
    'log.title': 'Engine log',
    'status.online': 'online',
    'status.active': 'server active',
    'status.offline': 'unreachable',
    'status.saving': 'saving…',
    'status.saved': 'saved',
    'card.loaded': 'loaded',
    'card.unloaded': 'not loaded',
    'card.inUse': 'active',
    'card.stopped': 'stopped',
  }
};

var uiLang = 'it';
try {
  var savedUi = localStorage.getItem('ailocal_android_lang');
  if (savedUi === 'it' || savedUi === 'en') uiLang = savedUi;
  else if ((navigator.language || '').toLowerCase().indexOf('en') === 0) uiLang = 'en';
} catch (e) {}

function tr(k, fb) {
  return (DICT[uiLang] && DICT[uiLang][k]) || fb || k;
}

function applyUiLang() {
  document.documentElement.lang = uiLang;
  el('uiLangBtn').textContent = uiLang === 'it' ? 'EN' : 'IT';
  var nodes = document.querySelectorAll('[data-i18n]');
  for (var i = 0; i < nodes.length; i++) {
    var key = nodes[i].getAttribute('data-i18n');
    if (DICT[uiLang] && DICT[uiLang][key] != null) nodes[i].textContent = DICT[uiLang][key];
  }
  el('pgMicNote').textContent = (navigator.mediaDevices && navigator.mediaDevices.getUserMedia) ? '' : tr('pg.micNeedHttps');
}

function card(title, rows, badge, badgeClass) {
  var cells = rows.map(function(r) { return '<dt>' + r[0] + '</dt><dd>' + r[1] + '</dd>'; }).join('');
  var b = badge ? '<span class="badge ' + (badgeClass || '') + '">' + badge + '</span>' : '';
  return '<div class="card"><h2>' + title + b + '</h2><dl class="kv">' + cells + '</dl></div>';
}

function esc(v) {
  return String(v == null ? '' : v).replace(/[&<>"]/g, function(c) {
    return { '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;' }[c];
  });
}

var voicesCache = [];
var ttsBlobUrl = null;
var vcBlobUrl = null;

async function getJSON(url) {
  var r = await fetch(url, { cache: 'no-store' });
  if (!r.ok) throw new Error('HTTP ' + r.status + ' su ' + url);
  return r.json();
}

function fillVoiceSelect(targetId, list, selected) {
  var sel = el(targetId);
  sel.innerHTML = '';
  (list || []).forEach(function(v) {
    var o = document.createElement('option');
    o.value = v.id;
    o.textContent = v.name || v.id;
    if (v.id === selected) o.selected = true;
    sel.appendChild(o);
  });
  if (!sel.options.length) {
    var o = document.createElement('option');
    o.value = ''; o.textContent = '—';
    sel.appendChild(o);
  }
}

async function loadVoices(selected) {
  try {
    var v = await getJSON('api/voices');
    voicesCache = v || [];
    fillVoiceSelect('voice', voicesCache, selected);
    fillVoiceSelect('pgTtsVoice', voicesCache, selected || (voicesCache[0] && voicesCache[0].id) || '');
  } catch (e) {
    fillVoiceSelect('voice', [], selected);
    fillVoiceSelect('pgTtsVoice', [], selected);
  }
}

function updateSherpaNote() {
  var p = el('tts').value;
  el('sherpaWarn').hidden = !(p === 'supertonic' || p === 'kokoro');
  el('qwenWarn').hidden = p !== 'qwen';
  el('qwenModeWrap').hidden = p !== 'qwen';
}

function applySettings(s) {
  el('llm').value = (s.llm && s.llm.provider) || 'omni';
  el('stt').value = (s.stt && s.stt.provider) || 'omni';
  el('tts').value = (s.tts && s.tts.provider) || 'lfm3-omni';
  el('qwenMode').value = (s.tts && s.tts.qwenMode) || 'both';
  el('lang').value = (s.tts && s.tts.language) || 'it';
  el('temp').value = (s.llm && s.llm.temperature != null) ? s.llm.temperature : 0;
  el('speed').value = (s.tts && s.tts.speed != null) ? s.tts.speed : 1;
  el('steps').value = (s.tts && s.tts.steps != null) ? s.tts.steps : 8;
  el('translate').value = String(!!(s.stt && s.stt.translate));
  el('sysPrompt').value = (s.llm && s.llm.systemPrompt) || '';
  el('pgTtsLang').value = (s.tts && s.tts.language) || 'it';
  el('pgVcLang').value = (s.tts && s.tts.language) || 'it';
  loadVoices((s.tts && s.tts.voice) || '');
  updateSherpaNote();
  refreshQwenVoices();
  refreshPrompts();
}

async function loadAll() {
  var s = await getJSON('api/settings');
  applySettings(s);
}

async function save() {
  var btn = el('save');
  var msg = el('msg');
  btn.disabled = true;
  msg.className = 'msg';
  msg.textContent = tr('status.saving');
  try {
    var s = await getJSON('api/settings');
    s.llm.provider = el('llm').value;
    s.stt.provider = el('stt').value;
    s.tts.provider = el('tts').value;
    s.tts.qwenMode = el('qwenMode').value;
    s.tts.voice = el('voice').value;
    s.tts.language = el('lang').value;
    s.stt.language = el('lang').value;
    s.llm.temperature = parseFloat(el('temp').value) || 0;
    s.llm.systemPrompt = el('sysPrompt').value.trim();
    s.tts.speed = parseFloat(el('speed').value) || 1;
    s.tts.steps = parseInt(el('steps').value, 10) || 8;
    s.stt.translate = el('translate').value === 'true';

    var r = await fetch('api/settings', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify(s),
    });
    if (!r.ok) throw new Error('HTTP ' + r.status);
    msg.className = 'msg ok';
    msg.textContent = tr('status.saved');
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
    var h = await getJSON('health');
    var st = await getJSON('api/settings');
    var hw = h.hardware || {};

    var ok = h.omni === true;
    el('dot').className = 'dot ' + (ok ? 'ok' : 'off');
    el('status').textContent = ok ? tr('status.online') : tr('status.active');

    var ttsProvider = (st.tts && st.tts.provider) || 'lfm3-omni';
    var sttProvider = (st.stt && st.stt.provider) || 'omni';
    var llmProvider = (st.llm && st.llm.provider) || 'omni';
    var voices = (h.voices || []).join(', ') || '—';
    var loadedTxt = ok ? tr('card.loaded') : tr('card.unloaded');
    var badgeTxt = ok ? tr('card.inUse') : tr('card.stopped');
    var badgeCls = ok ? 'ok' : 'off';

    var cards = [
      card('Chat (LLM)', [
        ['Provider', esc(llmProvider)],
        ['Status', loadedTxt],
        ['Backend', esc(hw.backend || 'CPU')],
        ['Temp', esc(st.llm && st.llm.temperature)],
      ], badgeTxt, badgeCls),
      card('STT', [
        ['Provider', esc(sttProvider)],
        ['Status', loadedTxt],
        ['Lang', esc(st.stt && st.stt.language)],
        ['Translate', (st.stt && st.stt.translate) ? tr('opt.yes') : tr('opt.no')],
      ], badgeTxt, badgeCls),
      card('TTS', [
        ['Provider', esc(ttsProvider)],
        ['Status', loadedTxt],
        ['Voices', esc(voices)],
        ['Speed', esc(st.tts && st.tts.speed)],
      ], badgeTxt, badgeCls),
      card('Hardware & API', [
        ['Backend', esc(hw.backend || 'CPU')],
        ['GPU layers', esc(hw.gpuLayers != null ? hw.gpuLayers : 0)],
        ['CPU threads', esc(hw.cpuThreads || '?')],
        ['Note', esc(hw.backendNote || '—')],
      ], null),
    ].join('');

    el('cards').innerHTML = cards;
    el('error').innerHTML = h.error ? '<div class="error">' + esc(h.error) + '</div>' : '';
    el('foot').textContent = (h.version ? h.version + ' · ' : '') + new Date().toLocaleTimeString(uiLang === 'en' ? 'en-US' : 'it-IT') + ' · 5 s';
    el('status').title = location.href;
  } catch (e) {
    el('dot').className = 'dot off';
    el('status').textContent = tr('status.offline');
    el('cards').innerHTML = card('Engine', [['Status', tr('card.unloaded')]], tr('card.stopped'), 'off');
    el('foot').textContent = String(e);
  }
}

/* ---- Audio conversion to 16 kHz mono PCM16 WAV for STT / Voice Chat ---- */
function encodeWav16k(floatSamples) {
  var len = floatSamples.length;
  var buf = new ArrayBuffer(44 + len * 2);
  var dv = new DataView(buf);
  function ws(off, s) { for (var i = 0; i < s.length; i++) dv.setUint8(off + i, s.charCodeAt(i)); }
  ws(0, 'RIFF'); dv.setUint32(4, 36 + len * 2, true); ws(8, 'WAVE');
  ws(12, 'fmt '); dv.setUint32(16, 16, true); dv.setUint16(20, 1, true);
  dv.setUint16(22, 1, true); dv.setUint32(24, 16000, true);
  dv.setUint32(28, 32000, true); dv.setUint16(32, 2, true); dv.setUint16(34, 16, true);
  ws(36, 'data'); dv.setUint32(40, len * 2, true);
  var pos = 44;
  for (var i = 0; i < len; i++) {
    var s = Math.max(-1, Math.min(1, floatSamples[i]));
    dv.setInt16(pos, s < 0 ? s * 0x8000 : s * 0x7FFF, true);
    pos += 2;
  }
  return new Blob([buf], { type: 'audio/wav' });
}

async function normalizeAudioToWav(blobOrFile) {
  var Ctx = window.AudioContext || window.webkitAudioContext;
  var Off = window.OfflineAudioContext || window.webkitOfflineAudioContext;
  if (!Ctx || !Off) return blobOrFile;
  try {
    var arr = await blobOrFile.arrayBuffer();
    var ctx = new Ctx();
    var decoded = await ctx.decodeAudioData(arr.slice(0));
    if (ctx.close) ctx.close().catch(function() {});
    var targetLen = Math.max(1, Math.ceil(decoded.duration * 16000));
    var off = new Off(1, targetLen, 16000);
    var src = off.createBufferSource();
    src.buffer = decoded;
    src.connect(off.destination);
    src.start(0);
    var rendered = await off.startRendering();
    return encodeWav16k(rendered.getChannelData(0));
  } catch (e) {
    return blobOrFile;
  }
}

async function record4sWav() {
  var stream = await navigator.mediaDevices.getUserMedia({ audio: true });
  return new Promise(function(resolve, reject) {
    var chunks = [];
    var rec = new MediaRecorder(stream);
    rec.ondataavailable = function(ev) { if (ev.data && ev.data.size > 0) chunks.push(ev.data); };
    rec.onerror = function(ev) { stream.getTracks().forEach(function(t) { t.stop(); }); reject(ev.error || new Error('Mic error')); };
    rec.onstop = async function() {
      stream.getTracks().forEach(function(t) { t.stop(); });
      try {
        var raw = new Blob(chunks, { type: rec.mimeType || 'audio/webm' });
        resolve(await normalizeAudioToWav(raw));
      } catch (err) { reject(err); }
    };
    rec.start();
    setTimeout(function() { if (rec.state === 'recording') rec.stop(); }, 4000);
  });
}

/* ---- Playground actions ---- */
async function runPgChat() {
  var btn = el('pgChatSend'), status = el('pgChatStatus'), out = el('pgChatOut');
  btn.disabled = true; status.className = 'msg'; status.textContent = tr('pg.working');
  out.className = 'out';
  var t0 = performance.now();
  try {
    var payload = {
      model: 'local-omni',
      messages: [{ role: 'user', content: el('pgChatInput').value }],
      max_tokens: parseInt(el('pgChatTokens').value, 10) || 160
    };
    var tempRaw = el('pgChatTemp').value.trim();
    if (tempRaw !== '') payload.temperature = parseFloat(tempRaw);
    var r = await fetch('v1/chat/completions', {
      method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(payload)
    });
    var text = await r.text();
    if (!r.ok) throw new Error(text || ('HTTP ' + r.status));
    var data = JSON.parse(text);
    var answer = (data.choices && data.choices[0] && data.choices[0].message && data.choices[0].message.content) || '';
    var ms = Math.round(performance.now() - t0);
    var comp = (data.usage && data.usage.completion_tokens) || 0;
    var tps = ms > 0 ? (comp * 1000 / ms).toFixed(1) : '0.0';
    out.textContent = answer || '(vuoto)';
    status.className = 'msg ok';
    status.textContent = comp + ' tok · ' + ms + ' ms (' + tps + ' tok/s)';
  } catch (e) {
    out.className = 'out err';
    out.textContent = String(e);
    status.className = 'msg err';
    status.textContent = 'Errore';
  } finally {
    btn.disabled = false;
  }
}

async function runPgTts() {
  var btn = el('pgTtsRun'), status = el('pgTtsStatus'), audio = el('pgTtsAudio');
  btn.disabled = true; status.className = 'msg'; status.textContent = tr('pg.working');
  var t0 = performance.now();
  try {
    var r = await fetch('v1/audio/speech', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({
        model: 'local-omni',
        input: el('pgTtsInput').value,
        voice: el('pgTtsVoice').value || el('voice').value || 'female',
        language: el('pgTtsLang').value || el('lang').value || 'it'
      })
    });
    if (!r.ok) throw new Error(await r.text() || ('HTTP ' + r.status));
    var blob = await r.blob();
    if (ttsBlobUrl) URL.revokeObjectURL(ttsBlobUrl);
    ttsBlobUrl = URL.createObjectURL(blob);
    audio.src = ttsBlobUrl;
    audio.load();
    audio.play().catch(function() {});
    status.className = 'msg ok';
    status.textContent = Math.round(performance.now() - t0) + ' ms · ' + (el('pgTtsVoice').value || 'default');
  } catch (e) {
    status.className = 'msg err';
    status.textContent = String(e);
  } finally {
    btn.disabled = false;
  }
}

async function runPgStt(overrideBlob) {
  var btn = el('pgSttRun'), status = el('pgSttStatus'), out = el('pgSttOut');
  var file = overrideBlob || (el('pgSttFile').files && el('pgSttFile').files[0]);
  if (!file) { status.className = 'msg err'; status.textContent = tr('pg.needFile'); return; }
  btn.disabled = true; status.className = 'msg'; status.textContent = tr('pg.working'); out.className = 'out';
  try {
    var wav = await normalizeAudioToWav(file);
    var form = new FormData();
    form.append('file', wav, 'audio.wav');
    form.append('language', el('pgSttLang').value);
    var endpoint = el('translate').value === 'true' ? 'v1/audio/translations' : 'v1/audio/transcriptions';
    var r = await fetch(endpoint, { method: 'POST', body: form });
    var txt = await r.text();
    if (!r.ok) throw new Error(txt || ('HTTP ' + r.status));
    var data = JSON.parse(txt);
    out.textContent = data.text || '(vuoto)';
    status.className = 'msg ok';
    status.textContent = Math.round(data.duration || 0) + ' ms (' + (data.language || 'auto') + ')';
  } catch (e) {
    out.className = 'out err';
    out.textContent = String(e);
    status.className = 'msg err';
    status.textContent = 'Errore';
  } finally {
    btn.disabled = false;
  }
}

async function runPgVoiceChat(overrideBlob) {
  var btn = el('pgVcRun'), status = el('pgVcStatus'), out = el('pgVcOut'), audio = el('pgVcAudio');
  var file = overrideBlob || (el('pgVcFile').files && el('pgVcFile').files[0]);
  if (!file) { status.className = 'msg err'; status.textContent = tr('pg.needFile'); return; }
  btn.disabled = true; status.className = 'msg'; status.textContent = tr('pg.working'); out.className = 'out';
  var t0 = performance.now();
  try {
    var wav = await normalizeAudioToWav(file);
    var form = new FormData();
    form.append('file', wav, 'audio.wav');
    form.append('chat_id', el('pgVcChatId').value.trim() || 'android-playground');
    form.append('language', el('pgVcLang').value);
    form.append('voice', el('pgTtsVoice').value || el('voice').value || 'female');
    var r = await fetch('v1/voice/chat', { method: 'POST', body: form });
    var txt = await r.text();
    if (!r.ok) throw new Error(txt || ('HTTP ' + r.status));
    var data = JSON.parse(txt);
    out.textContent = 'User: ' + (data.userText || '—') + '\nAssistant: ' + (data.assistantText || '—');
    if (data.audioBase64) {
      if (vcBlobUrl) URL.revokeObjectURL(vcBlobUrl);
      var bin = atob(data.audioBase64);
      var bytes = new Uint8Array(bin.length);
      for (var i = 0; i < bin.length; i++) bytes[i] = bin.charCodeAt(i);
      vcBlobUrl = URL.createObjectURL(new Blob([bytes], { type: data.mimeType || 'audio/wav' }));
      audio.src = vcBlobUrl;
      audio.load();
      audio.play().catch(function() {});
    }
    status.className = 'msg ok';
    status.textContent = Math.round(performance.now() - t0) + ' ms';
  } catch (e) {
    out.className = 'out err';
    out.textContent = String(e);
    status.className = 'msg err';
    status.textContent = 'Errore';
  } finally {
    btn.disabled = false;
  }
}

async function refreshLog() {
  try {
    var r = await fetch('api/log', { cache: 'no-store' });
    if (!r.ok) throw new Error('HTTP ' + r.status);
    var txt = await r.text();
    var lines = txt.split('\n').slice(-120).join('\n');
    el('logOut').textContent = lines || '—';
  } catch (e) {
    el('logOut').textContent = String(e);
  }
}

/* ---- Wiring ---- */
el('mainTabs').addEventListener('click', function(e) {
  var btn = e.target.closest('.tab-btn');
  if (!btn) return;
  var view = btn.getAttribute('data-view');
  document.querySelectorAll('#mainTabs .tab-btn').forEach(function(b) { b.classList.toggle('active', b === btn); });
  document.querySelectorAll('.view').forEach(function(v) { v.classList.toggle('active', v.id === 'view-' + view); });
  if (view === 'log') refreshLog();
});

el('pgTabs').addEventListener('click', function(e) {
  var btn = e.target.closest('.tab-btn');
  if (!btn) return;
  var pane = btn.getAttribute('data-pane');
  document.querySelectorAll('#pgTabs .tab-btn').forEach(function(b) { b.classList.toggle('active', b === btn); });
  document.querySelectorAll('#view-playground .pane').forEach(function(p) { p.classList.toggle('active', p.id === 'pane-' + pane); });
});

el('uiLangBtn').addEventListener('click', function() {
  uiLang = uiLang === 'it' ? 'en' : 'it';
  try { localStorage.setItem('ailocal_android_lang', uiLang); } catch (e) {}
  applyUiLang();
  refresh();
});

async function refreshLive() {
  try {
    var lv = await getJSON('api/status/live');
    var busy = lv.activeCount > 0;
    el('liveBadge').textContent = busy ? (lv.activeCount + ' active') : 'Idle';
    el('liveBadge').className = 'badge ' + (busy ? 'ok' : 'off');
    var mem = lv.memory || {};
    var gpu = lv.gpu || {};
    el('liveGrid').innerHTML =
      '<div class="kv"><dt>RAM App</dt><dd>' + esc(mem.totalAppRamMb || 0) + ' MB</dd></div>' +
      '<div class="kv"><dt>RAM Free</dt><dd>' + ((mem.systemFreeMb || 0) / 1024).toFixed(1) + ' / ' + ((mem.systemTotalMb || 0) / 1024).toFixed(1) + ' GB</dd></div>' +
      '<div class="kv"><dt>Mode</dt><dd>' + (gpu.cpuOnlyMode ? 'CPU' : 'GPU') + '</dd></div>' +
      '<div class="kv"><dt>Omni</dt><dd>' + ((lv.engines && lv.engines.llm) ? 'ON' : 'OFF') + '</dd></div>';
    el('liveActive').textContent = busy
      ? lv.active.map(function(o) { return o.kind.toUpperCase() + ' ' + o.path + ' (' + (o.elapsedMs / 1000).toFixed(1) + 's)'; }).join(' · ')
      : '';
  } catch (e) {}
}

async function refreshQwenVoices() {
  try {
    var data = await getJSON('api/tts/qwen/voices');
    var list = data.customVoices || [];
    if (!list.length) {
      el('qvList').innerHTML = '<div class="sub">—</div>';
      return;
    }
    el('qvList').innerHTML = list.map(function(v) {
      return '<div style="border:1px solid var(--stroke);border-radius:9px;padding:8px 10px;">' +
        '<b>' + esc(v.name) + '</b> <code>clone:' + esc(v.id) + '</code> ' +
        '<span class="sub">' + esc((v.language || 'it').toUpperCase()) + ' · ' + Number(v.durationSec || 0).toFixed(1) + 's · ' +
        (v.encoded ? ('emb ' + v.embeddingDim + (v.iclEncoded ? ' · ICL ' + v.iclFrames : '')) : 'WAV') + '</span> ' +
        '<button type="button" class="ghost pill" data-del-qv="' + esc(v.id) + '">×</button>' +
        (v.audioAvailable ? '<audio controls preload="none" src="api/tts/qwen/voices/' + encodeURIComponent(v.id) + '/audio" style="margin-top:6px;height:30px"></audio>' : '') +
        '</div>';
    }).join('');
    document.querySelectorAll('[data-del-qv]').forEach(function(b) {
      b.addEventListener('click', async function() {
        var id = b.getAttribute('data-del-qv');
        await fetch('api/tts/qwen/voices/' + encodeURIComponent(id), { method: 'DELETE' });
        refreshQwenVoices();
        loadVoices(el('voice').value);
      });
    });
  } catch (e) {}
}

async function refreshPrompts() {
  try {
    var st = await getJSON('api/prompts');
    var list = st.prompts || [];
    el('promptsList').innerHTML = list.map(function(p) {
      var def = p.id === st.defaultId;
      return '<div style="display:flex;align-items:center;gap:8px;border:1px solid var(--stroke);border-radius:8px;padding:6px 10px;">' +
        '<span style="flex:1"><b>' + esc(p.name) + (def ? ' ★' : '') + '</b> <code class="sub">' + esc(p.id) + '</code></span>' +
        (!def ? '<button type="button" class="ghost pill" data-def-pr="' + esc(p.id) + '">★</button>' : '') +
        (list.length > 1 ? '<button type="button" class="ghost pill" data-del-pr="' + esc(p.id) + '">×</button>' : '') +
        '</div>';
    }).join('');
    document.querySelectorAll('[data-def-pr]').forEach(function(b) {
      b.addEventListener('click', async function() {
        await fetch('api/prompts/' + encodeURIComponent(b.getAttribute('data-def-pr')) + '/default', { method: 'PUT' });
        refreshPrompts();
      });
    });
    document.querySelectorAll('[data-del-pr]').forEach(function(b) {
      b.addEventListener('click', async function() {
        await fetch('api/prompts/' + encodeURIComponent(b.getAttribute('data-del-pr')), { method: 'DELETE' });
        refreshPrompts();
      });
    });
  } catch (e) {}
}

el('tts').addEventListener('change', function() {
  updateSherpaNote();
  loadVoices(el('voice').value);
});
el('qwenMode').addEventListener('change', function() {
  save().then(function() { loadVoices(el('voice').value); });
});
el('qvRefresh').addEventListener('click', refreshQwenVoices);
el('qvForm').addEventListener('submit', async function(e) {
  e.preventDefault();
  var file = el('qvFile').files && el('qvFile').files[0];
  var name = el('qvName').value.trim();
  if (!name || !file) { el('qvMsg').className = 'msg err'; el('qvMsg').textContent = 'Nome e WAV richiesti'; return; }
  var fd = new FormData();
  fd.append('file', file);
  fd.append('name', name);
  fd.append('language', el('qvLang').value);
  fd.append('referenceText', el('qvRefText').value.trim());
  fd.append('effect', 'none');
  var r = await fetch('api/tts/qwen/voices', { method: 'POST', body: fd });
  if (r.ok) {
    el('qvName').value = ''; el('qvRefText').value = ''; el('qvFile').value = '';
    el('qvMsg').className = 'msg ok'; el('qvMsg').textContent = 'Creata';
    refreshQwenVoices(); loadVoices(el('voice').value);
  } else {
    el('qvMsg').className = 'msg err'; el('qvMsg').textContent = await r.text();
  }
});
el('prSave').addEventListener('click', async function() {
  var name = el('prName').value.trim(), prompt = el('prText').value.trim();
  if (!name || !prompt) { el('prMsg').className = 'msg err'; el('prMsg').textContent = 'Nome e testo richiesti'; return; }
  var r = await fetch('api/prompts', {
    method: 'POST', headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ name: name, prompt: prompt })
  });
  if (r.ok) {
    el('prName').value = ''; el('prText').value = '';
    el('prMsg').className = 'msg ok'; el('prMsg').textContent = 'Salvato';
    refreshPrompts();
  }
});
el('save').addEventListener('click', save);
el('reload').addEventListener('click', function() {
  loadAll().catch(function(e) { el('msg').className = 'msg err'; el('msg').textContent = String(e); });
});

el('pgChatSend').addEventListener('click', runPgChat);
el('pgTtsRun').addEventListener('click', runPgTts);
el('pgSttRun').addEventListener('click', function() { runPgStt(null); });
el('pgVcRun').addEventListener('click', function() { runPgVoiceChat(null); });
el('logRefresh').addEventListener('click', refreshLog);

if (navigator.mediaDevices && navigator.mediaDevices.getUserMedia) {
  el('pgSttRec').hidden = false;
  el('pgVcRec').hidden = false;
  el('pgSttRec').addEventListener('click', function() {
    el('pgSttRec').disabled = true;
    el('pgSttStatus').textContent = 'REC 4s…';
    record4sWav().then(function(wav) { return runPgStt(wav); }).catch(function(e) {
      el('pgSttStatus').className = 'msg err'; el('pgSttStatus').textContent = String(e);
    }).finally(function() { el('pgSttRec').disabled = false; });
  });
  el('pgVcRec').addEventListener('click', function() {
    el('pgVcRec').disabled = true;
    el('pgVcStatus').textContent = 'REC 4s…';
    record4sWav().then(function(wav) { return runPgVoiceChat(wav); }).catch(function(e) {
      el('pgVcStatus').className = 'msg err'; el('pgVcStatus').textContent = String(e);
    }).finally(function() { el('pgVcRec').disabled = false; });
  });
}

applyUiLang();
loadAll().catch(function() {});
refresh();
refreshLive();
setInterval(refresh, 5000);
setInterval(refreshLive, 2000);
</script>
</body>
</html>
""".trimIndent()
}
