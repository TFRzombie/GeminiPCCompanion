/* Expanded information panels (one reusable system) + clock + waveform. */
(function () {
  'use strict';
  const { ico, esc, num, dur, uptime, mbps } = GPC;
  const S = GPC.state;
  const P = (GPC.panels = {});
  const head = (icon, title, extra = '') => `<div class="xh">${ico(icon, 20)}${title}<span class="sp2"></span>${extra}<button class="xclose" data-x>${ico('x', 18)}</button></div>`;

  P.weather = {
    title: 'Weather',
    render: () => {
      const w = S.weather;
      if (!w || w.error) return head('cloud', 'WEATHER') + `<div class="unavail"><b>Weather unavailable</b>${esc(w?.error || 'Not loaded yet')}</div>`;
      const hours = (w.hours || []).slice(0, 8).map((h, i) => `<div class="hr">${i ? new Date(h.time).toLocaleTimeString([], { hour: 'numeric' }) : 'Now'}${ico(h.icon, 30)}<b>${Math.round(h.temp)}°</b>${h.precip != null ? `<em>${h.precip}%</em>` : ''}</div>`).join('');
      const days = (w.days || []).slice(0, 6).map((d, i) => `<div class="day">${ico(d.icon, 26)}<div>${i ? new Date(d.date + 'T12:00').toLocaleDateString([], { weekday: 'short' }) : 'Today'}<br><b>${Math.round(d.hi)}°</b> / ${Math.round(d.lo)}°</div></div>`).join('');
      return head('cloud', 'WEATHER · ' + esc(w.location), `<span class="tag">${esc(w.source)} · ${GPC.ago(w.fetchedAt)} ago</span>`) +
        `<div class="xbody xwx"><div class="card xwnow"><div style="color:#dfe6ee">${ico(w.icon, 150)}</div><div><div class="big">${Math.round(w.temp)}<sup>${esc(w.unit)}</sup></div><div class="cd">${esc(w.text)}<small>Feels like ${Math.round(w.feels)}° · H ${Math.round(w.hi)}° / L ${Math.round(w.lo)}°</small></div></div></div>
        <div style="display:grid;grid-template-rows:1fr auto auto;gap:10px;min-height:0"><div class="hrs">${hours}</div>
        <div class="fpsgrid" style="grid-template-columns:repeat(5,1fr)"><div><span>Humidity</span><b>${Math.round(w.humidity)}%</b></div><div><span>Wind</span><b>${Math.round(w.wind)} <small style="font-size:16px">${esc(w.windUnit)} ${esc(w.windDir)}</small></b></div><div><span>Gusts</span><b>${Math.round(w.gusts)}</b></div><div><span>Precip</span><b>${w.precipChance ?? '—'}%</b></div><div><span>Clouds</span><b>${Math.round(w.cloud)}%</b></div></div>
        <div class="days">${days}</div></div></div>`;
    },
  };

  P.notification = {
    title: 'Notification',
    render: d => {
      const items = S.notifications?.items || [];
      const n = d && d.id != null ? items.find(x => x.id === d.id) || d : items[(d && d.pick) || 0];
      if (!n) return head('bell', 'NOTIFICATIONS') + `<div class="unavail"><b>No notifications</b>${esc(S.notifications?.unavailable || 'Nothing has arrived since the companion started.')}</div>`;
      if (n.unread) GPC.post('/api/notifications/read?id=' + n.id).catch(() => {});
      const img = n.images && n.images[0] ? `<img src="${esc(n.images[0])}" alt="" onerror="this.remove()">` : '';
      return head('bell', 'NOTIFICATION', `<span class="tag ${n.priority === 'high' ? 'red' : ''}">${n.priority === 'high' ? 'IMPORTANT' : (S.notifications?.unread || 0) + ' UNREAD'}</span>`) +
        `<div class="xbody xnote"><div style="min-width:0"><div class="app"><div class="dcb" style="font-size:26px;font-weight:700">${esc((n.app || '?')[0])}</div>${esc(n.app)}<span class="tm">· ${new Date(n.time).toLocaleTimeString([], { hour: 'numeric', minute: '2-digit' })} (${GPC.ago(n.time)} ago)</span></div>
        <h2>${esc(n.title)}</h2><p>${n.hidden ? '<span class="na">Message hidden by privacy setting</span>' : esc(n.body)}</p></div>${img}</div>`;
    },
  };

  P.media = {
    title: 'Now playing',
    render: () => {
      const m = S.media || {};
      if (!m.available) return head('music', 'NOW PLAYING') + `<div class="unavail"><b>Nothing playing</b>Start Spotify (or any media app) and it will appear here.</div>`;
      return head('music', 'NOW PLAYING · ' + esc(m.app), `<span class="tag ${m.status === 'playing' ? 'ok' : ''}">${esc(m.status.toUpperCase())}</span>`) +
        `<div class="xbody xmed"><div class="art" style="${m.artDataUrl ? `background-image:url('${m.artDataUrl}')` : ''}"></div><div style="display:flex;flex-direction:column;justify-content:center;min-width:0">
        <h2 data-live="title">${esc(m.title)}</h2><p>${esc(m.artist)}${m.album ? ' · ' + esc(m.album) : ''}</p>${m.playlist ? `<p style="font-size:20px">Playlist: ${esc(m.playlist)}</p>` : ''}
        <div class="prog" style="font-size:19px;margin-top:22px"><span data-live="pos">${dur(m.positionSec)}</span><div class="bar"><i data-live="bar" style="width:${m.durationSec ? 100 * m.positionSec / m.durationSec : 0}%"></i></div><span>${dur(m.durationSec)}</span></div>
        <div class="mctl"><button class="cb" data-m="previous">${ico('prev', 26, 1)}</button><button class="cb pp" data-m="toggle">${ico(m.status === 'playing' ? 'pause' : 'play', 32, 1)}</button><button class="cb" data-m="next">${ico('next', 26, 1)}</button>
        <span style="margin-left:20px;color:var(--mut);font-size:20px;display:flex;align-items:center;gap:8px">${ico('vol', 24)}${m.systemVolume ?? '—'}%${m.appVolume != null ? ` · ${esc(m.app)} ${m.appVolume}%` : ''}</span></div></div></div>`;
    },
    live: (el) => { const m = S.media || {}; GPC.setT(el, '[data-live=pos]', dur(m.positionSec)); const b = el.querySelector('[data-live=bar]'); if (b) b.style.width = (m.durationSec ? 100 * m.positionSec / m.durationSec : 0) + '%'; },
    events: ['media'],
  };

  const card = (k, v, u, n, sk) => `<div class="card"><span class="k">${k}</span><b class="v">${v}<small>${u}</small></b>${sk ? `<svg class="spark" data-sk="${sk}" viewBox="0 0 200 40" preserveAspectRatio="none"></svg>` : ''}<div class="n">${n}</div></div>`;
  P.pc = {
    title: 'PC health',
    render: () => {
      const t = S.telemetry || {}, g = t.gpu || {};
      const disks = (t.disks || []).map(d => `${esc(d.name)} ${Math.round(d.freeGb)} GB free`).join(' · ');
      return head('cpu', 'PC HEALTH · ' + esc(t.machine || ''), `<span class="tag">${esc((t.mode || '').toUpperCase())}</span>`) + `<div class="xbody xpc">` +
        card('CPU usage', num(t.cpuPercent), '%', esc(t.cpuName || ''), 'cpu') + card('CPU temp', num(t.cpuTempC), '°C', t.cpuTempC == null ? 'Needs admin sensor access' : esc(t.cpuTempSource)) + card('CPU clock', num(t.cpuClockGhz, 2), 'GHz', 'Live effective clock', 'clk') +
        card('GPU usage', num(g.usagePercent), '%', esc(g.name || ''), 'gpu') + card('GPU temp', num(g.tempC), '°C', `Fan ${num(g.fanPercent)}% · ${num(g.powerW)} W`, 'gt') + card('GPU clock', num(g.clockMhz), 'MHz', `Memory ${num(g.memClockMhz)} MHz`) +
        card('VRAM', num(g.vramPercent), '%', `${num((g.vramUsedMb || 0) / 1024, 1)} / ${num((g.vramTotalMb || 0) / 1024, 0)} GB`, 'vram') + card('RAM', num(t.ramPercent), '%', `${num(t.ramUsedGb, 1)} / ${num(t.ramTotalGb, 0)} GB · ${num(t.ramAvailableGb, 1)} free`, 'ram') +
        card('Storage', (t.disks || []).length, ' drives', disks) + card('Download', mbps(t.net?.downMbps), 'Mbps', esc(t.net?.adapter || ''), 'dn') + card('Ping', num(t.net?.pingMs), 'ms', `Jitter ${num(t.net?.jitterMs, 1)} · loss ${num(t.net?.packetLossPercent, 1)}%`, 'ping') + card('Uptime', uptime(t.uptimeSec || 0), '', 'Since last restart') + `</div>`;
    },
    live: el => {
      const h = GPC.hist; if (!h.length) return;
      const m = { cpu: x => x.cpuPercent, clk: x => x.cpuClockGhz, gpu: x => x.gpu?.usagePercent, gt: x => x.gpu?.tempC, vram: x => x.gpu?.vramPercent, ram: x => x.ramPercent, dn: x => x.net?.downMbps, ping: x => x.net?.pingMs };
      el.querySelectorAll('[data-sk]').forEach(s => GPC.spark(s, h.map(m[s.dataset.sk]), ['cpu', 'gpu', 'vram', 'ram'].includes(s.dataset.sk) ? 100 : 0));
    },
    events: ['telemetry'], rerender: true,
  };

  P.fps = {
    title: 'Performance',
    render: () => {
      const f = S.fps || {}, t = S.telemetry || {}, g = S.game?.current;
      if (!f.available) return head('pulse', 'PERFORMANCE') + `<div class="xbody" style="grid-template-columns:1fr 1fr 1fr 1fr">${card('FPS', '—', '', esc(f.reason || 'Unavailable'))}${card('GPU', num(t.gpu?.usagePercent), '%', '')}${card('CPU', num(t.cpuPercent), '%', '')}${card('VRAM', num(t.gpu?.vramPercent), '%', '')}</div>`;
      return head('pulse', 'PERFORMANCE' + (g ? ' · ' + esc(g.name) : ''), `<span class="tag">${f.frames} frames</span>`) + `<div class="xbody" style="grid-template-columns:repeat(6,1fr);grid-template-rows:auto 1fr">` +
        card('FPS', num(f.fps), '', 'Last second') + card('Average', num(f.avg), '', 'This session') + card('1% low', num(f.low1), '', 'Worst 1% frames') + card('Min', num(f.min), '', '') + card('Max', num(f.max), '', '') + card('Frame time', num(f.frameTimeMs, 1), 'ms', '') +
        `<div class="card" style="grid-column:1/5"><span class="k">FPS · last 10 s</span><svg class="spark" data-fps style="height:85%" viewBox="0 0 200 40" preserveAspectRatio="none"></svg></div>` +
        `<div class="card" style="grid-column:5/7"><div class="sysrow">GPU <b>${num(t.gpu?.usagePercent)}% · ${num(t.gpu?.tempC)}°C</b></div><div class="sysrow">CPU <b>${num(t.cpuPercent)}%</b></div><div class="sysrow">VRAM <b>${num(t.gpu?.vramPercent)}%</b></div><div class="sysrow">RAM <b>${num(t.ramPercent)}%</b></div><div class="sysrow">Ping <b>${num(t.net?.pingMs)} ms</b></div></div></div>`;
    },
    live: el => GPC.spark(el.querySelector('[data-fps]'), S.fps?.history),
    events: ['fps'], rerender: true,
  };

  P.network = {
    title: 'Network',
    render: () => {
      const n = S.telemetry?.net || {};
      return head('wifi', 'NETWORK · ' + esc(n.adapter || ''), `<span class="tag ${n.internet ? 'ok' : 'red'}">${n.internet ? 'ONLINE' : 'OFFLINE'}</span>`) + `<div class="xbody" style="grid-template-columns:repeat(6,1fr);grid-template-rows:auto 1fr">` +
        card('Download', mbps(n.downMbps), 'Mbps', 'Current traffic') + card('Upload', mbps(n.upMbps), 'Mbps', 'Current traffic') + card('Ping', num(n.pingMs), 'ms', 'Internet') + card('Router', num(n.gatewayPingMs), 'ms', 'Gateway latency') + card('Jitter', num(n.jitterMs, 1), 'ms', '') + card('Loss', num(n.packetLossPercent, 1), '%', 'Last minute') +
        `<div class="card" style="grid-column:1/5"><span class="k">Download · last 90 s</span><svg class="spark" data-n style="height:85%" viewBox="0 0 200 40" preserveAspectRatio="none"></svg></div><div class="card" style="grid-column:5/7"><div class="sysrow">Type <b>${esc(n.type)}</b></div><div class="sysrow">Stability <b>${esc(n.stability)}</b></div><div class="sysrow">Internet <b>${n.internet ? 'reachable' : 'unreachable'}</b></div></div></div>`;
    },
    live: el => GPC.spark(el.querySelector('[data-n]'), GPC.hist.map(h => h.net?.downMbps)),
    events: ['telemetry'], rerender: true,
  };

  P.game = {
    title: 'Game',
    render: () => {
      const g = S.game || {}, c = g.current;
      const recent = (g.recent || []).map(r => `<div class="xrow"><div class="tx"><b>${esc(r.name)}</b><span>Last session ${uptime(r.lastSessionSec)} · ${GPC.ago(r.lastPlayed)} ago</span></div></div>`).join('');
      return head('pad', c ? 'NOW PLAYING' : 'GAMES', `<span class="tag">Today ${uptime(g.todaySec || 0)}</span>`) +
        `<div class="xbody" style="grid-template-columns:1.2fr 1fr"><div class="card" style="display:flex;flex-direction:column;justify-content:center;gap:10px;${c && c.art ? `background:linear-gradient(90deg,#0a0a0d 35%,rgba(10,10,13,.6)),url('${esc(c.art)}') right/cover` : ''}">
        <span class="k">${c ? 'In game' : 'No game running'}</span><b style="font-size:54px;font-weight:600;line-height:1.05">${esc(c ? c.name : 'Desktop')}</b>
        ${c ? `<div class="timer"><span class="k">Session</span><b data-live="t" style="font-size:44px">${dur((Date.now() - new Date(c.start)) / 1000)}</b></div>` : ''}
        ${(g.others || []).length ? `<div class="n">Also running: ${g.others.map(o => esc(o.name)).join(', ')}</div>` : ''}</div>
        <div class="xlist"><span class="k">Recent</span>${recent || '<div class="n">No sessions recorded yet.</div>'}</div></div>`;
    },
    live: el => { const c = S.game?.current; if (c) GPC.setT(el, '[data-live=t]', dur((Date.now() - new Date(c.start)) / 1000)); },
    events: ['tick'],
  };

  P.storage = {
    title: 'Storage',
    render: () => head('disk', 'STORAGE') + `<div class="xbody" style="grid-template-columns:repeat(${Math.min(4, (S.telemetry?.disks || []).length || 1)},1fr)">` +
      (S.telemetry?.disks || []).map(d => `<div class="card"><span class="k">${esc(d.name)} ${esc(d.label)}</span><b class="v">${d.freeGb >= 1000 ? (d.freeGb / 1024).toFixed(1) : Math.round(d.freeGb)}<small>${d.freeGb >= 1000 ? 'TB' : 'GB'} free</small></b><div class="bar ${100 - d.usedPercent < 10 ? '' : 'ok'}" style="margin:12px 0"><i style="width:${d.usedPercent}%"></i></div><div class="n">${Math.round(d.usedPercent)}% used of ${Math.round(d.totalGb)} GB</div></div>`).join('') + `</div>`,
  };

  P.diagnostics = {
    title: 'Diagnostics',
    render: d => {
      const r = (d && d.report) || S.diagnostics;
      if (d && d.running) return head('stetho', 'DIAGNOSING') + `<div class="xbody" style="align-content:center;justify-items:center;gap:20px"><div class="orb" style="width:90px;height:90px"><i></i><i></i><b style="inset:30px"></b></div><b style="font-size:32px">Checking ${esc(d.current || '')}…</b><div class="prog2" style="width:60%"><i style="width:${Math.round((d.progress || 0) * 100)}%"></i></div></div>`;
      if (!r) return head('stetho', 'DIAGNOSTICS') + `<div class="unavail"><b>No diagnosis yet</b>Press Diagnose to check the PC.</div>`;
      const issues = (r.issues || []).slice(0, 6).map(i => `<div class="xrow"><span class="sv ${esc(i.status)}"></span><div class="tx"><b>${esc(i.name)}</b><span>${esc(i.summary)}</span></div>${i.fixId ? `<button class="tag red" data-fix="${esc(i.fixId)}">FIX</button>` : ''}</div>`).join('');
      return head('stetho', 'DIAGNOSIS · ' + esc(r.overall.toUpperCase()), `<span class="tag ${r.overall === 'healthy' ? 'ok' : r.overall === 'critical' ? 'red' : 'warn'}">${r.critical} critical · ${r.warnings} warnings · ${r.ok} ok</span>`) +
        `<div class="xbody" style="grid-template-columns:1fr"><div class="xlist">${issues || '<div class="xrow"><span class="sv"></span><div class="tx"><b>No problems found</b><span>Everything that could be checked looks healthy.</span></div></div>'}
        ${(r.notChecked || []).length ? `<div class="n" style="font-size:16px;color:var(--mut2)">Not checked: ${r.notChecked.map(esc).join(' · ')}</div>` : ''}</div></div>`;
    },
    events: ['diagnostics'], rerender: true,
  };

  P.ai = {
    title: 'Assistant',
    render: () => {
      const a = S.assistant || {};
      const steps = (a.steps || []).map(s => `<span class="tag ${s.status === 'ok' ? 'ok' : s.status === 'running' ? 'warn' : 'red'}">${esc(s.tool.replace(/_/g, ' '))}</span>`).join(' ');
      return head('ai', esc(a.name || 'Gemini'), `<span class="tag">${esc((a.state || '').toUpperCase())}</span>`) + `<div class="xbody xai" style="align-content:center"><div>${a.lastHeard ? `<div class="heard">“${esc(a.lastHeard)}”</div>` : ''}<p>${esc(a.lastReply || '')}</p><div style="margin-top:14px;display:flex;gap:6px;flex-wrap:wrap">${steps}</div></div></div>`;
    },
    events: ['assistant'], rerender: true,
  };

  P.clock = { title: 'Clock', render: () => `<div class="clk" data-clock style="container-type:size;height:100%"></div>`, after: el => GPC.buildClock(el.querySelector('[data-clock]')) };

  // ================= CLOCK =================
  const clocks = new Set();
  GPC.buildClock = el => {
    el.innerHTML = `<div class="clk"><canvas class="clkwave"></canvas><div class="digits"><span class="dg"><i>0</i></span><span class="dg"><i>0</i></span><span class="colon">:</span><span class="dg"><i>0</i></span><span class="dg"><i>0</i></span><span class="sec"></span><span class="ampm"></span></div><div class="cdate"></div><div class="secbar"><i></i></div></div>`;
    el._digits = [...el.querySelectorAll('.dg')];
    clocks.add(el);
    GPC.wave(el.querySelector('.clkwave'), true);
    tickClock(el, true);
  };
  function setDigit(dg, ch) {
    const live = [...dg.querySelectorAll('i:not(.out)')];
    if (live.length === 1 && live[0].textContent === ch) return;
    live.forEach(o => { o.classList.add('out'); setTimeout(() => o.remove(), 600); });
    const n = document.createElement('i'); n.textContent = ch; dg.appendChild(n);
  }
  function tickClock(el, first) {
    if (!document.body.contains(el)) { clocks.delete(el); return; }
    const c = GPC.display().clock, d = new Date();
    el.style.setProperty('--clock-scale', c.scale || 1);
    let h = d.getHours(); const ap = h >= 12 ? 'PM' : 'AM'; if (!c.h24) h = h % 12 || 12;
    const hs = c.h24 ? String(h).padStart(2, '0') : String(h).padStart(2, ' '), ms = String(d.getMinutes()).padStart(2, '0');
    const chars = [hs[0] === ' ' ? '' : hs[0], hs[1], ms[0], ms[1]];
    el._digits.forEach((dg, i) => { dg.style.display = chars[i] === '' ? 'none' : ''; setDigit(dg, chars[i] || '0'); });
    GPC.setT(el, '.sec', c.showSeconds ? String(d.getSeconds()).padStart(2, '0') : '');
    GPC.setT(el, '.ampm', c.h24 ? '' : ap);
    GPC.setT(el, '.cdate', d.toLocaleDateString([], { weekday: 'long', month: 'long', day: 'numeric', year: 'numeric' }));
    const bar = el.querySelector('.secbar i');
    const s = d.getSeconds() + d.getMilliseconds() / 1000;
    bar.style.transition = 'none'; bar.style.transform = `scaleX(${s / 60})`;
    void bar.offsetWidth;
    bar.style.transition = `transform ${60 - s}s linear`; bar.style.transform = 'scaleX(1)';
  }
  setInterval(() => clocks.forEach(c => tickClock(c)), 1000);

  // ================= WAVEFORM (canvas, only animates when visible; idle state at ~15 fps) =================
  const waves = new Set();
  GPC.wave = (cv, ambient) => { if (cv) waves.add({ cv, ambient, cx: cv.getContext('2d'), amp: .1 }); };
  let lastFrame = 0;
  function frame(ts) {
    requestAnimationFrame(frame);
    const st = S.assistant?.state || 'ready';
    const reduced = GPC.display().reducedMotion;
    const busy = st !== 'ready';
    if (ts - lastFrame < (busy && !reduced ? 16 : 66)) return; // 60 fps when active, 15 fps idle
    lastFrame = ts;
    const intensity = GPC.display().animIntensity ?? 1;
    const t = ts / 1000 * (GPC.display().animSpeed || 1);
    waves.forEach(w => {
      if (!document.body.contains(w.cv)) { waves.delete(w); return; }
      const r = w.cv.getBoundingClientRect(); if (r.width < 4 || r.height < 4) return;
      const k = devicePixelRatio || 1, W = Math.round(r.width * k), H = Math.round(r.height * k);
      if (w.cv.width !== W || w.cv.height !== H) { w.cv.width = W; w.cv.height = H; }
      const cx = w.cx; cx.setTransform(k, 0, 0, k, 0, 0);
      const w0 = r.width, h0 = r.height, N = Math.max(24, Math.min(96, Math.round(w0 / 9))), g = w0 / N;
      cx.clearRect(0, 0, w0, h0);
      const mode = w.ambient ? 'ready' : st;
      const tgt = { ready: .14, listening: 1, thinking: .8, speaking: 1 }[mode] ?? .14;
      w.amp += (tgt - w.amp) * .08;
      const mic = GPC.micLevel || 0;
      const rgb = getComputedStyle(document.documentElement).getPropertyValue('--accent-rgb') || '255,51,71';
      for (let i = 0; i < N; i++) {
        const e = .35 + .65 * Math.sin(Math.PI * (i + .5) / N); let a;
        if (mode === 'ready') a = .16 + .12 * Math.sin(t * 1.5 + i * .31) * Math.sin(t * .7 + i * .12);
        else if (mode === 'listening') a = .12 + (.3 + mic * 1.2) * Math.abs(Math.sin(t * 7 + i * .65) * Math.sin(t * 3.3 + i * .19));
        else if (mode === 'thinking') { const p = ((t * .75) % 1.15) * N; a = .06 + .9 * Math.exp(-Math.pow(i - p, 2) / 28); }
        else a = .14 + .8 * Math.abs(Math.sin(t * 5.2 + i * .33) * Math.sin(t * 2.1 + i * .11));
        a *= intensity;
        const bh = Math.max(3, Math.min(1, a) * e * h0 * .95), x = i * g + g * .2, bw = g * .6, y = (h0 - bh) / 2;
        cx.fillStyle = `rgba(${rgb},${mode === 'ready' ? .5 : .95})`;
        cx.beginPath(); cx.roundRect ? cx.roundRect(x, y, bw, bh, bw / 2) : cx.rect(x, y, bw, bh); cx.fill();
      }
    });
  }
  requestAnimationFrame(frame);
  GPC.on('mic', d => GPC.micLevel = d.level);
})();
