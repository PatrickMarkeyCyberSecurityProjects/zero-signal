(() => {
  'use strict';
  const $ = id => document.getElementById(id);
  const host = window.chrome && window.chrome.webview;
  const send = m => { if (host) host.postMessage(m); };
  const root = document.documentElement;

  const S = { np: null, status: null, settings: null, tm: null, history: [], hIdx: -1, busy: false };
  const MODE_BRIEF = {
    focus: 'Deep work. Steady, low-distraction selections. Slow preset rotation.',
    flow: 'Balanced. Favourites mixed with adjacent discoveries.',
    energy: 'High tempo, big dynamics. Fast rotation with beat cuts.',
    chill: 'Slow, warm and spacious. Long blends.',
    discover: 'Unfamiliar artists, deep cuts and new releases.',
  };

  // ---------------------------------------------------------------- helpers
  const text = (id, v) => { const el = $(id); if (el.textContent !== v) el.textContent = v; };
  const cls = (el, name, on) => el.classList.toggle(name, !!on);
  const led = (id, state) => { $(id).className = 'led' + (state ? ' ' + state : ''); };
  const fmtTime = s => { s = Math.max(0, Math.floor(s || 0)); return Math.floor(s / 60) + ':' + String(s % 60).padStart(2, '0'); };
  const fmtHz = hz => !hz ? '—' : hz >= 1000 ? (hz / 1000).toFixed(hz >= 10000 ? 0 : 1) + ' kHz' : Math.round(hz) + ' Hz';
  const db = v => v > 0 ? 20 * Math.log10(v) : -Infinity;
  const level = v => Math.max(0, Math.min(1, (db(v) + 60) / 60));

  // ---------------------------------------------------------------- terminal
  const log = $('log'), input = $('input');
  function line(kind, s) {
    const stick = log.scrollTop + log.clientHeight >= log.scrollHeight - 24;
    const el = document.createElement('div');
    el.className = kind;
    el.textContent = s;
    log.appendChild(el);
    while (log.childElementCount > 400) log.firstElementChild.remove();
    if (stick || kind === 'user') log.scrollTop = log.scrollHeight;
  }
  $('line').addEventListener('submit', e => {
    e.preventDefault();
    const v = input.value.trim();
    if (!v) return;
    input.value = '';
    S.history = S.history.filter(h => h !== v); S.history.push(v); S.hIdx = -1;
    if (v === 'clear' || v === 'cls') { log.textContent = ''; return; }
    line('user', v);
    send({ t: 'cmd', text: v });
  });
  input.addEventListener('keydown', e => {
    if (e.key === 'ArrowUp' || e.key === 'ArrowDown') {
      if (!S.history.length) return;
      e.preventDefault();
      if (S.hIdx < 0) S.hIdx = S.history.length;
      S.hIdx = Math.max(0, Math.min(S.history.length, S.hIdx + (e.key === 'ArrowUp' ? -1 : 1)));
      input.value = S.history[S.hIdx] || '';
      requestAnimationFrame(() => input.setSelectionRange(input.value.length, input.value.length));
    } else if (e.key === 'Escape') {
      if (S.busy) send({ t: 'cmd', text: 'abort' }); else input.value = '';
    }
  });
  $('term').addEventListener('mouseup', () => { if (!String(getSelection())) input.focus(); });
  addEventListener('keydown', e => {
    if (e.target === input || e.target.tagName === 'SELECT' || e.ctrlKey || e.altKey || e.metaKey) return;
    if (e.key.length === 1) input.focus();
  });

  // ---------------------------------------------------------------- spectrum (drawn only from real analysis frames)
  const cv = $('spectrum'), ctx = cv.getContext('2d');
  const N = 48, cur = new Float32Array(N), peak = new Float32Array(N), target = new Float32Array(N);
  let raf = 0, signal = false, accent = '122,212,236', hi = '196,242,255', lastReadout = 0;
  function readColors() {
    const cs = getComputedStyle(root);
    accent = cs.getPropertyValue('--a').trim(); hi = cs.getPropertyValue('--hi').trim();
    schedule();
  }
  // Redraws are driven by analysis frames (about 30 per second), not by the display refresh rate,
  // so a 120 Hz or 165 Hz monitor does not multiply the work. A short timer finishes the decay
  // after the signal stops.
  let lastDraw = 0, decayTimer = 0;
  function schedule() {
    if (raf) return;
    const wait = 30 - (performance.now() - lastDraw);
    if (wait > 1) { if (!decayTimer) decayTimer = setTimeout(() => { decayTimer = 0; schedule(); }, wait); return; }
    raf = requestAnimationFrame(draw);
  }
  function draw() {
    raf = 0; lastDraw = performance.now();
    const dpr = devicePixelRatio || 1, w = Math.round(cv.clientWidth * dpr), h = Math.round(cv.clientHeight * dpr);
    if (w < 2 || h < 2) return;
    if (cv.width !== w || cv.height !== h) { cv.width = w; cv.height = h; }
    ctx.clearRect(0, 0, w, h);
    ctx.fillStyle = `rgba(${accent},.10)`;
    for (let g = 1; g < 4; g++) ctx.fillRect(0, Math.round(h * g / 4), w, 1);
    const step = w / N, bw = Math.max(1, Math.floor(step) - Math.max(1, Math.round(dpr)));
    let moving = false;
    for (let i = 0; i < N; i++) {
      const t = target[i];
      cur[i] += (t - cur[i]) * (t > cur[i] ? 0.8 : 0.4);
      peak[i] = Math.max(cur[i], peak[i] - 0.022);
      if (cur[i] > 0.004 || peak[i] > 0.004) moving = true;
      const x = Math.floor(i * step), bh = Math.round(cur[i] * (h - 2));
      if (bh > 0) { ctx.fillStyle = `rgba(${accent},${0.35 + cur[i] * 0.6})`; ctx.fillRect(x, h - bh, bw, bh); }
      const py = h - Math.round(peak[i] * (h - 2)) - 1;
      if (peak[i] > 0.01) { ctx.fillStyle = `rgb(${hi})`; ctx.fillRect(x, py, bw, 1); }
    }
    if (!signal && !moving) {
      ctx.fillStyle = `rgba(${accent},.34)`;
      ctx.font = `${Math.round(9 * dpr)}px "Cascadia Mono", Consolas, monospace`;
      ctx.textAlign = 'center';
      ctx.fillText('N O   S I G N A L', w / 2, h / 2);
    }
    if (moving) schedule();
  }
  const meter = (id, v) => { $(id).style.transform = `scaleX(${v.toFixed(3)})`; };

  // ---------------------------------------------------------------- now playing
  const PLAY = 'M6 3.5l11 6.5-11 6.5z', PAUSE = 'M6.5 4v12M13.5 4v12';
  let progTimer = 0;
  function position() {
    const n = S.np; if (!n) return 0;
    let p = n.pos;
    if (n.status === 'playing' && n.stamp > 0) p += (Date.now() - n.stamp) / 1000;
    return n.dur > 0 ? Math.min(p, n.dur) : p;
  }
  function renderProgress() {
    const n = S.np, p = position(), d = n ? n.dur : 0;
    $('prog-fill').style.width = d > 0 ? (p / d * 100).toFixed(2) + '%' : '0';
    text('t-pos', fmtTime(p)); text('t-rem', d > 0 ? '-' + fmtTime(d - p) : '0:00');
  }
  function renderNp() {
    const n = S.np; if (!n) return;
    const has = n.connected && n.title;
    cls($('right'), 'idle', !has);
    text('np-title', has ? n.title : 'NO TRACK');
    text('np-artist', has ? n.artist : n.appRunning ? 'Apple Music is open. Press play, or type a request below.' : 'Apple Music is not running. Type a request below to start it.');
    text('np-album', has ? n.album : '');
    text('np-status', has ? n.status.toUpperCase() : 'IDLE');
    $('ico-play').firstElementChild.setAttribute('d', n.status === 'playing' ? PAUSE : PLAY);
    cls($('tp-shuffle'), 'on', n.shuffle === true);
    cls($('tp-repeat'), 'on', n.repeat === 'all' || n.repeat === 'one');
    cls($('tp-repeat'), 'one', n.repeat === 'one');
    clearInterval(progTimer);
    if (n.status === 'playing') progTimer = setInterval(renderProgress, 500);
    renderProgress(); renderLink();
  }
  function renderLink() {
    const n = S.np, st = S.status, sig = S.tm && S.tm.sig;
    let label = 'OFFLINE', l = '';
    if (n && n.connected) { label = 'LINKED · ' + n.status.toUpperCase(); l = n.status === 'playing' ? 'live' : 'on'; }
    else if (n && n.appRunning) { label = 'APP OPEN · IDLE'; l = 'on'; }
    text('link-state', label); led('link-led', l);
    if (!st) return;
    const a = st.audio;
    const tap = a.state === 'capturing' ? (sig ? 'LIVE' : 'ARMED') : a.state === 'error' ? 'ERROR' : 'WAITING';
    text('tap-state', tap); $('tap-state').className = a.state === 'error' ? 'bad' : '';
    $('tap-state').title = a.error || 'Process-specific loopback: only Apple Music is captured, in memory, never stored.';
    text('tap-src', a.pid ? `${a.target} · ${a.pid}` : '—');
    $('tap-src').title = a.pid ? `Windows process loopback on ${a.target}.exe (pid ${a.pid}), ${a.rate / 1000} kHz` : '';
    text('api-state', st.ai.apiOk ? 'SIGNED IN' : st.ai.api.toUpperCase());
    $('api-state').className = st.ai.apiOk ? '' : 'warn';
    $('api-state').title = st.ai.apiOk ? 'Apple Music API (MCP) is signed in.' : 'Library and recommendations need a one-time sign-in. Type: signin';
  }

  // ---------------------------------------------------------------- message handlers
  const H = {
    init(m) {
      S.history = m.history || [];
      line('sys', `ZERO//SIGNAL ${m.version}  ·  type help for commands, or just ask for music`);
      requestAnimationFrame(() => { $('app').classList.remove('booting'); setTimeout(reportRect, 700); });
      input.focus();
    },
    settings(m) {
      S.settings = m;
      const themeChanged = root.dataset.theme !== m.theme, designChanged = root.dataset.design !== m.design;
      root.dataset.theme = m.theme; root.dataset.design = m.design;
      document.querySelectorAll('#themes button').forEach(b => cls(b, 'on', b.dataset.theme === m.theme));
      cls($('pin'), 'on', m.alwaysOnTop);
      cls($('pv-auto'), 'on', m.autoRotate); cls($('pv-favonly'), 'on', m.favoritesOnly);
      pick($('pv-rot'), m.rotationSeconds, v => v + 's'); pick($('pv-blend'), m.transitionSeconds, v => v + 's'); pick($('pv-fps'), m.fpsLimit, v => v);
      const modes = $('modes');
      if (!modes.childElementCount) m.modes.forEach(x => {
        const b = document.createElement('button'); b.textContent = x.label; b.dataset.mode = x.id;
        b.addEventListener('click', () => send({ t: 'mode', m: x.id })); modes.appendChild(b);
      });
      modes.querySelectorAll('button').forEach(b => cls(b, 'on', b.dataset.mode === m.mode));
      text('mode-name', (m.modes.find(x => x.id === m.mode) || { label: m.mode }).label);
      text('mode-brief', MODE_BRIEF[m.mode] || '');
      text('mode-rot', `HOLD ${m.rotationSeconds}s`);
      text('pre-rot', m.autoRotate ? `AUTO · ${m.rotationSeconds}s${m.beatCuts ? ' · BEAT' : ''}` : 'LOCKED');
      if (themeChanged) readColors();
      if (designChanged) setTimeout(reportRect, 60);
    },
    status(m) {
      S.status = m;
      const a = m.ai, st = a.state;
      text('ai-state', st.toUpperCase()); led('ai-led', st === 'thinking' ? 'busy' : st === 'online' ? 'live' : st === 'standby' ? 'on' : st === 'error' ? 'bad' : '');
      text('ai-model', (a.model || '').toUpperCase());
      text('ai-cli', a.cli ? 'CLAUDE CODE ' + a.cli.split(' ')[0] : 'NOT INSTALLED');
      text('ai-time', st === 'online' || st === 'error' ? a.detail : '');
      const servers = Object.entries(a.mcp || {});
      text('ai-mcp', servers.length ? servers.map(([k, v]) => `${k.toUpperCase()} ${v === 'connected' ? 'OK' : v.toUpperCase()}`).join(' · ') : 'ON DEMAND');
      $('ai-mcp').title = 'MCP tool servers the AI can call. They start with each request.';
      S.busy = st === 'thinking';
      cls($('bottom'), 'busy', S.busy);
      text('term-state', S.busy ? 'THINKING · ESC TO ABORT' : st === 'offline' ? 'AI OFFLINE · LOCAL COMMANDS ONLY' : 'READY');
      led('term-led', S.busy ? 'busy' : st === 'offline' ? '' : 'on');
      const v = m.viz;
      text('viz-engine', v.engine ? `PROJECTM ${v.engine} · ${v.presets.toLocaleString()} PRESETS` : '');
      if (v.error) text('viz-msg', 'VISUALIZER UNAVAILABLE: ' + v.error);
      else if (v.ready && !v.presets) text('viz-msg', 'NO PRESETS FOUND. RUN Get-Presets.ps1 (see README)');
      S.renderer = (v.renderer || '').replace(/\/PCIe.*$/i, '').replace(/^NVIDIA GeForce |^AMD |^Intel\(R\) /i, '');
      renderLink(); renderSys();
    },
    np(m) { S.np = m; renderNp(); },
    art(m) { const a = $('art'); a.style.backgroundImage = m.url ? `url("${m.url}")` : ''; cls(a, 'has', !!m.url); },
    preset(m) {
      text('pre-name', m.name || '—'); text('viz-name', m.name || '');
      $('viz-name').title = m.name || '';
      text('pre-cat', m.category || '—'); text('pre-idx', m.total ? `${m.index.toLocaleString()} / ${m.total.toLocaleString()}` : '—');
      text('pre-favs', String(m.favCount));
      const f = $('pv-fav'); f.innerHTML = (m.fav ? '&#9733;' : '&#9734;') + ' FAV'; cls(f, 'on', m.fav);
    },
    favs() { },
    au(m) {
      signal = !!m.s;
      for (let i = 0; i < N; i++) target[i] = m.b[i] / 255;
      meter('m-l', level(m.l)); meter('m-r', level(m.r)); meter('m-b', m.x[0]); meter('m-m', m.x[1]); meter('m-t', m.x[2]);
      const now = performance.now();
      if (!signal || now - lastReadout > 180) {
        lastReadout = now;
        text('sig-state', signal ? 'LIVE · 48 KHZ' : 'NO SIGNAL');
        text('r-peak', signal ? fmtHz(m.p) : '—'); text('r-cen', signal ? fmtHz(m.c) : '—');
        text('r-rms', signal && m.rms > 0 ? db(m.rms).toFixed(1) + ' dB' : '—');
      }
      schedule();
    },
    tm(m) { S.tm = m; renderSys(); renderLink(); },
    term(m) { line(m.k, m.s); },
    aidone() { },
    win(m) { $('wmax').firstElementChild.firstElementChild.setAttribute('d', m.maximized ? 'M1.5 3.5h5v5h-5zM3.5 3.5v-2h5v5h-2' : 'M1.5 1.5h7v7h-7z'); },
  };
  function renderSys() {
    const m = S.tm; if (!m) return;
    text('t-fps', m.fps ? m.fps.toFixed(0) + '/' + m.limit : '—');
    text('t-ms', m.ms ? m.ms.toFixed(1) + 'ms' : '—');
    text('t-cpu', m.cpu.toFixed(1) + '%');
    text('t-gpu', m.gpu < 0 ? 'n/a' : m.gpu.toFixed(0) + '%');
    text('t-mem', m.mem + 'M');
    $('t-mem').title = 'Private memory of this app plus its interface (WebView2) processes.';
    text('sys-state', m.standby ? 'STANDBY · LOW FPS' : (S.renderer || ''));
    $('p-sys').title = 'Measured for this app and its interface processes. Standby drops the frame rate when no audio is playing.';
  }
  function pick(sel, value, label) {
    const v = String(value);
    if (![...sel.options].some(o => o.value === v)) { const o = document.createElement('option'); o.value = v; o.textContent = label(v); sel.appendChild(o); }
    sel.value = v;
  }
  if (host) host.addEventListener('message', e => { const f = H[e.data.t]; if (f) f(e.data); });

  // ---------------------------------------------------------------- controls
  const on = (id, fn) => $(id).addEventListener('click', fn);
  on('pv-prev', () => send({ t: 'preset', a: 'prev' }));
  on('pv-next', () => send({ t: 'preset', a: 'next' }));
  on('pv-fav', () => send({ t: 'preset', a: 'fav' }));
  on('pv-auto', () => send({ t: 'set', k: 'auto', v: S.settings.autoRotate ? 'off' : 'on' }));
  on('pv-favonly', () => send({ t: 'set', k: 'favonly', v: S.settings.favoritesOnly ? 'off' : 'on' }));
  $('pv-rot').addEventListener('change', e => send({ t: 'set', k: 'rotate', v: e.target.value }));
  $('pv-blend').addEventListener('change', e => send({ t: 'set', k: 'transition', v: e.target.value }));
  $('pv-fps').addEventListener('change', e => send({ t: 'set', k: 'fps', v: e.target.value }));
  on('tp-play', () => send({ t: 'transport', a: 'toggle' }));
  on('tp-next', () => send({ t: 'transport', a: 'next' }));
  on('tp-prev', () => send({ t: 'transport', a: 'previous' }));
  on('tp-shuffle', () => send({ t: 'transport', a: 'shuffle' }));
  on('tp-repeat', () => send({ t: 'transport', a: 'repeat' }));
  $('progress').addEventListener('click', e => {
    if (!S.np || !(S.np.dur > 0)) return;
    const r = $('progress').getBoundingClientRect();
    send({ t: 'seek', f: Math.max(0, Math.min(1, (e.clientX - r.left) / r.width)) });
  });
  $('themes').addEventListener('click', e => { const t = e.target.dataset.theme; if (t) send({ t: 'set', k: 'theme', v: t }); });
  on('pin', () => send({ t: 'set', k: 'top', v: S.settings.alwaysOnTop ? 'off' : 'on' }));
  on('wmin', () => send({ t: 'win', a: 'min' }));
  on('wmax', () => send({ t: 'win', a: 'max' }));
  on('wclose', () => send({ t: 'win', a: 'close' }));
  $('bar').addEventListener('mousedown', e => { if (e.button === 0 && !e.target.closest('.bar-tools') && e.detail === 1) send({ t: 'win', a: 'drag' }); });
  $('bar').addEventListener('dblclick', e => { if (!e.target.closest('.bar-tools')) send({ t: 'win', a: 'max' }); });
  addEventListener('contextmenu', e => { if (!e.target.closest('.log')) e.preventDefault(); });

  // ---------------------------------------------------------------- tell the host where the visualizer goes
  const vp = $('viewport');
  let lastRect = '';
  function reportRect() {
    const r = vp.getBoundingClientRect();
    const key = [r.left, r.top, r.width, r.height, devicePixelRatio].map(v => v.toFixed(2)).join();
    if (key === lastRect) return;
    lastRect = key;
    send({ t: 'vizRect', x: r.left, y: r.top, w: r.width, h: r.height, dpr: devicePixelRatio });
  }
  new ResizeObserver(() => { reportRect(); schedule(); }).observe(vp);
  new ResizeObserver(schedule).observe(cv);
  addEventListener('resize', reportRect);

  readColors();
  send({ t: 'ready' });
})();
