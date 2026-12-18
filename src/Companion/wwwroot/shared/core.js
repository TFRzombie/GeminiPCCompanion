/* Gemini PC Companion: shared client core (connection, pairing, icons, themes, formatting).
   Used by the mini display (/display/) and the main app (/app/). No frameworks, no build step. */
(function () {
  'use strict';
  const G = (window.GPC = window.GPC || {});

  // ---------------- state store ----------------
  const state = { mic: null, gamemode: null, phone: null, decks: [], telemetry: null, game: null, fps: null, media: null, notifications: { items: [], unread: 0 }, weather: null, assistant: { state: 'ready' }, voice: null, approvals: [], config: null, integrations: [], diagnostics: null, chat: [] };
  const subs = {};
  G.state = state;
  G.on = (type, fn) => { (subs[type] = subs[type] || []).push(fn); return () => subs[type] = subs[type].filter(f => f !== fn); };
  G.emit = (type, data) => { (subs[type] || []).forEach(f => { try { f(data); } catch (e) { console.error(type, e); } }); (subs['*'] || []).forEach(f => f(type, data)); };

  // ---------------- API ----------------
  G.api = async (path, opts = {}) => {
    const r = await fetch(path, { credentials: 'same-origin', headers: { 'Content-Type': 'application/json' }, ...opts, body: opts.body && typeof opts.body !== 'string' ? JSON.stringify(opts.body) : opts.body });
    if (r.status === 401) { G.emit('unpaired'); throw new Error('not paired'); }
    const text = await r.text();
    let data = null; try { data = text ? JSON.parse(text) : null; } catch { data = text; }
    if (!r.ok) throw new Error((data && (data.error || data.title)) || ('HTTP ' + r.status));
    return data;
  };
  G.post = (p, b) => G.api(p, { method: 'POST', body: b || {} });
  G.put = (p, b) => G.api(p, { method: 'PUT', body: b || {} });
  G.tool = (name, args, expand) => G.post('/api/tools/' + name + (expand ? '?expand=1' : ''), args || {});

  // ---------------- WebSocket ----------------
  let ws, retry = 0, connected = false;
  G.send = (type, data) => { if (ws && ws.readyState === 1) ws.send(JSON.stringify({ type, data })); };
  G.connected = () => connected;
  function connect() {
    ws = new WebSocket((location.protocol === 'https:' ? 'wss://' : 'ws://') + location.host + '/ws');
    ws.onopen = () => { connected = true; retry = 0; G.emit('connection', true); };
    ws.onclose = () => { connected = false; G.emit('connection', false); setTimeout(start, Math.min(8000, 500 * 2 ** retry++)); };
    ws.onmessage = ev => {
      let m; try { m = JSON.parse(ev.data); } catch { return; }
      if (m.type === 'notifications') state.notifications = m.data;
      else if (m.type === 'config') state.config = m.data;
      else if (m.type in state) state[m.type] = m.data;
      G.emit(m.type, m.data);
    };
  }
  async function start() {
    try {
      const s = await G.api('/api/state');
      Object.assign(state, { telemetry: s.telemetry, game: s.game, fps: s.fps, media: s.media, weather: s.weather, voice: s.voice, approvals: s.approvals, config: s.config, integrations: s.integrations, diagnostics: s.diagnostics });
      state.notifications = { items: s.notifications || [], unread: (s.notifications || []).filter(n => n.unread).length };
      G.emit('ready', state);
      connect();
    } catch (e) {
      if (e.message !== 'not paired') { G.emit('connection', false); setTimeout(start, 3000); }
    }
  }
  G.start = start;

  // ---------------- pairing screen ----------------
  G.on('unpaired', () => {
    if (document.getElementById('gpcPair')) return;
    const d = document.createElement('div');
    d.id = 'gpcPair';
    d.innerHTML = `<div class="pairbox"><div class="pairlogo">${G.ico('ai', 34)}</div><h1>Pair this screen</h1>
      <p>Enter the 6-digit code from the companion's tray icon (right-click → Show pairing code) or its console window.</p>
      <form><input inputmode="numeric" maxlength="6" autocomplete="one-time-code" placeholder="000000"><button>Pair</button></form><small></small></div>`;
    document.body.appendChild(d);
    const f = d.querySelector('form'), i = d.querySelector('input'), m = d.querySelector('small');
    if (new URLSearchParams(location.search).get('pair') === 'failed') m.textContent = 'That link\'s code expired. Enter a new code.';
    i.focus();
    f.onsubmit = async e => {
      e.preventDefault();
      try { await G.post('/api/pair', { code: i.value.trim() }); d.remove(); history.replaceState(null, '', location.pathname + location.hash); start(); }
      catch (err) { m.textContent = 'Wrong or expired code.'; i.select(); }
    };
  });

  // ---------------- icons ----------------
  const P = {
    home: 'M3 11l9-8 9 8|M5 10v10h5v-6h4v6h5V10', chat: 'M21 12a8 8 0 01-11.6 7.1L4 20l1-4.6A8 8 0 1121 12z',
    pulse: 'M3 12h4l3-8 4 16 3-8h4', pad: 'M6 6h12a4 4 0 014 4v4a3 3 0 01-5.2 2L15.5 14h-7l-1.3 2A3 3 0 012 14v-4a4 4 0 014-4z|M8 9v4M6 11h4|M15.5 10.5h.01|M18 12.5h.01',
    music: 'M9 18V5l12-2v13|M9 18a3 3 0 11-6 0 3 3 0 016 0z|M21 16a3 3 0 11-6 0 3 3 0 016 0z', bell: 'M6 8a6 6 0 1112 0c0 7 3 9 3 9H3s3-2 3-9|M10 21h4',
    cloud: 'M7 18a4 4 0 010-8 5 5 0 019.6-1A4.5 4.5 0 0117 18z', bolt: 'M13 2L4 14h7l-1 8 9-12h-7z',
    gear: 'M12 15a3 3 0 100-6 3 3 0 000 6z|M19.4 15a1.7 1.7 0 00.3 1.8l.1.1a2 2 0 11-2.8 2.8l-.1-.1a1.7 1.7 0 00-1.8-.3 1.7 1.7 0 00-1 1.5V21a2 2 0 01-4 0v-.1a1.7 1.7 0 00-1.1-1.5 1.7 1.7 0 00-1.8.3l-.1.1a2 2 0 11-2.8-2.8l.1-.1a1.7 1.7 0 00.3-1.8 1.7 1.7 0 00-1.5-1H3a2 2 0 010-4h.1a1.7 1.7 0 001.5-1.1 1.7 1.7 0 00-.3-1.8l-.1-.1a2 2 0 112.8-2.8l.1.1a1.7 1.7 0 001.8.3H9a1.7 1.7 0 001-1.5V3a2 2 0 014 0v.1a1.7 1.7 0 001 1.5 1.7 1.7 0 001.8-.3l.1-.1a2 2 0 112.8 2.8l-.1.1a1.7 1.7 0 00-.3 1.8V9a1.7 1.7 0 001.5 1H21a2 2 0 010 4h-.1a1.7 1.7 0 00-1.5 1z',
    mic: 'M12 2a3 3 0 00-3 3v6a3 3 0 006 0V5a3 3 0 00-3-3z|M5 11a7 7 0 0014 0|M12 18v4', micoff: 'M3 3l18 18|M9 9v2a3 3 0 005.1 2.1|M15 9.3V5a3 3 0 00-5.9-.7|M5 11a7 7 0 0011.5 5.4|M19 11a7 7 0 01-.6 2.8|M12 18v4',
    send: 'M22 2L11 13|M22 2l-7 20-4-9-9-4z',
    play: 'M7 4l13 8-13 8z', pause: 'M7 4h3.5v16H7z|M13.5 4H17v16h-3.5z', prev: 'M19 20L9 12l10-8z|M5 4v16', next: 'M5 4l10 8-10 8z|M19 4v16',
    ai: 'M12 3l2.2 6.3L20.5 11.5l-6.3 2.2L12 20l-2.2-6.3L3.5 11.5l6.3-2.2z', cpu: 'M6 6h12v12H6z|M9 9h6v6H9z|M9 2v3|M15 2v3|M9 19v3|M15 19v3|M2 9h3|M2 15h3|M19 9h3|M19 15h3',
    gpu: 'M2 7h18v10H2z|M6 10a2 2 0 100 4 2 2 0 000-4z|M14 10a2 2 0 100 4 2 2 0 000-4z|M20 9h2v6h-2|M5 17v3', ram: 'M3 7h18v9H3z|M6 16v3|M10 16v3|M14 16v3|M18 16v3|M7 10v3|M11 10v3|M15 10v3',
    lock: 'M5 11h14v10H5z|M8 11V7a4 4 0 018 0v4', moon: 'M21 13A9 9 0 1111 3a7 7 0 0010 10z', vol: 'M4 9v6h4l5 4V5L8 9z|M16.5 8.5a5 5 0 010 7|M19 6a9 9 0 010 12',
    mute: 'M4 9v6h4l5 4V5L8 9z|M17 9l5 6|M22 9l-5 6', cam: 'M3 7h4l2-3h6l2 3h4v12H3z|M12 17a4 4 0 100-8 4 4 0 000 8z', rec: 'M12 21a9 9 0 100-18 9 9 0 000 18z|M12 15a3 3 0 100-6 3 3 0 000 6z',
    folder: 'M3 7a2 2 0 012-2h4l2 2h8a2 2 0 012 2v8a2 2 0 01-2 2H5a2 2 0 01-2-2z', monitor: 'M3 5h18v11H3z|M8 21h8|M12 16v5',
    snow: 'M7 16a4 4 0 010-8 5 5 0 019.6-1A4.5 4.5 0 0117 16|M8 19v.01|M12 20v.01|M16 19v.01|M10 22v.01|M14 22v.01',
    rain: 'M7 15a4 4 0 010-8 5 5 0 019.6-1A4.5 4.5 0 0117 15|M8 18l-1 3|M12 18l-1 3|M16 18l-1 3', storm: 'M7 15a4 4 0 010-8 5 5 0 019.6-1A4.5 4.5 0 0117 15|M12 14l-2 4h4l-2 4',
    partly: 'M8 4v1|M3.5 7.5l.7.7|M2 12h1|M12.5 7.5l-.7.7|M5.5 11a3 3 0 015.2-2|M9 20a4 4 0 010-8 5 5 0 019.6-1A4.5 4.5 0 0119 20z',
    clock: 'M12 21a9 9 0 100-18 9 9 0 000 18z|M12 7v5l3 2', check: 'M5 12.5l4.5 4.5L19 7.5', x: 'M6 6l12 12|M18 6L6 18', win: 'M3 5l8-1v8H3z|M13 4l8-1v9h-8z|M3 14h8v7l-8-1z|M13 14h8v8l-8-1z',
    steam: 'M12 21a9 9 0 100-18 9 9 0 000 18z|M8 13l3 1.5|M15.5 10.5a2 2 0 11-.01 0z|M10 15a1.6 1.6 0 11-3 .5', dl: 'M12 3v12|M7 11l5 5 5-5|M4 20h16', ul: 'M12 21V9|M7 13l5-5 5 5|M4 4h16',
    temp: 'M14 14.8V5a2 2 0 10-4 0v9.8a4 4 0 104 0z', disk: 'M4 7c0-1.7 3.6-3 8-3s8 1.3 8 3-3.6 3-8 3-8-1.3-8-3z|M4 7v10c0 1.7 3.6 3 8 3s8-1.3 8-3V7',
    vr: 'M3 8h18v8a2 2 0 01-2 2h-4l-1.5-3h-3L9 18H5a2 2 0 01-2-2z', search: 'M11 18a7 7 0 100-14 7 7 0 000 14z|M21 21l-4.5-4.5', plug: 'M9 2v6|M15 2v6|M6 8h12v4a6 6 0 01-12 0z|M12 18v4',
    phone: 'M7 2h10v20H7z|M11 18h2', task: 'M4 5h16v14H4z|M8 15v-3|M12 15V9|M16 15v-5', expl: 'M3 7a2 2 0 012-2h4l2 2h8a2 2 0 012 2v8a2 2 0 01-2 2H5a2 2 0 01-2-2z',
    sun: 'M12 16a4 4 0 100-8 4 4 0 000 8z|M12 2v2|M12 20v2|M2 12h2|M20 12h2|M5 5l1.5 1.5|M17.5 17.5L19 19|M19 5l-1.5 1.5|M6.5 17.5L5 19',
    sleep: 'M21 13A9 9 0 1111 3a7 7 0 0010 10z|M15 4h4l-4 4h4', wifi: 'M2 9a15 15 0 0120 0|M5 12.5a10 10 0 0114 0|M8.5 16a5 5 0 017 0|M12 19.5h.01',
    stetho: 'M5 3v6a5 5 0 0010 0V3|M10 14v2a5 5 0 0010 0v-2|M20 12a2 2 0 100-4 2 2 0 000 4z', shield: 'M12 3l8 3v6c0 5-3.5 8-8 9-4.5-1-8-4-8-9V6z',
    list: 'M8 6h13|M8 12h13|M8 18h13|M3 6h.01|M3 12h.01|M3 18h.01', grid: 'M3 3h7v7H3z|M14 3h7v7h-7z|M3 14h7v7H3z|M14 14h7v7h-7z', power: 'M12 2v10|M18.4 6.6a9 9 0 11-12.8 0',
    alert: 'M12 3l10 18H2z|M12 10v4|M12 17.5h.01', wrench: 'M14.7 6.3a4 4 0 00-5.4 5.4L3 18l3 3 6.3-6.3a4 4 0 005.4-5.4l-2.5 2.5-2.5-.7-.7-2.5z',
    palette: 'M12 21a9 9 0 110-18c5 0 9 3.6 9 8a4 4 0 01-4 4h-2a2 2 0 00-1 3.7A1.6 1.6 0 0112 21z|M7.5 11h.01|M10 7h.01|M15 7h.01', history: 'M3 12a9 9 0 103-6.7L3 8|M3 3v5h5|M12 7v5l3 2',
    expand: 'M15 3h6v6|M9 21H3v-6|M21 3l-7 7|M3 21l7-7', layout: 'M3 3h18v18H3z|M3 9h18|M9 9v12', code: 'M8 7l-5 5 5 5|M16 7l5 5-5 5', robot: 'M5 8h14v11H5z|M12 4v4|M9 13h.01|M15 13h.01|M9 16h6|M2 12v3|M22 12v3',
  };
  G.ico = (n, s = 18, fill) => `<svg width="${s}" height="${s}" viewBox="0 0 24 24" fill="${fill ? 'currentColor' : 'none'}" stroke="currentColor" stroke-width="1.9" stroke-linecap="round" stroke-linejoin="round">${(P[n] || P.ai).split('|').map(d => `<path d="${d}"/>`).join('')}</svg>`;

  // ---------------- formatting ----------------
  G.esc = s => String(s ?? '').replace(/[&<>"']/g, c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c]));
  G.num = (v, d = 0, dash = '—') => v === null || v === undefined || Number.isNaN(+v) ? dash : (+v).toFixed(d);
  G.dur = sec => { if (sec == null) return '—'; sec = Math.max(0, Math.floor(sec)); const h = Math.floor(sec / 3600), m = Math.floor(sec % 3600 / 60), s = sec % 60; return h ? `${h}:${String(m).padStart(2, '0')}:${String(s).padStart(2, '0')}` : `${m}:${String(s).padStart(2, '0')}`; };
  G.uptime = sec => { const d = Math.floor(sec / 86400), h = Math.floor(sec % 86400 / 3600), m = Math.floor(sec % 3600 / 60); return d ? `${d}d ${h}h` : h ? `${h}h ${m}m` : `${m}m`; };
  G.ago = t => { if (!t) return ''; const s = (Date.now() - new Date(t)) / 1000; return s < 50 ? 'now' : s < 3600 ? Math.round(s / 60) + ' min' : s < 86400 ? Math.round(s / 3600) + ' h' : Math.round(s / 86400) + ' d'; };
  G.mbps = v => v == null ? '—' : v >= 100 ? v.toFixed(0) : v >= 10 ? v.toFixed(1) : v.toFixed(2);
  G.pct = v => Math.max(0, Math.min(100, +v || 0));

  // ---------------- themes ----------------
  G.themes = {
    'dark-red': { name: 'Dark Red Gaming', bg: '#050506', panel: '#0d0d10', panel2: '#131317', line: '#25252c', line2: '#34343d', accent: '#ff3347', accent2: '#d9182b', accentDeep: '#6d0e17', text: '#f1f1f4', muted: '#8e8e9a', muted2: '#5f5f6a', glow: 1, opacity: 1, font: 'Bahnschrift', style: 'corners' },
    'matte-black': { name: 'Matte Black', bg: '#000000', panel: '#0a0a0a', panel2: '#101010', line: '#1d1d1d', line2: '#2a2a2a', accent: '#e8e8ea', accent2: '#b5b5b8', accentDeep: '#3a3a3d', text: '#f4f4f5', muted: '#8a8a8f', muted2: '#55555a', glow: 0, opacity: 1, font: 'Segoe UI Variable Display', style: 'flat' },
    'minimal-red': { name: 'Minimal Red', bg: '#09090a', panel: '#0f0f11', panel2: '#0f0f11', line: '#1f1f23', line2: '#2b2b30', accent: '#ff3b4e', accent2: '#c8142a', accentDeep: '#4a0c13', text: '#f3f3f5', muted: '#8b8b95', muted2: '#5b5b64', glow: .2, opacity: 1, font: 'Segoe UI Variable Display', style: 'flat' },
    'dark-gray': { name: 'Clean Dark Gray', bg: '#141416', panel: '#1c1c1f', panel2: '#222226', line: '#2e2e33', line2: '#3b3b42', accent: '#ff4d5e', accent2: '#d32a3b', accentDeep: '#5a1a21', text: '#f5f5f7', muted: '#9a9aa4', muted2: '#6a6a74', glow: .3, opacity: 1, font: 'Segoe UI Variable Display', style: 'rounded' },
    'high-contrast': { name: 'High Contrast', bg: '#000000', panel: '#000000', panel2: '#000000', line: '#ffffff', line2: '#ffffff', accent: '#ff2a3d', accent2: '#ff2a3d', accentDeep: '#ff2a3d', text: '#ffffff', muted: '#e0e0e0', muted2: '#bdbdbd', glow: 0, opacity: 1, font: 'Segoe UI', style: 'outline' },
    'performance': { name: 'Performance Monitor', bg: '#040506', panel: '#0a0c0d', panel2: '#0e1112', line: '#1c2224', line2: '#2a3235', accent: '#ff3347', accent2: '#d9182b', accentDeep: '#5d0d15', text: '#e9eef0', muted: '#80909a', muted2: '#56646c', glow: .6, opacity: 1, font: 'Cascadia Mono', style: 'corners' },
    'futuristic': { name: 'Futuristic AI', bg: '#050405', panel: '#0e0a0c', panel2: '#160f12', line: '#2a1c21', line2: '#3a262d', accent: '#ff4458', accent2: '#e01f35', accentDeep: '#7a1020', text: '#fbf3f5', muted: '#a38f96', muted2: '#6f5c63', glow: 1.6, opacity: .92, font: 'Bahnschrift', style: 'corners' },
    'custom': { name: 'Custom Theme' },
  };
  G.applyTheme = (display) => {
    const d = display || (state.config && state.config.display) || {};
    const t = Object.assign({}, G.themes['dark-red'], G.themes[d.theme] || {}, d.theme === 'custom' ? (d.customTheme || {}) : {}, d.themeOverrides || {});
    const r = document.documentElement.style;
    const map = { bg: '--bg', panel: '--panel', panel2: '--panel2', line: '--line', line2: '--line2', accent: '--red2', accent2: '--red', accentDeep: '--redd', text: '--txt', muted: '--mut', muted2: '--mut2' };
    for (const k in map) if (t[k]) r.setProperty(map[k], t[k]);
    r.setProperty('--glow', t.glow ?? 1);
    r.setProperty('--panel-opacity', t.opacity ?? 1);
    r.setProperty('--font', `${t.font || 'Bahnschrift'}, "Segoe UI Variable Display", "Segoe UI", system-ui, sans-serif`);
    const a = hexToRgb(t.accent || '#ff3347');
    r.setProperty('--accent-rgb', a.join(','));
    r.setProperty('--anim-speed', d.animSpeed ?? 1);
    r.setProperty('--font-scale', d.fontScale ?? 1);
    document.documentElement.dataset.style = t.style || 'corners';
    document.documentElement.dataset.reduced = d.reducedMotion ? '1' : '0';
    document.documentElement.dataset.density = d.density || 'normal';
  };
  function hexToRgb(h) { h = h.replace('#', ''); if (h.length === 3) h = h.split('').map(c => c + c).join(''); const n = parseInt(h, 16); return [(n >> 16) & 255, (n >> 8) & 255, n & 255]; }

  // ---------------- default display config ----------------
  G.defaultDisplay = () => ({
    theme: 'dark-red', background: { kind: 'lines', id: '', dim: 0.55, blur: 0, panels: 0.82 }, quickButtons: null, adaptive: true, aiClockWhenIdle: true, themeOverrides: {}, customTheme: {}, animSpeed: 1, animIntensity: 1, reducedMotion: false, density: 'normal', fontScale: 1, gap: 12,
    activeLayout: 'command', notifyPosition: 'top-left', notifySeconds: 6, notificationExpandSeconds: 10, speechTailSeconds: 5,
    clock: { idleEnabled: true, idleMinutes: 5, style: 'split', showSeconds: true, h24: false, side: ['pc', 'media'] },
    layouts: G.defaultLayouts(),
  });
  G.widgetTypes = {
    pc: { name: 'PC status', icon: 'cpu' }, ai: { name: 'AI assistant', icon: 'ai' }, game: { name: 'Game', icon: 'pad' }, fps: { name: 'FPS & frame time', icon: 'pulse' },
    media: { name: 'Spotify / media', icon: 'music' }, notifications: { name: 'Notifications', icon: 'bell' }, network: { name: 'Network', icon: 'wifi' }, weather: { name: 'Weather', icon: 'cloud' },
    clock: { name: 'Clock', icon: 'clock' }, system: { name: 'System info', icon: 'shield' }, storage: { name: 'Storage', icon: 'disk' }, controls: { name: 'Quick buttons', icon: 'bolt' }, temps: { name: 'Temperatures', icon: 'temp' }, pulse: { name: 'PC pulse (animated)', icon: 'pulse' }, uptime: { name: 'Uptime', icon: 'clock' },
  };
  G.defaultLayouts = () => ({
    command: { name: 'Command Center', cols: 12, rows: 6, widgets: [
      { id: 'w8', type: 'pulse', x: 0, y: 0, w: 5, h: 4 }, { id: 'w10', type: 'uptime', x: 0, y: 4, w: 5, h: 2 }, { id: 'w2', type: 'ai', x: 5, y: 0, w: 3, h: 6 },
      { id: 'w3', type: 'game', x: 8, y: 0, w: 4, h: 2 }, { id: 'w4', type: 'media', x: 8, y: 2, w: 4, h: 2 },
      { id: 'w5', type: 'notifications', x: 8, y: 4, w: 4, h: 1 }, { id: 'w6', type: 'network', x: 8, y: 5, w: 4, h: 1 },
      { id: 'w7', type: 'controls', x: 8, y: 0, w: 4, h: 4, fill: true }, { id: 'w9', type: 'temps', x: 8, y: 0, w: 4, h: 4, fill: true } ] },
    gaming: { name: 'Gaming Focus', cols: 12, rows: 6, widgets: [
      { id: 'g1', type: 'fps', x: 0, y: 0, w: 5, h: 6 }, { id: 'g2', type: 'pc', x: 5, y: 0, w: 3, h: 6 },
      { id: 'g3', type: 'game', x: 8, y: 0, w: 4, h: 2 }, { id: 'g4', type: 'network', x: 8, y: 2, w: 4, h: 2 }, { id: 'g5', type: 'media', x: 8, y: 4, w: 4, h: 2 } ] },
    glance: { name: 'At a Glance', cols: 12, rows: 6, widgets: [
      { id: 'a1', type: 'clock', x: 0, y: 0, w: 5, h: 4 }, { id: 'a2', type: 'weather', x: 0, y: 4, w: 5, h: 2 },
      { id: 'a3', type: 'pc', x: 5, y: 0, w: 3, h: 6 }, { id: 'a4', type: 'media', x: 8, y: 0, w: 4, h: 3 }, { id: 'a5', type: 'notifications', x: 8, y: 3, w: 4, h: 3 } ] },
    minimal: { name: 'Minimal', cols: 12, rows: 6, widgets: [
      { id: 'm1', type: 'pc', x: 0, y: 0, w: 4, h: 6 }, { id: 'm2', type: 'clock', x: 4, y: 0, w: 4, h: 6 }, { id: 'm3', type: 'media', x: 8, y: 0, w: 4, h: 6 } ] },
  });
  G.display = () => {
    const d = Object.assign(G.defaultDisplay(), (state.config && state.config.display) || {});
    d.clock = Object.assign(G.defaultDisplay().clock, d.clock || {});
    if (!d.layouts || !Object.keys(d.layouts).length) d.layouts = G.defaultLayouts();
    // Layouts saved before quick buttons existed: add them to the free space of the Command Center once.
    const raw = (state.config && state.config.display) || {};
    // Older Command Center layouts (the one with a separate PC stats box) move to the new one once,
    // unless the user had already rearranged it.
    const cmd = d.layouts.command;
    if ((raw.layoutVersion || 0) < 4 && cmd && cmd.widgets.some(w => w.type === 'pc' && w.x === 0 && w.w === 4 && w.h === 6) && cmd.widgets.some(w => w.type === 'ai' && w.x === 4))
      d.layouts = { ...d.layouts, command: G.defaultLayouts().command };
    else if ((raw.layoutVersion || 0) < 5 && cmd && cmd.widgets.some(w => w.type === 'pulse' && w.x === 0 && w.w === 5 && w.h === 6) && !cmd.widgets.some(w => w.type === 'uptime'))
      d.layouts = { ...d.layouts, command: G.defaultLayouts().command };
    d.layoutVersion = 5;
    if (!d.layouts[d.activeLayout]) d.activeLayout = Object.keys(d.layouts)[0];
    return d;
  };
})();
