/* Dashboard widgets. Each widget type builds its markup once, then patches only changed values
   on every update, so the display stays light on CPU. Values the companion can't measure show "—". */
(function () {
  'use strict';
  const { ico, esc, num, dur, uptime, mbps, pct } = GPC;
  const W = (GPC.widgets = {});
  const S = GPC.state;

  // helpers: set text / width only when changed
  const setT = (root, sel, v) => { const e = root.querySelector(sel); if (e && e.textContent !== String(v)) e.textContent = v; return e; };
  const setW = (root, sel, p) => { const e = root.querySelector(sel); if (e) e.style.width = pct(p) + '%'; };
  const cls = (e, c, on) => e && e.classList.toggle(c, !!on);
  GPC.setT = setT; GPC.setW = setW;

  function spark(svg, data, max) {
    if (!svg || !data || data.length < 2) return;
    const m = max || Math.max(1, ...data.filter(v => v != null));
    const pts = data.map((v, i) => [i / (data.length - 1) * 200, 38 - (v == null ? 0 : Math.min(1, v / m)) * 34]);
    const l = pts.map((p, i) => (i ? 'L' : 'M') + p[0].toFixed(1) + ' ' + p[1].toFixed(1)).join(' ');
    svg.innerHTML = `<path class="f" d="${l} L200 40 L0 40Z"/><path class="a" d="${l}"/>`;
  }
  GPC.spark = spark;
  const hist = []; // rolling telemetry history for sparklines
  GPC.on('telemetry', t => { hist.push(t); if (hist.length > 90) hist.shift(); });
  GPC.hist = hist;

  // ================= PC =================
  W.pc = {
    build: el => {
      el.className = 'panel pc';
      el.innerHTML = `<div class="ph"><span>${ico('cpu', 17)}PC STATUS</span><span data-f="mode">LIVE</span></div>
      <div class="meters">
        <div class="m"><div class="mt"><span class="k">CPU</span><b data-f="cpu">—</b><u>%</u><span class="tmp"><em data-f="cpuc"></em><i style="font-style:normal" data-f="cput">—</i><s>°C</s></span></div><div class="bar"><i data-b="cpu"></i></div></div>
        <div class="m"><div class="mt"><span class="k">GPU</span><b data-f="gpu">—</b><u>%</u><span class="tmp"><em data-f="gpuc"></em><i style="font-style:normal" data-f="gput">—</i><s>°C</s></span></div><div class="bar"><i data-b="gpu"></i></div></div>
        <div class="m"><div class="mt"><span class="k">RAM</span><b data-f="ram">—</b><u>%</u><span class="tmp"><i style="font-style:normal" data-f="ramgb">—</i><s data-f="ramtot"> / — GB</s></span></div><div class="bar ok"><i data-b="ram"></i></div></div>
      </div>
      <div class="pcrows"><div>VRAM <b data-f="vram">—</b></div><div>RAM free <b data-f="ramfree">—</b></div><div>GPU power <b data-f="gpow">—</b></div><div>GPU fan <b data-f="gfan">—</b></div></div>
      <div class="pcdisks" data-f="disks"></div>
      <div class="pcfoot"><span data-f="up">Uptime —</span><span data-f="fg"></span></div>`;
    },
    update: el => {
      const t = S.telemetry; if (!t) return;
      const g = t.gpu || {};
      setT(el, '[data-f=mode]', (t.mode || 'live').toUpperCase());
      setT(el, '[data-f=cpu]', num(t.cpuPercent)); setW(el, '[data-b=cpu]', t.cpuPercent);
      const ct = setT(el, '[data-f=cput]', num(t.cpuTempC)); cls(ct, 'na', t.cpuTempC == null);
      if (ct) ct.title = t.cpuTempC == null ? 'CPU package temperature needs admin sensor access' : t.cpuTempSource;
      setT(el, '[data-f=cpuc]', t.cpuClockGhz ? t.cpuClockGhz.toFixed(2) + ' GHz' : '');
      setT(el, '[data-f=gpu]', num(g.usagePercent)); setW(el, '[data-b=gpu]', g.usagePercent);
      setT(el, '[data-f=gput]', num(g.tempC));
      setT(el, '[data-f=gpuc]', g.clockMhz ? Math.round(g.clockMhz) + ' MHz' : '');
      setT(el, '[data-f=ram]', num(t.ramPercent)); setW(el, '[data-b=ram]', t.ramPercent);
      setT(el, '[data-f=ramgb]', num(t.ramUsedGb, 1)); setT(el, '[data-f=ramtot]', ` / ${num(t.ramTotalGb, 0)} GB`);
      setT(el, '[data-f=vram]', g.vramUsedMb != null ? `${(g.vramUsedMb / 1024).toFixed(1)} / ${(g.vramTotalMb / 1024).toFixed(0)} GB` : '—');
      setT(el, '[data-f=ramfree]', num(t.ramAvailableGb, 1) + ' GB');
      setT(el, '[data-f=gpow]', g.powerW != null ? Math.round(g.powerW) + ' W' : '—');
      setT(el, '[data-f=gfan]', g.fanPercent != null ? Math.round(g.fanPercent) + '%' : '—');
      setT(el, '[data-f=up]', 'Uptime ' + uptime(t.uptimeSec));
      setT(el, '[data-f=fg]', t.foregroundApp || '');
      const want = S.config?.display?.pcDrives;
      const disks = (t.disks || []).filter(d => !want || want.includes(d.name));
      const dk = el.querySelector('[data-f=disks]');
      const sig = disks.map(d => d.name + d.usedPercent).join();
      if (dk.dataset.sig !== sig) {
        dk.dataset.sig = sig;
        dk.innerHTML = disks.slice(0, 4).map(d => { const free = 100 - d.usedPercent; return `<div class="pcdisk"><b>${esc(d.name)}</b><div class="bar ${free < 10 ? '' : 'ok'}"><i style="width:${d.usedPercent}%"></i></div><span>${d.freeGb >= 1000 ? (d.freeGb / 1024).toFixed(1) + ' TB' : Math.round(d.freeGb) + ' GB'} free</span></div>`; }).join('') + (disks.length > 4 ? `<div class="pcdisk"><b>+${disks.length - 4}</b><span>more drives</span></div>` : '');
      }
    },
    events: ['telemetry'],
  };

  // ================= AI =================
  W.ai = {
    build: el => {
      el.className = 'panel ai';
      el.innerHTML = `<div class="aih"><div class="orb"><i></i><i></i><b></b></div><div><h2 data-f="name">GEMINI</h2><p data-f="sub">Google Gemini</p></div><div class="stat"><i></i><span data-f="stat">READY</span></div></div>
      <canvas class="wave"></canvas>
      <div class="resp"><div class="k"><span>Last response</span><span data-f="model"></span></div><div class="heard" data-f="heard"></div><p data-f="reply">Ask me anything about your PC, or tell me what to do.</p></div>
      <div class="steps" data-f="steps"></div>
      <div class="ask"><div class="field"><span style="color:var(--mut)">${ico('ai', 20)}</span><input placeholder="Type a request…" autocomplete="off" data-f="in"><button class="sq" data-a="send">${ico('send', 18)}</button></div></div>
      <div class="aif"><div class="micind" data-f="mic">${ico('mic', 22)}<span data-f="mictxt">MIC OFF</span></div><div class="wake" data-f="wake"></div><button class="talk" data-a="talk">${ico('mic', 22)}<span>TAP TO TALK</span></button></div>`;
      const inp = el.querySelector('[data-f=in]');
      const go = () => { const v = inp.value.trim(); if (!v) return; inp.value = ''; GPC.send('ask', { text: v }); };
      el.querySelector('[data-a=send]').onclick = go;
      inp.onkeydown = e => { if (e.key === 'Enter') go(); };
      el.querySelector('[data-a=talk]').onclick = () => { if (['listening', 'speaking', 'thinking'].includes(S.assistant?.state)) GPC.send('stopSpeaking'); else GPC.send('listen'); };
      GPC.wave(el.querySelector('.wave'));
    },
    update: el => {
      const a = S.assistant || {}, v = S.voice || {};
      setT(el, '[data-f=name]', a.name || 'Gemini');
      setT(el, '[data-f=sub]', `Google Gemini · ${a.toolCount || 0} tools`);
      setT(el, '[data-f=stat]', !a.hasKey ? 'SETUP' : (a.state || 'ready').toUpperCase());
      cls(el.querySelector('.stat'), 'off', !a.hasKey);
      setT(el, '[data-f=model]', a.model || '');
      setT(el, '[data-f=heard]', a.lastHeard ? '“' + a.lastHeard + '”' : '');
      const reply = !a.hasKey ? 'Add your Gemini API key in the main app (Settings → AI) to turn me on.' : a.state === 'thinking' ? 'Thinking…' : a.state === 'listening' ? 'Listening…' : (a.lastReply || 'Ask me anything about your PC, or tell me what to do.');
      setT(el, '[data-f=reply]', reply);
      const st = el.querySelector('[data-f=steps]');
      const sig = JSON.stringify((a.steps || []).map(s => s.tool + s.status));
      if (st.dataset.sig !== sig) { st.dataset.sig = sig; st.innerHTML = (a.steps || []).slice(-6).map(s => `<span class="${esc(s.status)}">${ico(s.status === 'ok' ? 'check' : s.status === 'running' ? 'clock' : 'x', 13)}${esc(s.tool.replace(/_/g, ' '))}</span>`).join(''); }
      const mic = el.querySelector('[data-f=mic]');
      mic.className = 'micind' + (v.micState === 'recording' ? ' rec' : v.micState === 'wake-listening' ? ' on' : '');
      setT(el, '[data-f=mictxt]', { 'wake-listening': 'WAKE ON', recording: 'LISTENING', sending: 'SENDING' }[v.micState] || 'MIC OFF');
      const wk = el.querySelector('[data-f=wake]');
      const wt = v.wakeUnavailable ? `Wake word unavailable<br><b style="font-size:14px;font-weight:400">${esc(v.wakeUnavailable).slice(0, 80)}</b>` : v.wakeEnabled ? `Wake word <b>“${esc((v.wakePhrases || [])[0] || '')}”</b><br>Offline detection` : 'Wake word off<br>Tap to talk uses the PC mic';
      if (wk.dataset.t !== wt) { wk.dataset.t = wt; wk.innerHTML = wt; }
      setT(el, '.talk span', ['listening', 'speaking', 'thinking'].includes(a.state) ? 'STOP' : 'TAP TO TALK');
    },
    events: ['assistant', 'voice'],
  };

  // ================= GAME =================
  W.game = {
    build: el => {
      el.className = 'panel g';
      el.innerHTML = `<div class="ph"><span>${ico('pad', 17)}GAME</span><span class="tag" data-f="tag">○ IDLE</span></div>
      <div class="gt"><div><h3 data-f="title">Desktop</h3><p data-f="sub">No game running</p></div><div class="fpsb"><b data-f="fps">—</b><small>FPS</small></div></div>
      <div class="timer"><span class="k" style="font-size:14px">Session</span><b data-f="timer">—</b><span class="tag" data-f="gpu">GPU —</span></div>
      <div class="grecent" data-f="recent"></div>`;
    },
    update: el => {
      const g = S.game || {}, c = g.current, f = S.fps || {};
      const tag = setT(el, '[data-f=tag]', c ? '● IN GAME' : '○ IDLE'); tag.className = 'tag ' + (c ? 'red' : '');
      setT(el, '[data-f=title]', c ? c.name : 'Desktop');
      setT(el, '[data-f=sub]', c ? (g.others?.length ? `Also running: ${g.others.map(o => o.name).join(', ')}` : `${c.gameId.split(':')[0].replace(/^./, s => s.toUpperCase())} · ${c.exe}`) : `No game running · today ${uptime(g.todaySec || 0)}`);
      const fp = setT(el, '[data-f=fps]', c && f.available && f.fps != null ? Math.round(f.fps) : '—');
      if (fp) fp.title = f.available ? '' : (f.reason || '');
      setT(el, '[data-f=timer]', c ? dur((Date.now() - new Date(c.start)) / 1000) : '—');
      const fs = S.fps; const gt = setT(el, '[data-f=gpu]', c && fs && fs.available ? 'AVG ' + num(fs.avg) + ' FPS' : ''); gt.className = 'tag ' + (c ? 'ok' : ''); gt.style.display = gt.textContent ? '' : 'none';
      const r = el.querySelector('[data-f=recent]');
      const sig = (g.recent || []).map(x => x.gameId).join();
      if (r.dataset.sig !== sig) { r.dataset.sig = sig; r.innerHTML = (g.recent || []).slice(0, 4).map(x => `<span>${esc(x.name)}</span>`).join(''); }
    },
    events: ['game', 'fps', 'telemetry', 'tick'],
  };

  // ================= FPS =================
  W.fps = {
    build: el => {
      el.className = 'panel fpsw';
      el.innerHTML = `<div class="ph"><span>${ico('pulse', 17)}PERFORMANCE</span><span class="tag" data-f="src">PRESENTMON</span></div><div data-f="body" style="display:flex;flex-direction:column;gap:8px;flex:1;min-height:0"></div>`;
    },
    update: el => {
      const f = S.fps || {}, t = S.telemetry || {}, b = el.querySelector('[data-f=body]');
      if (!f.available) {
        const html = `<div class="unavail"><b>${esc(S.game?.current ? 'FPS unavailable' : 'No game running')}</b>${esc(f.reason || '')}${f.reason === 'PresentMon not installed' ? '<br>Install it from the main app → Diagnostics (Apply fix), or set its path in Settings → Games.' : ''}</div>
        <div class="fpsgrid"><div><span>GPU</span><b>${num(t.gpu?.usagePercent)}%</b></div><div><span>CPU</span><b>${num(t.cpuPercent)}%</b></div><div><span>GPU temp</span><b>${num(t.gpu?.tempC)}°</b></div><div><span>VRAM</span><b>${num(t.gpu?.vramPercent)}%</b></div></div>`;
        if (b.dataset.mode !== 'na' + f.reason) { b.dataset.mode = 'na' + f.reason; b.innerHTML = html; } else b.querySelector('.fpsgrid').outerHTML = html.slice(html.indexOf('<div class="fpsgrid"'));
        return;
      }
      if (b.dataset.mode !== 'ok') {
        b.dataset.mode = 'ok';
        b.innerHTML = `<div class="fpsbig"><b data-f="fps">—</b><span>FPS</span><span style="margin-left:auto" data-f="ft">— ms</span></div>
        <div class="fpsgrid"><div><span>Average</span><b data-f="avg">—</b></div><div><span>1% low</span><b data-f="low">—</b></div><div><span>Min</span><b data-f="min">—</b></div><div><span>Max</span><b data-f="max">—</b></div></div>
        <svg class="fpschart spark" viewBox="0 0 200 40" preserveAspectRatio="none"></svg>
        <div class="fpsgrid"><div><span>GPU</span><b data-f="g">—</b></div><div><span>CPU</span><b data-f="c">—</b></div><div><span>GPU temp</span><b data-f="gt">—</b></div><div><span>Ping</span><b data-f="p">—</b></div></div>`;
      }
      setT(b, '[data-f=fps]', num(f.fps)); setT(b, '[data-f=ft]', num(f.frameTimeMs, 1) + ' ms');
      setT(b, '[data-f=avg]', num(f.avg)); setT(b, '[data-f=low]', num(f.low1)); setT(b, '[data-f=min]', num(f.min)); setT(b, '[data-f=max]', num(f.max));
      setT(b, '[data-f=g]', num(t.gpu?.usagePercent) + '%'); setT(b, '[data-f=c]', num(t.cpuPercent) + '%'); setT(b, '[data-f=gt]', num(t.gpu?.tempC) + '°'); setT(b, '[data-f=p]', num(t.net?.pingMs) + ' ms');
      spark(b.querySelector('.fpschart'), f.history);
    },
    events: ['fps', 'telemetry'],
  };

  // ================= MEDIA =================
  W.media = {
    build: el => {
      el.className = 'panel sp';
      el.innerHTML = `<div class="ph"><span>${ico('music', 17)}<span data-f="app">MEDIA</span></span><span class="tag" data-f="tag">—</span></div>
      <div class="sprow"><div class="sart" data-f="art"></div><div class="tx"><h4 data-f="title">Nothing playing</h4><p data-f="sub">Open Spotify to see it here</p></div>
      <div class="ctl"><button class="cb" data-m="previous">${ico('prev', 17, 1)}</button><button class="cb pp" data-m="toggle"></button><button class="cb" data-m="next">${ico('next', 17, 1)}</button></div></div>
      <div class="prog"><span data-f="pos">0:00</span><div class="bar"><i data-b="pos"></i></div><span data-f="dur">0:00</span></div>`;
      el.querySelectorAll('[data-m]').forEach(b => b.onclick = () => GPC.post('/api/media/' + b.dataset.m).catch(e => GPC.toast(e.message)));
    },
    update: el => {
      const m = S.media || {};
      setT(el, '[data-f=app]', (m.app || 'Media').toUpperCase());
      const tag = setT(el, '[data-f=tag]', m.status === 'playing' ? '▶ PLAYING' : m.status === 'paused' ? '❚❚ PAUSED' : m.available ? m.status.toUpperCase() : 'IDLE');
      tag.className = 'tag ' + (m.status === 'playing' ? 'ok' : '');
      setT(el, '[data-f=title]', m.available ? m.title || '—' : 'Nothing playing');
      setT(el, '[data-f=sub]', m.available ? [m.artist, m.playlist || m.album].filter(Boolean).join(' · ') : 'Open Spotify to see it here');
      const art = el.querySelector('[data-f=art]');
      const url = m.artDataUrl || '';
      if (art.dataset.u !== url.slice(-60)) { art.dataset.u = url.slice(-60); art.style.backgroundImage = url ? `url("${url}")` : ''; art.innerHTML = url ? '' : `<div style="display:grid;place-items:center;height:100%;color:var(--mut2)">${ico('music', 30)}</div>`; }
      const pp = el.querySelector('[data-m=toggle]'); const pi = m.status === 'playing' ? 'pause' : 'play';
      if (pp.dataset.i !== pi) { pp.dataset.i = pi; pp.innerHTML = ico(pi, 19, 1); }
      setT(el, '[data-f=pos]', dur(m.positionSec || 0)); setT(el, '[data-f=dur]', dur(m.durationSec || 0));
      setW(el, '[data-b=pos]', m.durationSec ? 100 * m.positionSec / m.durationSec : 0);
    },
    events: ['media'],
  };

  // ================= NOTIFICATIONS =================
  W.notifications = {
    build: el => {
      el.className = 'panel nw-wrap';
      el.innerHTML = `<div class="nw"><div class="dcb">${ico('bell', 26)}<em data-f="count">0</em></div><div class="tx"><b data-f="title">Notifications</b><span data-f="msg">Nothing new</span></div><span class="tag" data-f="tag">0 NEW</span></div><div class="nlist" data-f="list"></div>`;
      el.onclick = () => GPC.expand('notification', { pick: 0 }, { hold: 'time' });
      el.style.cursor = 'pointer';
    },
    update: el => {
      const n = S.notifications || { items: [] }, items = n.items || [], u = n.unread || 0, last = items[0];
      const c = setT(el, '[data-f=count]', u); c.style.display = u ? '' : 'none';
      const tag = setT(el, '[data-f=tag]', u + ' NEW'); tag.className = 'tag ' + (u ? 'red' : '');
      setT(el, '[data-f=title]', last ? last.app : 'Notifications');
      setT(el, '[data-f=msg]', n.unavailable ? 'Unavailable: ' + n.unavailable : last ? (last.title + (last.body ? ': ' + last.body.split('\n')[0] : '')) : 'Nothing new');
      const l = el.querySelector('[data-f=list]');
      const sig = items.slice(1, 6).map(x => x.id).join();
      if (l.dataset.sig !== sig) { l.dataset.sig = sig; l.innerHTML = items.slice(1, 6).map(x => `<div><b>${esc(x.app)}</b><span>${esc(x.title)}${x.body ? ' · ' + esc(x.body.split('\n')[0]) : ''}</span></div>`).join(''); }
    },
    events: ['notifications'],
  };

  // ================= NETWORK =================
  W.network = {
    build: el => {
      el.className = 'panel netcol';
      const row = `<span class="dot" data-f="dot"></span>
        <div class="nv"><span>${ico('dl', 12)}Down</span><b data-f="dn">—<small>Mbps</small></b></div>
        <div class="nv"><span>Up</span><b data-f="up">—<small>Mbps</small></b></div>
        <div class="nv"><span>Ping</span><b data-f="ping">—<small>ms</small></b></div>
        <div class="nv"><span>Loss</span><b data-f="loss">—<small>%</small></b></div>
        <div class="nv" style="margin-left:auto;text-align:right"><span data-f="type">—</span><b data-f="stab" style="font-size:20px;display:block;max-width:150px;overflow:hidden;text-overflow:ellipsis;white-space:nowrap">—</b></div>`;
      // second line: which connection the PC is using (Wi-Fi name + signal, or the phone's mobile data)
      el.innerHTML = `<div class="ph"><span>${ico('wifi', 17)}NETWORK</span><span class="tag" data-f="tag">—</span></div><div class="netw">${row}</div><div class="netvia" data-f="via"></div><svg class="netchart spark" viewBox="0 0 200 40" preserveAspectRatio="none"></svg>`;
    },
    update: el => {
      const n = S.telemetry?.net; if (!n) return;
      const d = el.querySelector('[data-f=dot]'); d.className = 'dot ' + (!n.internet ? 'bad' : n.stability === 'unstable' ? 'bad' : n.stability === 'fair' ? 'fair' : '');
      el.querySelector('[data-f=dn]').firstChild.textContent = mbps(n.downMbps);
      el.querySelector('[data-f=up]').firstChild.textContent = mbps(n.upMbps);
      el.querySelector('[data-f=ping]').firstChild.textContent = num(n.pingMs);
      el.querySelector('[data-f=loss]').firstChild.textContent = num(n.packetLossPercent, 0);
      setT(el, '[data-f=type]', n.phoneTether ? 'PHONE DATA' : n.ssid ? 'WI-FI ' + (n.signalPercent != null ? n.signalPercent + '%' : '') : (n.via || n.type || '—'));
      setT(el, '[data-f=stab]', !n.internet ? 'offline' : n.phoneTether ? (S.phone?.carrier || 'Phone') : (n.ssid || n.stability));
      const ph = S.phone, via = el.querySelector('[data-f=via]');
      const wifi = n.ssid ? `${ico('wifi', 13)}<b>${esc(n.ssid)}</b>${n.signalPercent != null ? `<span>${n.signalPercent}% signal</span>` : ''}` : '';
      const phone = n.phoneTether ? `<em class="viaphone">${ico('phone', 13)}Using phone data${ph && ph.carrier ? ' · ' + esc(ph.carrier) + (ph.networkType ? ' ' + esc(ph.networkType) : '') : ''}</em>`
        : ph && ph.connected && ph.mode === 'backup' ? `<span class="viabk">${ico('phone', 13)}Phone backup ready</span>` : '';
      const h = wifi + phone; if (via._h !== h) { via._h = h; via.innerHTML = h; }
      const tag = setT(el, '[data-f=tag]', n.internet ? 'ONLINE' : n.connected ? 'NO INTERNET' : 'OFFLINE'); tag.className = 'tag ' + (n.internet ? 'ok' : 'red');
      spark(el.querySelector('.netchart'), hist.map(h => h.net?.downMbps));
    },
    events: ['telemetry', 'phone'],
  };

  // ================= WEATHER =================
  W.weather = {
    build: el => { el.className = 'panel'; el.innerHTML = `<div class="wxw" data-f="b"></div>`; el.onclick = () => GPC.expand('weather', null, { hold: 'time' }); el.style.cursor = 'pointer'; },
    update: el => {
      const w = S.weather, b = el.querySelector('[data-f=b]');
      if (!w || w.error) { b.innerHTML = `<div class="unavail"><b>Weather</b>${esc(w?.error || 'Loading…')}</div>`; return; }
      b.innerHTML = `<div class="wi">${ico(w.icon, 80)}</div><div><div class="t">${Math.round(w.temp)}<sup>${esc(w.unit)}</sup></div></div><div class="d">${esc(w.text)}<small>Feels ${Math.round(w.feels)}° · H ${Math.round(w.hi)}° / L ${Math.round(w.lo)}°</small><small>${esc(w.location)}</small></div>`;
    },
    events: ['weather'],
  };

  // ================= SYSTEM =================
  W.system = {
    build: el => { el.className = 'panel sys'; el.innerHTML = `<div class="ph"><span>${ico('shield', 17)}SYSTEM</span><span class="tag" data-f="h">—</span></div><div data-f="b" class="sys"></div>`; },
    update: el => {
      const t = S.telemetry; if (!t) return;
      const warns = [];
      (t.disks || []).forEach(d => { const f = 100 - d.usedPercent; if (f < 5 || d.freeGb < 15) warns.push(['crit', `${d.name} almost full (${Math.round(d.freeGb)} GB free)`]); else if (f < 12) warns.push(['', `${d.name} low on space`]); });
      if (t.gpu?.tempC >= 83) warns.push(['crit', `GPU hot: ${Math.round(t.gpu.tempC)}°C`]);
      if (t.ramPercent >= 90) warns.push(['', `RAM ${Math.round(t.ramPercent)}% used`]);
      if (t.net && !t.net.internet) warns.push(['crit', 'No internet']);
      const dg = S.diagnostics;
      const h = setT(el, '[data-f=h]', warns.some(w => w[0] === 'crit') ? 'ATTENTION' : warns.length ? 'CHECK' : 'HEALTHY'); h.className = 'tag ' + (warns.some(w => w[0] === 'crit') ? 'red' : warns.length ? 'warn' : 'ok');
      el.querySelector('[data-f=b]').innerHTML = `<div class="sysrow">Activity <b>${esc(t.foregroundApp || '—')}</b></div><div class="sysrow">Mode <b>${esc(t.mode)}</b></div><div class="sysrow">Recording <b>${t.recording?.length ? esc(t.recording.join(', ')) + ' running' : 'none detected'}</b></div><div class="sysrow">Uptime <b>${uptime(t.uptimeSec)}</b></div>${dg ? `<div class="sysrow">Last diagnosis <b>${esc(dg.overall)} · ${GPC.ago(dg.started)} ago</b></div>` : ''}` + warns.slice(0, 3).map(w => `<div class="warnline ${w[0]}">${ico('alert', 16)}${esc(w[1])}</div>`).join('');
    },
    events: ['telemetry', 'diagnostics'],
  };

  // ================= STORAGE =================
  W.storage = {
    build: el => { el.className = 'panel'; el.innerHTML = `<div class="ph"><span>${ico('disk', 17)}STORAGE</span></div><div class="pcdisks" data-f="b" style="margin:0;padding:0;gap:12px"></div>`; },
    update: el => {
      const t = S.telemetry; if (!t) return;
      el.querySelector('[data-f=b]').innerHTML = (t.disks || []).map(d => `<div class="pcdisk"><b>${esc(d.name)}</b><div class="bar ${100 - d.usedPercent < 10 ? '' : 'ok'}"><i style="width:${d.usedPercent}%"></i></div><span>${Math.round(d.freeGb)} / ${Math.round(d.totalGb)} GB free</span></div>`).join('');
    },
    events: ['telemetry'],
  };

  // ================= QUICK CONTROLS =================
  // ================= QUICK BUTTONS =================
  // Which buttons show is set in the PC app (Themes & motion → Quick buttons); every one can be turned off.
  const QB = GPC.quickButtons = {
    talk: { name: 'Talk to Gemini', icon: 'mic', run: () => GPC.send(['listening', 'speaking', 'thinking'].includes(S.assistant?.state) ? 'stopSpeaking' : 'listen'), on: () => ['listening', 'speaking', 'thinking'].includes(S.assistant?.state), label: () => ['listening', 'speaking', 'thinking'].includes(S.assistant?.state) ? 'Stop' : 'Talk' },
    micmute: { name: 'Mute PC mic', icon: 'mic', iconOn: 'micoff', run: async () => { S.mic = await GPC.post('/api/mic', {}); }, on: () => S.mic?.muted, label: () => S.mic?.muted ? 'Mic muted' : 'Mic on', warn: true },
    gamemode: { name: 'Game mode', icon: 'pad', run: () => gameModeAsk(), on: () => S.gamemode?.on, label: () => S.gamemode?.on ? 'Game mode on' : 'Game mode' },
    playpause: { name: 'Play / pause', icon: 'play', run: () => GPC.post('/api/media/toggle'), on: () => S.media?.status === 'playing', label: () => S.media?.status === 'playing' ? 'Pause' : 'Play', iconOn: 'pause' },
    next: { name: 'Next track', icon: 'next', run: () => GPC.post('/api/media/next'), label: () => 'Next' },
    voldown: { name: 'Volume down', icon: 'vol', run: () => GPC.post('/api/volume', { percent: Math.max(0, (S.media?.systemVolume ?? 50) - 10) }), label: () => 'Vol −' + (S.media?.systemVolume != null ? ' ' + S.media.systemVolume + '%' : '') },
    volup: { name: 'Volume up', icon: 'vol', run: () => GPC.post('/api/volume', { percent: Math.min(100, (S.media?.systemVolume ?? 50) + 10) }), label: () => 'Vol +' },
    mute: { name: 'Mute speakers', icon: 'mute', run: () => GPC.post('/api/volume', { mute: !S.media?.systemMuted }), on: () => S.media?.systemMuted, label: () => S.media?.systemMuted ? 'Sound off' : 'Sound on', warn: true },
    quiet: { name: 'Quiet notifications', icon: 'moon', run: () => GPC.post('/api/quiet', {}), on: () => S.config?.notifications?.quiet, label: () => S.config?.notifications?.quiet ? 'Quiet on' : 'Quiet' },
    screenshot: { name: 'Screenshot', icon: 'cam', run: async () => { const r = await GPC.tool('take_screenshot'); GPC.toast('Screenshot saved' + (r?.result?.saved ? ': ' + r.result.saved.split(/[\\/]/).pop() : '')); }, label: () => 'Screenshot' },
    lock: { name: 'Lock PC', icon: 'lock', run: () => GPC.tool('lock_pc'), label: () => 'Lock PC' },
    diag: { name: 'Diagnose', icon: 'stetho', run: () => GPC.runDiagnose(), label: () => 'Diagnose' },
    explorer: { name: 'File Explorer', icon: 'expl', run: () => GPC.tool('open_file_explorer'), label: () => 'Explorer' },
  };
  GPC.defaultQuickButtons = ['talk', 'micmute', 'gamemode', 'playpause', 'voldown', 'volup', 'quiet', 'screenshot', 'lock'];
  async function gameModeAsk() {
    if (S.gamemode?.on) { S.gamemode = await GPC.post('/api/gamemode', { mute: false }); return; }
    try { S.gamemode = await GPC.api('/api/gamemode'); } catch { }
    const apps = S.gamemode?.running || [];
    const box = document.createElement('div'); box.className = 'gmask';
    box.innerHTML = `<div class="gmcard"><h3>${ico('pad', 22)}Turn on game mode?</h3>
      ${apps.length ? `<p>Close these apps (they get to save first, like pressing their X):</p><div class="gmapps">${apps.map(a => `<label><input type="checkbox" checked value="${esc(a)}">${esc(a)}</label>`).join('')}</div>` : '<p>No background apps to close right now.</p>'}
      <p class="m">Also: High performance power plan and quiet notifications. Both go back when game mode turns off.</p>
      <div class="row"><button data-x="no">Cancel</button><button data-x="yes" class="pri">Turn on</button></div></div>`;
    document.body.appendChild(box);
    box.onclick = async e => {
      const x = e.target.closest('[data-x]')?.dataset.x; if (!x && e.target !== box) return;
      const keep = [...box.querySelectorAll('.gmapps input:checked')].map(i => i.value);
      box.remove();
      if (x === 'yes') { const r = await GPC.post('/api/gamemode', { mute: true, apps: keep }); S.gamemode = r; GPC.toast(r.lastClosed?.length ? 'Game mode on · closed ' + r.lastClosed.join(', ') : 'Game mode on'); }
    };
  }
  W.controls = {
    build: el => {
      el.className = 'panel qcp';
      const ids = (GPC.D().quickButtons || GPC.defaultQuickButtons).filter(k => QB[k]);
      el.innerHTML = `<div class="qc" style="--n:${ids.length}">${ids.map(k => `<button data-q="${k}">${ico(QB[k].icon, 26)}<span></span></button>`).join('')}</div>`;
      el.querySelectorAll('[data-q]').forEach(b => b.onclick = async () => {
        const q = QB[b.dataset.q]; b.classList.add('busy');
        try { await q.run(); } catch (e) { GPC.toast(e.message); } finally { b.classList.remove('busy'); W.controls.update(el); }
      });
      if (!S.mic) GPC.api('/api/mic').then(m => { S.mic = m; W.controls.update(el); }).catch(() => { });
      if (!S.gamemode) GPC.api('/api/gamemode').then(m => { S.gamemode = m; W.controls.update(el); }).catch(() => { });
    },
    update: el => el.querySelectorAll('[data-q]').forEach(b => {
      const q = QB[b.dataset.q], on = !!q.on?.();
      b.classList.toggle('on', on); b.classList.toggle('warn', on && !!q.warn);
      const t = q.label(); const sp = b.querySelector('span'); if (sp.textContent !== t) sp.textContent = t;
      if (q.iconOn) { const ic = on ? q.iconOn : q.icon; if (b._ic !== ic) { b._ic = ic; b.querySelector('svg').outerHTML = ico(ic, 26); } }
    }),
    events: ['assistant', 'media', 'mic', 'gamemode', 'config'],
  };

  // ================= TEMPERATURES =================
  W.temps = {
    build: el => {
      el.className = 'panel tmpw';
      el.innerHTML = `<div class="ph"><span>${ico('temp', 17)}TEMPERATURES</span><span class="m" data-f="note"></span></div>
        <div class="tmb"><div class="tmrow"><div class="tml"><span>CPU</span><b data-f="c">—</b></div><svg class="spark" data-f="cs" viewBox="0 0 200 40" preserveAspectRatio="none"></svg></div>
        <div class="tmrow"><div class="tml"><span>GPU</span><b data-f="g">—</b></div><svg class="spark" data-f="gs" viewBox="0 0 200 40" preserveAspectRatio="none"></svg></div></div>`;
    },
    update: el => {
      const t = S.telemetry; if (!t) return;
      const deg = v => v == null ? '—' : Math.round(v) + '°C';
      const c = setT(el, '[data-f=c]', deg(t.cpuTempC)); cls(c, 'hot', t.cpuTempC >= 85);
      const g = setT(el, '[data-f=g]', deg(t.gpu?.tempC)); cls(g, 'hot', t.gpu?.tempC >= 83);
      setT(el, '[data-f=note]', t.cpuTempC == null ? 'CPU temp unavailable' : 'last ' + Math.round(GPC.hist.length * (t.intervalSec || 1)) + ' s');
      spark(el.querySelector('[data-f=cs]'), GPC.hist.map(h => h.cpuTempC), 100);
      spark(el.querySelector('[data-f=gs]'), GPC.hist.map(h => h.gpu?.tempC), 100);
    },
    events: ['telemetry'],
  };

  // ================= PC PULSE (animated) =================
  // Flowing red and white ribbons driven by the real numbers: CPU sets the red ribbon's height, GPU the white
  // one, network traffic the speed and the sparks. When the PC is idle it calms down; nothing is made up.
  W.pulse = {
    build: el => {
      el.className = 'panel pulsew';
      el.innerHTML = `<canvas></canvas><div class="pl-legend"><span class="r"><i></i>CPU</span><span class="w"><i></i>GPU</span><span class="ram"><i></i>RAM</span><span class="vr"><i></i>VRAM</span><span><i class="n"></i>Sparks = internet <b data-f="n">—</b></span></div><div class="pl-title">${ico('pulse', 15)}PC PULSE</div>`;
      const cv = el.querySelector('canvas'), cx = cv.getContext('2d');
      const st = { cpu: 0, gpu: 0, ram: 0, vram: 0, net: 0, t: 0, sparks: [] };
      el._pl = st;
      const draw = () => {
        if (!el.isConnected) return;
        requestAnimationFrame(draw);
        if (document.hidden || el.offsetParent === null) return;
        const dpr = Math.min(2, devicePixelRatio || 1), w = el.clientWidth, h = el.clientHeight;
        if (cv.width !== Math.round(w * dpr) || cv.height !== Math.round(h * dpr)) { cv.width = Math.round(w * dpr); cv.height = Math.round(h * dpr); }
        cx.setTransform(dpr, 0, 0, dpr, 0, 0); cx.clearRect(0, 0, w, h);
        const t = S.telemetry, reduce = GPC.D?.().reducedMotion;
        // ease toward the live values so changes glide instead of jumping
        const k = 0.04;
        st.cpu += ((t?.cpuPercent ?? 0) / 100 - st.cpu) * k;
        st.gpu += ((t?.gpu?.usagePercent ?? 0) / 100 - st.gpu) * k;
        st.ram += ((t?.ramPercent ?? 0) / 100 - st.ram) * k;
        st.vram += ((t?.gpu?.vramPercent ?? 0) / 100 - st.vram) * k;
        const mb = (t?.net?.downMbps ?? 0) + (t?.net?.upMbps ?? 0);
        st.net += (Math.min(1, Math.log10(1 + mb) / 2.5) - st.net) * k;
        st.t += reduce ? 0 : 0.012 + st.net * 0.05 + st.cpu * 0.02;
        const mid = h * 0.56;
        // faint grid
        cx.strokeStyle = 'rgba(255,255,255,.045)'; cx.lineWidth = 1;
        for (let x = 0; x < w; x += 28) { cx.beginPath(); cx.moveTo(x + .5, 0); cx.lineTo(x + .5, h); cx.stroke(); }
        for (let y = 0; y < h; y += 28) { cx.beginPath(); cx.moveTo(0, y + .5); cx.lineTo(w, y + .5); cx.stroke(); }
        const ribbon = (amp, freq, phase, color, glow, lines) => {
          for (let l = 0; l < lines; l++) {
            cx.beginPath();
            for (let x = 0; x <= w; x += 4) {
              const p = x / w;
              const env = Math.sin(p * Math.PI);
              const y = mid + env * (Math.sin(p * freq * 6.28 + st.t * 2 + phase + l * 0.18) * amp + Math.sin(p * freq * 2.1 * 6.28 - st.t * 1.3 + l * 0.3) * amp * 0.35);
              x ? cx.lineTo(x, y) : cx.moveTo(x, y);
            }
            cx.strokeStyle = color.replace('A', (0.9 - l / lines * 0.75).toFixed(2));
            cx.lineWidth = l ? 1 : 2.2; cx.shadowColor = glow; cx.shadowBlur = l ? 0 : 14;
            cx.stroke();
          }
          cx.shadowBlur = 0;
        };
        ribbon(6 + st.vram * h * 0.26, 0.8, 3.1, 'rgba(140,140,150,A)', 'rgba(160,160,170,.4)', 3);
        ribbon(6 + st.ram * h * 0.28, 1.7, 4.4, 'rgba(255,150,160,A)', 'rgba(255,120,130,.5)', 3);
        ribbon(8 + st.gpu * h * 0.32, 1.4, 1.7, 'rgba(235,235,240,A)', 'rgba(255,255,255,.6)', 6);
        ribbon(8 + st.cpu * h * 0.36, 1.1, 0, 'rgba(255,48,64,A)', 'rgba(255,40,60,.9)', 8);
        // sparks ride the red ribbon, more of them when the network is busy
        if (!reduce && Math.random() < 0.08 + st.net * 0.6) st.sparks.push({ x: 0, v: 1.2 + Math.random() * 2.5 + st.net * 4, o: Math.random() * 6.28, life: 1 });
        st.sparks = st.sparks.filter(s => s.x < w && s.life > 0);
        for (const s of st.sparks) {
          s.x += s.v; s.life -= 0.004;
          const p = s.x / w, env = Math.sin(p * Math.PI);
          const y = mid + env * Math.sin(p * 1.1 * 6.28 + st.t * 2) * (8 + st.cpu * h * 0.36) + Math.sin(s.o + st.t * 3) * 6;
          const g = cx.createRadialGradient(s.x, y, 0, s.x, y, 7);
          g.addColorStop(0, 'rgba(255,255,255,.95)'); g.addColorStop(0.4, 'rgba(255,60,75,.7)'); g.addColorStop(1, 'rgba(255,40,60,0)');
          cx.fillStyle = g; cx.beginPath(); cx.arc(s.x, y, 7, 0, 6.28); cx.fill();
        }
        // labels that ride on each ribbon, so it reads at a glance
        const tag = (amp, freq, phase, text, fill, dy, at = 0.8) => {
          const x = w * at, p = at, env = Math.sin(p * Math.PI);
          const y = mid + env * (Math.sin(p * freq * 6.28 + st.t * 2 + phase) * amp + Math.sin(p * freq * 2.1 * 6.28 - st.t * 1.3) * amp * 0.35) + dy;
          cx.font = '600 15px Bahnschrift, Segoe UI, sans-serif'; const tw = cx.measureText(text).width;
          cx.fillStyle = 'rgba(8,8,10,.78)'; cx.beginPath(); cx.roundRect(x - 6, y - 13, tw + 12, 22, 6); cx.fill();
          cx.fillStyle = fill; cx.fillText(text, x, y + 3);
        };
        const t2 = S.telemetry;
        tag(8 + st.cpu * h * 0.36, 1.1, 0, 'CPU ' + num(t2?.cpuPercent) + '%', '#ff4a5a', -22);
        tag(8 + st.gpu * h * 0.32, 1.4, 1.7, 'GPU ' + num(t2?.gpu?.usagePercent) + '%', '#eeeef2', 24);
        tag(6 + st.ram * h * 0.28, 1.7, 4.4, 'RAM ' + num(t2?.ramPercent) + '%', '#ff98a2', -20, 0.12);
        tag(6 + st.vram * h * 0.26, 0.8, 3.1, 'VRAM ' + num(t2?.gpu?.vramPercent) + '%', '#a8a8b2', 22, 0.12);
        // scan line
        if (!reduce) {
          const sx = (st.t * 60) % (w + 120) - 60;
          const sg = cx.createLinearGradient(sx - 60, 0, sx + 6, 0);
          sg.addColorStop(0, 'rgba(255,40,60,0)'); sg.addColorStop(1, 'rgba(255,40,60,.16)');
          cx.fillStyle = sg; cx.fillRect(sx - 60, 0, 66, h);
        }
      };
      requestAnimationFrame(draw);
    },
    update: el => {
      const t = S.telemetry; if (!t) return;
      setT(el, '[data-f=n]', mbps((t.net?.downMbps ?? 0) + (t.net?.upMbps ?? 0)) + ' Mbps');
    },
    events: ['telemetry'],
  };

  // ================= UPTIME =================
  // PC uptime in big text, plus how long the apps with open windows have been running (asked from the PC
  // every 30 s; the minutes tick on the phone in between).
  const prettyName = n => ({ chrome: 'Chrome', msedge: 'Edge', firefox: 'Firefox', Discord: 'Discord', Spotify: 'Spotify', steam: 'Steam', Code: 'VS Code', lghub: 'G HUB', explorer: 'Explorer', SystemSettings: 'Settings', WindowsTerminal: 'Terminal', obs64: 'OBS' })[n] || n.charAt(0).toUpperCase() + n.slice(1);
  const hm = sec => { if (sec == null || sec < 0) return '—'; const d = Math.floor(sec / 86400), h = Math.floor(sec % 86400 / 3600), m = Math.floor(sec % 3600 / 60); return d ? `${d}d ${h}h` : h ? `${h}h ${m}m` : `${m}m`; };
  W.uptime = {
    build: el => {
      el.className = 'panel upw';
      el.innerHTML = `<div class="up-main"><span>${ico('clock', 16)}PC UPTIME</span><b data-f="pc">—</b><em data-f="since"></em></div><div class="up-apps" data-f="apps"></div>`;
      const load = () => { if (!el.isConnected) return clearInterval(el._iv); GPC.api('/api/apps/windows').then(a => { el._apps = a.filter(x => x.startedAt && x.memoryMb > 20).sort((x, y) => new Date(x.startedAt) - new Date(y.startedAt)).slice(0, 6); W.uptime.update(el); }).catch(() => { }); };
      load(); el._iv = setInterval(load, 30000);
    },
    update: el => {
      const t = S.telemetry; if (!t) return;
      const base = t._at || Date.now(); // uptime grows between samples
      setT(el, '[data-f=pc]', hm(t.uptimeSec));
      const boot = new Date(Date.now() - t.uptimeSec * 1000);
      setT(el, '[data-f=since]', 'since ' + boot.toLocaleString([], { weekday: 'short', hour: 'numeric', minute: '2-digit' }));
      const a = el._apps || [];
      const html = a.map(x => `<div><span>${esc(prettyName(x.name))}</span><b>${hm((Date.now() - new Date(x.startedAt)) / 1000)}</b></div>`).join('') || '<div class="m">No app windows open</div>';
      const box = el.querySelector('[data-f=apps]'); if (box._h !== html) { box._h = html; box.innerHTML = html; }
    },
    events: ['telemetry'],
  };

  // ================= CLOCK =================
  W.clock = {
    build: el => { el.className = 'panel'; el.style.containerType = 'size'; GPC.buildClock(el); },
    update: () => {}, events: [],
  };
})();
