/* Gemini PC Companion: main app. Every page reads real data from the companion's local API;
   anything that is not available says so instead of showing a placeholder number. */
(function () {
  'use strict';
  const S = GPC.state, $ = (s, r = document) => r.querySelector(s), $$ = (s, r = document) => [...r.querySelectorAll(s)];
  const esc = GPC.esc, ico = GPC.ico;
  const page = $('#page'), head = $('#headAct');

  // ---------------- navigation ----------------
  const NAV = [
    ['Deck', [['deck', 'Deck control', 'phone'], ['keys', 'Keys & connections', 'plug']]],
    ['Overview', [['home', 'Dashboard', 'home'], ['chat', 'Assistant', 'ai'], ['monitor', 'PC monitoring', 'pulse']]],
    ['Play', [['games', 'Games', 'pad'], ['media', 'Media & Spotify', 'music'], ['notifications', 'Notifications', 'bell']]],
    ['Health', [['diagnostics', 'Diagnostics', 'stetho']]],
    ['Display', [['editor', 'Layout editor', 'layout'], ['appearance', 'Themes & motion', 'palette']]],
    ['System', [['integrations', 'Integrations', 'plug'], ['tools', 'Tools & permissions', 'wrench'], ['scripts', 'Scripts', 'bolt'], ['history', 'Execution history', 'history'], ['logs', 'Logs', 'code'], ['security', 'Security', 'shield'], ['settings', 'Settings', 'gear']]],
  ];
  const TITLES = Object.fromEntries(NAV.flatMap(g => g[1]).map(x => [x[0], x[1]]));
  $('#nav').innerHTML = NAV.map(([g, items]) => `<div class="grp">${g}</div>` + items.map(([id, name, ic]) => `<a href="#${id}" data-p="${id}">${ico(ic, 17)}<span>${name}</span>${id === 'notifications' ? '<span class="cnt" id="navNotes" hidden></span>' : id === 'deck' ? '<span class="cnt" id="navDecks" hidden style="background:#1f3a29"></span>' : ''}</a>`).join('')).join('');
  $('#brandIco').innerHTML = ico('ai', 20);

  let current = null, cleanup = [];
  const onState = (type, fn) => cleanup.push(GPC.on(type, fn));
  function route() {
    const id = (location.hash || '#home').slice(1).split('?')[0];
    const p = PAGES[id] ? id : 'home';
    cleanup.forEach(f => { try { f(); } catch { } }); cleanup = [];
    current = p;
    $$('#nav a').forEach(a => a.classList.toggle('on', a.dataset.p === p));
    $('#pageTitle').textContent = TITLES[p];
    head.innerHTML = ''; head.style.visibility = ''; page.innerHTML = '';
    page.scrollTop = 0;
    PAGES[p]();
  }
  addEventListener('hashchange', route);

  // ---------------- helpers ----------------
  function toast(msg, ok) { const t = document.createElement('div'); t.className = 'toast' + (ok ? ' ok' : ''); t.textContent = msg; $('#toasts').appendChild(t); setTimeout(() => t.remove(), 4500); }
  async function act(fn, okMsg) { try { const r = await fn(); if (okMsg) toast(typeof okMsg === 'function' ? okMsg(r) : okMsg, true); return r; } catch (e) { toast(e.message); throw e; } }
  const button = (label, icon, cls = '') => `<button class="btn ${cls}">${icon ? ico(icon, 15) : ''}${esc(label)}</button>`;
  function headBtn(label, icon, fn, cls) { const w = document.createElement('span'); w.innerHTML = button(label, icon, cls); const b = w.firstChild; b.onclick = fn; head.appendChild(b); return b; }
  const pill = (s, txt) => `<span class="pill ${esc(s)}">${esc(txt ?? s)}</span>`;
  const time = t => t ? new Date(t).toLocaleString([], { month: 'short', day: 'numeric', hour: 'numeric', minute: '2-digit' }) : '—';
  const cfg = () => S.config || {};
  async function saveConfig(mut, msg = 'Saved') {
    const c = JSON.parse(JSON.stringify(cfg())); delete c.secrets;
    mut(c);
    const r = await act(() => GPC.put('/api/config', c), msg);
    if (r && r.restartNeeded) toast('Restart the companion for the network change to apply.');
    return r;
  }
  const html = (el, h) => { el.innerHTML = h; return el; };
  const card = (title, icon, body, right = '') => `<div class="card"><h3>${icon ? ico(icon, 15) : ''}${esc(title)}${right ? `<span class="r">${right}</span>` : ''}</h3>${body}</div>`;

  // ---------------- connection + global events ----------------
  GPC.on('connection', on => { $('#connDot').className = 'dot ' + (on ? 'ok' : 'bad'); $('#connText').textContent = on ? 'Companion connected' : 'Companion offline'; });
  GPC.on('ready', () => { $('#brandName').textContent = cfg().assistantName || 'Gemini PC'; GPC.applyTheme(); navCounts(); approvals(); route(); });
  GPC.on('config', () => { GPC.applyTheme(); $('#brandName').textContent = cfg().assistantName || 'Gemini PC'; });
  GPC.on('notifications', navCounts);
  GPC.on('decks', navCounts);
  function navCounts() {
    const n = S.notifications.unread || 0, el = $('#navNotes'); if (el) { el.hidden = !n; el.textContent = n; }
    const d = (S.decks || []).length, de = $('#navDecks'); if (de) { de.hidden = !d; de.textContent = d; }
  }
  GPC.api('/api/decks').then(d => { S.decks = d; navCounts(); }).catch(() => { });
  GPC.on('toast', d => toast(d.text || d.message || String(d)));
  GPC.on('approvals', approvals);

  function approvals() {
    const list = S.approvals || [], m = $('#approvalModal');
    if (!list.length) { m.innerHTML = ''; return; }
    const a = list[0];
    m.innerHTML = `<div class="modal"><h2>${ico('shield', 18)} Approve this action?</h2><p>${esc(a.description)}</p>
      <div class="row small muted" style="margin-bottom:14px">Tool <span class="mono">${esc(a.tool)}</span> · ${pill(a.risk)} · expires ${new Date(a.expires).toLocaleTimeString()}</div>
      <div class="row" style="justify-content:flex-end"><button class="btn" data-a="0">Deny</button><button class="btn pri" data-a="1">Approve</button></div></div>`;
    $$('[data-a]', m).forEach(b => b.onclick = () => act(() => GPC.post('/api/approvals/' + a.id, { allow: b.dataset.a === '1' })));
  }

  // ---------------- mini chart ----------------
  function chart(canvas, series, opts = {}) {
    const dpr = devicePixelRatio || 1, w = canvas.clientWidth, h = canvas.clientHeight;
    canvas.width = w * dpr; canvas.height = h * dpr;
    const c = canvas.getContext('2d'); c.scale(dpr, dpr); c.clearRect(0, 0, w, h);
    const max = opts.max ?? Math.max(1, ...series.flatMap(s => s.data.filter(v => v != null))) * 1.15;
    c.strokeStyle = '#1c1c22'; c.lineWidth = 1;
    for (let i = 1; i < 4; i++) { const y = Math.round(h * i / 4) + .5; c.beginPath(); c.moveTo(0, y); c.lineTo(w, y); c.stroke(); }
    c.fillStyle = '#5f5f6a'; c.font = '11px Segoe UI'; c.fillText((opts.fmt || (v => v.toFixed(0)))(max), 4, 12);
    series.forEach(s => {
      const n = s.data.length; if (n < 2) return;
      c.beginPath(); let started = false;
      s.data.forEach((v, i) => { if (v == null) { started = false; return; } const x = i / (n - 1) * w, y = h - (v / max) * (h - 4) - 2; started ? c.lineTo(x, y) : c.moveTo(x, y); started = true; });
      c.strokeStyle = s.color; c.lineWidth = 1.8; c.stroke();
    });
  }

  // =============================================================== PAGES
  const PAGES = {};

  // ---------------- deck control ----------------
  const PANELS = [['weather', 'Weather'], ['notification', 'Last notification'], ['media', 'Media'], ['pc', 'PC health'], ['fps', 'FPS'], ['network', 'Network'], ['game', 'Game'], ['storage', 'Storage'], ['diagnostics', 'Diagnostics']];
  const deckCmd = (id, action, value) => act(() => GPC.post(`/api/decks/${id}/command`, { action, value }));
  function deckControls(id, st) {
    const d = GPC.display(), layouts = Object.entries(d.layouts);
    return `<div class="form" style="grid-template-columns:110px 1fr;margin-top:12px">
      <label>Layout</label><select class="in" data-dk="layout" data-id="${id}"><option value="">Shared (${esc(d.layouts[d.activeLayout]?.name)})</option>${layouts.map(([k, l]) => `<option value="${esc(k)}" ${st && st.layoutOverride && st.layout === k ? 'selected' : ''}>${esc(l.name)}</option>`).join('')}</select>
      <label>Theme</label><select class="in" data-dk="theme" data-id="${id}"><option value="">Shared (${esc(GPC.themes[d.theme]?.name || d.theme)})</option>${Object.entries(GPC.themes).filter(([k]) => k !== 'custom').map(([k, t]) => `<option value="${k}" ${st && st.themeOverride && st.theme === k ? 'selected' : ''}>${esc(t.name)}</option>`).join('')}</select>
      <label>Dim screen</label><div class="row"><input type="range" class="grow" min="0" max="0.85" step="0.05" value="${st ? st.dim : 0}" data-dk="dim" data-id="${id}"><span class="small muted" style="width:44px;text-align:right">${Math.round((st ? st.dim : 0) * 100)}%</span></div>
      <label>Show panel</label><div class="row wrap">${PANELS.map(([k, n]) => `<button class="btn sm" data-dx="${k}" data-id="${id}">${n}</button>`).join('')}</div>
      <label>Actions</label><div class="row wrap"><button class="btn sm" data-da="clock" data-id="${id}" data-v="${st && st.clock ? '0' : '1'}">${ico('clock', 13)}${st && st.clock ? 'Hide clock' : 'Show clock'}</button><button class="btn sm" data-da="notifyTest" data-id="${id}">${ico('bell', 13)}Test notification</button>${id !== 'all' ? `<button class="btn sm" data-da="awake" data-id="${id}" data-v="${st && st.awakeWanted ? '0' : '1'}">${ico('sun', 13)}${st && st.awakeWanted ? 'Let screen sleep' : 'Keep screen awake'}</button>` : `<button class="btn sm" data-da="awake" data-id="all" data-v="1">${ico('sun', 13)}Keep all awake</button>`}<button class="btn sm" data-da="identify" data-id="${id}">${ico('search', 13)}Identify</button>${id !== 'all' ? `<button class="btn sm" data-da="rename" data-id="${id}">Rename</button>` : ''}<button class="btn sm" data-da="reload" data-id="${id}">${ico('history', 13)}Reload</button></div></div>`;
  }
  function wireDeckControls(root) {
    $$('[data-dk]', root).forEach(i => i.onchange = () => deckCmd(i.dataset.id, i.dataset.dk, i.type === 'range' ? +i.value : (i.value || null)));
    $$('input[type=range][data-dk]', root).forEach(i => i.oninput = () => i.nextElementSibling.textContent = Math.round(i.value * 100) + '%');
    $$('[data-dx]', root).forEach(b => b.onclick = () => deckCmd(b.dataset.id, 'expand', b.dataset.dx));
    $$('[data-da]', root).forEach(b => b.onclick = () => {
      const a = b.dataset.da;
      if (a === 'rename') { const n = prompt('Name for this deck', ''); if (n !== null) deckCmd(b.dataset.id, 'rename', n.trim()); return; }
      deckCmd(b.dataset.id, a, a === 'clock' || a === 'awake' ? b.dataset.v === '1' : null);
    });
  }
  PAGES.deck = () => {
    headBtn('Edit the layout', 'layout', () => location.hash = 'editor');
    headBtn('Open display on this PC', 'monitor', () => window.open('/display/', 'gpcDisplay', 'width=1440,height=480'));
    page.innerHTML = `<div id="dkList"></div><div class="sect" id="dkAll"></div><div class="sect"><h2>Phone internet for the PC</h2><div id="dkNet"></div></div><div class="sect"><h2>Set up a phone with a USB cable</h2><div id="dkUsb"></div></div><div class="sect"><h2>Or connect a phone over Wi-Fi</h2><div id="dkConnect"></div></div>`;
    const usb = (steps) => {
      const p = S.phone;
      $('#dkUsb').innerHTML = card('One-click phone setup', 'phone', `<div class="small muted" style="line-height:1.6;margin-bottom:12px">Plug the phone into this PC with a data cable and turn on <b>USB debugging</b> (Settings → About phone → tap <i>Build number</i> 7 times, then Settings → System → Developer options → USB debugging). Then press Set up. It will:<br>• link the display over the cable, so no Wi-Fi or firewall setup is needed<br>• keep the screen on while charging, and turn it sideways with rotation locked<br>• install the Gemini Deck app if its APK is available, or open the display in Chrome<br>• pair the phone and open the display</div>
        <div class="row wrap"><button class="btn pri" id="usbGo" ${p?.connected ? '' : 'disabled'}>${p?.connected ? 'Set up ' + esc(p.model || 'phone') : 'Waiting for a phone…'}</button>${p && !p.connected ? `<span class="small muted">${esc(p.problem || '')}</span>` : ''}</div>
        ${steps ? `<div style="margin-top:14px">${steps.map(x => `<div class="row" style="gap:10px;margin:6px 0"><span style="color:${x.ok ? 'var(--ok)' : 'var(--warn)'}">${x.ok ? '✓' : '!'}</span><b style="min-width:240px">${esc(x.name)}</b><span class="small muted">${esc(x.detail)}</span></div>`).join('')}</div>` : ''}`);
      const b = $('#usbGo'); if (b) b.onclick = async () => { b.disabled = true; b.textContent = 'Setting up…'; const r = await act(() => GPC.post('/api/phone/setup', { installApp: true })); usb(r?.steps); if (r) toast(r.ok ? 'Phone set up' : 'Setup finished with problems', r.ok); };
    };
    usb(); onState('phone', () => { if (!$('#dkUsb .row b')) usb(); });
    const net = () => {
      const p = S.phone, t = S.telemetry?.net;
      if (!p) { $('#dkNet').innerHTML = '<div class="card muted">Checking the phone…</div>'; return; }
      const modes = [['off', 'Off', 'The PC only uses its own Wi-Fi.'], ['backup', 'Backup', 'Turns on by itself if the PC loses internet for ' + (cfg().phone?.backupAfterSec || 20) + ' s, and off again once Wi-Fi is healthy for ' + (cfg().phone?.restoreAfterSec || 60) + ' s.'], ['on', 'Always on', 'Keeps the phone sharing its mobile data with the PC.']];
      $('#dkNet').innerHTML = `<div class="grid2">${card('Phone over USB', 'phone', p.connected
        ? `<dl class="kv"><dt>Phone</dt><dd>${esc(p.model || 'Android phone')} · Android ${esc(p.android || '')}</dd><dt>Mobile network</dt><dd>${esc(p.carrier || '—')} ${esc(p.networkType || '')}</dd><dt>Battery</dt><dd>${p.battery ?? '—'}%${p.charging ? ' · charging' : ''}</dd><dt>Sharing internet</dt><dd>${p.tethering ? (p.tetherHasInternet ? 'yes, over USB' : 'starting…') : 'no'}</dd><dt>PC is using</dt><dd>${t ? (t.phoneTether ? 'the phone’s mobile data' : esc(t.via || t.type) + (t.ssid ? ' · ' + esc(t.ssid) : '')) : '—'}</dd></dl>${p.lastAction ? `<div class="small muted" style="margin-top:8px">Last change: ${esc(p.lastAction)}</div>` : ''}`
        : `<div class="notice">${esc(p.problem || 'Phone not connected.')}</div><div class="small muted" style="margin-top:10px;line-height:1.5">This needs the phone plugged into the PC by USB with <b>USB debugging</b> on (Settings → System → Developer options). ${p.adbFound ? '' : 'Android platform tools (adb) must be installed.'}</div>`)}
        ${card('Use the phone’s mobile data', 'wifi', `<div class="row wrap" style="margin-bottom:10px">${modes.map(([k, n]) => `<button class="btn ${p.mode === k ? 'pri' : ''}" data-pm="${k}" ${p.connected || k === 'off' ? '' : 'disabled'}>${n}</button>`).join('')}</div><div class="small muted" style="line-height:1.5">${esc(modes.find(m => m[0] === p.mode)?.[2] || '')}</div>
          <div class="notice info" style="margin-top:12px">Uses your phone plan’s data (some plans limit hotspot data). Windows sends traffic through one connection at a time, so this is a backup or a swap, not Wi-Fi + phone added together. The phone stays connected to the display over Wi-Fi either way.</div>`)}</div>`;
      $$('[data-pm]').forEach(b => b.onclick = async () => { b.disabled = true; const r = await act(() => GPC.post('/api/phone/internet', { mode: b.dataset.pm })); if (r) { toast(r.message, true); S.phone = r.status; await GPC.api('/api/config').then(c => S.config = c); net(); } });
    };
    GPC.api('/api/phone').then(p => { S.phone = p; net(); }).catch(() => { });
    onState('phone', net);
    const list = () => {
      const decks = (S.decks || []);
      $('#dkList').innerHTML = decks.length ? `<div class="cards" style="grid-template-columns:repeat(auto-fill,minmax(460px,1fr))">${decks.map(k => { const st = k.state || {}; return `<div class="card" data-deck="${k.id}"><h3>${ico(k.local ? 'monitor' : 'phone', 15)}${esc(st.name || 'Deck')}<span class="r">${pill(st.visible === false ? 'warn' : 'connected', st.visible === false ? 'screen off / hidden' : 'live')}</span></h3>
        <dl class="kv"><dt>Device</dt><dd>${esc(st.device || '')}</dd><dt>Address</dt><dd>${k.usb && !k.local ? 'USB cable' : esc(k.ip) + (k.local ? ' (this PC)' : '')}</dd><dt>Screen</dt><dd>${st.screen ? `${st.screen.w}×${st.screen.h} · showing ${st.screen.vw}×${st.screen.vh}` : '—'}</dd><dt>Layout</dt><dd>${esc(st.layoutName || '')}${st.layoutOverride ? ' (this deck only)' : ''}</dd><dt>Screen awake</dt><dd>${{ wakelock: 'yes (wake lock)', video: 'yes (video keep-awake)', off: 'no, normal sleep', 'needs-tap': 'tap the phone once to start', released: 'lost, retrying' }[st.awake] || '—'}</dd><dt>Connected</dt><dd>${time(k.connected)}</dd></dl>
        ${deckControls(k.id, st)}</div>`; }).join('')}</div>`
        : `<div class="card"><div class="empty" style="padding:24px">No deck is connected right now. Open the display on your phone (steps below) or on this PC, and it shows up here within a second.</div></div>`;
      wireDeckControls($('#dkList'));
      $('#dkAll').innerHTML = decks.length > 1 ? card('All decks at once', 'grid', deckControls('all', null)) : '';
      if (decks.length > 1) wireDeckControls($('#dkAll'));
    };
    GPC.api('/api/decks').then(d => { S.decks = d; list(); });
    let pending = null;
    onState('decks', () => { clearTimeout(pending); pending = setTimeout(() => { if (!page.contains(document.activeElement) || document.activeElement === document.body) list(); }, 300); });
    const connect = async () => {
      const n = await GPC.api('/api/network/lan');
      const best = n.addresses[0];
      const url = best ? `http://${best.ip}:${n.port}/pair?code=${n.code}&next=/display/` : '';
      $('#dkConnect').innerHTML = `<div class="grid2">${card('1 · Let your phone reach this PC', 'wifi', n.allowLan
        ? `<div class="row" style="margin-bottom:8px">${pill('connected', 'Wi-Fi access on')}</div><div class="small muted" style="line-height:1.5">Phones on your home network can open the display after pairing. It's never reachable from the internet. If the phone can't load the page, allow “GeminiPCCompanion” for <b>Private</b> networks in Windows Security → Firewall → Allow an app.</div><button class="btn sm danger" id="lanOff" style="margin-top:10px">Turn Wi-Fi access off</button>`
        : `<div class="small muted" style="line-height:1.5;margin-bottom:10px">Right now only this PC can open the display. Turn on Wi-Fi access so your phone can connect. The companion restarts itself (about 5 seconds), and Windows may ask you to allow it on <b>private</b> networks. Say yes to private, not public.</div><button class="btn pri" id="lanOn">${ico('wifi', 14)}Turn on Wi-Fi access</button>`)}
        ${card('2 · Open it on your phone', 'phone', best ? `<div class="small muted">Phone on the same Wi-Fi, open Chrome (or Safari) and type:</div><div class="mono" style="font-size:16px;margin:8px 0;padding:10px;border-radius:8px;background:#0a0a0d;border:1px solid var(--line2);user-select:all;word-break:break-all">${esc(url)}</div>
          <div class="row"><span class="small muted">Or open <span class="mono">http://${esc(best.ip)}:${n.port}/display/</span> and enter the code</span><b style="font-size:22px;letter-spacing:.2em;margin-left:auto">${n.code}</b></div>
          <div class="small muted" style="margin-top:10px;line-height:1.5">The code works once and changes every 15 minutes. Then use the browser menu → <b>Add to Home screen</b>, open it from there, and turn the phone sideways. It opens full screen with no browser bars.${n.addresses.length > 1 ? `<br>Other addresses of this PC: ${n.addresses.slice(1).map(a => `<span class="mono">${esc(a.ip)}</span> (${esc(a.adapter)})`).join(', ')}` : ''}</div>`
          : '<div class="muted">This PC has no network address right now.</div>')}</div>`;
      const lan = on => saveConfig(c => c.server.allowLan = on, on ? 'Wi-Fi access on' : 'Wi-Fi access off').then(r => { if (r && r.restartNeeded) { toast('Restarting the companion…', true); GPC.post('/api/restart').catch(() => { }); setTimeout(() => location.reload(), 7000); } });
      if ($('#lanOn')) $('#lanOn').onclick = () => lan(true);
      if ($('#lanOff')) $('#lanOff').onclick = () => lan(false);
    };
    connect(); const iv = setInterval(() => { if (!page.contains(document.activeElement) || document.activeElement === document.body) connect(); }, 60000); cleanup.push(() => clearInterval(iv));
  };

  // ---------------- keys & connections ----------------
  PAGES.keys = () => {
    headBtn('Run diagnostics', 'stetho', () => { location.hash = 'settings?tab=Diagnose'; });
    page.innerHTML = `<div class="grid2"><div id="kG"></div><div id="kS"></div><div id="kW"></div><div id="kP"></div></div><div class="sect notice info">Keys are stored encrypted with Windows (DPAPI) under your account, and only ever sent to the service they belong to. A stored key is never shown again. Paste a new one to replace it.</div>`;
    const st = id => (S.integrations || []).find(i => i.id === id) || {};
    const draw = () => {
      const c = cfg(), g = st('gemini'), sp = st('spotify'), w = st('weather'), pm = st('presentmon');
      $('#kG').innerHTML = card('Google Gemini (the assistant)', 'ai', `<div class="row" style="margin-bottom:10px">${pill(g.status || 'needs-setup')}<span class="small muted grow ell">${esc(g.detail || '')}</span></div>
        <div class="row"><input class="in grow" id="kGk" type="password" autocomplete="off" placeholder="${c.secrets?.geminiKey ? 'Key stored. Paste a new one to replace it' : 'Paste your Gemini API key'}"><button class="btn pri" id="kGs">Save</button></div>
        <div class="row" style="margin-top:10px"><button class="btn sm" id="kGt">Test connection</button>${c.secrets?.geminiKey ? '<button class="btn sm danger" id="kGd">Remove key</button>' : ''}<a class="btn sm" href="https://aistudio.google.com/apikey" target="_blank" rel="noopener">Get a free key</a></div><div class="small muted" id="kGo" style="margin-top:8px"></div>`);
      $('#kS').innerHTML = card('Spotify', 'music', `<div class="row" style="margin-bottom:10px">${pill(sp.status || 'needs-setup')}<span class="small muted grow">${esc(sp.detail || '')}</span></div>
        ${sp.status === 'connected' ? `<div class="row"><button class="btn danger sm" id="kSd">Disconnect</button><span class="small muted">Playlists and “play my … playlist” are on.</span></div>`
          : `<button class="btn pri" id="kSc" ${c.spotify?.clientId ? '' : 'disabled'}>${ico('music', 14)}Auto-connect Spotify</button><div class="small muted" style="margin:8px 0;line-height:1.5">${c.spotify?.clientId ? 'Opens Spotify’s sign-in. Approve it and you are connected; it renews itself after that.' : 'Spotify needs a Client ID once before auto-connect works (Spotify doesn’t allow apps to skip this). In the Spotify developer dashboard: Create app → any name → Redirect URI below → tick Web API → Save → copy the Client ID here.'}</div>`}
        <div class="row" style="margin-top:6px"><input class="in grow" id="kSi" value="${esc(c.spotify?.clientId || '')}" placeholder="Spotify Client ID"><button class="btn" id="kSs">Save ID</button></div>
        <div class="small muted" style="margin-top:8px">Redirect URI: <span class="mono" style="user-select:all">http://127.0.0.1:${c.server?.port || 8787}/api/spotify/callback</span> · <a style="color:var(--red2)" href="https://developer.spotify.com/dashboard" target="_blank" rel="noopener">Open Spotify dashboard</a></div>
        <div class="small muted" style="margin-top:6px">Play, pause, skip and album art already work without this. Spotify controls playback through its API only with Premium.</div>`);
      $('#kW').innerHTML = card('Weather', 'cloud', `<div class="row" style="margin-bottom:10px">${pill(w.status || 'starting')}<span class="small muted">No key needed (Open-Meteo)</span></div><div class="row"><input class="in grow" id="kWl" value="${esc(c.weather?.location || '')}" placeholder="City"><button class="btn" id="kWs">Save</button></div>`);
      $('#kP').innerHTML = card('PresentMon (FPS)', 'pulse', `<div class="row" style="margin-bottom:10px">${pill(pm.status || 'needs-setup')}<span class="small muted grow">${esc(pm.detail || '')}</span></div><div class="row"><input class="in grow" id="kPp" value="${esc(c.games?.presentMonPath || '')}" placeholder="Path to PresentMon.exe (or leave empty and use the tools folder)"><button class="btn" id="kPs">Save</button></div><div class="row" style="margin-top:8px"><button class="btn sm" id="kPo">${ico('folder', 13)}Open tools folder</button></div>`);
      $('#kGs').onclick = async () => { const v = $('#kGk').value.trim(); if (!v) return toast('Paste the key first'); await act(() => GPC.put('/api/secrets', { key: 'geminiKey', value: v }), 'Gemini key saved'); $('#kGk').value = ''; await refreshInt(); await GPC.api('/api/config').then(c => S.config = c); draw(); $('#kGt').click(); };
      $('#kGt').onclick = async () => { $('#kGo').textContent = 'Testing…'; try { const r = await GPC.post('/api/gemini/test'); $('#kGo').textContent = `Working. ${r.model} answered “${(r.reply || '').trim()}”.`; } catch (e) { $('#kGo').textContent = 'Not working: ' + e.message; } await refreshInt(); };
      if ($('#kGd')) $('#kGd').onclick = async () => { if (!confirm('Remove the stored Gemini key?')) return; await act(() => GPC.put('/api/secrets', { key: 'geminiKey', value: '' }), 'Key removed'); await refreshInt(); await GPC.api('/api/config').then(c => S.config = c); draw(); };
      if ($('#kSc')) $('#kSc').onclick = () => { location.href = '/api/spotify/login'; };
      if ($('#kSd')) $('#kSd').onclick = () => act(() => GPC.post('/api/spotify/disconnect'), 'Spotify disconnected').then(refreshInt).then(draw);
      $('#kSs').onclick = () => saveConfig(x => x.spotify.clientId = $('#kSi').value.trim(), 'Spotify Client ID saved').then(refreshInt).then(draw);
      $('#kWs').onclick = () => saveConfig(x => { if (x.weather.location !== $('#kWl').value.trim()) { x.weather.latitude = null; x.weather.longitude = null; } x.weather.location = $('#kWl').value.trim(); }, 'Location saved').then(() => GPC.post('/api/weather/refresh').catch(() => { })).then(refreshInt).then(draw);
      $('#kPs').onclick = () => saveConfig(x => x.games.presentMonPath = $('#kPp').value.trim(), 'Saved').then(refreshInt).then(draw);
      $('#kPo').onclick = () => act(() => GPC.post('/api/open/tools'));
    };
    refreshInt().then(draw); draw();
  };

  // ---------------- dashboard ----------------
  PAGES.home = () => {
    headBtn('Open mini display', 'monitor', () => window.open('/display/', 'gpcDisplay', 'width=1440,height=480'));
    headBtn('Run diagnostics', 'stetho', () => { location.hash = 'diagnostics'; setTimeout(() => $('#runDiag')?.click(), 50); }, 'pri');
    const el = html(document.createElement('div'), `<div class="cards" id="hc"></div><div class="grid2 sect"><div id="hInt"></div><div id="hAct"></div></div>`);
    page.appendChild(el);
    const draw = () => {
      const t = S.telemetry; if (!t) return;
      const g = t.gpu, n = t.net, game = S.game && S.game.current, m = S.media;
      $('#hc').innerHTML = [
        card('CPU', 'cpu', `<div class="big">${GPC.num(t.cpuPercent)}<small>%</small></div><div class="sub">${t.cpuClockGhz ? t.cpuClockGhz.toFixed(2) + ' GHz' : 'clock n/a'} · ${t.cpuTempC != null ? Math.round(t.cpuTempC) + '°C (' + esc(t.cpuTempSource || 'sensor') + ')' : 'temp unavailable'}</div><div class="sub ell">${esc(t.cpuName)}</div>`),
        card('GPU', 'gpu', g ? `<div class="big">${GPC.num(g.usagePercent)}<small>%</small></div><div class="sub">${GPC.num(g.tempC)}°C · ${GPC.num(g.clockMhz)} MHz · ${GPC.num(g.powerW)} W</div><div class="sub">VRAM ${(g.vramUsedMb / 1024).toFixed(1)} / ${(g.vramTotalMb / 1024).toFixed(0)} GB</div>` : `<div class="sub">GPU data unavailable</div>`),
        card('Memory', 'ram', `<div class="big">${GPC.num(t.ramPercent)}<small>%</small></div><div class="sub">${t.ramUsedGb.toFixed(1)} of ${t.ramTotalGb.toFixed(0)} GB used · ${t.ramAvailableGb.toFixed(1)} GB free</div>`),
        card('Network', 'wifi', `<div class="big">${GPC.mbps(n.downMbps)}<small>Mbps down</small></div><div class="sub">Up ${GPC.mbps(n.upMbps)} Mbps · ping ${GPC.num(n.pingMs)} ms · loss ${GPC.num(n.packetLossPercent)}% · ${esc(n.stability)}</div>`),
        card('Storage', 'disk', t.disks.map(d => `<div class="row small" style="margin:4px 0"><b style="width:26px">${esc(d.name)}</b><div class="bar grow ${d.usedPercent > 90 ? '' : 'ok'}"><i style="width:${d.usedPercent}%"></i></div><span class="muted" style="width:90px;text-align:right">${d.freeGb >= 1000 ? (d.freeGb / 1024).toFixed(1) + ' TB' : d.freeGb.toFixed(0) + ' GB'} free</span></div>`).join('')),
        card('Now', 'pad', `<dl class="kv"><dt>Mode</dt><dd>${esc(t.mode)}</dd><dt>Game</dt><dd>${game ? esc(game.name) + ' · ' + GPC.dur(game.durationSec) : 'none'}</dd><dt>Media</dt><dd>${m && m.available ? esc(m.title || m.app) : 'nothing playing'}</dd><dt>Active app</dt><dd>${esc(t.foregroundApp)}</dd><dt>Uptime</dt><dd>${GPC.uptime(t.uptimeSec)}</dd></dl>`),
      ].join('');
    };
    draw(); onState('telemetry', draw);
    const ints = () => { $('#hInt').innerHTML = card('Integrations', 'plug', `<table class="t">${(S.integrations || []).map(i => `<tr><td>${esc(i.name)}</td><td>${pill(i.status)}</td><td class="muted small">${esc(i.detail)}</td></tr>`).join('')}</table>`, `<a class="btn sm" href="#integrations">Manage</a>`); };
    ints(); const iv = setInterval(async () => { try { S.integrations = await GPC.api('/api/integrations'); ints(); } catch { } }, 10000); cleanup.push(() => clearInterval(iv));
    const acts = async () => { try { const h = await GPC.api('/api/history?n=8'); $('#hAct').innerHTML = card('Recent actions', 'history', h.length ? `<table class="t">${h.map(e => `<tr><td class="small muted">${time(e.time)}</td><td class="mono">${esc(e.tool)}</td><td>${pill(e.status)}</td></tr>`).join('')}</table>` : '<div class="muted">No tool has run yet.</div>', `<a class="btn sm" href="#history">All</a>`); } catch { } };
    acts(); onState('history', acts);
  };

  // ---------------- assistant chat ----------------
  PAGES.chat = () => {
    headBtn('Tap to talk', 'mic', () => act(() => GPC.post('/api/assistant/listen'), 'Listening on the PC microphone…'));
    headBtn('Stop', 'x', () => act(() => GPC.post('/api/assistant/cancel')));
    headBtn('New conversation', 'history', () => act(() => GPC.post('/api/assistant/reset'), 'Conversation cleared'));
    page.innerHTML = `<div class="chatwrap"><div class="chat" id="chat"></div>
      <div><div class="composer"><textarea id="q" rows="1" placeholder="Ask anything, or tell me to do something on this PC…"></textarea><button class="btn pri" id="send">${ico('send', 15)}Send</button></div>
      <div class="small muted" id="aiState" style="margin-top:6px"></div></div></div>`;
    const chatEl = $('#chat'), q = $('#q');
    const render = list => {
      if (!list || !list.length) { chatEl.innerHTML = `<div class="empty">${S.assistantInfo && !S.assistantInfo.hasKey ? 'Gemini is not set up yet. Add your API key in <a href="#settings" style="color:var(--red2)">Settings</a>.' : 'Try “what\'s using my GPU?”, “launch Cyberpunk”, “weather today”, or “diagnose my PC”.'}</div>`; return; }
      chatEl.innerHTML = list.map(m => `<div class="msg ${m.role}">${esc(m.text)}${m.steps && m.steps.length ? `<div class="steps">${m.steps.map(s => `<div class="step">${ico(s.ok === false ? 'x' : 'check', 12)}<code>${esc(s.tool)}</code> ${esc(s.status || '')}</div>`).join('')}</div>` : ''}<div class="meta">${new Date(m.time).toLocaleTimeString([], { hour: 'numeric', minute: '2-digit' })} · ${esc(m.source)}</div></div>`).join('');
      chatEl.scrollTop = chatEl.scrollHeight;
    };
    GPC.api('/api/assistant/chat').then(render).catch(() => { });
    onState('chat', render);
    const st = a => { S.assistantInfo = a; $('#aiState').textContent = a.hasKey ? `${a.name || 'Assistant'} · ${a.state}${a.model ? ' · ' + a.model : ''} · ${a.toolCount} tools${a.error ? ' · last error: ' + a.error : ''}` : 'No Gemini API key yet: Settings → AI.'; };
    onState('assistant', st);
    const send = async () => { const text = q.value.trim(); if (!text) return; q.value = ''; try { await GPC.post('/api/assistant/ask', { text, source: 'app' }); } catch (e) { toast(e.message); } };
    $('#send').onclick = send;
    q.onkeydown = e => { if (e.key === 'Enter' && !e.shiftKey) { e.preventDefault(); send(); } };
    q.oninput = () => { q.style.height = 'auto'; q.style.height = q.scrollHeight + 'px'; };
    q.focus();
  };

  // ---------------- monitoring ----------------
  PAGES.monitor = () => {
    page.innerHTML = `<div class="grid2">
      ${card('CPU & GPU usage (%)', 'cpu', '<canvas class="chart" id="c1"></canvas><div class="small muted"><span style="color:#ff3347">■</span> CPU <span style="color:#9ab0ff">■</span> GPU · last 10 minutes</div>')}
      ${card('Temperatures (°C)', 'temp', '<canvas class="chart" id="c2"></canvas><div class="small muted"><span style="color:#f0a63a">■</span> GPU core · CPU package temperature needs admin rights and is not shown</div>')}
      ${card('Memory (%)', 'ram', '<canvas class="chart" id="c3"></canvas><div class="small muted"><span style="color:#35c46b">■</span> RAM <span style="color:#c58bff">■</span> VRAM</div>')}
      ${card('Network', 'wifi', '<canvas class="chart" id="c4"></canvas><div class="small muted"><span style="color:#ff3347">■</span> Down Mbps <span style="color:#9ab0ff">■</span> Up Mbps <span style="color:#f0a63a">■</span> ping ms</div>')}
      </div><div class="sect"><h2>Top processes</h2><div id="procs" class="card"></div></div>`;
    let hist = [];
    const draw = () => {
      if (!hist.length) return;
      const col = k => hist.map(h => h[k]);
      chart($('#c1'), [{ data: col('cpu'), color: '#ff3347' }, { data: col('gpu'), color: '#9ab0ff' }], { max: 100 });
      chart($('#c2'), [{ data: col('gpuTemp'), color: '#f0a63a' }], { max: 100 });
      chart($('#c3'), [{ data: col('ram'), color: '#35c46b' }, { data: col('vram'), color: '#c58bff' }], { max: 100 });
      chart($('#c4'), [{ data: col('down'), color: '#ff3347' }, { data: col('up'), color: '#9ab0ff' }, { data: col('ping'), color: '#f0a63a' }], { fmt: v => v.toFixed(1) });
    };
    GPC.api('/api/telemetry/history?n=600').then(h => { hist = h; draw(); });
    onState('telemetry', t => { hist.push({ time: t.time, cpu: t.cpuPercent, gpu: t.gpu?.usagePercent, gpuTemp: t.gpu?.tempC, ram: t.ramPercent, vram: t.gpu?.vramPercent, down: t.net.downMbps, up: t.net.upMbps, ping: t.net.pingMs }); if (hist.length > 600) hist.shift(); draw(); });
    const procs = async () => { try { const r = await GPC.tool('list_processes', { top: 15 }); const list = r.result.processes || r.result; $('#procs').innerHTML = `<table class="t"><tr><th>Process</th><th>Instances</th><th>Memory</th><th></th></tr>${list.map(p => `<tr><td>${esc(p.name)}</td><td class="muted">${p.count}</td><td>${p.memoryMb} MB</td><td style="text-align:right"><button class="btn sm danger" data-close="${esc(p.name)}">Close</button></td></tr>`).join('')}</table>`; $$('[data-close]').forEach(b => b.onclick = () => act(() => GPC.tool('close_app', { name: b.dataset.close }), r => 'Close requested')); } catch (e) { $('#procs').textContent = e.message; } };
    procs(); const iv = setInterval(procs, 8000); cleanup.push(() => clearInterval(iv));
    const rs = () => draw(); addEventListener('resize', rs); cleanup.push(() => removeEventListener('resize', rs));
  };

  // ---------------- games ----------------
  PAGES.games = () => {
    headBtn('Rescan library', 'search', async () => { const n = await act(() => GPC.post('/api/games/rescan'), n => `Found ${n} games`); load(); });
    page.innerHTML = `<div id="gNow"></div><div class="sect"><div class="row" style="margin-bottom:12px"><input class="in grow" id="gq" placeholder="Search your games"><select class="in" id="gsrc"><option value="">All launchers</option><option>Steam</option><option>Epic</option><option>Xbox</option><option>Folder</option><option>Shortcut</option></select><select class="in" id="gsort"><option value="recent">Recently played</option><option value="name">Name</option><option value="size">Size</option></select></div><div class="games" id="glist"></div></div>
      <div class="grid2 sect"><div id="gSess"></div><div id="gFps"></div></div>`;
    let games = [];
    const now = () => {
      const g = S.game, c = g && g.current;
      $('#gNow').innerHTML = card('Playing now', 'pad', c ? `<div class="row"><div class="grow"><div class="big" style="font-size:22px">${esc(c.name)}</div><div class="sub">${GPC.dur(c.durationSec)} this session · ${esc(c.exe)} (PID ${c.pid})</div></div></div>` : `<div class="muted">No game running. Today: ${GPC.dur(g ? g.todaySec : 0)} played.</div>`);
    };
    now(); onState('game', now);
    const draw = () => {
      const q = $('#gq').value.toLowerCase(), src = $('#gsrc').value, sort = $('#gsort').value;
      let l = games.filter(g => g.installed && (!q || g.name.toLowerCase().includes(q)) && (!src || g.source === src));
      l.sort(sort === 'name' ? (a, b) => a.name.localeCompare(b.name) : sort === 'size' ? (a, b) => (b.sizeGb || 0) - (a.sizeGb || 0) : (a, b) => new Date(b.lastPlayed || 0) - new Date(a.lastPlayed || 0));
      $('#glist').innerHTML = l.map(g => `<div class="game"><div class="art" style="${g.art ? `background-image:url('${esc(g.art)}')` : ''}">${g.art ? '' : ico('pad', 30)}</div><div class="gi"><b class="ell">${esc(g.name)}</b><div class="small muted">${esc(g.source)}${g.sizeGb ? ' · ' + g.sizeGb.toFixed(0) + ' GB' : ''}${g.lastPlayed ? ' · played ' + GPC.ago(g.lastPlayed) + ' ago' : ''}</div><div class="row" style="margin-top:auto"><button class="btn sm pri" data-launch="${esc(g.id)}">${ico('play', 12)}Launch</button></div></div></div>`).join('') || '<div class="muted">No games match.</div>';
      $$('[data-launch]').forEach(b => b.onclick = async () => { const r = await act(() => GPC.post('/api/games/launch', { id: b.dataset.launch })); if (r) toast(r.ok ? (r.result?.message || 'Launch requested through the launcher. Waiting for the game process…') : (r.error || 'Launch failed'), r.ok); });
    };
    const load = async () => { games = await GPC.api('/api/games'); draw(); };
    load(); ['#gq', '#gsrc', '#gsort'].forEach(s => $(s).oninput = draw);
    GPC.api('/api/games/sessions').then(s => { $('#gSess').innerHTML = card('Play sessions', 'history', s.length ? `<table class="t"><tr><th>Game</th><th>Started</th><th>Length</th></tr>${s.slice(0, 15).map(x => `<tr><td>${esc(x.name)}</td><td class="muted">${time(x.start)}</td><td>${GPC.dur(x.durationSec)}</td></tr>`).join('')}</table>` : '<div class="muted">Sessions appear here after you play something while the companion is running.</div>'); });
    const fps = () => { const f = S.fps, pm = (S.integrations || []).find(i => i.id === 'presentmon'); $('#gFps').innerHTML = card('FPS monitoring', 'pulse', f && f.available ? `<dl class="kv"><dt>Current</dt><dd>${GPC.num(f.current)} fps</dd><dt>Average</dt><dd>${GPC.num(f.avg)}</dd><dt>1% low</dt><dd>${GPC.num(f.low1)}</dd><dt>Frame time</dt><dd>${GPC.num(f.frameTimeMs, 1)} ms</dd></dl>` : `<div class="notice info">${esc(f && f.reason || 'No game running.')}<br><br>FPS, 1% lows and frame times come from Intel PresentMon (free, open source). ${pm && pm.status === 'connected' ? 'PresentMon is installed.' : 'It is not installed yet. Put PresentMon.exe in the companion\'s tools folder or set its path in Settings → Games. Reading frame data needs the companion to run as administrator, or your account in the "Performance Log Users" group.'}</div>`); };
    fps(); onState('fps', fps);
  };

  // ---------------- media ----------------
  PAGES.media = () => {
    page.innerHTML = `<div class="grid2"><div id="mNow"></div><div id="mSpot"></div></div><div class="sect" id="mVol"></div>`;
    const now = () => {
      const m = S.media;
      $('#mNow').innerHTML = card('Now playing', 'music', m && m.available ? `<div class="row" style="align-items:flex-start">${m.art ? `<img src="${m.art}" style="width:110px;height:110px;border-radius:10px;object-fit:cover">` : ''}<div class="grow"><div style="font-size:18px;font-weight:600">${esc(m.title)}</div><div class="muted">${esc(m.artist)}${m.album ? ' · ' + esc(m.album) : ''}</div><div class="small muted" style="margin-top:6px">${esc(m.app)} · ${m.playing ? 'playing' : 'paused'}</div>
        <div class="row" style="margin-top:12px"><button class="btn" data-m="previous">${ico('prev', 14)}</button><button class="btn pri" data-m="toggle">${ico(m.playing ? 'pause' : 'play', 14)}</button><button class="btn" data-m="next">${ico('next', 14)}</button></div></div></div>` : '<div class="muted">No app is playing media. Start Spotify (or any player) and it shows up here.</div>');
      $$('[data-m]').forEach(b => b.onclick = () => act(() => GPC.post('/api/media/' + b.dataset.m)));
    };
    now(); onState('media', now);
    const spot = () => {
      const i = (S.integrations || []).find(x => x.id === 'spotify') || {}, c = cfg().spotify || {};
      $('#mSpot').innerHTML = card('Spotify account', 'music', `<div class="row" style="margin-bottom:10px">${pill(i.status || 'needs-setup')}<span class="muted small">${esc(i.detail || '')}</span></div>
        <div class="small muted" style="line-height:1.5;margin-bottom:10px">Now playing, album art and play/pause/skip already work through Windows media controls. Linking your Spotify account adds your playlists and “play my X playlist”. Playback control through the Spotify API needs Spotify Premium.</div>
        <div class="form" style="grid-template-columns:110px 1fr"><label>Client ID</label><input class="in" id="spId" value="${esc(c.clientId || '')}" placeholder="From developer.spotify.com/dashboard"><div class="hint">Create an app there with redirect URI <span class="mono">http://127.0.0.1:${cfg().server?.port || 8787}/api/spotify/callback</span>. No client secret is needed.</div></div>
        <div class="row" style="margin-top:12px"><button class="btn" id="spSave">Save client ID</button>${i.status === 'connected' ? '<button class="btn danger" id="spOut">Disconnect</button><button class="btn" id="spPl">Show playlists</button>' : `<a class="btn pri" href="/api/spotify/login" ${c.clientId ? '' : 'style="pointer-events:none;opacity:.45"'}>Connect Spotify</a>`}</div><div id="spList" style="margin-top:10px"></div>`);
      $('#spSave').onclick = () => saveConfig(c => c.spotify.clientId = $('#spId').value.trim(), 'Client ID saved').then(refreshInt).then(spot);
      if ($('#spOut')) $('#spOut').onclick = () => act(() => GPC.post('/api/spotify/disconnect'), 'Disconnected').then(refreshInt).then(spot);
      if ($('#spPl')) $('#spPl').onclick = async () => { const l = await act(() => GPC.api('/api/spotify/playlists')); $('#spList').innerHTML = (l || []).map(p => `<div class="row small" style="padding:4px 0"><span class="grow ell">${esc(p.name)}</span><button class="btn sm" data-pl="${esc(p.name)}">Play</button></div>`).join(''); $$('[data-pl]').forEach(b => b.onclick = () => act(() => GPC.tool('spotify_play_playlist', { name: b.dataset.pl }), 'Playing')); };
    };
    spot();
    const vol = async () => { try { const d = await GPC.api('/api/volume'); $('#mVol').innerHTML = card('Volume', 'vol', `<div class="row"><span style="width:120px">Master</span><input type="range" min="0" max="100" value="${d.percent}" id="mv" class="grow"><span id="mvv" style="width:40px;text-align:right">${d.percent}</span><button class="btn sm" id="mute">${ico(d.muted ? 'mute' : 'vol', 13)}${d.muted ? 'Unmute' : 'Mute'}</button></div><div class="small muted" style="margin-top:8px">Output: ${esc(d.device)} · ${d.devices.length} output devices</div>`); $('#mv').onchange = e => act(() => GPC.post('/api/volume', { percent: +e.target.value })); $('#mv').oninput = e => $('#mvv').textContent = e.target.value; $('#mute').onclick = () => act(() => GPC.post('/api/volume', { mute: !d.muted })).then(vol); } catch (e) { $('#mVol').innerHTML = card('Volume', 'vol', esc(e.message)); } };
    vol();
  };
  async function refreshInt() { try { S.integrations = await GPC.api('/api/integrations'); } catch { } }

  // ---------------- notifications ----------------
  PAGES.notifications = () => {
    headBtn('Mark all read', 'check', () => act(() => GPC.post('/api/notifications/read'), 'Marked read'));
    headBtn('Clear list', 'x', () => act(() => GPC.post('/api/notifications/clear'), 'Cleared'));
    page.innerHTML = '<div id="nl"></div>';
    const draw = () => {
      const n = S.notifications, items = n.items || [];
      $('#nl').innerHTML = (n.unavailable ? `<div class="notice">${esc(n.unavailable)}</div>` : '') + (items.length ? `<div class="card">${items.map(x => `<div class="row" style="padding:10px 0;border-bottom:1px solid #18181d;align-items:flex-start">${x.images && x.images.length ? `<img class="nimg" src="/api/notifications/${x.id}/image/0">` : `<div class="nimg" style="display:grid;place-items:center;color:var(--mut)">${ico('bell', 18)}</div>`}<div class="grow"><div class="row"><b>${esc(x.app)}</b>${x.unread ? pill('connected', 'new') : ''}${x.priority === 'high' ? pill('critical', 'high') : ''}<span class="muted small" style="margin-left:auto">${time(x.time)}</span></div><div>${esc(x.title)}</div><div class="muted small">${esc(x.body)}</div></div></div>`).join('')}</div>` : '<div class="empty">No notifications yet. New Windows notifications (Discord, Steam, Spotify, system) appear here and slide in on the mini display.</div>');
    };
    draw(); onState('notifications', draw);
  };

  // ---------------- diagnostics ----------------
  PAGES.diagnostics = () => {
    page.innerHTML = `<div class="card"><div class="row wrap"><div class="grow"><b>Check this PC</b><div class="small muted">Read-only checks of hardware, Windows, storage, network, gaming and apps. Nothing is changed unless you approve a fix.</div></div>
      <select class="in" id="dScope"><option value="full">Everything</option><option value="hardware">Hardware</option><option value="windows">Windows</option><option value="storage">Storage</option><option value="network">Network</option><option value="gaming">Gaming</option><option value="apps">Apps</option></select>
      <label class="row small"><input type="checkbox" id="dSpeed"> Include speed test</label><button class="btn pri" id="runDiag">${ico('stetho', 15)}Run diagnostics</button></div>
      <div class="progress" style="margin-top:12px"><i id="dProg" style="width:0"></i></div><div class="small muted" id="dCur" style="margin-top:6px"></div></div>
      <div class="sect" id="dRep"></div><div class="sect"><h2>Earlier reports</h2><div id="dOld" class="row wrap"></div></div>`;
    const run = () => act(() => GPC.post('/api/diagnostics/run', { scope: $('#dScope').value, speedTest: $('#dSpeed').checked }));
    $('#runDiag').onclick = run;
    const prog = d => { if (!d) return; $('#dProg').style.width = (d.progress * 100) + '%'; $('#dCur').textContent = d.running ? 'Checking ' + d.current + '…' : ''; if (!d.running && d.report) loadLast(); };
    onState('diagnostics', prog);
    const render = r => {
      if (!r) { $('#dRep').innerHTML = '<div class="muted">No report yet.</div>'; return; }
      const order = { critical: 0, warn: 1, info: 2, unavailable: 3, ok: 4 };
      const checks = [...r.checks].sort((a, b) => (order[a.status] ?? 5) - (order[b.status] ?? 5));
      $('#dRep').innerHTML = card(`Report · ${time(r.finished)} · ${r.scope}`, 'stetho', `<div class="row" style="margin-bottom:8px">${pill(r.overall)} <span class="muted small">${r.checks.filter(c => c.status === 'critical').length} critical · ${r.checks.filter(c => c.status === 'warn').length} warnings · ${r.checks.filter(c => c.status === 'ok').length} ok</span></div>
        ${checks.map(c => `<div class="chk"><div>${pill(c.status)}</div><div><b>${esc(c.category)} · ${esc(c.name)}</b> <span class="muted">${esc(c.summary)}</span></div>${c.evidence && c.evidence.length ? `<div class="ev">${c.evidence.map(esc).join('\n')}</div>` : ''}${c.recommendation ? `<div class="rec">${esc(c.recommendation)}</div>` : ''}${c.fixId ? `<div style="grid-column:2" class="row wrap"><button class="btn sm ${(FIX[c.fixId]||{}).kind === 'auto' ? 'pri' : ''}" data-fix="${esc(c.fixId)}" title="${esc((FIX[c.fixId]||{}).explain || '')}">${ico('wrench', 12)}${esc((FIX[c.fixId]||{}).label || 'Fix')}</button>${c.fixId === 'free_space' ? `<button class="btn sm" data-fix="empty_recycle_bin">${ico('wrench', 12)}Empty Recycle Bin</button>` : ''}${c.fixId === 'restart_pc' ? `<button class="btn sm" data-cancelrs>Cancel restart</button>` : ''}<span class="small muted" data-fixout="${esc(c.fixId)}"></span></div>` : ''}</div>`).join('')}
        ${r.notChecked && r.notChecked.length ? `<div class="notice info" style="margin-top:14px"><b>Not checked</b> (the report does not cover these):<br>${r.notChecked.map(esc).join('<br>')}</div>` : ''}
        ${r.actionsTaken && r.actionsTaken.length ? `<div class="small muted" style="margin-top:10px">Actions taken: ${esc(JSON.stringify(r.actionsTaken))}</div>` : ''}`);
      const autoN = r.checks.filter(c => c.fixId && (FIX[c.fixId] || {}).kind === 'auto').length;
      $('#dRep').insertAdjacentHTML('afterbegin', `<div class="card row wrap" style="margin-bottom:12px"><div class="grow"><b>Auto-fix all</b><div class="small muted">${autoN ? `Runs the ${autoN} safe fix${autoN > 1 ? 'es' : ''} below (no admin needed, nothing permanent). Restarting, emptying the Recycle Bin and force-closing apps are never automatic: use their own buttons.` : 'Nothing here can be fixed automatically. Items with their own button still work.'}</div></div><button class="btn pri" id="fixAll" ${autoN ? '' : 'disabled'}>${ico('wrench', 15)}Auto-fix all</button></div><div id="fixAllOut" class="small"></div>`);
      const say = r => r && (r.result != null ? (typeof r.result === 'string' ? r.result : (r.result.verify || r.next || JSON.stringify(r.result).slice(0, 160))) : r.error) || 'Done';
      const runFix = async (id, btn) => {
        const out = document.querySelector(`[data-fixout="${id}"]`); const f = FIX[id] || {};
        if (f.kind === 'link' && f.url) { location.hash = f.url.split('#')[1] || ''; return; }
        let body = {};
        if (f.kind === 'confirm') { if (!confirm(f.label + '\n\n' + f.explain + '\n\nGo ahead?')) return; body = { confirmed: true }; }
        btn.disabled = true; const was = btn.innerHTML; btn.innerHTML = 'Working…';
        try { const r = await GPC.post('/api/diagnostics/autofix/' + id, body); if (out) out.textContent = say(r) + (r.next ? ' ' + r.next : ''); toast(say(r)); }
        catch (e) { if (out) out.textContent = 'Failed: ' + e.message; toast('Fix failed: ' + e.message); }
        btn.disabled = false; btn.innerHTML = was;
      };
      $$('[data-fix]').forEach(b => b.onclick = () => runFix(b.dataset.fix, b));
      $$('[data-cancelrs]').forEach(b => b.onclick = () => act(() => GPC.post('/api/diagnostics/cancel-restart'), r => r.result));
      const fa = $('#fixAll'); if (fa) fa.onclick = async () => {
        fa.disabled = true; fa.textContent = 'Fixing…'; $('#fixAllOut').innerHTML = '';
        try { const res = await GPC.post('/api/diagnostics/autofix-all');
          $('#fixAllOut').innerHTML = res.map(x => `<div>${x.outcome && x.outcome.ok === false ? '✗' : '✓'} <b>${esc(x.label)}</b>: ${esc(say(x.outcome))}</div>`).join('') + '<div class="muted">Re-running the check to confirm…</div>';
          run();
        } catch (e) { $('#fixAllOut').textContent = 'Failed: ' + e.message; }
        fa.disabled = false; fa.textContent = 'Auto-fix all';
      };
    };
    let FIX = {};
    const loadLast = () => GPC.api('/api/diagnostics/fixes').then(l => { FIX = Object.fromEntries(l.map(f => [f.id, f])); }).catch(() => { }).then(() => GPC.api('/api/diagnostics/last')).then(render).catch(() => render(null));
    loadLast();
    GPC.api('/api/diagnostics/reports').then(l => { $('#dOld').innerHTML = l.map(id => `<button class="btn sm" data-r="${esc(id)}">${esc(id.replace('diag-', ''))}</button>`).join('') || '<span class="muted">None</span>'; $$('[data-r]').forEach(b => b.onclick = () => GPC.api('/api/diagnostics/reports/' + b.dataset.r).then(render)); });
  };

  // ---------------- layout editor ----------------
  let draft = null;
  const sendPreview = (extra = {}) => { const f = $('#pv'); if (f && f.contentWindow) f.contentWindow.postMessage(Object.assign({ type: 'preview', display: draft }, extra), location.origin); };
  function editorHeader(saveLabel = 'Save to display') {
    headBtn('Reset to default', 'history', () => { if (!confirm('Reset all layouts, theme and display settings to the defaults?')) return; draft = GPC.defaultDisplay(); route(); });
    headBtn('Discard changes', 'x', () => { draft = null; route(); });
    headBtn(saveLabel, 'check', () => act(() => GPC.put('/api/config/display', draft), 'Saved: the mini display updated'), 'pri');
  }
  PAGES.editor = () => {
    if (!draft) draft = JSON.parse(JSON.stringify(GPC.display()));
    editorHeader();
    page.innerHTML = `<div class="editor"><div><div class="row wrap" style="margin-bottom:10px"><select class="in" id="lay"></select><button class="btn sm" id="lNew">New layout</button><button class="btn sm" id="lDup">Duplicate</button><button class="btn sm" id="lRen">Rename</button><button class="btn sm danger" id="lDel">Delete</button><span class="small muted" style="margin-left:auto">Drag to move · corner to resize · 12×6 grid</span></div>
      <div class="canvasWrap"><div class="egrid" id="eg"></div></div>
      <div class="row small muted" style="margin:12px 0 6px">Live preview (real data, not saved until you press Save)<span style="margin-left:auto" class="row"><button class="btn sm" id="pvN">Test notification</button><button class="btn sm" id="pvW">Test expand</button><button class="btn sm" id="pvC">Show clock</button></span></div>
      <div class="preview"><iframe id="pv" src="/display/?preview=1"></iframe></div></div>
      <div><div class="card"><h3>${ico('grid', 15)}Add widget</h3><div class="palette" id="pal"></div></div><div class="card" style="margin-top:12px" id="props"></div></div></div>`;
    const L = () => draft.layouts[draft.activeLayout];
    let sel = null;
    const layoutsSel = () => { $('#lay').innerHTML = Object.entries(draft.layouts).map(([k, l]) => `<option value="${esc(k)}" ${k === draft.activeLayout ? 'selected' : ''}>${esc(l.name)}${k === draft.activeLayout ? ' (active)' : ''}</option>`).join(''); };
    layoutsSel();
    $('#lay').onchange = e => { draft.activeLayout = e.target.value; sel = null; draw(); layoutsSel(); };
    const key = () => 'l' + Date.now().toString(36);
    $('#lNew').onclick = () => { const name = prompt('Layout name', 'My layout'); if (!name) return; const k = key(); draft.layouts[k] = { name, cols: 12, rows: 6, widgets: [] }; draft.activeLayout = k; layoutsSel(); draw(); };
    $('#lDup').onclick = () => { const k = key(); draft.layouts[k] = JSON.parse(JSON.stringify(L())); draft.layouts[k].name += ' copy'; draft.activeLayout = k; layoutsSel(); draw(); };
    $('#lRen').onclick = () => { const n = prompt('Layout name', L().name); if (n) { L().name = n; layoutsSel(); } };
    $('#lDel').onclick = () => { if (Object.keys(draft.layouts).length < 2) return toast('Keep at least one layout'); if (!confirm('Delete layout "' + L().name + '"?')) return; delete draft.layouts[draft.activeLayout]; draft.activeLayout = Object.keys(draft.layouts)[0]; layoutsSel(); draw(); };
    $('#pal').innerHTML = Object.entries(GPC.widgetTypes).map(([k, w]) => `<button data-add="${k}">${ico(w.icon, 13)}${esc(w.name)}</button>`).join('');
    $$('[data-add]').forEach(b => b.onclick = () => {
      const l = L(), w = { id: 'w' + Date.now().toString(36), type: b.dataset.add, x: 0, y: 0, w: 3, h: 2 };
      outer: for (let y = 0; y <= 6 - w.h; y++) for (let x = 0; x <= 12 - w.w; x++) { if (!l.widgets.some(o => x < o.x + o.w && x + w.w > o.x && y < o.y + o.h && y + w.h > o.y)) { w.x = x; w.y = y; break outer; } }
      l.widgets.push(w); sel = w.id; draw();
    });
    const eg = $('#eg');
    function draw() {
      const l = L();
      eg.innerHTML = l.widgets.map(w => `<div class="ew ${w.id === sel ? 'sel' : ''}" data-id="${w.id}" style="left:${w.x / 12 * 100}%;top:${w.y / 6 * 100}%;width:calc(${w.w / 12 * 100}% - 4px);height:calc(${w.h / 6 * 100}% - 4px);margin:2px">${ico(GPC.widgetTypes[w.type]?.icon || 'grid', 18)}<span>${esc(GPC.widgetTypes[w.type]?.name || w.type)}</span><span class="small" style="opacity:.6">${w.w}×${w.h}</span><button class="del" data-del="${w.id}">${ico('x', 12)}</button><i class="rs"></i></div>`).join('');
      props(); sendPreview();
    }
    function props() {
      const w = L().widgets.find(x => x.id === sel);
      $('#props').innerHTML = w ? `<h3>${ico('gear', 15)}${esc(GPC.widgetTypes[w.type]?.name)}</h3><div class="form" style="grid-template-columns:90px 1fr">
        <label>Type</label><select class="in" id="pt">${Object.entries(GPC.widgetTypes).map(([k, t]) => `<option value="${k}" ${k === w.type ? 'selected' : ''}>${esc(t.name)}</option>`).join('')}</select>
        <label>Position</label><div class="row"><input class="in" type="number" min="0" max="11" id="px" value="${w.x}" style="width:70px"><input class="in" type="number" min="0" max="5" id="py" value="${w.y}" style="width:70px"></div>
        <label>Size</label><div class="row"><input class="in" type="number" min="1" max="12" id="pw" value="${w.w}" style="width:70px"><input class="in" type="number" min="1" max="6" id="ph" value="${w.h}" style="width:70px"></div></div>`
        : `<h3>${ico('gear', 15)}Widget settings</h3><div class="muted small">Select a widget on the grid to change it. Widgets adapt their content to their size: small tiles show the key number, big ones show details and graphs.</div>`;
      if (!w) return;
      $('#pt').onchange = e => { w.type = e.target.value; draw(); };
      [['px', 'x', 12], ['py', 'y', 6], ['pw', 'w', 12], ['ph', 'h', 6]].forEach(([id, k, max]) => $('#' + id).onchange = e => { w[k] = Math.max(k === 'x' || k === 'y' ? 0 : 1, Math.min(max, +e.target.value)); w.x = Math.min(w.x, 12 - w.w); w.y = Math.min(w.y, 6 - w.h); draw(); });
    }
    eg.onpointerdown = e => {
      const del = e.target.closest('[data-del]');
      if (del) { L().widgets = L().widgets.filter(w => w.id !== del.dataset.del); sel = null; draw(); return; }
      const el = e.target.closest('.ew'); if (!el) { sel = null; draw(); return; }
      const w = L().widgets.find(x => x.id === el.dataset.id); sel = w.id;
      $$('.ew', eg).forEach(x => x.classList.toggle('sel', x === el)); props();
      const resize = e.target.classList.contains('rs'), r = eg.getBoundingClientRect(), cw = r.width / 12, ch = r.height / 6;
      const start = { x: e.clientX, y: e.clientY, w: { ...w } };
      el.setPointerCapture(e.pointerId);
      el.onpointermove = m => {
        const dx = Math.round((m.clientX - start.x) / cw), dy = Math.round((m.clientY - start.y) / ch);
        if (resize) { w.w = Math.max(1, Math.min(12 - w.x, start.w.w + dx)); w.h = Math.max(1, Math.min(6 - w.y, start.w.h + dy)); }
        else { w.x = Math.max(0, Math.min(12 - w.w, start.w.x + dx)); w.y = Math.max(0, Math.min(6 - w.h, start.w.y + dy)); }
        Object.assign(el.style, { left: w.x / 12 * 100 + '%', top: w.y / 6 * 100 + '%', width: `calc(${w.w / 12 * 100}% - 4px)`, height: `calc(${w.h / 6 * 100}% - 4px)` });
      };
      el.onpointerup = () => { el.onpointermove = el.onpointerup = null; draw(); };
    };
    $('#pv').onload = () => setTimeout(() => sendPreview(), 600);
    $('#pvN').onclick = () => sendPreview({ notify: true });
    $('#pvW').onclick = () => sendPreview({ expand: 'weather' });
    let clockOn = false; $('#pvC').onclick = () => { clockOn = !clockOn; sendPreview({ clock: clockOn }); };
    draw();
  };

  // ---------------- appearance ----------------
  PAGES.appearance = () => {
    if (!draft) draft = JSON.parse(JSON.stringify(GPC.display()));
    editorHeader();
    const d = draft; d.themeOverrides = d.themeOverrides || {}; d.customTheme = d.customTheme || {};
    const T = () => Object.assign({}, GPC.themes['dark-red'], GPC.themes[d.theme] || {}, d.theme === 'custom' ? d.customTheme : {}, d.themeOverrides);
    page.innerHTML = `<div class="editor"><div>
      <div class="card"><h3>${ico('palette', 15)}Theme</h3><div class="swatches" id="sws"></div></div>
      <div class="card" style="margin-top:12px"><h3>${ico('gear', 15)}Colors & style</h3><div class="form" id="colors"></div></div>
      <div class="row small muted" style="margin:12px 0 6px">Live preview<span style="margin-left:auto" class="row"><button class="btn sm" id="pvN">Test notification</button><button class="btn sm" id="pvW">Test expand</button><button class="btn sm" id="pvC">Show clock</button></span></div>
      <div class="preview"><iframe id="pv" src="/display/?preview=1"></iframe></div></div>
      <div><div class="card"><h3>${ico('bolt', 15)}Motion & density</h3><div class="form" style="grid-template-columns:130px 1fr" id="motion"></div></div>
      <div class="card" style="margin-top:12px"><h3>${ico('bell', 15)}Notifications & panels</h3><div class="form" style="grid-template-columns:150px 1fr" id="timing"></div></div>
      <div class="card" style="margin-top:12px"><h3>${ico('clock', 15)}Clock & idle screen</h3><div class="form" style="grid-template-columns:150px 1fr" id="clockf"></div></div>
      <div class="card" style="margin-top:12px"><h3>${ico('monitor', 15)}Background</h3><div id="bgf"></div></div>
      <div class="card" style="margin-top:12px"><h3>${ico('bolt', 15)}Quick buttons</h3><div id="qbf"></div></div>
      <div class="card" style="margin-top:12px"><h3>${ico('pad', 15)}Game mode</h3><div id="gmf"></div></div></div></div>`;
    $('#sws').innerHTML = Object.entries(GPC.themes).map(([k, t]) => { const x = Object.assign({}, GPC.themes['dark-red'], t, k === 'custom' ? d.customTheme : {}); return `<button class="sw ${k === d.theme ? 'on' : ''}" data-th="${k}" style="background:${x.panel};color:${x.text}"><b>${esc(t.name)}</b><span class="bars"><i style="background:${x.bg};border:1px solid ${x.line2}"></i><i style="background:${x.accent}"></i><i style="background:${x.accent2}"></i><i style="background:${x.muted}"></i></span></button>`; }).join('');
    $$('[data-th]').forEach(b => b.onclick = () => { d.theme = b.dataset.th; d.themeOverrides = {}; PAGES.appearance.redraw(); });
    const colorKeys = [['bg', 'Background'], ['panel', 'Widget background'], ['line', 'Borders'], ['accent', 'Accent'], ['accent2', 'Accent (deep)'], ['text', 'Text'], ['muted', 'Secondary text']];
    const t = T();
    $('#colors').innerHTML = colorKeys.map(([k, n]) => `<label>${n}</label><div class="row"><input type="color" data-c="${k}" value="${t[k]}"><span class="mono muted">${t[k]}</span></div>`).join('') +
      `<label>Glow</label><input type="range" min="0" max="2" step=".1" data-n="glow" value="${t.glow}">
       <label>Widget opacity</label><input type="range" min=".5" max="1" step=".02" data-n="opacity" value="${t.opacity}">
       <label>Font</label><select class="in" data-s="font">${['Bahnschrift', 'Segoe UI Variable Display', 'Segoe UI', 'Cascadia Mono', 'Consolas', 'Arial'].map(f => `<option ${f === t.font ? 'selected' : ''}>${f}</option>`).join('')}</select>
       <label>Widget style</label><select class="in" data-s="style">${['corners', 'flat', 'rounded', 'outline'].map(f => `<option ${f === t.style ? 'selected' : ''}>${f}</option>`).join('')}</select>
       <div class="hint">Changing a color saves it as an override on the selected theme. Pick “Custom Theme” to build your own from scratch.</div>`;
    const target = () => d.theme === 'custom' ? d.customTheme : d.themeOverrides;
    $$('[data-c]').forEach(i => i.oninput = () => { target()[i.dataset.c] = i.value; i.nextElementSibling.textContent = i.value; sendPreview(); });
    $$('[data-n]').forEach(i => i.oninput = () => { target()[i.dataset.n] = +i.value; sendPreview(); });
    $$('[data-s]').forEach(i => i.onchange = () => { target()[i.dataset.s] = i.value; sendPreview(); });
    const field = (el, rows) => { el.innerHTML = rows.map(r => `<label>${r[0]}</label>${r[1]}${r[2] ? `<div class="hint">${r[2]}</div>` : ''}`).join(''); };
    const rng = (path, min, max, step, val, unit = '') => `<div class="row"><input type="range" class="grow" min="${min}" max="${max}" step="${step}" data-p="${path}" value="${val}"><span style="width:48px;text-align:right" class="small">${val}${unit}</span></div>`;
    field($('#motion'), [
      ['Animation speed', rng('animSpeed', .25, 2, .05, d.animSpeed ?? 1, '×')],
      ['Animation intensity', rng('animIntensity', 0, 1.5, .05, d.animIntensity ?? 1, '×')],
      ['Hide unused boxes', `<input type="checkbox" data-p="adaptive" ${d.adaptive !== false ? 'checked' : ''}>`, 'No game open, nothing playing on Spotify, no new notifications: those boxes step aside and the others grow into the space.'],
      ['Clock in the AI box', `<input type="checkbox" data-p="aiClockWhenIdle" ${d.aiClockWhenIdle !== false ? 'checked' : ''}>`, 'Shows the time while the assistant is idle; “Hey Gemini” brings the assistant back.'],
      ['Reduce motion', `<input type="checkbox" data-p="reducedMotion" ${d.reducedMotion ? 'checked' : ''}>`, 'Turns off movement; data still updates.'],
      ['Screen burn-in protection', `<input type="checkbox" data-p="burnIn" ${d.burnIn !== false ? 'checked' : ''}>`, 'Moves the whole picture a few pixels every minute in a slow loop, so pixels that stay lit for hours do not burn into the screen. On by default; turn it off to keep the picture still.'],
      ['Density', `<select class="in" data-p="density">${['compact', 'normal', 'comfortable'].map(x => `<option ${x === (d.density || 'normal') ? 'selected' : ''}>${x}</option>`).join('')}</select>`],
      ['Text size', rng('fontScale', .8, 1.3, .05, d.fontScale ?? 1, '×')],
      ['Widget gap', rng('gap', 4, 24, 1, d.gap ?? 12, 'px')],
    ]);
    field($('#timing'), [
      ['Notification position', `<select class="in" data-p="notifyPosition">${['top-left', 'top-right', 'bottom-left', 'bottom-right'].map(x => `<option ${x === d.notifyPosition ? 'selected' : ''}>${x}</option>`).join('')}</select>`],
      ['Notification shows for', rng('notifySeconds', 2, 20, 1, d.notifySeconds, 's')],
      ['“Show last notification” panel', rng('notificationExpandSeconds', 3, 30, 1, d.notificationExpandSeconds, 's')],
      ['Panel stays after speech', rng('speechTailSeconds', 1, 20, 1, d.speechTailSeconds, 's'), 'The countdown starts only once the assistant has finished speaking.'],
    ]);
    const c = d.clock;
    field($('#clockf'), [
      ['Idle clock screen', `<input type="checkbox" data-p="clock.idleEnabled" ${c.idleEnabled ? 'checked' : ''}>`],
      ['Show after idle', rng('clock.idleMinutes', 1, 60, 1, c.idleMinutes, 'm')],
      ['Style', `<select class="in" data-p="clock.style"><option value="split" ${c.style !== 'full' ? 'selected' : ''}>Clock + widgets beside it</option><option value="full" ${c.style === 'full' ? 'selected' : ''}>Clock only, full width</option></select>`, 'Alerts and notifications still appear over the clock.'],
      ['Show seconds', `<input type="checkbox" data-p="clock.showSeconds" ${c.showSeconds ? 'checked' : ''}>`],
      ['24-hour', `<input type="checkbox" data-p="clock.h24" ${c.h24 ? 'checked' : ''}>`],
      ['Clock size', rng('clock.scale', .6, 1.4, .05, c.scale ?? 1, '×')],
      ['Beside the clock', `<div class="row wrap">${['pc', 'media', 'weather', 'notifications', 'network', 'game'].map(k => `<label class="row small"><input type="checkbox" data-side="${k}" ${(c.side || []).includes(k) ? 'checked' : ''}>${GPC.widgetTypes[k].name}</label>`).join('')}</div>`],
    ]);
    // ---- background ----
    d.background = Object.assign({ kind: 'lines', id: '', dim: 0.55, blur: 0, panels: 0.82 }, d.background || {});
    const B = d.background;
    const bgDraw = (wp) => {
      const kinds = [['lines', 'Black with lines', 'The default'], ['solid', 'Plain theme color', ''], ['pcwallpaper', 'Match my PC', 'Whatever Wallpaper Engine shows on your PC'], ['wallpaper', 'Pick a wallpaper', 'From your Wallpaper Engine library']];
      $('#bgf').innerHTML = `<div class="row wrap" style="gap:8px">${kinds.map(([k, n]) => `<button class="btn sm ${B.kind === k ? 'pri' : ''}" data-bgk="${k}">${n}</button>`).join('')}</div>
        <div class="small muted" style="margin:8px 0">${esc(kinds.find(k => k[0] === B.kind)?.[2] || '')}</div>
        ${B.kind === 'wallpaper' || B.kind === 'pcwallpaper' ? `<div class="form" style="grid-template-columns:150px 1fr;margin-top:6px">
          <label>Darken</label>${rng('background.dim', 0, .9, .05, B.dim)}
          <label>Box see-through</label>${rng('background.panels', .3, 1, .02, B.panels)}
          <label>Blur</label>${rng('background.blur', 0, 12, 1, B.blur, 'px')}</div>` : ''}
        ${B.kind === 'wallpaper' ? (wp ? (wp.items.length ? `<div class="wpgrid">${wp.items.map(i => `<button class="wp ${i.id === B.id ? 'on' : ''}" data-wp="${i.id}" title="${esc(i.title)}"><img loading="lazy" src="/api/wallpapers/${i.id}/preview"><span>${i.plays ? '▶ ' : ''}${esc(i.title)}</span></button>`).join('')}</div>
          <div class="hint">▶ = video, plays on the deck. Scene and web wallpapers only run inside Wallpaper Engine, so the deck shows their preview picture.</div>` : '<div class="notice">No Wallpaper Engine wallpapers found in your Steam Workshop folders.</div>') : '<div class="muted small">Loading your wallpapers…</div>') : ''}`;
      $$('[data-bgk]').forEach(b => b.onclick = () => { B.kind = b.dataset.bgk; bgDraw(wp); sendPreview(); bindP(); if (B.kind === 'wallpaper' && !wp) GPC.api('/api/wallpapers').then(w => { wp = w; bgDraw(wp); bindP(); }); });
      $$('[data-wp]').forEach(b => b.onclick = () => { B.id = b.dataset.wp; $$('[data-wp]').forEach(x => x.classList.toggle('on', x === b)); sendPreview(); });
    };
    bgDraw(); if (B.kind === 'wallpaper') GPC.api('/api/wallpapers').then(w => { bgDraw(w); bindP(); });
    // ---- quick buttons ----
    const QBN = { talk: 'Talk to Gemini', micmute: 'Mute PC mic', gamemode: 'Game mode', playpause: 'Play / pause', next: 'Next track', voldown: 'Volume down', volup: 'Volume up', mute: 'Mute speakers', quiet: 'Quiet notifications', screenshot: 'Screenshot', lock: 'Lock PC', diag: 'Diagnose', explorer: 'File Explorer' };
    const QDEF = ['talk', 'micmute', 'gamemode', 'playpause', 'voldown', 'volup', 'quiet', 'screenshot', 'lock'];
    const qOn = d.quickButtons || QDEF;
    $('#qbf').innerHTML = `<div class="row wrap" style="gap:6px 16px">${Object.entries(QBN).map(([k, n]) => `<label class="row small"><input type="checkbox" data-qb="${k}" ${qOn.includes(k) ? 'checked' : ''}>${n}</label>`).join('')}</div>
      <div class="hint">The buttons fill free space on the deck (for example when no game is open and nothing is playing). Add a “Quick buttons” box in the Layout editor to place them anywhere.</div>`;
    $$('[data-qb]').forEach(i => i.onchange = () => { d.quickButtons = Object.keys(QBN).filter(k => $(`[data-qb="${k}"]`).checked); sendPreview(); });
    // ---- game mode (saved right away; it's a PC setting, not a look) ----
    const gmDraw = async () => {
      const [st, wins] = await Promise.all([GPC.api('/api/gamemode'), GPC.api('/api/apps/windows')]);
      const lc = x => x.toLowerCase(), picked = new Set(st.closeApps.map(lc)), keep = new Set(st.keepOpen.map(lc)), auto = new Set(st.autoApps.map(lc)), will = new Set(st.running.map(lc));
      const names = [...new Set([...st.closeApps, ...st.keepOpen, ...wins.map(w => w.name)])];
      const status = n => keep.has(lc(n)) ? 'keep' : picked.has(lc(n)) || (st.auto && auto.has(lc(n))) ? 'close' : 'keep';
      $('#gmf').innerHTML = `<div class="small muted" style="line-height:1.5;margin-bottom:8px">Game mode closes background apps the polite way (like pressing their X, so they can save), switches to the High performance power plan, and quiets deck notifications. Turning it off puts the power plan and notifications back. The deck always shows the list first so you can untick anything.</div>
        <label class="row small" style="margin-bottom:8px"><input type="checkbox" id="gmAuto" ${st.auto ? 'checked' : ''}><b>Automatic</b>&nbsp;<span class="muted">close common background apps (browsers, Teams/Slack/Zoom, cloud sync, Settings…) when they're open. Games, Discord, Spotify, Steam and other launchers, mouse/keyboard software, OBS and this app are never closed.</span></label>
        <div class="small muted" style="margin:6px 0">Open right now (tick = close in game mode):</div>
        <div class="row wrap" style="gap:6px 16px">${names.map(n => { const w = wins.find(x => x.name === n); return `<label class="row small" title="${esc(w?.title || '')}"><input type="checkbox" data-gm="${esc(n)}" ${status(n) === 'close' ? 'checked' : ''}>${esc(n)}${w ? ` <span class="muted">${w.memoryMb} MB</span>` : ''}</label>`; }).join('') || '<span class="muted small">No apps with windows open.</span>'}</div>
        <div class="hint">Would close right now: ${st.running.length ? st.running.map(esc).join(', ') : 'nothing'}. Game mode is ${st.on ? '<b>on</b>' : 'off'}.</div>`;
      const save = async () => {
        const boxes = $$('[data-gm]'), isAuto = $('#gmAuto').checked;
        const close = boxes.filter(x => x.checked && !(isAuto && auto.has(lc(x.dataset.gm)))).map(x => x.dataset.gm);
        const keepOpen = boxes.filter(x => !x.checked && isAuto && auto.has(lc(x.dataset.gm))).map(x => x.dataset.gm);
        await GPC.put('/api/gamemode/apps', { apps: close, keepOpen, auto: isAuto }); toast('Game mode saved', true); gmDraw();
      };
      $$('[data-gm]').forEach(i => i.onchange = save); $('#gmAuto').onchange = save;
    };
    gmDraw().catch(e => $('#gmf').innerHTML = `<div class="notice">${esc(e.message)}</div>`);
    const setP = (p, v) => { const ks = p.split('.'); let o = d; while (ks.length > 1) o = o[ks.shift()]; o[ks[0]] = v; };
    const bindP = () => $$('[data-p]').forEach(i => i[i.type === 'range' ? 'oninput' : 'onchange'] = () => { const v = i.type === 'checkbox' ? i.checked : i.type === 'range' ? +i.value : i.value; setP(i.dataset.p, v); if (i.type === 'range') i.nextElementSibling.textContent = i.value + (i.nextElementSibling.textContent.replace(/[\d.]+/, '')); sendPreview(); });
    bindP();
    $$('[data-side]').forEach(i => i.onchange = () => { c.side = $$('[data-side]').filter(x => x.checked).map(x => x.dataset.side).slice(0, 3); sendPreview(); });
    $('#pv').onload = () => setTimeout(() => sendPreview(), 600);
    $('#pvN').onclick = () => sendPreview({ notify: true });
    $('#pvW').onclick = () => sendPreview({ expand: 'pc' });
    let clockOn = false; $('#pvC').onclick = () => { clockOn = !clockOn; sendPreview({ clock: clockOn }); };
  };
  PAGES.appearance.redraw = () => { const y = page.scrollTop; head.innerHTML = ''; PAGES.appearance(); page.scrollTop = y; };

  // ---------------- integrations ----------------
  PAGES.integrations = () => {
    headBtn('Refresh', 'history', () => refreshInt().then(draw));
    page.innerHTML = '<div class="cards" id="ints"></div><div class="sect notice info">Each integration uses an official or documented source on this PC. When one is not connected, the features that depend on it say “unavailable” instead of showing made-up values.</div>';
    const where = { gemini: '#settings?tab=AI', spotify: '#media', presentmon: '#keys', voice: '#settings?tab=Voice', weather: '#settings?tab=Weather', notifications: '#settings?tab=Notifications' };
    const draw = () => { $('#ints').innerHTML = (S.integrations || []).map(i => card(i.name, 'plug', `<div class="row" style="margin-bottom:8px">${pill(i.status)}</div><div class="small muted" style="min-height:34px">${esc(i.detail)}</div>${where[i.id] ? `<a class="btn sm" style="margin-top:10px" href="${where[i.id]}">Set up</a>` : ''}`)).join(''); };
    refreshInt().then(draw); draw();
  };

  // ---------------- tools ----------------
  PAGES.tools = () => {
    page.innerHTML = `<div class="notice info" style="margin-bottom:14px">The assistant can only act through these tools. It never runs free-form commands. <b>Safe</b> tools run directly, <b>Confirm</b> tools ask you first, <b>Dangerous</b> tools always ask, even when you started them. You can tighten or loosen each one.</div><div class="row" style="margin-bottom:10px"><input class="in grow" id="tq" placeholder="Filter tools"></div><div class="card" id="tl"></div><div class="sect"><h2>Missing capabilities the assistant reported</h2><div class="card" id="miss"></div></div>`;
    let tools = [];
    const draw = () => {
      const q = $('#tq').value.toLowerCase();
      const by = {}; tools.filter(t => !q || (t.name + t.description + t.category).toLowerCase().includes(q)).forEach(t => (by[t.category] = by[t.category] || []).push(t));
      $('#tl').innerHTML = Object.entries(by).map(([cat, l]) => `<div class="small muted" style="letter-spacing:.12em;text-transform:uppercase;margin:12px 0 4px">${esc(cat)}</div><table class="t">${l.map(t => `<tr><td style="width:230px" class="mono">${esc(t.name)}</td><td class="small">${esc(t.description)}</td><td style="width:90px">${pill(t.risk)}</td><td style="width:150px"><select class="in" data-perm="${esc(t.name)}" style="height:28px"><option value="default">Default (${t.risk === 'Safe' ? 'run' : 'ask'})</option>${t.risk === 'Dangerous' ? '' : `<option value="allow" ${t.permission === 'allow' ? 'selected' : ''}>Always allow</option>`}<option value="confirm" ${t.permission === 'confirm' ? 'selected' : ''}>Always ask</option><option value="deny" ${t.permission === 'deny' ? 'selected' : ''}>Blocked</option></select></td></tr>`).join('')}</table>`).join('');
      $$('[data-perm]').forEach(s => s.onchange = () => act(() => GPC.put(`/api/tools/${s.dataset.perm}/permission`, { permission: s.value }), 'Permission saved'));
    };
    GPC.api('/api/tools').then(t => { tools = t; draw(); });
    $('#tq').oninput = draw;
    GPC.api('/api/missing').then(m => $('#miss').innerHTML = m.length ? `<table class="t">${m.map(x => `<tr><td>${esc(x.request)}</td><td class="mono small">${esc(x.proposal)}</td><td class="muted small">${time(x.time)}</td></tr>`).join('')}</table>` : '<div class="muted">None yet. When you ask for something no tool can do, the assistant says so and logs it here so a reviewed tool can be added later.</div>');
  };

  // ---------------- scripts ----------------
  PAGES.scripts = () => {
    page.innerHTML = `<div class="grid2">${card('Approved scripts', 'code', `<div class="small muted" style="line-height:1.5">Put PowerShell scripts you have reviewed into the approved-scripts folder. The assistant can list them and run one by name, and each run asks for your approval. It cannot write or edit scripts itself.</div><div class="row" style="margin-top:12px"><button class="btn" id="oScripts">${ico('folder', 14)}Open folder</button></div><div id="scr" style="margin-top:10px"></div>`)}</div>`;
    $('#oScripts').onclick = () => act(() => GPC.post('/api/open/scripts'));
    GPC.tool('list_approved_scripts').then(r => { const l = r.result.scripts || r.result || []; $('#scr').innerHTML = l.length ? l.map(s => `<div class="row small" style="padding:4px 0"><span class="mono grow">${esc(s.name || s)}</span><button class="btn sm" data-run="${esc(s.name || s)}">Run</button></div>`).join('') : '<div class="small muted">The folder is empty.</div>'; $$('[data-run]').forEach(b => b.onclick = () => act(() => GPC.tool('run_approved_script', { name: b.dataset.run }), 'Script finished')); }).catch(e => $('#scr').textContent = e.message);
  };

  // ---------------- history + logs ----------------
  PAGES.history = () => {
    page.innerHTML = '<div class="card" id="hl"></div>';
    const load = () => GPC.api('/api/history?n=300').then(h => $('#hl').innerHTML = h.length ? `<table class="t"><tr><th>Time</th><th>Tool</th><th>From</th><th>Status</th><th>Arguments</th><th>Result</th></tr>${h.map(e => `<tr><td class="small muted" style="white-space:nowrap">${time(e.time)}</td><td class="mono">${esc(e.tool)}</td><td class="small">${esc(e.source)}</td><td>${pill(e.status)}</td><td class="mono small" style="max-width:260px;word-break:break-all">${esc(e.args)}</td><td class="small" style="max-width:340px;word-break:break-word">${esc(e.result)}</td></tr>`).join('')}</table>` : '<div class="muted">Nothing has run yet.</div>');
    load(); onState('history', load);
  };
  PAGES.logs = () => {
    headBtn('Open data folder', 'folder', () => act(() => GPC.post('/api/open/data')));
    page.innerHTML = '<div class="row" style="margin-bottom:10px"><select class="in" id="lv"><option value="">All levels</option><option>info</option><option>warn</option><option>error</option></select></div><div class="card mono" id="ll" style="white-space:pre-wrap;line-height:1.5"></div>';
    const load = () => GPC.api('/api/logs?n=400').then(l => { const lv = $('#lv').value; $('#ll').innerHTML = l.filter(x => !lv || x.level.toLowerCase().startsWith(lv)).map(x => `<div style="color:${/err/i.test(x.level) ? '#ff8a96' : /warn/i.test(x.level) ? '#f5c276' : '#b9b9c2'}">${new Date(x.time).toLocaleTimeString()}  ${esc(x.level.padEnd(5))}  ${esc(x.message)}</div>`).join(''); });
    load(); $('#lv').onchange = load; const iv = setInterval(load, 5000); cleanup.push(() => clearInterval(iv));
  };

  // ---------------- security ----------------
  PAGES.security = () => {
    const c = cfg();
    page.innerHTML = `<div class="grid2">${card('Pairing', 'lock', `<div class="small muted" style="line-height:1.5">Screens and browsers pair with a one-time 6-digit code. After pairing they hold a token in a protected cookie. The code changes every 15 minutes.</div><div class="row" style="margin-top:12px"><button class="btn" id="code">Show pairing code</button><span class="big" id="codev" style="font-size:24px;letter-spacing:.2em"></span></div>`)}
      ${card('Sign out every screen', 'shield', `<div class="small muted" style="line-height:1.5">Makes a new access token. Every paired browser, including this one and the mini display, must pair again.</div><button class="btn danger" id="rot" style="margin-top:12px">Rotate token</button>`)}
      ${card('Network exposure', 'wifi', `<dl class="kv"><dt>Listening on</dt><dd>${c.server?.allowLan ? 'your local network (port ' + c.server.port + ')' : '127.0.0.1 only (this PC)'}</dd><dt>Internet</dt><dd>never exposed</dd></dl><div class="small muted" style="margin-top:10px">Change in Settings → Network. Requests from other sites are refused (host and origin checks).</div>`)}
      ${card('Secrets', 'lock', `<dl class="kv"><dt>Gemini API key</dt><dd>${c.secrets?.geminiKey ? 'stored, encrypted' : 'not set'}</dd><dt>Spotify link</dt><dd>${c.secrets?.spotifyLinked ? 'stored, encrypted' : 'not linked'}</dd></dl><div class="small muted" style="margin-top:10px">Encrypted with Windows DPAPI for your user account. The app never shows a stored key again.</div>`)}
      ${card('Microphone & privacy', 'mic', `<div class="small muted" style="line-height:1.5">Wake word detection runs offline with Windows speech recognition. Audio is only sent to Gemini after the wake word or Tap to talk, and the display shows when the mic is recording. Nothing is recorded or uploaded in the background.</div>`)}
      ${card('Safety rules', 'shield', `<div class="small muted" style="line-height:1.5">The assistant cannot run arbitrary commands, edit the app, or install tools. Shutdown, restart and similar always need your approval. Every action is written to the execution history.</div>`)}</div>`;
    $('#code').onclick = async () => { const r = await act(() => GPC.api('/api/security/code')); $('#codev').textContent = r.code; };
    $('#rot').onclick = () => { if (confirm('Sign out every paired screen, including this one?')) act(() => GPC.post('/api/security/rotate')).then(() => location.reload()); };
  };

  // ---------------- settings ----------------
  PAGES.settings = () => {
    const c = JSON.parse(JSON.stringify(cfg()));
    const startTab = new URLSearchParams(location.hash.split('?')[1] || '').get('tab') || 'AI';
    headBtn('Save settings', 'check', () => saveConfig(x => { Object.assign(x, collect()); }), 'pri');
    page.innerHTML = `<div class="tabs" id="stabs">${['AI', 'Voice', 'Weather', 'Notifications', 'Games', 'Startup', 'Network', 'Updates', 'Diagnose'].map(t => `<button data-t="${t}" class="${t === startTab ? 'on' : ''}">${t}</button>`).join('')}</div><div id="sbody"></div>`;
    const sec = {};
    sec.AI = `<div class="form">
      <label>Assistant name</label><input class="in" id="sName" value="${esc(c.assistantName)}"><div class="hint">Shown on the display and used in replies.</div>
      <label>Gemini API key</label><div class="row"><input class="in grow" id="sKey" type="password" autocomplete="off" placeholder="${c.secrets?.geminiKey ? 'A key is stored. Paste a new one to replace it.' : 'Paste your key from aistudio.google.com/apikey'}"><button class="btn" id="sKeySave">Save key</button>${c.secrets?.geminiKey ? '<button class="btn danger" id="sKeyDel">Remove</button>' : ''}</div><div class="hint">Stored encrypted on this PC. It is sent only to Google's Gemini API.</div>
      <label>Model</label><div class="row"><select class="in grow" id="sModel"><option value="auto">auto (newest stable Flash)</option>${c.gemini.model !== 'auto' ? `<option selected>${esc(c.gemini.model)}</option>` : ''}</select><button class="btn" id="sModels">Load models</button><button class="btn" id="sTest">Test connection</button></div><div class="hint" id="sTestOut"></div>
      <label>Creativity</label><input type="range" min="0" max="1" step=".05" id="sTemp" value="${c.gemini.temperature}">
      <label>Max tool steps per request</label><input class="in" type="number" min="1" max="20" id="sRounds" value="${c.gemini.maxToolRounds}" style="width:90px"></div>`;
    sec.Voice = `<div class="form">
      <label>Wake word</label><label class="row"><input type="checkbox" id="vWake" ${c.voice.wakeWordEnabled ? 'checked' : ''}> Listen for a wake phrase</label><div class="hint">Runs offline. “Hey Google” is Google's own wake word on your phone and speakers; saying it near them may wake those too. You can use any phrase here, for example “hey computer”.</div>
      <label>Wake phrases</label><input class="in" id="vPhr" value="${esc(c.voice.wakePhrases.join(', '))}"><div class="hint">Comma-separated.</div>
      <label>Wake sensitivity</label><input type="range" min=".5" max=".95" step=".01" id="vConf" value="${c.voice.wakeConfidence}"><div class="hint">Higher means fewer false triggers.</div>
      <label>Microphone</label><select class="in" id="vMic"><option value="">Windows default</option></select>
      <label>Speak replies</label><input type="checkbox" id="vSpeak" ${c.voice.speakReplies ? 'checked' : ''}>
      <label>Voice</label><div class="row"><select class="in grow" id="vVoice"><option value="">Windows default</option></select><button class="btn" id="vTest">Test voice</button></div>
      <label>Speech volume</label><input type="range" min="0" max="100" id="vVol" value="${c.voice.ttsVolume}">
      <label>Speech rate</label><input type="range" min="-5" max="5" id="vRate" value="${c.voice.ttsRate}">
      <label>Longest request</label><input class="in" type="number" min="4" max="30" id="vMax" value="${c.voice.maxUtteranceSec}" style="width:90px"><div class="hint">Seconds of recording after the wake word or Tap to talk.</div></div>`;
    sec.Weather = `<div class="form"><label>Location</label><input class="in" id="wLoc" value="${esc(c.weather.location)}"><div class="hint">City name. Weather comes from Open-Meteo, which needs no API key.</div>
      <label>Units</label><select class="in" id="wUnits"><option value="fahrenheit" ${c.weather.units === 'fahrenheit' ? 'selected' : ''}>°F, mph</option><option value="celsius" ${c.weather.units === 'celsius' ? 'selected' : ''}>°C, km/h</option></select>
      <label>Refresh every</label><input class="in" type="number" min="5" max="120" id="wRef" value="${c.weather.refreshMinutes}" style="width:90px"></div>`;
    sec.Notifications = `<div class="form"><label>Show notifications</label><input type="checkbox" id="nOn" ${c.notifications.enabled ? 'checked' : ''}>
      <label>Show message text</label><input type="checkbox" id="nContent" ${c.notifications.showContent ? 'checked' : ''}><div class="hint">Off = privacy mode: only the app name is shown on the display.</div>
      <label>Show images</label><input type="checkbox" id="nImg" ${c.notifications.showImages ? 'checked' : ''}><div class="hint">Avatars and pictures that the notification itself includes.</div>
      <label>Muted apps</label><input class="in" id="nMute" value="${esc((c.notifications.mutedApps || []).join(', '))}"><div class="hint">Comma-separated app names to ignore.</div></div>`;
    sec.Games = `<div class="form"><label>Extra game folders</label><textarea class="in" id="gDirs" rows="3">${esc((c.games.extraGameFolders || []).join('\n'))}</textarea><div class="hint">One folder per line. Each subfolder with a game .exe is added to the library.</div>
      <label>Not games</label><textarea class="in" id="gNot" rows="3">${esc((c.games.notGames || []).join('\n'))}</textarea><div class="hint">Steam apps that should never count as “playing a game”.</div>
      <label>PresentMon path</label><input class="in" id="gPm" value="${esc(c.games.presentMonPath || '')}" placeholder="Leave empty to look in the tools folder"></div>`;
    sec.Startup = `<div class="form"><label>Start with Windows</label><input type="checkbox" id="stRun" ${c.startup.runAtLogin ? 'checked' : ''}><div class="hint">Runs in the background from the tray at sign-in.</div>
      <label>Open the display on start</label><input type="checkbox" id="stDisp" ${c.startup.openDisplayOnStart ? 'checked' : ''}></div>`;
    sec.Network = `<div class="form"><label>Port</label><input class="in" type="number" id="nPort" value="${c.server.port}" style="width:110px">
      <label>Allow other devices on Wi-Fi</label><input type="checkbox" id="nLan" ${c.server.allowLan ? 'checked' : ''}><div class="hint">Off by default. When on, a phone or tablet on your network can open the display after pairing. It is never exposed to the internet. Needs a restart, and Windows may ask to allow it through the firewall.</div></div>`;
    sec.Diagnose = `<div class="row wrap"><div class="grow"><b>Diagnose this PC</b><div class="small muted">Read-only checks. Nothing changes unless you approve a fix.</div></div><button class="btn" data-diag="network">Network</button><button class="btn" data-diag="storage">Storage</button><button class="btn" data-diag="gaming">Gaming</button><button class="btn pri" data-diag="full">${ico('stetho', 14)}Full diagnose</button></div>
      <div class="progress" style="margin-top:12px"><i id="sdProg" style="width:0"></i></div><div class="small muted" id="sdCur" style="margin-top:6px"></div><div id="sdOut" style="margin-top:10px"></div>`;
    sec.Updates = `<div id="updBody"><div class="row wrap"><button class="btn" disabled>${ico('history', 14)}Checking GitHub…</button></div></div>`;
    const body = $('#sbody');
    Object.entries(sec).forEach(([k, h]) => { const d = document.createElement('div'); d.className = 'card'; d.dataset.sec = k; d.hidden = k !== startTab; d.innerHTML = h; body.appendChild(d); });
    const sdSummary = r => { if (!r) { $('#sdOut').innerHTML = '<div class="muted small">No diagnosis yet.</div>'; return; }
      $('#sdOut').innerHTML = `<div class="row" style="margin-bottom:8px">${pill(r.overall)}<span class="small muted">${r.critical} critical · ${r.warnings} warnings · ${r.ok} ok · ${time(r.started)} · ${esc(r.scope)}</span><a class="btn sm" style="margin-left:auto" href="#diagnostics">Full report</a></div>` +
        (r.issues.length ? r.issues.map(i => `<div class="chk"><div>${pill(i.status)}</div><div><b>${esc(i.category)} · ${esc(i.name)}</b> <span class="muted">${esc(i.summary)}</span></div>${i.recommendation ? `<div class="rec">${esc(i.recommendation)}</div>` : ''}${i.fixId ? `<div style="grid-column:2"><button class="btn sm" data-sfix="${esc(i.fixId)}">${ico('wrench', 12)}Apply fix</button></div>` : ''}</div>`).join('') : '<div class="small" style="color:#5fdc90">No problems found in what was checked.</div>') +
        (r.notChecked && r.notChecked.length ? `<div class="small muted" style="margin-top:8px">Not checked: ${r.notChecked.map(esc).join('; ')}</div>` : '');
      $$('[data-sfix]').forEach(b => b.onclick = () => { location.hash = '#diagnostics'; }); };
    sdSummary(S.diagnostics);
    $$('[data-diag]').forEach(b => b.onclick = () => act(() => GPC.post('/api/diagnostics/run', { scope: b.dataset.diag, speedTest: b.dataset.diag === 'network' })));
    onState('diagnostics', d => { if (!d) return; $('#sdProg').style.width = (d.progress * 100) + '%'; $('#sdCur').textContent = d.running ? 'Checking ' + d.current + '…' : ''; if (!d.running && d.report) { S.diagnostics = d.report; sdSummary(d.report); } });
    $$('#stabs button').forEach(b => b.onclick = () => { $$('#stabs button').forEach(x => x.classList.toggle('on', x === b)); $$('[data-sec]').forEach(d => d.hidden = d.dataset.sec !== b.dataset.t); head.style.visibility = b.dataset.t === 'Diagnose' ? 'hidden' : ''; if (b.dataset.t === 'Updates') loadUpdates(false); });
    head.style.visibility = startTab === 'Diagnose' ? 'hidden' : '';
    // AI
    $('#sKeySave').onclick = async () => { const v = $('#sKey').value.trim(); if (!v) return toast('Paste a key first'); await act(() => GPC.put('/api/secrets', { key: 'geminiKey', value: v }), 'Key saved and encrypted'); $('#sKey').value = ''; await refreshInt(); };
    if ($('#sKeyDel')) $('#sKeyDel').onclick = () => confirm('Remove the stored Gemini key?') && act(() => GPC.put('/api/secrets', { key: 'geminiKey', value: '' }), 'Key removed');
    $('#sModels').onclick = async () => { const l = await act(() => GPC.api('/api/gemini/models')); if (!l) return; const s = $('#sModel'), cur = s.value; s.innerHTML = '<option value="auto">auto (newest stable Flash)</option>' + l.map(m => `<option ${m === cur ? 'selected' : ''}>${esc(m)}</option>`).join(''); };
    $('#sTest').onclick = async () => { $('#sTestOut').textContent = 'Testing…'; try { const r = await GPC.post('/api/gemini/test'); $('#sTestOut').textContent = `Connected. Model ${r.model} replied: ${r.reply}`; } catch (e) { $('#sTestOut').textContent = 'Failed: ' + e.message; } refreshInt(); };
    // Voice lists
    GPC.api('/api/voice').then(v => { $('#vMic').innerHTML += v.microphones.map((m, i) => `<option value="${i}" ${i === c.voice.micDevice ? 'selected' : ''}>${esc(m)}</option>`).join(''); $('#vVoice').innerHTML += v.voices.map(m => `<option value="${esc(m)}" ${m === c.voice.ttsVoice ? 'selected' : ''}>${esc(m)}</option>`).join(''); });
    $('#vTest').onclick = () => saveConfig(x => Object.assign(x, collect()), 'Saved').then(() => act(() => GPC.post('/api/voice/test')));
    const lines = s => s.split(/[\n,]/).map(x => x.trim()).filter(Boolean);
    function collect() {
      const x = JSON.parse(JSON.stringify(cfg())); delete x.secrets;
      x.assistantName = $('#sName').value.trim() || 'Gemini';
      x.gemini.model = $('#sModel').value; x.gemini.temperature = +$('#sTemp').value; x.gemini.maxToolRounds = +$('#sRounds').value;
      Object.assign(x.voice, { wakeWordEnabled: $('#vWake').checked, wakePhrases: lines($('#vPhr').value).map(s => s.toLowerCase()), wakeConfidence: +$('#vConf').value, micDevice: +$('#vMic').value || 0, speakReplies: $('#vSpeak').checked, ttsVoice: $('#vVoice').value, ttsVolume: +$('#vVol').value, ttsRate: +$('#vRate').value, maxUtteranceSec: +$('#vMax').value });
      if (x.weather.location !== $('#wLoc').value.trim()) { x.weather.latitude = null; x.weather.longitude = null; }
      Object.assign(x.weather, { location: $('#wLoc').value.trim(), units: $('#wUnits').value, refreshMinutes: +$('#wRef').value });
      Object.assign(x.notifications, { enabled: $('#nOn').checked, showContent: $('#nContent').checked, showImages: $('#nImg').checked, mutedApps: lines($('#nMute').value) });
      Object.assign(x.games, { extraGameFolders: $('#gDirs').value.split('\n').map(s => s.trim()).filter(Boolean), notGames: $('#gNot').value.split('\n').map(s => s.trim()).filter(Boolean), presentMonPath: $('#gPm').value.trim() });
      x.startup.openDisplayOnStart = $('#stDisp').checked;
      Object.assign(x.server, { port: +$('#nPort').value, allowLan: $('#nLan').checked });
      return x;
    }
    $('#stRun').onchange = e => act(() => GPC.post('/api/startup', { enabled: e.target.checked }), e.target.checked ? 'Will start with Windows' : 'Removed from startup');
    // Updates: check the GitHub releases page, update the Windows app or the phone APK
    const relLink = href => `<a href="${esc(href)}" target="_blank" rel="noopener" style="color:var(--red2)">Release page on GitHub</a>`;
    // Light formatting for release notes: bold headings and bold/italic text, a simple bullet, links.
    // Markdown signs (##, **, backticks) are removed. Input is escaped first.
    function lightNotes(text) {
      const inline = s => {
        // Code spans are set aside first, so their text is not touched by the other rules.
        const codes = [];
        let t = esc(s).replace(/`([^`]+)`/g, (_, c) => '\u0000' + (codes.push('<code>' + c + '</code>') - 1) + '\u0000');
        t = t.replace(/\*\*([^*]+)\*\*/g, '<b>$1</b>')
          .replace(/(^|[\s(])__([^_\n]+)__(?=$|[\s.,;:!?)])/g, '$1<b>$2</b>')
          .replace(/\*([^*\n]+)\*/g, '<i>$1</i>')
          .replace(/(^|\s)_([^_\n]+)_(?=[\s.,;:!?)]|$)/g, '$1<i>$2</i>')
          .replace(/\[([^\]]+)\]\((https?:[^)\s]+)\)/g, '<a href="$2" target="_blank" rel="noopener" style="color:var(--red2)">$1</a>')
          // Marks left without a pair: show the text and drop the raw Markdown signs.
          .replace(/\[([^\]\n]+)\]\([^)\n]*\)?/g, '$1')
          .replace(/`/g, '')
          .replace(/\*\*|__/g, '')
          .replace(/(^|[\s(])\*(?=\S)/g, '$1')
          .replace(/(\S)\*(?=$|[\s.,;:!?])/g, '$1')
          .replace(/(^|[\s(])_(?=[^\s_])/g, '$1')
          .replace(/([^\s_])_(?=$|\s|[.,;:!?](?:\s|$))/g, '$1');
        return t.replace(/\u0000(\d+)\u0000/g, (_, i) => codes[+i]);
      };
      const out = [];
      for (const raw of text.replace(/\r/g, '').split('\n')) {
        const line = raw.trimEnd().replace(/^\s*>\s?/, '');
        let m;
        if (!line.trim() || /^\s*([-*_])\1{2,}\s*$/.test(line)) continue;
        if ((m = line.match(/^\s*#{1,6}\s+(.*)$/))) out.push(`<b>${inline(m[1])}</b>`);
        else if ((m = line.match(/^\s*[-*+]\s+(.*)$/))) out.push('• ' + inline(m[1]));
        else if ((m = line.match(/^\s*(\d+)[.)]\s+(.*)$/))) out.push(m[1] + '. ' + inline(m[2]));
        else out.push(inline(line));
      }
      return out.join('\n');
    }
    // Auto update switch (on by default): shared by all states of the Update tab.
    const autoRow = () => `<div class="row wrap" style="margin-top:12px"><label style="display:flex;align-items:center;gap:8px;cursor:pointer"><input type="checkbox" id="updAuto" ${cfg().updates?.auto !== false ? 'checked' : ''}><span><b>Update automatically</b></span></label><span class="small muted">On by default. Checks GitHub when the companion starts and every 6 hours, then downloads and installs a newer Windows app and restarts. Settings stay.</span></div><div class="small" id="updAutoOut" style="margin-top:4px"></div>`;
    const wireAuto = () => {
      const ab = $('#updAuto'); if (!ab) return;
      ab.onchange = async () => {
        const out = $('#updAutoOut'); out.textContent = '';
        try {
          const r = await GPC.post('/api/updates/auto', { enabled: ab.checked });
          if (S.config) S.config.updates = Object.assign({}, S.config.updates || {}, { auto: r.auto });
          toast(r.auto ? 'Automatic updates are on' : 'Automatic updates are off', true);
        } catch (e) { ab.checked = !ab.checked; out.innerHTML = `<span style="color:#ff8a96">Could not save: ${esc(e.message)}</span>`; }
      };
    };
    function drawUpdates(u, phone) {
      const el = $('#updBody'); if (!el) return;
      if (!u || u.error) {
        el.innerHTML = `<div class="row wrap" style="margin-bottom:10px"><span>This PC: <b>Gemini PC Companion ${esc((u && u.current) || '')}</b></span><span class="grow"></span><button class="btn sm" id="updCheck">${ico('history', 13)}Check again</button></div>`
          + `<div class="notice">${ico('alert', 14)} Could not check GitHub: ${esc((u && u.error) || 'no answer')}${u && u.url ? ' · ' + relLink(u.url) : ''}</div>`
          + autoRow();
        $('#updCheck').onclick = () => loadUpdates(true);
        wireAuto();
        return;
      }
      const when = u.publishedAt ? ` · published ${time(u.publishedAt)}` : '';
      const head = u.updateAvailable
        ? `<div class="notice info"><b>A new version is ready: v${esc(u.latest)}</b><br>You have v${esc(u.current)}. ${relLink(u.url)}${when}</div>`
        : `<div class="row wrap"><span class="pill ok">Up to date</span><span class="small muted">v${esc(u.current)} is the latest release on GitHub${when} · ${relLink(u.url)}</span></div>`;
      // New commits on main after the latest release: shown only, never installed (there is no built file yet).
      const mainRow = u.mainAhead > 0
        ? `<div class="notice info" style="margin-top:12px"><b>New code on main: ${u.mainAhead} commit${u.mainAhead === 1 ? '' : 's'} since v${esc(u.latest || '')}</b><br><span class="small">This code is not built yet. It will arrive in a later release; the update buttons below only install built releases.</span>`
          + ((u.mainCommits || []).length ? `<div class="small" style="margin-top:6px;line-height:1.5">${u.mainCommits.map(c => `<div><code>${esc(c.sha)}</code> ${esc(c.message)}${c.at ? ` <span class="muted">· ${time(c.at)}</span>` : ''}</div>`).join('')}${u.mainAhead > u.mainCommits.length ? `<div class="muted">and ${u.mainAhead - u.mainCommits.length} more</div>` : ''}</div>` : '')
          + (u.mainUrl ? `<div class="small" style="margin-top:6px"><a href="${esc(u.mainUrl)}" target="_blank" rel="noopener" style="color:var(--red2)">See the changes on GitHub</a></div>` : '') + `</div>`
        : '';
      el.innerHTML = `<div class="row wrap" style="margin-bottom:12px"><span>This PC: <b>Gemini PC Companion ${esc(u.current)}</b></span><span class="grow"></span><button class="btn sm" id="updCheck">${ico('history', 13)}Check again</button></div>`
        + head
        + autoRow()
        + mainRow
        + (u.mainError ? `<div class="small muted" style="margin-top:8px">Main branch check: ${esc(u.mainError)}</div>` : '')
        + (u.lastFailure ? `<div class="notice" style="margin-top:12px">${ico('alert', 14)} ${esc(u.lastFailure)}</div>` : '')
        + (u.updateAvailable ? `<div class="row wrap" style="margin-top:12px"><button class="btn pri" id="updDesk">${ico('monitor', 14)}Update the Windows app to ${esc(u.latest)}</button><span class="small muted">Downloads the release zip (${(u.desktopSize / 1048576).toFixed(1)} MB), replaces the app files and restarts the companion. Settings stay.</span></div><div class="small" id="updDeskOut" style="margin-top:8px"></div>` : '')
        + (u.notes ? `<div style="margin-top:14px"><div class="small muted" style="margin-bottom:6px">What's new in v${esc(u.latest)}</div><div class="updnotes">${lightNotes(u.notes.trim())}</div></div>` : '')
        + `<div class="sect" style="margin-top:18px"><h2>Phone app (GeminiDeck)</h2><div class="small muted" style="margin-bottom:10px;line-height:1.5">The latest release APK is installed on the phone over the USB cable. Plug the phone in with USB debugging on. If the old app was signed with a different key, it is removed first, then the display is opened and paired again.</div>`
        + `<div class="small" style="margin-bottom:10px">Phone update will use: ${phone && phone.connected ? `<b>${esc(phone.model || 'Android phone')}</b>${phone.serial ? ` <span class="mono muted">(${esc(phone.serial)})</span>` : ''} · connected over USB` : `<span class="muted">${esc((phone && phone.problem) || 'No phone connected over USB')}</span>`}</div>`
        + `<div class="row wrap"><button class="btn" id="updPhone" ${phone && phone.connected ? '' : 'disabled'}>${ico('phone', 14)}${u.updateAvailable ? 'Update phone APK on the phone' : 'Install phone APK on the phone'}</button><span class="small muted">${phone && phone.connected && phone.serial ? 'When several USB devices are connected, the Motorola phone is picked.' : ''} <a href="#deck" style="color:var(--red2)">Deck control</a></span></div><div id="updPhoneOut" style="margin-top:10px"></div></div>`;
      $('#updCheck').onclick = () => loadUpdates(true);
      wireAuto();
      const db = $('#updDesk');
      if (db) db.onclick = async () => {
        if (!confirm(`Update the Windows app to v${u.latest}?\n\nThe companion closes, replaces its own files and starts again. The display reconnects by itself.`)) return;
        const out = $('#updDeskOut'); db.disabled = true; db.innerHTML = ico('history', 14) + 'Downloading and preparing…'; out.textContent = '';
        try {
          const r = await GPC.post('/api/updates/desktop');
          if (!r.ok) { out.textContent = r.message || 'Failed'; db.disabled = false; db.innerHTML = ico('monitor', 14) + 'Update the Windows app to ' + esc(u.latest); return; }
          out.textContent = 'Downloaded. Restarting the companion and finishing the update…';
          for (let i = 0; i < 45; i++) {
            await new Promise(res => setTimeout(res, 2500));
            try {
              const c = await GPC.api('/api/updates/check');
              if (c && c.latest && c.current === c.latest) { toast('Updated to version ' + c.latest, true); location.hash = 'settings?tab=Updates'; route(); try { await GPC.start(); } catch { } return; }
              // The helper wrote update-result.json after a failed file copy: show it now, not after a timeout.
              if (c && c.lastFailure) {
                out.innerHTML = `<span style="color:#ff8a96">${esc(c.lastFailure)}</span>`;
                toast('The update did not finish', false);
                db.disabled = false; db.innerHTML = ico('monitor', 14) + 'Update the Windows app to ' + esc(u.latest);
                return;
              }
            } catch { /* the companion is still restarting */ }
          }
          out.textContent = 'The companion is taking longer than expected. Refresh this page in a moment.'; db.disabled = false;
        } catch (e) { out.textContent = 'Failed: ' + e.message; db.disabled = false; db.innerHTML = ico('monitor', 14) + 'Update the Windows app to ' + esc(u.latest); }
      };
      const pb = $('#updPhone');
      pb.onclick = async () => {
        if (!confirm('Install the latest Gemini Deck APK on the phone?\n\nKeep the phone plugged in by USB with USB debugging on. This takes about 10 seconds.')) return;
        const out = $('#updPhoneOut'); pb.disabled = true; pb.innerHTML = ico('history', 14) + 'Installing on the phone…';
        out.innerHTML = '<div class="small muted">Downloading the APK and installing it on the phone…</div>';
        try {
          const r = await GPC.post('/api/updates/phone');
          out.innerHTML = `<div class="small" style="margin-bottom:6px">${r.ok ? '✓' : '✗'} ${esc(r.message || '')}</div>` + (r.steps || []).map(s => `<div class="small" style="color:${s.ok ? '#5fdc90' : '#ff8a96'};margin:3px 0">${s.ok ? '✓' : '✗'} ${esc(s.name)} <span class="muted">— ${esc(s.detail)}</span></div>`).join('');
          toast(r.message || (r.ok ? 'Installed' : 'Phone update failed'), r.ok);
        } catch (e) { out.innerHTML = `<div class="small" style="color:#ff8a96">✗ ${esc(e.message)}</div>`; }
        pb.disabled = false; pb.innerHTML = ico('phone', 14) + 'Install phone APK on the phone';
        loadUpdates(false); // refresh the phone connected state after the install
      };
    }
    // Refreshes both the release check and the phone state every time the tab is used or Check again is clicked.
    // A newer refresh wins; the phone refresh is never skipped because a check is still running.
    let updSeq = 0;
    async function loadUpdates(force) {
      const seq = ++updSeq;
      try {
        const [u, phone] = await Promise.all([GPC.api('/api/updates/check' + (force ? '?force=true' : '')), GPC.api('/api/phone').catch(() => null)]);
        if (seq !== updSeq) return;
        drawUpdates(u, phone);
      } catch (e) {
        if (seq !== updSeq) return;
        const el = $('#updBody'); if (el) el.innerHTML = `<div class="notice">Could not check for updates: ${esc(e.message)}</div>`;
      }
    }
    if (startTab === 'Updates') loadUpdates(false);
  };

  if (new URLSearchParams(location.search).get('spotify')) setTimeout(() => toast('Spotify: ' + new URLSearchParams(location.search).get('spotify'), true), 800);
  GPC.start();
})();
