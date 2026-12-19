/* Mini display controller: layout engine, live updates, expansion manager, notifications, alerts,
   approvals, idle clock. Designed at 640 px tall; width follows the real screen's aspect ratio. */
(function () {
  'use strict';
  const { ico, esc, num, uptime, mbps } = GPC;
  const S = GPC.state;
  const $ = s => document.querySelector(s);
  const stage = $('#stage'), grid = $('#grid');
  const preview = new URLSearchParams(location.search).has('preview');
  let previewDisplay = null;
  const LS = k => { try { return localStorage.getItem('gpc.' + k); } catch { return null; } };
  const LSset = (k, v) => { try { v == null ? localStorage.removeItem('gpc.' + k) : localStorage.setItem('gpc.' + k, v); } catch { } };
  // Per-deck overrides set from the PC's Deck control page (kept on this device only).
  const D = GPC.D = () => {
    if (previewDisplay) return previewDisplay;
    const d = GPC.display(), lay = LS('layout'), th = LS('theme');
    if (lay && d.layouts[lay]) d.activeLayout = lay;
    if (th && GPC.themes[th]) { d.theme = th; d.themeOverrides = {}; }
    return d;
  };

  // ---------------- fit to screen ----------------
  function fit() {
    const sc = innerHeight / 640;
    const w = Math.max(1280, Math.min(2600, innerWidth / sc));
    stage.style.width = w + 'px';
    stage.style.transform = `translate(-50%,-50%) scale(${Math.min(sc, innerWidth / w)})`;
    stage.classList.toggle('fill', Math.abs(innerWidth / innerHeight - w / 640) < .02 && !preview);
  }
  addEventListener('resize', fit); fit();

  // ---------------- screen burn-in protection ----------------
  // Every minute the whole picture moves a few pixels in a slow loop (9 spots around the center),
  // so pixels that stay lit for hours do not keep burning in the same place. On by default;
  // turn it off in Themes & motion (display.burnIn = false). The layout editor preview does not move.
  const BURN_STEPS = [[0, 0], [-5, 0], [-5, -4], [0, -4], [5, -4], [5, 0], [5, 4], [0, 4], [-5, 4]];
  let burnIdx = 0;
  const burnOn = () => !preview && D().burnIn !== false;
  function applyBurn() {
    if (!burnOn()) { burnIdx = 0; stage.style.left = '50%'; stage.style.top = '50%'; return; }
    const p = BURN_STEPS[burnIdx % BURN_STEPS.length];
    stage.style.transition = D().reducedMotion ? 'none' : '';
    stage.style.left = `calc(50% + ${p[0]}px)`; stage.style.top = `calc(50% + ${p[1]}px)`;
  }
  setInterval(() => {
    if (!burnOn() || document.hidden) return;
    burnIdx++; applyBurn();
  }, 60000);

  // ---------------- background: default lines, solid, or a Wallpaper Engine wallpaper ----------------
  const bg = document.createElement('div'); bg.id = 'bg'; stage.prepend(bg);
  let bgSig = '';
  const LINES = 'data:image/svg+xml,' + encodeURIComponent(`<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 1920 640" preserveAspectRatio="xMidYMid slice"><g fill="none" stroke="#fff" stroke-linecap="round">${
    Array.from({ length: 14 }, (_, i) => { const y = 40 + i * 44, a = 60 + (i % 5) * 18, ph = i * 0.7;
      const pts = Array.from({ length: 13 }, (_, k) => { const x = k * 160; return `${x},${(y + Math.sin(k * 0.55 + ph) * a * 0.5 + Math.cos(k * 0.21 + i) * 26).toFixed(1)}`; });
      return `<polyline points="${pts.join(' ')}" stroke-opacity="${(0.05 + (i % 4) * 0.025).toFixed(3)}" stroke-width="${i % 3 ? 1 : 1.6}"/>`; }).join('')}</g></svg>`);
  async function applyBg() {
    const b = Object.assign({ kind: 'lines', id: '', dim: 0.55, blur: 0, panels: 0.82 }, D().background || {});
    let id = b.id;
    if (b.kind === 'pcwallpaper') { try { id = (await GPC.api('/api/wallpapers')).current[0] || ''; } catch { id = ''; } }
    const sig = JSON.stringify([b, id]); if (sig === bgSig) return; bgSig = sig;
    stage.classList.toggle('hasbg', b.kind !== 'solid');
    stage.classList.toggle('haswp', b.kind === 'wallpaper' || b.kind === 'pcwallpaper');
    stage.style.setProperty('--panel-alpha', b.panels);
    if (b.kind === 'solid') { bg.innerHTML = ''; return; }
    if (b.kind === 'lines' || !id) { bg.innerHTML = `<div class="bgimg lines" style="background-image:url('${LINES}')"></div>`; return; }
    let item = null; try { item = (await GPC.api('/api/wallpapers')).items.find(i => i.id === id); } catch { }
    const shade = `<div class="bgshade" style="background:rgba(0,0,0,${b.dim})"></div>`, blur = b.blur ? `filter:blur(${b.blur}px);` : '';
    bg.innerHTML = item?.plays
      ? `<video class="bgimg" style="${blur}" src="/api/wallpapers/${id}/file" autoplay muted loop playsinline></video>${shade}`
      : `<div class="bgimg" style="${blur}background-image:url('/api/wallpapers/${id}/preview')"></div>${shade}`;
  }
  GPC.applyBg = applyBg;
  setInterval(() => { if ((D().background || {}).kind === 'pcwallpaper') { bgSig = bgSig + ''; applyBg(); } }, 60000);

  // ---------------- static chrome ----------------
  $('#icLogo').innerHTML = ico('ai', 17);
  $('#btnClock').innerHTML = ico('clock', 18);
  $('#btnDiag').innerHTML = ico('stetho', 18);
  $('#btnApp').innerHTML = ico('gear', 18);
  $('#btnApp').onclick = () => window.open('/app/', '_blank');
  $('#btnDiag').onclick = () => GPC.runDiagnose();
  let manualClock = false;
  $('#btnClock').onclick = () => { manualClock = !manualClock; idleCheck(); };

  // ---------------- layout engine ----------------
  let mounted = []; // {el, type, def}
  let layoutSig = '', visSig = '';
  // ---- adaptive layout: boxes with nothing to show step aside and their neighbours grow into the space ----
  const inUse = {
    game: () => !!S.game?.current, fps: () => !!S.game?.current,
    media: () => !!S.media?.available, notifications: () => (S.notifications?.unread || 0) > 0,
  };
  let aiHold = 0; // tapping the clock opens the assistant for a while
  const aiIdle = () => { if (Date.now() < aiHold || document.activeElement?.closest?.('[data-type=ai]')) return false; const a = S.assistant || {}; return (a.state || 'ready') === 'ready' && !(S.approvals || []).length; };
  function effective(L, d) {
    const ws = (L.widgets || []).filter(w => !w.hidden && GPC.widgets[w.type]).map(w => ({ ...w }));
    if (d.adaptive === false) return ws.map(w => ({ ...w, show: true }));
    const hasClock = ws.some(w => w.type === 'clock');
    ws.forEach(w => w.show = w.fill ? false : w.type === 'ai' && hasClock && d.aiClockWhenIdle !== false ? !aiIdle() : (!inUse[w.type] || inUse[w.type]()));
    if (ws.every(w => !w.show)) ws.forEach(w => w.show = true);
    // "fill" boxes (quick buttons) take whatever free rows are left in their area, and only show if there are some.
    const covers = (a, x, y) => x >= a.x && x < a.x + a.w && y >= a.y && y < a.y + a.h;
    for (const f of ws.filter(w => w.fill)) {
      const others = ws.filter(o => o !== f && o.show && (!o.fill || o.placed));
      let best = null, run = null;
      for (let y = f.y; y < f.y + f.h; y++) {
        let free = true; for (let x = f.x; x < f.x + f.w; x++) if (others.some(o => covers(o, x, y))) free = false;
        if (free) { run = run ? { y: run.y, h: run.h + 1 } : { y, h: 1 }; if (!best || run.h > best.h) best = { ...run }; } else run = null;
      }
      f.show = !!best;
      if (best) {
        // Use only the rows the box needs (a few buttons = one row); the box below grows up into the rest.
        const need = f.type === 'controls' ? Math.ceil(((D().quickButtons || GPC.defaultQuickButtons || []).length || 1) / 4) : best.h;
        const h = Math.max(1, Math.min(best.h, need));
        ws.filter(o => !o.show && o !== f && o.x >= f.x && o.x + o.w <= f.x + f.w && o.y < best.y + best.h && o.y + o.h > best.y).forEach(o => o.taken = true);
        f.y = best.y; f.h = h;
        const below = ws.filter(o => o.show && !o.fill && o.x === f.x && o.w === f.w && o.y === best.y + best.h).sort((a, b) => a.y - b.y)[0];
        const laterFill = ws.some(o => o.fill && !o.placed && o !== f && o.x === f.x && o.w === f.w);
        if (!laterFill && below && h < best.h) { below.h += below.y - (f.y + h); below.y = f.y + h; }
        else if (!laterFill && h < best.h) f.h = best.h; // nothing below to grow: keep the space
        f.placed = true;
      }
    }
    // Grow visible neighbours into hidden boxes: same column span (vertical) first, then same row span.
    let changed = true, guard = 0;
    while (changed && guard++ < 20) {
      changed = false;
      for (const h of ws.filter(w => !w.show && !w.taken)) {
        const v = ws.find(o => o.show && o.x === h.x && o.w === h.w && (o.y + o.h === h.y || h.y + h.h === o.y));
        const z = v || ws.find(o => o.show && o.y === h.y && o.h === h.h && (o.x + o.w === h.x || h.x + h.w === o.x));
        if (!z) continue;
        if (v) { const top = Math.min(z.y, h.y); z.h += h.h; z.y = top; } else { const left = Math.min(z.x, h.x); z.w += h.w; z.x = left; }
        h.taken = true; changed = true;
      }
    }
    return ws;
  }
  function place(el, w) { el.style.gridColumn = `${w.x + 1} / span ${w.w}`; el.style.gridRow = `${w.y + 1} / span ${w.h}`; }
  function renderLayout(force) {
    const d = D(), L = d.layouts[d.activeLayout];
    const sig = JSON.stringify([L, d.gap, d.adaptive, d.aiClockWhenIdle, d.quickButtons]);
    if (!force && sig === layoutSig) { reflow(); return; }
    layoutSig = sig; visSig = '';
    grid.style.setProperty('--gap', (d.gap ?? 12) + 'px');
    grid.style.gridTemplateColumns = `repeat(${L.cols || 12},minmax(0,1fr))`;
    grid.style.gridTemplateRows = `repeat(${L.rows || 6},minmax(0,1fr))`;
    grid.innerHTML = ''; mounted = [];
    for (const w of L.widgets || []) {
      if (w.hidden || !GPC.widgets[w.type]) continue;
      const el = document.createElement('section');
      place(el, w); el.dataset.type = w.type;
      grid.appendChild(el);
      GPC.widgets[w.type].build(el, w);
      el.insertAdjacentHTML('beforeend', '<i class="sweep"></i>');
      const m = { el, type: w.type, def: w, id: w.id };
      if (w.type === 'ai') { // the AI box shows the clock while the assistant is idle
        const alt = document.createElement('section'); place(alt, w); alt.dataset.type = 'clock'; alt.className = 'aiswap';
        grid.appendChild(alt); GPC.widgets.clock.build(alt, w); alt.classList.add('aiswap'); m.alt = alt;
        alt.title = 'Tap to talk to the assistant'; alt.onclick = () => { aiHold = Date.now() + 45000; reflow(); };
      }
      mounted.push(m);
    }
    updateAll();
    reflow(true);
    if (typeof chrome === 'function') chrome();
  }
  function reflow(first) {
    const d = D(), L = d.layouts[d.activeLayout]; if (!L) return;
    const eff = effective(L, d), byId = Object.fromEntries(eff.map(w => [w.id, w]));
    const clockMode = d.aiClockWhenIdle !== false && d.adaptive !== false && aiIdle() && !eff.some(w => w.type === 'clock');
    const sig = JSON.stringify([eff.map(w => [w.id, w.show, w.x, w.y, w.w, w.h]), clockMode]);
    if (sig === visSig) return;
    const anim = !first && visSig !== '' && !d.reducedMotion;
    visSig = sig;
    const before = new Map(mounted.flatMap(m => [m.el, m.alt].filter(Boolean)).map(e => [e, e.getBoundingClientRect()]));
    for (const m of mounted) {
      const w = byId[m.id]; if (!w) continue;
      const wasShown = m.el.style.display !== 'none';
      m.el.style.display = w.show ? '' : 'none';
      place(m.el, w);
      if (m.alt) {
        place(m.alt, w);
        const showClock = w.show && clockMode, wasClock = m.alt.classList.contains('on');
        m.alt.classList.toggle('on', showClock);
        m.el.classList.toggle('aihide', showClock);
        if (anim && wasClock && !showClock) { m.el.classList.remove('aiwake'); void m.el.offsetWidth; m.el.classList.add('aiwake'); }
      }
      if (anim && w.show && !wasShown) m.el.animate([{ opacity: 0, transform: 'scale(.96)' }, { opacity: 1, transform: 'none' }], { duration: 380 / (d.animSpeed || 1), easing: 'cubic-bezier(.2,.9,.3,1)' });
    }
    if (anim) for (const [e, r0] of before) {
      if (e.style.display === 'none' || !r0.width) continue;
      const r1 = e.getBoundingClientRect(); if (!r1.width) continue;
      const sc = stage.getBoundingClientRect().width / stage.offsetWidth || 1;
      const dx = (r0.left - r1.left) / sc, dy = (r0.top - r1.top) / sc, sx = r0.width / r1.width, sy = r0.height / r1.height;
      if (Math.abs(dx) + Math.abs(dy) + Math.abs(1 - sx) + Math.abs(1 - sy) < .01) continue;
      e.animate([{ transformOrigin: 'top left', transform: `translate(${dx}px,${dy}px) scale(${sx},${sy})` }, { transformOrigin: 'top left', transform: 'none' }], { duration: 420 / (d.animSpeed || 1), easing: 'cubic-bezier(.2,.9,.3,1)' });
    }
    if (!first) updateAll();
    if (typeof chrome === 'function') chrome();
  }
  ['game', 'media', 'notifications', 'assistant', 'approvals'].forEach(ev => GPC.on(ev, () => reflow()));
  function updateAll() { mounted.forEach(m => { try { GPC.widgets[m.type].update(m.el, m.def); } catch (e) { console.error(m.type, e); } }); }
  const byEvent = ev => mounted.forEach(m => { if (GPC.widgets[m.type].events.includes(ev)) { try { GPC.widgets[m.type].update(m.el, m.def); } catch (e) { console.error(e); } } });
  ['telemetry', 'game', 'fps', 'media', 'notifications', 'weather', 'assistant', 'voice', 'diagnostics', 'phone'].forEach(ev => GPC.on(ev, () => { byEvent(ev); }));
  setInterval(() => { byEvent('tick'); GPC.emit('tick'); reflow(); }, 1000);

  // ---------------- top bar + strip ----------------
  function chrome() {
    const t = S.telemetry, w = S.weather, a = S.assistant || {};
    $('#projName').textContent = (S.config?.projectName || 'Gemini PC').replace(/ Companion$/i, '').toUpperCase();
    if (t) {
      const mc = $('#modeChip'); mc.textContent = (t.mode || '').toUpperCase(); mc.className = 'modechip ' + t.mode;
      const g = t.gpu || {};
      const cls = (v, w1, w2) => v >= w2 ? 'crit' : v >= w1 ? 'warn' : '';
      // Show each stat once: the top bar only carries PC numbers when no PC widget is on screen.
      const types = new Set(mounted.filter(m => m.el.style.display !== 'none').map(m => m.type));
      $('#topStats').innerHTML = types.has('pc') || types.has('pulse') ? '' : `<span class="${cls(t.cpuPercent, 85, 97)}">CPU <b>${num(t.cpuPercent)}%</b></span><span class="${cls(g.tempC, 80, 87)}">GPU <b>${num(g.usagePercent)}% · ${num(g.tempC)}°C</b></span><span class="${cls(t.ramPercent, 85, 95)}">RAM <b>${num(t.ramPercent)}%</b></span><span>VRAM <b>${num(g.vramPercent)}%</b></span>`;
    }
    const d = new Date();
    const net = t?.net;
    const types2 = new Set(mounted.filter(m => m.el.style.display !== 'none').map(m => m.type));
    const gb = v => v >= 1000 ? (v / 1024).toFixed(1) + ' TB' : Math.round(v) + ' GB';
    $('#strip').innerHTML =
      `<div>${ico('clock', 18)}<b>${d.toLocaleTimeString([], { hour: 'numeric', minute: '2-digit' })}</b><span class="m2">${d.toLocaleDateString([], { weekday: 'short', month: 'short', day: 'numeric' })}</span></div>` +
      `<div>${w && !w.error ? `${ico(w.icon, 20)}<b>${Math.round(w.temp)}${esc(w.unit)}</b><span class="m2">${esc(w.text)}</span>` : `${ico('cloud', 20)}<span class="m2">${w?.error ? 'Weather unavailable' : 'Weather…'}</span>`}</div>` +
      (mounted.some(m => m.type === 'network' && m.el.style.display !== 'none') ? '' : `<div><i class="d ${net?.internet ? '' : 'bad'}"></i>Internet<b>${net ? mbps(net.downMbps) : '—'}</b><span class="m2">Mbps ·</span><b>${num(net?.pingMs)}</b><span class="m2">ms</span></div>`) +
      (types2.has('pc') ? '' : `<div>${ico('disk', 18)}${(t?.disks || []).map(k => `<b>${esc(k.name)}</b><span class="m2">${gb(k.totalGb - k.freeGb)} / ${gb(k.totalGb)}</span>`).join('<span class="m2" style="opacity:.4">|</span>') || '<span class="m2">—</span>'}</div>`) +
      `<div><i class="d"></i>PC<b>${esc(t?.machine || '—')}</b><span class="m2">${t ? 'Online' : 'Offline'}</span></div>` +
      `<div><i class="d ${!GPC.connected() ? 'bad' : a.hasKey ? '' : 'off'}"></i>Assistant<b>${esc(a.name || 'Gemini')}</b><span class="m2">${!GPC.connected() ? 'Offline' : a.hasKey ? (a.error ? 'Error' : 'Connected') : 'Needs API key'}</span></div>`;
  }
  GPC.on('telemetry', chrome); GPC.on('weather', chrome); GPC.on('assistant', () => { stage.dataset.ai = S.assistant?.state || 'ready'; chrome(); });
  GPC.on('connection', c => { $('#offline').classList.toggle('on', !c); chrome(); });

  // ---------------- toast ----------------
  let tt;
  GPC.toast = m => { const t = $('#toast'); t.textContent = m; t.classList.add('on'); clearTimeout(tt); tt = setTimeout(() => t.classList.remove('on'), 2200); };
  GPC.on('toast', d => GPC.toast(d.text));

  // ---------------- expansion manager ----------------
  const xEl = $('#expand'), xin = $('#xin'), xbar = $('#xbar');
  const PRI = { alert: 3, notification: 2 };
  const panelWidget = { weather: 'weather', notification: 'notifications', media: 'media', pc: 'pc', fps: 'fps', network: 'network', game: 'game', storage: 'storage', ai: 'ai', clock: 'clock', diagnostics: 'system' };
  let cur = null; const queue = [];
  GPC.expand = (panel, data, opts = {}) => {
    if (!GPC.panels[panel]) return;
    const item = { panel, data, hold: opts.hold || 'time', seconds: opts.seconds, pri: PRI[panel] || 1, born: Date.now(), tailStart: null };
    if (cur && cur.pri > item.pri && remaining(cur) > 0) { queue.push(item); return; }
    show(item);
  };
  function seconds(item) {
    const d = D();
    if (item.seconds) return item.seconds;
    if (item.hold === 'speech') return d.speechTailSeconds ?? 5;
    return item.panel === 'notification' ? (d.notificationExpandSeconds ?? 10) : item.panel === 'diagnostics' ? 25 : 8;
  }
  function remaining(item) { return item.tailStart ? seconds(item) * 1000 - (Date.now() - item.tailStart) : Infinity; }
  function show(item) {
    const switching = !!cur;
    cur = item;
    if (item.hold === 'time') item.tailStart = Date.now();
    const d = D();
    xEl.style.left = d.expandArea === 'full' ? '14px' : leftKeep() + 'px';
    const render = () => { xin.innerHTML = GPC.panels[item.panel].render(item.data); GPC.panels[item.panel].after?.(xin); GPC.panels[item.panel].live?.(xin); wire(); };
    if (switching) { xin.style.opacity = 0; setTimeout(() => { render(); xin.style.transition = 'opacity .25s'; xin.style.opacity = 1; }, 160); }
    else {
      render();
      // grow out of the matching widget when it is on screen
      const src = mounted.find(m => m.type === panelWidget[item.panel]);
      if (src && !d.reducedMotion) {
        const a = xEl.getBoundingClientRect(), b = src.el.getBoundingClientRect(), k = a.width / xEl.offsetWidth;
        xEl.style.transition = 'none';
        xEl.style.clipPath = `inset(${(b.top - a.top) / k}px ${(a.right - b.right) / k}px ${(a.bottom - b.bottom) / k}px ${(b.left - a.left) / k}px round 12px)`;
        void xEl.offsetWidth; xEl.style.transition = '';
      }
      xEl.classList.add('on');
      requestAnimationFrame(() => xEl.style.clipPath = 'inset(0 0 0 0 round 14px)');
    }
    grid.classList.toggle('dim', d.expandArea === 'full');
  }
  function leftKeep() {
    const L = D().layouts[D().activeLayout];
    const left = (L.widgets || []).find(w => w.x === 0 && w.y === 0 && w.h >= (L.rows || 6) - 1 && !w.hidden);
    if (!left) return 14;
    const m = mounted.find(x => x.def === left || x.def.id === left.id);
    return m ? m.el.offsetLeft + m.el.offsetWidth + (D().gap ?? 12) : 14;
  }
  function wire() {
    xin.querySelectorAll('[data-x]').forEach(b => b.onclick = close);
    xin.querySelectorAll('[data-m]').forEach(b => b.onclick = () => GPC.post('/api/media/' + b.dataset.m).then(() => setTimeout(() => cur?.panel === 'media' && rerender(), 500)).catch(e => GPC.toast(e.message)));
    xin.querySelectorAll('[data-fix]').forEach(b => b.onclick = async () => {
      const id = b.dataset.fix, was = b.textContent;
      try {
        GPC.fixCatalog = GPC.fixCatalog || await GPC.api('/api/diagnostics/fixes');
        const f = GPC.fixCatalog.find(x => x.id === id) || {};
        if (f.kind === 'link' && f.url) { GPC.toast((f.label || 'Open it') + ' in the main app on the PC'); return; }
        if (f.kind === 'confirm' && !confirm((f.label || id) + '\n\n' + (f.explain || '') + '\n\nGo ahead?')) return;
        b.textContent = '…';
        const r = await GPC.post('/api/diagnostics/autofix/' + id, f.kind === 'confirm' ? { confirmed: true } : {});
        const res = r && r.result;
        GPC.toast(typeof res === 'string' ? res : (res && res.verify) || (r && r.next) || 'Done');
        b.textContent = '✓';
      } catch (e) { GPC.toast(e.message); b.textContent = was; }
    });
  }
  function close() {
    cur = null;
    xEl.classList.remove('on'); grid.classList.remove('dim');
    xbar.style.transform = 'scaleX(0)';
    const next = queue.sort((a, b) => b.pri - a.pri).shift();
    if (next) setTimeout(() => show(next), 350);
  }
  let lastRerender = 0;
  function rerender() { if (!cur) return; xin.innerHTML = GPC.panels[cur.panel].render(cur.data); GPC.panels[cur.panel].after?.(xin); GPC.panels[cur.panel].live?.(xin); wire(); }
  GPC.on('*', (type) => {
    if (!cur) return;
    const p = GPC.panels[cur.panel];
    if (!(p.events || []).includes(type)) return;
    if (p.rerender && Date.now() - lastRerender > 1000) { lastRerender = Date.now(); rerender(); }
    else p.live?.(xin);
  });
  setInterval(() => {
    if (!cur) return;
    const st = S.assistant?.state;
    if (cur.hold === 'speech') {
      if (['thinking', 'speaking', 'listening'].includes(st) && Date.now() - cur.born < 120000) { cur.tailStart = null; xbar.style.transform = 'scaleX(0)'; return; }
      if (!cur.tailStart) cur.tailStart = Date.now(); // assistant finished speaking: start the countdown now
    }
    const left = remaining(cur), total = seconds(cur) * 1000;
    xbar.style.transform = `scaleX(${Math.max(0, left / total)})`;
    if (left <= 0) close();
  }, 100);
  GPC.on('expand', e => GPC.expand(e.panel, e.data, { hold: e.hold, seconds: e.seconds }));
  GPC.on('diagnostics', d => { if (d.running) { if (!cur || cur.panel !== 'diagnostics') GPC.expand('diagnostics', d, { hold: 'time', seconds: 120 }); else cur.data = d; } else if (cur?.panel === 'diagnostics') { cur.data = d; cur.tailStart = Date.now(); cur.seconds = 25; rerender(); } });
  GPC.runDiagnose = async () => { try { await GPC.post('/api/diagnostics/run', { scope: 'full' }); } catch (e) { GPC.toast(e.message); } };

  // ---------------- notification slide-ins ----------------
  const stack = $('#notifyStack');
  GPC.on('notify', n => {
    const d = D();
    if (S.config && S.config.notifications && S.config.notifications.enabled === false) return;
    if (S.config?.notifications?.quiet && n.id !== -999) return; // quiet / game mode: collected, not popped up
    stack.className = d.notifyPosition || 'top-left';
    const el = document.createElement('div');
    el.className = 'nt' + (n.priority === 'high' ? ' high' : '');
    el.innerHTML = `<div class="dcb">${esc((n.app || '?')[0])}</div><div class="tx"><b>${esc(n.app)} · ${n.source === 'companion' ? 'ALERT' : 'NEW'}</b><span>${esc(n.title)}</span>${n.body ? `<small>${esc(n.body.split('\n')[0])}</small>` : ''}</div>${n.images?.[0] ? `<img src="${esc(n.images[0])}" onerror="this.remove()">` : ''}`;
    el.onclick = () => { el.remove(); GPC.expand('notification', { id: n.id }, { hold: 'time' }); };
    stack.prepend(el);
    while (stack.children.length > 3) stack.lastChild.remove();
    { void document.body.offsetWidth; setTimeout(() => el.classList.add('on'), 20); }
    setTimeout(() => { el.classList.remove('on'); setTimeout(() => el.remove(), 500); }, (d.notifySeconds ?? 6) * 1000);
    const w = mounted.find(m => m.type === 'notifications'); if (w) { w.el.classList.remove('flash'); void w.el.offsetWidth; w.el.classList.add('flash'); }
    if (n.priority === 'high') GPC.expand('notification', { id: n.id }, { hold: 'time' });
  });

  // ---------------- persistent alerts ----------------
  GPC.on('alert', a => {
    const bar = $('#alertBar');
    if (bar.querySelector(`[data-k="${CSS.escape(a.key)}"]`)) return;
    const el = document.createElement('div'); el.className = 'al'; el.dataset.k = a.key;
    el.innerHTML = `${ico('alert', 24)}<div class="tx"><b>${esc(a.title)}</b><span>${esc(a.body)}</span></div><button>${ico('x', 16)}</button>`;
    el.querySelector('button').onclick = () => el.remove();
    bar.appendChild(el);
  });

  // ---------------- approvals ----------------
  function approvals() {
    const layer = $('#approvalLayer'), a = (S.approvals || [])[0];
    if (!a) { layer.classList.remove('on'); layer.innerHTML = ''; return; }
    if (layer.dataset.id === a.id && layer.classList.contains('on')) return;
    layer.dataset.id = a.id;
    const total = new Date(a.expires) - new Date(a.asked), left = new Date(a.expires) - Date.now();
    layer.innerHTML = `<div class="apv"><span class="k">${a.risk === 'Dangerous' ? '⚠ HIGH-IMPACT ACTION' : 'APPROVAL NEEDED'} · ${esc(a.tool.replace(/_/g, ' '))}</span><h2>${esc(a.description)}</h2><p>${esc(S.assistant?.name || 'Gemini')} wants to do this. Nothing happens unless you approve.</p>
      <div class="btns"><button class="no">DENY</button><button class="yes">APPROVE</button></div><div class="tbar"><i style="transform:scaleX(${left / total});transition:transform ${left / 1000}s linear"></i></div></div>`;
    layer.classList.add('on');
    requestAnimationFrame(() => layer.querySelector('.tbar i').style.transform = 'scaleX(0)');
    layer.querySelector('.yes').onclick = () => GPC.send('approve', { id: a.id, allow: true });
    layer.querySelector('.no').onclick = () => GPC.send('approve', { id: a.id, allow: false });
  }
  GPC.on('approvals', approvals);

  // ---------------- idle clock screen ----------------
  const cs = $('#clockScreen');
  let clockOn = false, clockSig = '';
  function idleCheck() {
    const c = D().clock, t = S.telemetry;
    const idle = !preview && c.idleEnabled && t && t.userIdleSec >= (c.idleMinutes || 5) * 60 && !S.game?.current && (S.assistant?.state || 'ready') === 'ready';
    const on = manualClock || idle;
    $('#btnClock').classList.toggle('on', on);
    // Side boxes follow the same rule as the dashboard: nothing playing / no game → not shown.
    const side = (c.side || []).filter(x => GPC.widgets[x] && x !== 'clock' && (D().adaptive === false || !inUse[x] || inUse[x]()));
    const sig = JSON.stringify([c, side]);
    if (on && (!clockOn || sig !== clockSig)) {
      clockSig = sig;
      const split = c.style !== 'full' && side.length;
      cs.style.gridTemplateColumns = split ? '2fr 1fr' : '1fr';
      cs.style.gridTemplateRows = '1fr';
      cs.innerHTML = `<section class="panel bigclock"></section>` + (split ? `<div style="display:grid;gap:12px;grid-template-rows:repeat(${side.length},1fr);min-height:0">${side.map(s => `<section data-side="${s}" style="min-height:0;overflow:hidden"></section>`).join('')}</div>` : '');
      GPC.buildClock(cs.querySelector('.bigclock'));
      cs.querySelectorAll('[data-side]').forEach(el => { const t = el.dataset.side; GPC.widgets[t].build(el); GPC.widgets[t].update(el); el._type = t; });
    }
    if (on !== clockOn) { clockOn = on; cs.classList.toggle('on', on); grid.style.opacity = on ? 0 : ''; grid.style.pointerEvents = on ? 'none' : ''; }
    if (on) cs.querySelectorAll('[data-side]').forEach(el => GPC.widgets[el._type].update(el));
  }
  setInterval(idleCheck, 1000);

  // ---------------- deck: report to the PC and take commands from its Deck control page ----------------
  const dimEl = document.createElement('div');
  dimEl.style.cssText = 'position:fixed;inset:0;background:#000;pointer-events:none;z-index:9999;transition:opacity .4s;opacity:' + (+LS('dim') || 0);
  document.body.appendChild(dimEl);
  // ---- keep the screen awake (on by default for phones/tablets, off for the PC's own window) ----
  // Screen Wake Lock needs HTTPS or localhost; on a plain-HTTP Wi-Fi address Chrome hides it, so we fall
  // back to a tiny muted, playing video, which Android keeps the screen on for.
  // A phone on the USB link also loads from localhost, so "this PC" means localhost on a non-mobile browser.
  const isMobile = /Android|iPhone|iPad|Mobile|GeminiDeck/i.test(navigator.userAgent);
  const isLocal = (location.hostname === '127.0.0.1' || location.hostname === 'localhost') && !isMobile;
  const awakeWanted = () => (LS('awake') ?? (isLocal ? '0' : '1')) === '1';
  let awakeMode = 'off', wl = null, kv = null;
  async function applyAwake() {
    if (preview) return;
    if (!awakeWanted()) {
      try { wl && wl.release(); } catch { } wl = null;
      if (kv) { kv.pause(); kv.remove(); kv = null; }
      awakeMode = 'off'; return;
    }
    if ('wakeLock' in navigator) {
      try { if (!wl || wl.released) { wl = await navigator.wakeLock.request('screen'); wl.addEventListener('release', () => { if (awakeMode === 'wakelock') awakeMode = 'released'; }); } awakeMode = 'wakelock'; return; }
      catch { /* fall through to video */ }
    }
    if (!kv) {
      const cv = document.createElement('canvas'); cv.width = cv.height = 16;
      const cx = cv.getContext('2d'); let f = 0;
      setInterval(() => { cx.fillStyle = f++ % 2 ? '#000' : '#010101'; cx.fillRect(0, 0, 16, 16); }, 1000);
      kv = document.createElement('video');
      kv.muted = true; kv.playsInline = true; kv.loop = true; kv.setAttribute('muted', ''); kv.setAttribute('playsinline', '');
      kv.style.cssText = 'position:fixed;right:0;bottom:0;width:2px;height:2px;opacity:.01;pointer-events:none;z-index:1';
      kv.srcObject = cv.captureStream(2);
      document.body.appendChild(kv);
    }
    try { await kv.play(); awakeMode = 'video'; }
    catch { awakeMode = 'needs-tap'; addEventListener('pointerdown', () => applyAwake().then(() => reportDeck(false)), { once: true }); }
  }
  document.addEventListener('visibilitychange', () => { if (!document.hidden) applyAwake().then(() => reportDeck(false)); });
  setInterval(() => { if (awakeWanted() && kv && kv.paused && !document.hidden) applyAwake(); }, 15000);
  applyAwake();

  // ---- go full screen by itself when a phone/tablet turns sideways ----
  // Chrome allows requestFullscreen() from the screen.orientation "change" handler after a rotation,
  // without a tap. The PC's own window (localhost) and preview frames stay in their normal window.
  const autoFullscreen = !preview && !isLocal;
  function enterFullscreenOnRotate() {
    if (!autoFullscreen || document.fullscreenElement || document.visibilityState !== 'visible') return;
    if (!screen.orientation || !screen.orientation.type.startsWith('landscape')) return;
    try {
      const p = document.documentElement.requestFullscreen({ navigationUI: 'hide' });
      if (p && p.catch) p.catch(() => { });
    } catch { }
  }
  if (autoFullscreen) {
    if (screen.orientation && screen.orientation.addEventListener) screen.orientation.addEventListener('change', enterFullscreenOnRotate);
    addEventListener('orientationchange', enterFullscreenOnRotate);
  }

  function deviceLabel() {
    const ua = navigator.userAgent;
    if (/Android/i.test(ua)) { const m = ua.match(/Android [\d.]+; ([^;)]+)/); const model = m ? m[1].replace(/ Build.*/, '').trim() : ''; return model && model !== 'K' ? 'Android · ' + model : 'Android phone'; }
    if (/iPhone|iPad/i.test(ua)) return /iPad/.test(ua) ? 'iPad' : 'iPhone';
    return /Windows/i.test(ua) ? 'Windows PC' : 'Browser';
  }
  function deckState() {
    const d = D();
    return { role: preview ? 'preview' : 'display', name: LS('deckName') || (isLocal ? 'PC display window' : deviceLabel()),
      device: deviceLabel(), screen: { w: screen.width, h: screen.height, vw: innerWidth, vh: innerHeight, dpr: devicePixelRatio },
      layout: d.activeLayout, layoutName: d.layouts[d.activeLayout]?.name, layoutOverride: !!LS('layout'), theme: d.theme, themeOverride: !!LS('theme'),
      clock: $('#btnClock').classList.contains('on'), dim: +LS('dim') || 0, expanded: !!document.querySelector('#expand.on'), visible: !document.hidden, awake: awakeMode, awakeWanted: awakeWanted(), secure: window.isSecureContext };
  }
  let lastDeck = '';
  function reportDeck(force) { const st = deckState(), sig = JSON.stringify(st); if (force || sig !== lastDeck) { lastDeck = sig; GPC.send(force ? 'hello' : 'deckState', st); } }
  GPC.on('connection', c => { if (c) reportDeck(true); });
  setInterval(() => reportDeck(false), 2000);
  document.addEventListener('visibilitychange', () => reportDeck(false));
  GPC.on('deck', m => {
    const v = m.value;
    switch (m.action) {
      case 'layout': LSset('layout', v); renderLayout(true); GPC.toast('Layout: ' + (D().layouts[D().activeLayout]?.name || '')); break;
      case 'sharedLayout': LSset('layout', null); LSset('theme', null); GPC.applyTheme(D()); renderLayout(true); GPC.toast('Using the shared layout'); break;
      case 'theme': LSset('theme', v); GPC.applyTheme(D()); renderLayout(true); break;
      case 'clock': manualClock = !!v; idleCheck(); break;
      case 'expand': GPC.expand(v, null, { hold: 'time', seconds: 8 }); break;
      case 'notifyTest': GPC.emit('notify', { id: -2, app: 'Deck control', title: 'Test from your PC', body: 'Notifications slide in like this.', time: new Date().toISOString(), images: [], source: 'companion' }); break;
      case 'dim': LSset('dim', String(Math.max(0, Math.min(.85, +v || 0)))); dimEl.style.opacity = +LS('dim'); break;
      case 'identify': GPC.toast('This is “' + deckState().name + '”'); stage.animate([{ filter: 'brightness(1.8)' }, { filter: 'none' }], { duration: 900, iterations: 2 }); break;
      case 'rename': LSset('deckName', String(v || '').slice(0, 40) || null); break;
      case 'awake': LSset('awake', v ? '1' : '0'); applyAwake().then(() => reportDeck(false)); GPC.toast(v ? 'Keeping the screen awake' : 'Screen can sleep normally'); break;
      case 'reload': location.reload(); return;
    }
    reportDeck(false);
  });

  // ---------------- boot ----------------
  GPC.on('ready', () => { GPC.applyTheme(D()); applyBg(); applyBurn(); renderLayout(true); chrome(); approvals(); });
  GPC.on('config', () => { GPC.applyTheme(D()); applyBg(); applyBurn(); renderLayout(); chrome(); });
  if (preview) {
    addEventListener('message', e => {
      if (e.origin !== location.origin || !e.data || e.data.type !== 'preview') return;
      previewDisplay = Object.assign(GPC.defaultDisplay(), e.data.display);
      previewDisplay.clock = Object.assign(GPC.defaultDisplay().clock, previewDisplay.clock || {});
      GPC.display = () => previewDisplay;
      GPC.applyTheme(previewDisplay); renderLayout();
      if (e.data.expand) GPC.expand(e.data.expand, null, { hold: 'time', seconds: 6 });
      if (e.data.clock !== undefined) { manualClock = e.data.clock; idleCheck(); }
      if (e.data.notify) GPC.emit('notify', { id: -999, app: 'Discord', title: 'Preview notification', body: 'This is how notifications slide in.', time: new Date().toISOString(), images: [] });
    });
  }
  GPC.start();
})();
