// Second Hunt Music Studio, DAW parts (docs/MUSIC_MAKER.md "The studio"): the arrangement's rows (tracks, return
// tracks, master), the track column on the right with its mixer controls, automation lanes (mixer, effects, DS lanes,
// tempo), selection, the clipboard (notes, clips, time ranges, tracks, effects) and right-click menus.
// Loaded before app.js; everything here runs after boot, so app.js's globals are there by then.
'use strict';

let devTypes = {};                     // effect device type -> { label, help, params: [{ key, label, min, max, def, unit, log, kind, choices }] }
let defaultReturns = [];
let maxReturns = 8;
const ADDH = 30;                       // the "+ Track / + Return" row
let rowsCache = [], rowsHeight = 0;
const minis = [];                      // header knobs, refreshed while automation plays
const letter = i => String.fromCharCode(65 + i);

// ------------------------------------------------------------------------------------------------------------ rows
function trackH() {
  return 44 + (view.showMix ? 22 : 0) + (view.showSends && song.returns.length ? 22 : 0) + (view.auto ? 24 : 0);
}
function rowList() {
  const r = song.tracks.map((t, i) => ({ kind: 't', i, obj: t }));
  r.push({ kind: 'add' });
  song.returns.forEach((x, i) => r.push({ kind: 'r', i, obj: x }));
  r.push({ kind: 'm', obj: song.master });
  return r;
}
function layoutRows() {
  TH = trackH();
  let y = 0;
  rowsCache = rowList().map((r, n) => { r.n = n; r.y = y; r.h = r.kind === 'add' ? ADDH : TH; y += r.h; return r; });
  rowsHeight = y;
}
const rowId = r => r.kind === 't' ? `t${r.i}` : r.kind === 'r' ? `r${r.i}` : r.kind;
const rowTop = r => RH + r.y - view.sy;            // on the arrangement canvas
const trackRow = i => rowsCache.find(r => r.kind === 't' && r.i === i);
function rowAtY(y) {                               // canvas y
  const yy = y - RH + view.sy;
  return rowsCache.find(r => yy >= r.y && yy < r.y + r.h) || null;
}
function selRow() {
  if (sel.kind === 'r') return rowsCache.find(r => r.kind === 'r' && r.i === sel.ret) || null;
  if (sel.kind === 'm') return rowsCache.find(r => r.kind === 'm') || null;
  return trackRow(sel.track) || null;
}
function isSelRow(r) {
  return r.kind === 't' ? sel.kind === 't' && r.i === sel.track : r.kind === 'r' ? sel.kind === 'r' && r.i === sel.ret : r.kind === 'm' && sel.kind === 'm';
}
function selectRow(r) {
  if (!r || r.kind === 'add') return;
  if (r.kind === 't') { sel.kind = 't'; selectTrack(r.i); return; }
  const changed = sel.kind !== r.kind || (r.kind === 'r' && sel.ret !== r.i);
  sel.kind = r.kind;
  if (r.kind === 'r') sel.ret = r.i;
  markHeaders();
  if (changed) { buildDevice(); buildMixerIfShown(); }
  if (view.tab === 'roll') switchTab('track'); // a return's effects (or the master) show in the device panel
  draw();
}
function scrollMax() { return Math.max(0, rowsHeight + 20 - (acv.H - RH)); }

// ------------------------------------------------------------------------------------------------- automation lanes
// a row's automatable knobs: the mixer (ours, live), the DS lanes (compiled into the sequence) and the song tempo
function laneDefs(r) {
  const L = [];
  const add = (key, label, group, min, max, def, extra = {}) => L.push({ key, label, group, min, max, def, ...extra });
  const sendLanes = skip => song.returns.forEach((x, j) => { if (j !== skip) add(`send:${j}`, `Send ${letter(j)} (${x.name})`, 'Mixer', 0, 1, 0, { fmt: fmtPct }); });
  if (r.kind === 't') {
    add('volumeDb', 'Volume', 'Mixer', -60, 6, 0, { fmt: fmtDb });
    add('pan', 'Pan', 'Mixer', -1, 1, 0, { fmt: fmtPan });
    sendLanes(-1);
    add('eq.lowCutHz', 'EQ low cut', 'Mixer', 0, 2000, 0, { fmt: v => v > 0 ? `${Math.round(v)} Hz` : 'off' });
    add('eq.low', 'EQ low', 'Mixer', -24, 24, 0, { fmt: fmtSignedDb });
    add('eq.mid', 'EQ mid', 'Mixer', -24, 24, 0, { fmt: fmtSignedDb });
    add('eq.midHz', 'EQ mid freq', 'Mixer', 100, 10000, 1200, { log: true, fmt: v => `${Math.round(v)} Hz` });
    add('eq.high', 'EQ high', 'Mixer', -24, 24, 0, { fmt: fmtSignedDb });
    deviceLanes(r.obj.devices || [], add);
    add('ds:volume', 'Volume (DS lane)', 'DS sequence', 0, 127, 127, { seq: true });
    add('ds:expression', 'Expression', 'DS sequence', 0, 127, 127, { seq: true });
    add('ds:pan', 'Pan (DS lane)', 'DS sequence', -64, 63, 0, { seq: true });
    add('ds:pitch', 'Pitch bend', 'DS sequence', -128, 127, 0, { seq: true });
    add('tempo', 'Song tempo (BPM)', 'Song', 20, 400, song.tempo, { seq: true });
  } else if (r.kind === 'r') {
    add('volumeDb', 'Volume', 'Mixer', -60, 6, 0, { fmt: fmtDb });
    add('pan', 'Pan', 'Mixer', -1, 1, 0, { fmt: fmtPan });
    sendLanes(r.i);
    deviceLanes(r.obj.devices, add);
  } else if (r.kind === 'm') {
    add('volumeDb', 'Volume', 'Master', -60, 6, -3, { fmt: fmtDb });
    add('tempo', 'Song tempo (BPM)', 'Song', 20, 400, song.tempo, { seq: true });
  }
  return L;
}
// an effect chain's knobs (a track's or a return's): "dev:<index>:<key>", grouped per effect
function deviceLanes(devices, add) {
  devices.forEach((d, di) => {
    const ty = devTypes[d.type];
    if (!ty) return;
    for (const p of ty.params) if (p.kind === 'range')
      add(`dev:${di}:${p.key}`, `${ty.label} ${p.label}`, `${di + 1}. ${ty.label}`, p.min, p.max, p.def, { log: p.log, fmt: v => fmtParam(p, v) });
  });
}
function laneDef(r, key) { const L = laneDefs(r); return L.find(l => l.key === key) || L[0]; }
function laneStore(r, create) {
  if (r.kind === 't') return r.obj.automation.mix ||= {};
  if (r.kind === 'r') return r.obj.automation ||= {};
  return song.master.automation ||= {};
}
function pointsOf(r, key, create) {
  if (!r || !key) return null;
  if (key === 'tempo') return song.tempoPoints;
  if (key.startsWith('ds:')) return r.kind === 't' ? r.obj.automation[key.slice(3)] : null;
  const store = laneStore(r);
  if (!store[key] && create) store[key] = [];
  return store[key] || null;
}
function pruneLanes(r) {
  if (!r || r.kind === 'add') return;
  const store = laneStore(r);
  for (const k of Object.keys(store)) if (!store[k]?.length) delete store[k];
}
const automated = (r, key) => (pointsOf(r, key, false)?.length || 0) > 0;
// the knob's own value (what plays where a lane has no points)
function staticValue(r, key) {
  const o = r.obj;
  if (key === 'tempo') return song.tempo;
  if (key.startsWith('ds:')) return laneDef(r, key).def;
  if (key === 'volumeDb') return o.volumeDb;
  if (key === 'pan') return o.pan ?? 0;
  if (key.startsWith('send:')) return o.sends?.[+key.slice(5)] ?? 0;
  if (key.startsWith('eq.')) return o.eq[key.slice(3)];
  if (key.startsWith('dev:')) { const [, d, p] = key.split(':'); return o.devices?.[+d]?.params[p] ?? 0; }
  return 0;
}
function valueAtLog(points, tick, fallback, log) {
  if (!points?.length) return fallback;
  const s = [...points].sort((a, b) => a.tick - b.tick);
  if (tick <= s[0].tick) return s[0].value;
  for (let i = 1; i < s.length; i++) {
    if (tick > s[i].tick) continue;
    const a = s[i - 1], b = s[i];
    if (b.tick === a.tick) return b.value;
    const f = (tick - a.tick) / (b.tick - a.tick);
    return log && a.value > 0 && b.value > 0 ? a.value * Math.pow(b.value / a.value, f) : a.value + (b.value - a.value) * f;
  }
  return s[s.length - 1].value;
}
function laneValue(r, key, tick) {
  if (key === 'tempo') return tempoAt(tick);
  const d = laneDef(r, key);
  return valueAtLog(pointsOf(r, key, false), tick, staticValue(r, key), d.log);
}
function laneChanged(key) {
  if (key === 'tempo' || key.startsWith('ds:')) seqChanged();
  else { mixChanged(); draw(); }
  refreshMinis();
  refreshAsliders();
  if (view.tab === 'roll') buildRollLanes();
}
// 0..1 up the lane, and back
function laneNorm(d, v) {
  if (d.log && d.min > 0) return Math.log(v / d.min) / Math.log(d.max / d.min);
  return (v - d.min) / (d.max - d.min);
}
function laneDenorm(d, f) {
  f = clamp(f, 0, 1);
  const v = d.log && d.min > 0 ? d.min * Math.pow(d.max / d.min, f) : d.min + f * (d.max - d.min);
  return d.seq || d.key === 'tempo' ? Math.round(v) : Math.round(v * 1000) / 1000;
}
function rowLaneKey(r) {
  const k = view.rowLane[rowId(r)];
  return laneDefs(r).some(l => l.key === k) ? k : 'volumeDb';
}
// open a knob's lane in the arrangement (the knobs' "show automation" button)
function showLane(r, key) {
  if (!r) return;
  view.rowLane[rowId(r)] = key;
  if (!view.auto) toggleAutoMode(true);
  else { buildHeaders(); draw(); }
  status(`Automation: ${laneDef(r, key).label} on ${rowName(r)}. Click the line to add points, drag them, double-click to remove.`);
}
function rowName(r) { return r.kind === 't' ? r.obj.name : r.kind === 'r' ? `${letter(r.i)} ${r.obj.name}` : 'Master'; }
function toggleAutoMode(force) {
  view.auto = force ?? !view.auto;
  buildHeaders();
  syncTransport();
  draw();
  status(view.auto ? 'Automation mode (A): each row shows one lane; pick it in the track column. Click the line to add a point.' : 'Automation mode off');
}

// -------------------------------------------------------------------------------------------- track column (right)
function fmtSignedDb(v) { return `${v > 0 ? '+' : ''}${(+v).toFixed(1)} dB`; }
function fmtParam(p, v) {
  if (p.kind === 'toggle') return v >= 0.5 ? 'on' : 'off';
  if (p.kind === 'choice') return (p.choices.find(c => Math.abs(c[0] - v) < 1e-6) || p.choices[0])[1];
  if (p.unit === '%') return fmtPct(v);
  if (p.unit === 'Hz') return v >= 1000 ? `${(v / 1000).toFixed(v >= 10000 ? 1 : 2)} kHz` : `${Math.round(v)} Hz`;
  if (p.unit === 'ms') return `${Math.round(v)} ms`;
  if (p.unit === 'dB') return fmtSignedDb(v);
  if (p.unit === 'Q') return `Q ${(+v).toFixed(2)}`;
  return String(Math.round(v * 100) / 100);
}
// a small drag-to-set value box (an Ableton-style number knob): drag up/right to raise, Shift for fine, double-click resets
function mini(label, r, key, obj, prop, spec, tip) {
  const fill = el('div', { class: 'fill' });
  const txt = el('span', { class: 'tx' });
  const box = el('span', { class: 'mini', title: `${tip || label}: drag to change (Shift = fine), double-click resets` }, fill, el('span', { class: 'lb' }, label), txt);
  const m = { box, fill, txt, r, key, obj, prop, spec };
  minis.push(m);
  updateMini(m);
  box.addEventListener('pointerdown', e => {
    e.stopPropagation();
    if (e.button !== 0) return;
    if (automated(r, key)) { showLane(r, key); return; } // it follows its lane: open the lane to edit it
    pushUndo();
    try { box.setPointerCapture(e.pointerId); } catch { }
    const x0 = e.clientX, y0 = e.clientY, f0 = laneNorm(spec, obj[prop]);
    let moved = false;
    const mv = ev => {
      const d = ((ev.clientX - x0) - (ev.clientY - y0)) / (ev.shiftKey ? 600 : 120);
      if (!moved && Math.abs(d) < 0.003) return;
      moved = true;
      obj[prop] = laneDenorm(spec, f0 + d);
      refreshMinis();
      mixChanged();
    };
    const up = () => {
      box.removeEventListener('pointermove', mv);
      if (!moved) undoStack.pop();
      else refreshAsliders();
    };
    box.addEventListener('pointermove', mv);
    box.addEventListener('pointerup', up, { once: true });
  });
  box.addEventListener('dblclick', e => {
    e.stopPropagation();
    if (automated(r, key)) return;
    pushUndo();
    obj[prop] = spec.def;
    refreshMinis();
    refreshAsliders();
    mixChanged();
  });
  box.addEventListener('contextmenu', e => {
    e.preventDefault();
    e.stopPropagation();
    const pts = pointsOf(r, key, false);
    menu(e.clientX, e.clientY, [
      { label: `Show ${laneDef(r, key)?.label || label} automation`, key: 'A', fn: () => showLane(r, key) },
      { label: 'Clear its automation', off: !pts?.length, fn: () => { pushUndo(); pts.length = 0; pruneLanes(r); buildHeaders(); refreshAsliders(); laneChanged(key); } },
      { label: 'Reset to default', off: automated(r, key), fn: () => { pushUndo(); obj[prop] = spec.def; refreshMinis(); refreshAsliders(); mixChanged(); } },
    ]);
  });
  return box;
}
function updateMini(m) {
  const auto = automated(m.r, m.key);
  const v = auto ? laneValue(m.r, m.key, playhead) : m.obj[m.prop];
  m.box.classList.toggle('auto', auto);
  m.txt.textContent = (m.spec.fmt || String)(v);
  const f = clamp(laneNorm(m.spec, v), 0, 1);
  if (m.spec.min < 0 && m.spec.max > 0 && m.key === 'pan') { // centre-out for balance
    m.fill.style.left = `${Math.min(f, 0.5) * 100}%`;
    m.fill.style.width = `${Math.abs(f - 0.5) * 100}%`;
  } else { m.fill.style.left = '0'; m.fill.style.width = `${f * 100}%`; }
}
function refreshMinis() { for (const m of minis) if (m.box.isConnected) updateMini(m); }

function buildHeaders() {
  layoutRows();
  const box = $('#theadsIn');
  box.textContent = '';
  for (let i = minis.length - 1; i >= 0; i--) if (!minis[i].box.isConnected) minis.splice(i, 1); // (the mixer's stay)
  for (const r of rowsCache) box.append(headerFor(r));
  box.style.transform = `translateY(${-view.sy}px)`;
  for (const b of document.querySelectorAll('#thbar button[data-sec]')) b.classList.toggle('on', !!view[b.dataset.sec]);
}
function headerFor(r) {
  if (r.kind === 'add') {
    const add = el('div', { class: 'th add', style: `top:${r.y}px;height:${r.h}px` },
      el('button', { title: 'Add a MIDI track (or drop an instrument here)', onclick: () => addTrack(), disabled: song.tracks.length >= 16 }, '+ Track'),
      el('button', { title: 'Add a return track: an effect bus the tracks send to', onclick: () => addReturn('reverb'), disabled: song.returns.length >= maxReturns }, '+ Return'));
    dropTarget(add, inst => addTrack(inst));
    return add;
  }
  const o = r.obj, isT = r.kind === 't', isR = r.kind === 'r', isM = r.kind === 'm';
  const color = isM ? '#e0a54f' : o.color;
  const h = el('div', { class: `th k${r.kind}` + (isSelRow(r) ? ' sel' : ''), 'data-row': rowId(r), style: `top:${r.y}px;height:${r.h}px;--c:${color}` }); // its colour: the strip by the clips and a tint
  if (isT) h.dataset.i = r.i;
  if (isR) h.dataset.r = r.i;
  const name = el('span', { class: 'nm', title: isM ? 'The master output' : 'Double-click to rename' }, isR ? `${letter(r.i)}  ${o.name}` : isM ? 'Master' : o.name);
  const r1 = el('div', { class: 'r1' });
  if (!isM) {
    const act = el('button', { class: 'act' + (o.mute ? '' : ' on'), title: `Track on/off (mute${isT ? ', M' : ''}). Lit = playing` }, isT ? String(r.i + 1) : letter(r.i));
    act.onclick = () => { pushUndo(); o.mute = !o.mute; buildHeaders(); buildMixerIfShown(); mixChanged(); };
    r1.append(act);
  }
  r1.append(name);
  if (isT || isR) {
    const s = el('button', { class: 's' + (o.solo ? ' on' : ''), title: isR ? 'Solo this return: hear only its effect (the tracks keep sending to it). Ctrl+click: add to the soloed ones' : 'Solo (Ctrl+click: add to the soloed tracks)' }, 'S');
    s.onclick = e => toggleSolo(o, e);
    r1.append(s);
  }
  if (isT) {
    const arm = el('button', { class: 'arm' + (view.arm === r.i ? ' on' : ''), title: 'Arm: record and play the keys/MIDI into this track (off: the selected track)' }, '●');
    arm.onclick = () => { view.arm = view.arm === r.i ? -1 : r.i; buildHeaders(); status(view.arm >= 0 ? `Keys and recording go to "${o.name}"` : 'Keys and recording go to the selected track'); };
    r1.append(arm);
  }
  const more = el('button', { class: 'more', title: 'Track menu (or right-click the header)' }, '⋯');
  more.onclick = e => { const b = more.getBoundingClientRect(); rowMenu(r, b.left, b.bottom); e.stopPropagation(); };
  r1.append(more);
  h.append(r1);
  const sub = isT ? instName(o.instrument) + (o.devices?.length ? `  ›  ${chainName(o)}` : '') : isR ? (o.devices.map(d => devTypes[d.type]?.label || d.type).join(' › ') || 'no effects (add one in the device panel)') : `${song.master.limiter ? 'limiter' : 'no limiter'}, ${song.master.quality === 'ds' ? 'DS 32 kHz' : 'HQ 48 kHz'}`;
  h.append(el('div', { class: 'ins', title: sub }, sub), el('div', { class: 'meter' }, el('div', { id: isT ? `tm${r.i}` : isR ? `tm${18 + r.i}` : 'tm16' })));
  if (view.showMix) {
    const row = el('div', { class: 'r2' }, mini('Vol', r, 'volumeDb', o, 'volumeDb', { min: -60, max: 6, def: isM ? -3 : 0, fmt: fmtDb }, 'Volume'));
    if (!isM) row.append(mini('Pan', r, 'pan', o, 'pan', { min: -1, max: 1, def: 0, fmt: fmtPan }, 'Balance'));
    h.append(row);
  }
  if (view.showSends && song.returns.length && !isM) {
    const row = el('div', { class: 'r2 sends' });
    song.returns.forEach((x, j) => {
      if (isR && j === r.i) return;
      row.append(mini(letter(j), r, `send:${j}`, o.sends, j, { min: 0, max: 1, def: 0, fmt: fmtPct }, `Send to ${letter(j)} ${x.name}`));
    });
    h.append(row);
  }
  if (view.auto) {
    const s = el('select', { class: 'lane', title: 'Which knob this row\'s automation lane shows' });
    let group = null, og = null;
    for (const l of laneDefs(r)) {
      if (l.group !== group) { group = l.group; og = el('optgroup', { label: group }); s.append(og); }
      og.append(el('option', { value: l.key }, (automated(r, l.key) ? '● ' : '') + l.label));
    }
    s.value = rowLaneKey(r);
    s.onchange = () => { view.rowLane[rowId(r)] = s.value; draw(); };
    s.addEventListener('pointerdown', e => e.stopPropagation());
    const clr = el('button', { class: 'clr', title: 'Remove every point of this lane' }, '✕');
    clr.onclick = e => {
      e.stopPropagation();
      const key = rowLaneKey(r), pts = pointsOf(r, key, false);
      if (!pts?.length) return;
      pushUndo();
      pts.length = 0;
      pruneLanes(r);
      buildHeaders();
      laneChanged(key);
    };
    h.append(el('div', { class: 'r2' }, el('span', { class: 'albl' }, 'Lane'), s, clr));
  }
  h.addEventListener('pointerdown', e => {
    if (['BUTTON', 'INPUT', 'SELECT', 'OPTION'].includes(e.target.tagName)) return;
    view.focus = 'tracks';
    selectRow(r);
  });
  h.addEventListener('contextmenu', e => { e.preventDefault(); view.focus = 'tracks'; selectRow(r); rowMenu(r, e.clientX, e.clientY); });
  if (!isM) name.ondblclick = () => renameRow(r, name);
  if (isT) dropTarget(h, inst => setInstrument(r.i, inst));
  return h;
}
function renameRow(r, name) {
  const o = r.obj;
  const inp = el('input', { value: o.name });
  name.textContent = '';
  name.append(inp);
  inp.focus();
  inp.select();
  const done = () => { if (inp.value.trim() && inp.value !== o.name) { pushUndo(); o.name = inp.value.trim(); } buildHeaders(); buildDevice(); buildMixerIfShown(); autosave(); };
  inp.onblur = done;
  inp.onkeydown = e => { if (e.key === 'Enter') inp.blur(); if (e.key === 'Escape') { inp.value = o.name; inp.blur(); } e.stopPropagation(); };
}
function markHeaders() {
  for (const h of document.querySelectorAll('#theadsIn .th[data-row]')) {
    const r = rowsCache.find(x => rowId(x) === h.dataset.row);
    h.classList.toggle('sel', !!r && isSelRow(r));
  }
}

// solo, as Ableton's: a click solos just this one (tracks and returns), Ctrl+click adds it to (or takes it out of) the
// soloed ones. A soloed return plays alone while every track keeps feeding it through its sends
function toggleSolo(o, e) {
  pushUndo();
  const v = !o.solo;
  if (!e?.ctrlKey && !e?.metaKey) for (const x of [...song.tracks, ...song.returns]) x.solo = false;
  o.solo = v;
  buildHeaders();
  buildMixerIfShown();
  mixChanged();
}
const chainName = o => o.devices.map(d => devTypes[d.type]?.label || d.type).join(' › ');

// --------------------------------------------------------------------------------------------- return tracks
function newReturn(type) {
  const n = song.returns.length;
  const dev = newDevice(type);
  return { name: devTypes[type]?.label || 'Return', color: COLORS[(n + 3) % COLORS.length], volumeDb: 0, pan: 0, mute: false, solo: false, sends: new Array(n + 1).fill(0), devices: dev ? [dev] : [], automation: {} };
}
// a new effect at its defaults; on a track the reverb, delay and chorus start part wet (on a return they're all wet),
// so adding one keeps the track's own sound
const TRACK_WET = { reverb: 0.3, delay: 0.3, chorus: 0.5 };
function newDevice(type, onTrack) {
  const ty = devTypes[type];
  if (!ty) return null;
  const params = {};
  for (const p of ty.params) params[p.key] = p.def;
  if (onTrack && TRACK_WET[type] !== undefined && 'mix' in params) params.mix = TRACK_WET[type];
  return { type, on: true, params };
}
function addReturn(type, at) {
  if (song.returns.length >= maxReturns) { status(`${maxReturns} return tracks at most`, true); return; }
  pushUndo();
  const r = typeof type === 'object' ? JSON.parse(JSON.stringify(type)) : newReturn(type);
  at = at ?? song.returns.length;
  insertReturn(r, at);
  sel.kind = 'r';
  sel.ret = at;
  refreshAll();
  mixChanged();
  status(`Return ${letter(at)} "${r.name}" added: turn up a track's send ${letter(at)} to feed it`);
}
// every send list and send lane shifts with the returns
function insertReturn(r, at) {
  const n = song.returns.length;
  r.sends = (r.sends || []).slice(0, n + 1);
  while (r.sends.length < n + 1) r.sends.push(0);
  r.sends.splice(at, 0, 0);
  r.sends.length = n + 1;
  song.returns.splice(at, 0, r);
  const shift = store => {
    const next = {};
    for (const [k, v] of Object.entries(store || {})) {
      if (k.startsWith('send:') && +k.slice(5) >= at) next[`send:${+k.slice(5) + 1}`] = v; else next[k] = v;
    }
    return next;
  };
  for (const t of song.tracks) { t.sends.splice(at, 0, 0); t.automation.mix = shift(t.automation.mix); }
  song.returns.forEach((x, i) => { if (x !== r) { x.sends.splice(at, 0, 0); x.automation = shift(x.automation); } });
  r.sends[at] = 0;
}
function deleteReturn(i) {
  pushUndo();
  song.returns.splice(i, 1);
  const shift = store => {
    const next = {};
    for (const [k, v] of Object.entries(store || {})) {
      if (!k.startsWith('send:')) { next[k] = v; continue; }
      const j = +k.slice(5);
      if (j < i) next[k] = v; else if (j > i) next[`send:${j - 1}`] = v;
    }
    return next;
  };
  for (const t of song.tracks) { t.sends.splice(i, 1); t.automation.mix = shift(t.automation.mix); }
  for (const x of song.returns) { x.sends.splice(i, 1); x.automation = shift(x.automation); }
  if (sel.kind === 'r') { sel.ret = Math.min(sel.ret, song.returns.length - 1); if (sel.ret < 0) sel.kind = 't'; }
  refreshAll();
  mixChanged();
}
// a device's lanes follow it when the chain is reordered (rr: the track's or return's row)
function moveDeviceLanes(rr, from, to) {
  const store = laneStore(rr), next = {};
  for (const [k, v] of Object.entries(store)) {
    if (!k.startsWith('dev:')) { next[k] = v; continue; }
    const [, d, p] = k.split(':');
    let j = +d;
    if (to === null) { if (j === from) continue; if (j > from) j--; }
    else if (j === from) j = to; else if (j === to) j = from;
    next[`dev:${j}:${p}`] = v;
  }
  for (const k of Object.keys(store)) delete store[k];
  Object.assign(store, next);
}

// ------------------------------------------------------------------------------------------- arrangement drawing
function drawArrange() {
  if (!acv?.W || view.mode !== 'arrange') return;
  const g = acv.g, W = acv.W, H = acv.H;
  g.fillStyle = '#1e1e1e';
  g.fillRect(0, 0, W, H);
  const bar = tpBar(), beat = tpBeat();
  for (const r of rowsCache) {
    const y = rowTop(r);
    if (y > H || y + r.h < RH) continue;
    g.fillStyle = r.kind === 'add' ? '#191919' : isSelRow(r) ? '#2d2b27' : r.kind === 'r' ? '#22252b' : r.kind === 'm' ? '#2a2620' : r.i % 2 ? '#232323' : '#262626';
    g.fillRect(0, y, W, r.h);
    g.fillStyle = '#171717';
    g.fillRect(0, y + r.h - 1, W, 1);
  }
  if (song.loop) {
    g.fillStyle = 'rgba(224,165,79,0.05)';
    g.fillRect(ax(song.loopStart), RH, (song.loopEnd - song.loopStart) * view.ppt, H);
  }
  let step = beat;
  while (step * view.ppt < 10) step *= 2;
  for (let t = Math.floor(view.sx / step) * step; ax(t) < W; t += step) {
    const x = Math.round(ax(t)) + 0.5;
    g.strokeStyle = t % bar === 0 ? '#3b3b3b' : '#2b2b2b';
    g.beginPath(); g.moveTo(x, RH); g.lineTo(x, H); g.stroke();
  }
  // clips
  for (const r of rowsCache) {
    if (r.kind !== 't') continue;
    const y = rowTop(r), t = r.obj;
    if (y > H || y + r.h < RH) continue;
    t.clips.forEach((c, ci) => {
      const x0 = ax(c.start), x1 = ax(c.start + c.length);
      if (x1 < 0 || x0 > W) return;
      const col = c.color || t.color, selected = sel.clips.has(c) || (r.i === sel.track && ci === sel.clip && sel.kind === 't');
      const dim = view.auto ? 0.55 : 1;
      g.globalAlpha = dim;
      g.fillStyle = hexA(col, selected ? 0.45 : 0.3);
      g.fillRect(x0, y + 2, x1 - x0, r.h - 4);
      g.fillStyle = col;
      g.fillRect(x0, y + 2, x1 - x0, 13);
      g.fillStyle = '#151515';
      g.font = '11px Segoe UI, sans-serif';
      g.save(); g.beginPath(); g.rect(x0, y, Math.max(0, x1 - x0 - 2), r.h); g.clip();
      g.fillText(c.name || t.name, x0 + 4, y + 12);
      if (c.notes.length) {
        let lo = 127, hi = 0;
        for (const n of c.notes) { lo = Math.min(lo, n.key); hi = Math.max(hi, n.key); }
        const span = Math.max(8, hi - lo + 1), bh = r.h - 22;
        g.fillStyle = hexA('#ffffff', 0.75);
        for (const n of c.notes) {
          if (n.tick >= c.length) continue;
          const nx = ax(c.start + n.tick), nw = Math.max(1, Math.min(n.length, c.length - n.tick) * view.ppt);
          const ny = y + 17 + (hi - n.key + (span - (hi - lo + 1)) / 2) / span * bh;
          g.fillRect(nx, ny, nw, Math.max(1.5, bh / span - 0.5));
        }
      }
      g.restore();
      g.strokeStyle = selected ? '#ffffff' : hexA(col, 0.9);
      g.lineWidth = selected ? 1.5 : 1;
      g.strokeRect(x0 + 0.5, y + 2.5, x1 - x0 - 1, r.h - 5);
      g.lineWidth = 1;
      g.globalAlpha = 1;
    });
  }
  // time selection
  if (sel.range) {
    const a = rowsCache[sel.range.r0], b = rowsCache[sel.range.r1];
    if (a && b) {
      const y0 = rowTop(a), y1 = rowTop(b) + b.h;
      g.fillStyle = 'rgba(120,170,255,0.16)';
      g.fillRect(ax(sel.range.t0), y0, (sel.range.t1 - sel.range.t0) * view.ppt, y1 - y0);
      g.strokeStyle = 'rgba(140,190,255,0.8)';
      g.strokeRect(Math.round(ax(sel.range.t0)) + 0.5, y0 + 0.5, (sel.range.t1 - sel.range.t0) * view.ppt, y1 - y0 - 1);
    }
  }
  if (view.auto) for (const r of rowsCache) if (r.kind !== 'add') drawEnvelope(g, r, W, H);
  if (drag?.type === 'clipNew') {
    const r = trackRow(drag.ti), y = rowTop(r);
    const a = Math.min(drag.t0, drag.t1), b = Math.max(drag.t0, drag.t1);
    g.strokeStyle = '#e0a54f';
    g.strokeRect(ax(a) + 0.5, y + 2.5, (b - a) * view.ppt, r.h - 5);
  }
  // ruler: top half loop brace, bottom half bar numbers (click = playhead)
  g.fillStyle = '#2a2a2a';
  g.fillRect(0, 0, W, RH);
  g.fillStyle = song.loop ? '#e0a54f' : '#5a5a5a';
  g.fillRect(ax(song.loopStart), 2, (song.loopEnd - song.loopStart) * view.ppt, RH / 2 - 4);
  let bstep = 1;
  while (bstep * bar * view.ppt < 44) bstep *= 2;
  g.fillStyle = '#aaa';
  g.font = '11px Segoe UI, sans-serif';
  for (let b = Math.floor(view.sx / bar / bstep) * bstep; ax(b * bar) < W; b += bstep) {
    const x = Math.round(ax(b * bar)) + 0.5;
    g.fillRect(x, RH - 9, 1, 9);
    g.fillText(String(b + 1), x + 3, RH - 3);
  }
  g.fillStyle = '#4fa3e0';
  g.beginPath(); const sxm = ax(playStart); g.moveTo(sxm - 5, RH / 2); g.lineTo(sxm + 5, RH / 2); g.lineTo(sxm, RH / 2 + 6); g.fill();
  g.strokeStyle = '#111'; g.beginPath(); g.moveTo(0, RH - 0.5); g.lineTo(W, RH - 0.5); g.stroke();
  const px = Math.round(ax(playhead)) + 0.5;
  g.strokeStyle = play.on ? '#ffffff' : '#bbbbbb';
  g.beginPath(); g.moveTo(px, 0); g.lineTo(px, H); g.stroke();
}
function envY(r, d, v) { const top = rowTop(r) + 5; return top + (1 - clamp(laneNorm(d, v), 0, 1)) * (r.h - 10); }
function envVal(r, d, y) { const top = rowTop(r) + 5; return laneDenorm(d, 1 - (y - top) / (r.h - 10)); }
function drawEnvelope(g, r, W, H) {
  const y0 = rowTop(r);
  if (y0 > H || y0 + r.h < RH) return;
  const key = rowLaneKey(r), d = laneDef(r, key), pts = pointsOf(r, key, false) || [];
  const col = r.kind === 'm' ? '#e0a54f' : r.obj.color;
  g.save();
  g.beginPath(); g.rect(0, y0, W, r.h); g.clip();
  g.strokeStyle = pts.length ? '#ff6b5e' : hexA(col, 0.6);
  g.lineWidth = pts.length ? 1.6 : 1;
  g.setLineDash(pts.length ? [] : [4, 3]);
  g.beginPath();
  for (let x = 0; x <= W; x += 3) {
    const y = envY(r, d, laneValue(r, key, atx(x)));
    if (x === 0) g.moveTo(x, y); else g.lineTo(x, y);
  }
  g.stroke();
  g.setLineDash([]);
  g.lineWidth = 1;
  for (const p of pts) {
    const x = ax(p.tick), y = envY(r, d, p.value);
    if (x < -5 || x > W + 5) continue;
    g.fillStyle = drag?.point === p ? '#fff' : '#ff6b5e';
    g.fillRect(x - 3, y - 3, 6, 6);
  }
  g.fillStyle = 'rgba(255,255,255,0.55)';
  g.font = '10px Segoe UI, sans-serif';
  g.fillText(`${d.label}${pts.length ? '' : ' (no points: click the line)'}`, 6, y0 + r.h - 5);
  g.restore();
}

// ------------------------------------------------------------------------------------------- arrangement mouse
function clipAt(t, x) { return t.clips.findIndex(c => x >= ax(c.start) && x <= ax(c.start + c.length)); }
function arrangeDown(e) {
  view.focus = 'arrange';
  closeMenu();
  const rc = acv.getBoundingClientRect(), x = e.clientX - rc.left, y = e.clientY - rc.top;
  const t = atx(x), free = e.altKey;
  if (e.button === 2) return; // the context menu
  capture(acv, e);
  if (y < RH) {
    if (y < RH / 2) {
      const xs = ax(song.loopStart), xe = ax(song.loopEnd);
      pushUndo();
      if (Math.abs(x - xs) < 6) drag = { type: 'loopS' };
      else if (Math.abs(x - xe) < 6) drag = { type: 'loopE' };
      else if (x > xs && x < xe) drag = { type: 'loopM', t0: t, s: song.loopStart, e: song.loopEnd };
      else drag = { type: 'loopNew', t0: floorTo(t, tpBar(), free) };
      return;
    }
    drag = { type: 'scrub' };
    setPlayhead(snapTo(t, snapArr(), free));
    return;
  }
  const r = rowAtY(y);
  if (!r || r.kind === 'add') { drag = null; return; }
  if (r.kind !== 't' || sel.kind !== 't' || r.i !== sel.track) selectRow(r);
  if (view.auto && autoDown(e, r, x, y, t, free)) return;
  if (r.kind === 't' && !view.auto) {
    const tr = r.obj, ci = clipAt(tr, x);
    if (ci >= 0) { clipDown(e, r, ci, x, t); return; }
    if (view.draw) { // draw mode: drag out a new clip
      pushUndo();
      drag = { type: 'clipNew', ti: r.i, t0: floorTo(t, snapArr(), free), t1: floorTo(t, snapArr(), free) + snapArr() };
      draw();
      return;
    }
  }
  // select mode on empty space: a time selection (a click alone moves the playhead)
  if (!e.shiftKey) sel.clips.clear();
  const t0 = snapTo(Math.max(0, t), snapArr(), free);
  const base = e.shiftKey && sel.range ? sel.range : null;
  drag = { type: 'range', r0: base ? base.r0 : r.n, t0: base ? base.t0 : t0, x0: x, moved: !!base };
  if (base) { arrangeMove(e); return; }
  sel.range = null;
  if (r.kind === 't') { sel.clip = -1; syncRollTools(); }
  draw();
}
// a double-click (the browser's own dblclick, after both clicks): empty track space makes a one-bar clip there and
// opens it in the piano roll, a clip opens in the roll, an automation point goes, below the rows adds a track
function arrangeDbl(e) {
  const rc = acv.getBoundingClientRect(), x = e.clientX - rc.left, y = e.clientY - rc.top;
  if (y < RH) return;
  const r = rowAtY(y), t = atx(x);
  if (!r) { addTrack(); return; }
  if (r.kind === 'add') return;
  if (view.auto) {
    const key = rowLaneKey(r), d = laneDef(r, key), pts = pointsOf(r, key, false) || [];
    const hit = pts.find(p => Math.abs(ax(p.tick) - x) < 6 && Math.abs(envY(r, d, p.value) - y) < 6);
    if (!hit) return;
    pushUndo();
    pts.splice(pts.indexOf(hit), 1);
    pruneLanes(r);
    buildHeaders();
    laneChanged(key);
    return;
  }
  if (r.kind !== 't') return;
  const tr = r.obj, ci = clipAt(tr, x);
  if (ci >= 0) { selectTrack(r.i, ci); switchTab('roll'); focusRollOnClip(); draw(); return; }
  if (view.draw) return; // (the first click already drew a clip)
  pushUndo();
  const bar = tpBar(), start = floorTo(Math.max(0, t), bar, e.altKey);
  tr.clips.push({ name: tr.name, color: '', start, length: bar, notes: [] });
  sel.clips = new Set([tr.clips[tr.clips.length - 1]]);
  sel.range = null;
  selectTrack(r.i, tr.clips.length - 1);
  switchTab('roll');
  focusRollOnClip();
  seqChanged();
}
function clipDown(e, r, ci, x, t) {
  const tr = r.obj, c = tr.clips[ci];
  if (e.shiftKey) { // add to / take from the selection
    if (sel.clips.has(c)) sel.clips.delete(c); else sel.clips.add(c);
    selectTrack(r.i, ci);
    drag = null;
    draw();
    return;
  }
  if (!sel.clips.has(c)) sel.clips = new Set([c]);
  sel.range = null;
  pushUndo();
  let primary = c;
  if (e.ctrlKey) { // ctrl-drag copies the selected clips
    const copies = new Set();
    for (const [ti, cl] of selectedClips()) {
      const copy = JSON.parse(JSON.stringify(cl));
      song.tracks[ti].clips.push(copy);
      copies.add(copy);
      if (cl === c) primary = copy;
    }
    sel.clips = copies;
  }
  selectTrack(r.i, tr.clips.indexOf(primary));
  const items = selectedClips().map(([ti, cl]) => ({ clip: cl, start: cl.start, len: cl.length, ti }));
  if (x > ax(c.start + c.length) - 6) drag = { type: 'clipR', items, primary, t0: t, moved: e.ctrlKey };
  else drag = { type: 'clipM', items, primary, t0: t, ti0: r.i, moved: e.ctrlKey };
}
function selectedClips() {
  const out = [];
  song.tracks.forEach((t, ti) => { for (const c of t.clips) if (sel.clips.has(c)) out.push([ti, c]); });
  return out;
}
function autoDown(e, r, x, y, t, free) {
  const key = rowLaneKey(r), d = laneDef(r, key);
  let pts = pointsOf(r, key, false) || [];
  const hit = pts.find(p => Math.abs(ax(p.tick) - x) < 6 && Math.abs(envY(r, d, p.value) - y) < 6);
  if (hit) { pushUndo(); drag = { type: 'aPt', r, key, d, point: hit, pts }; return true; }
  if (view.draw) { // draw mode: paint the lane on the grid
    pushUndo();
    pts = pointsOf(r, key, true);
    drag = { type: 'aPaint', r, key, d, pts, last: null };
    autoPaint(drag, t, envVal(r, d, y), free);
    return true;
  }
  if (Math.abs(y - envY(r, d, laneValue(r, key, t))) < 8) {
    pushUndo();
    pts = pointsOf(r, key, true);
    const point = { tick: Math.max(0, snapTo(t, snapTicks(), free)), value: envVal(r, d, y) };
    pts.push(point);
    pts.sort((a, b) => a.tick - b.tick);
    drag = { type: 'aPt', r, key, d, point, pts, created: true };
    buildHeaders();
    laneChanged(key);
    return true;
  }
  return false;
}
// draw mode: each grid step the pointer crosses gets one point at the pointer's height (a step shape)
function autoPaint(dr, t, v, free) {
  const s = Math.max(1, snapTicks()), cell = Math.max(0, floorTo(t, s, free));
  if (dr.last === cell) return;
  const lo = dr.last === null ? cell : Math.min(dr.last, cell), hi = dr.last === null ? cell : Math.max(dr.last, cell);
  for (let i = dr.pts.length - 1; i >= 0; i--) if (dr.pts[i].tick >= lo && dr.pts[i].tick < hi + s) dr.pts.splice(i, 1);
  for (let c = lo; c <= hi; c += s) dr.pts.push({ tick: c, value: v }, { tick: c + s - 1, value: v });
  dr.pts.sort((a, b) => a.tick - b.tick);
  dr.last = cell;
  dr.moved = true;
}
function arrangeMove(e) {
  const rc = acv.getBoundingClientRect(), x = e.clientX - rc.left, y = e.clientY - rc.top;
  const t = atx(x), free = e.altKey;
  if (!drag) {
    let cur = 'default';
    if (y < RH / 2) cur = Math.abs(x - ax(song.loopStart)) < 6 || Math.abs(x - ax(song.loopEnd)) < 6 ? 'ew-resize' : 'grab';
    else if (y >= RH) {
      const r = rowAtY(y);
      if (r && view.auto && r.kind !== 'add') cur = view.draw ? 'crosshair' : 'pointer';
      else if (r?.kind === 't') {
        const c = r.obj.clips.find(c => x >= ax(c.start) && x <= ax(c.start + c.length));
        cur = c ? (x > ax(c.start + c.length) - 6 ? 'ew-resize' : 'move') : view.draw ? 'crosshair' : 'text';
      }
    }
    acv.style.cursor = cur;
    return;
  }
  const s = snapArr();
  switch (drag.type) {
    case 'scrub': setPlayhead(snapTo(Math.max(0, t), s, free)); break;
    case 'loopS': song.loopStart = clamp(snapTo(t, s, free), 0, song.loopEnd - 1); break;
    case 'loopE': song.loopEnd = Math.max(song.loopStart + 1, snapTo(t, s, free)); break;
    case 'loopM': {
      const d = snapTo(t - drag.t0, s, free), len = drag.e - drag.s;
      song.loopStart = Math.max(0, drag.s + d);
      song.loopEnd = song.loopStart + len;
      break;
    }
    case 'loopNew': {
      const a = drag.t0, b = snapTo(t, s, free);
      song.loopStart = Math.max(0, Math.min(a, b));
      song.loopEnd = Math.max(song.loopStart + s, Math.max(a, b));
      song.loop = true;
      break;
    }
    case 'clipM': {
      const minStart = Math.min(...drag.items.map(o => o.start));
      const dt = Math.max(-minStart, snapTo(t - drag.t0, s, free));
      const r = rowAtY(y);
      let dti = r?.kind === 't' ? r.i - drag.ti0 : 0;
      const tis = drag.items.map(o => o.ti);
      if (Math.min(...tis) + dti < 0 || Math.max(...tis) + dti >= song.tracks.length) dti = 0;
      for (const o of drag.items) {
        o.clip.start = o.start + dt;
        const want = o.ti + dti, from = song.tracks.findIndex(tr => tr.clips.includes(o.clip));
        if (from !== want) {
          song.tracks[from].clips.splice(song.tracks[from].clips.indexOf(o.clip), 1);
          song.tracks[want].clips.push(o.clip);
        }
      }
      const pti = song.tracks.findIndex(tr => tr.clips.includes(drag.primary));
      if (pti !== sel.track || song.tracks[pti].clips.indexOf(drag.primary) !== sel.clip) selectTrack(pti, song.tracks[pti].clips.indexOf(drag.primary));
      drag.moved = true;
      break;
    }
    case 'clipR': {
      const p = drag.items.find(o => o.clip === drag.primary) || drag.items[0];
      const d = snapTo(p.start + p.len + (t - drag.t0), s, free) - p.start - p.len;
      for (const o of drag.items) o.clip.length = Math.max(s, o.len + d);
      drag.moved = true;
      break;
    }
    case 'clipNew': drag.t1 = Math.max(drag.t0 + snapArr(), snapTo(t, snapArr(), free)); break;
    case 'range': {
      if (!drag.moved && Math.abs(x - drag.x0) < 4) return;
      drag.moved = true;
      const r = rowAtY(y);
      let r1 = r ? r.n : (y < RH ? 0 : rowsCache.length - 1);
      if (rowsCache[r1]?.kind === 'add') r1 = r1 > drag.r0 ? r1 + 1 : r1 - 1;
      r1 = clamp(r1, 0, rowsCache.length - 1);
      const t1 = snapTo(Math.max(0, t), s, free);
      sel.range = { t0: Math.min(drag.t0, t1), t1: Math.max(drag.t0, t1), r0: Math.min(drag.r0, r1), r1: Math.max(drag.r0, r1) };
      if (sel.range.t1 === sel.range.t0) sel.range.t1 = sel.range.t0 + s;
      $('#pos').textContent = `${posText(sel.range.t0)} - ${posText(sel.range.t1)}`;
      break;
    }
    case 'aPt': {
      drag.point.tick = Math.max(0, snapTo(t, snapTicks(), free));
      drag.point.value = envVal(drag.r, drag.d, y);
      status(`${drag.d.label}: ${(drag.d.fmt || String)(drag.point.value)} at ${posText(drag.point.tick)}`);
      drag.moved = true;
      break;
    }
    case 'aPaint': autoPaint(drag, t, envVal(drag.r, drag.d, y), free); break;
  }
  if (drag.type.startsWith('loop') || drag.type === 'scrub') syncTransport();
  draw();
}
function arrangeUp() {
  if (!drag) return;
  const d = drag;
  drag = null;
  if (d.type === 'scrub') { if (play.on) startPlay(playhead, true); return; }
  if (d.type.startsWith('loop')) { syncTransport(); seqChanged(); return; }
  if (d.type === 'range') {
    if (!d.moved) { sel.range = null; if (!play.on) setPlayhead(d.t0); }
    else status(`Selected ${posText(sel.range.t0)} to ${posText(sel.range.t1)}: Ctrl+C copies, Ctrl+D duplicates, Delete clears, right-click for more`);
    syncTransport();
    draw();
    return;
  }
  if (d.type === 'clipNew') {
    const r = song.tracks[d.ti], a = Math.min(d.t0, d.t1), b = Math.max(d.t0, d.t1);
    r.clips.push({ name: r.name, color: '', start: a, length: Math.max(snapArr(), b - a), notes: [] });
    sel.clips = new Set([r.clips[r.clips.length - 1]]);
    selectTrack(d.ti, r.clips.length - 1);
    seqChanged();
    return;
  }
  if (d.type === 'aPt' || d.type === 'aPaint') {
    d.pts.sort((a, b) => a.tick - b.tick);
    if (!d.moved && !d.created) { undoStack.pop(); draw(); return; }
    buildHeaders();
    laneChanged(d.key);
    return;
  }
  if (d.moved) seqChanged();
  else undoStack.pop(); // a click without a move changed nothing
  draw();
}

// ------------------------------------------------------------------------------------- clipboard: copy, paste, ...
// kinds: notes (piano roll), arr (clips and/or a time range: rows of clips + lanes), track, return, device
function setClipboard(c, what) {
  clipboard = c;
  try { localStorage.setItem('shMusicStudio.clipboard', JSON.stringify(c)); } catch { }
  status(`Copied ${what}. Ctrl+V pastes${c.kind === 'arr' ? ' at the playhead on the selected track' : c.kind === 'notes' ? ' at the insert marker' : ''}; it stays copied across songs.`);
  syncEditButtons();
}
function loadClipboard() { try { clipboard = JSON.parse(localStorage.getItem('shMusicStudio.clipboard') || 'null'); } catch { clipboard = null; } }
// the part of a clip inside [t0, t1), as a clip starting at its own offset from t0
function sliceClip(c, t0, t1) {
  const a = Math.max(c.start, t0), b = Math.min(c.start + c.length, t1);
  if (b <= a) return null;
  const notes = [];
  for (const n of c.notes) {
    const abs = c.start + n.tick;
    if (abs < a || abs >= b || n.tick >= c.length) continue;
    notes.push({ ...n, tick: abs - a, length: Math.max(1, Math.min(n.length, b - abs)) });
  }
  return { ...JSON.parse(JSON.stringify(c)), start: a - t0, length: b - a, notes };
}
function laneSlice(pts, t0, t1, log) {
  if (!pts?.length) return null;
  const out = [{ tick: 0, value: valueAtLog(pts, t0, 0, log) }];
  for (const p of pts) if (p.tick > t0 && p.tick < t1) out.push({ tick: p.tick - t0, value: p.value });
  out.push({ tick: t1 - t0, value: valueAtLog(pts, t1, 0, log) });
  return out;
}
function rowLanes(r) {
  const out = {};
  if (r.kind === 't') { for (const k of ['volume', 'pan', 'pitch', 'expression']) if (r.obj.automation[k]?.length) out[`ds:${k}`] = r.obj.automation[k]; }
  for (const [k, v] of Object.entries(laneStore(r))) if (v?.length) out[k] = v;
  return out;
}
function copyRange() {
  const { t0, t1, r0, r1 } = sel.range;
  const rowsOut = [];
  for (let n = r0; n <= r1; n++) {
    const r = rowsCache[n];
    if (!r || r.kind === 'add') continue;
    const entry = { dr: n - r0, kind: r.kind, clips: [], lanes: {} };
    if (r.kind === 't') for (const c of r.obj.clips) { const s = sliceClip(c, t0, t1); if (s) entry.clips.push(s); }
    for (const [k, pts] of Object.entries(rowLanes(r))) { const sl = laneSlice(pts, t0, t1, laneDef(r, k)?.log); if (sl) entry.lanes[k] = sl; }
    rowsOut.push(entry);
  }
  return { kind: 'arr', span: t1 - t0, rows: rowsOut };
}
function copyClips() {
  const items = selectedClips();
  if (!items.length) return null;
  const minT = Math.min(...items.map(([ti]) => ti)), start = Math.min(...items.map(([, c]) => c.start));
  const end = Math.max(...items.map(([, c]) => c.start + c.length));
  const byRow = new Map();
  for (const [ti, c] of items) {
    const dr = trackRow(ti).n - trackRow(minT).n;
    if (!byRow.has(dr)) byRow.set(dr, { dr, kind: 't', clips: [], lanes: {} });
    byRow.get(dr).clips.push({ ...JSON.parse(JSON.stringify(c)), start: c.start - start });
  }
  return { kind: 'arr', span: end - start, rows: [...byRow.values()], clipsOnly: true, origin: start };
}
// make room: clips on a track lose what lies in [t0, t1) (split, trimmed or removed)
function clearTrackRange(t, t0, t1) {
  const keep = [];
  for (const c of t.clips) {
    const a = c.start, b = c.start + c.length;
    if (b <= t0 || a >= t1) { keep.push(c); continue; }
    if (a < t0) { const l = sliceClip(c, 0, t0); l.start = a; keep.push(l); }
    if (b > t1) { const r = sliceClip(c, t1, b); r.start = t1; keep.push(r); }
  }
  t.clips = keep;
}
function clearLaneRange(pts, t0, t1) {
  if (!pts) return;
  for (let i = pts.length - 1; i >= 0; i--) if (pts[i].tick >= t0 && pts[i].tick <= t1) pts.splice(i, 1);
}
function pasteArr(cb, at, baseRow) {
  const pasted = new Set();
  let lastRow = baseRow.n;
  for (const entry of cb.rows) {
    let r = rowsCache[baseRow.n + entry.dr];
    // clips only go on tracks; skip over the "+" row
    if (r?.kind === 'add') r = rowsCache[baseRow.n + entry.dr + 1];
    if (!r || r.kind === 'add') continue;
    lastRow = Math.max(lastRow, r.n);
    if (r.kind === 't' && entry.clips.length) {
      if (!cb.clipsOnly) clearTrackRange(r.obj, at, at + cb.span);
      else for (const c of entry.clips) clearTrackRange(r.obj, at + c.start, at + c.start + c.length);
      for (const c of entry.clips) { const copy = { ...JSON.parse(JSON.stringify(c)), start: at + c.start }; r.obj.clips.push(copy); pasted.add(copy); }
    }
    for (const [k, pts] of Object.entries(entry.lanes || {})) {
      const target = pointsOf(r, k, true);
      if (!target) continue;
      clearLaneRange(target, at, at + cb.span);
      for (const p of pts) target.push({ tick: at + p.tick, value: p.value });
      target.sort((a, b) => a.tick - b.tick);
    }
  }
  return { pasted, lastRow };
}
function pasteAt() { return floorTo(Math.max(0, playhead), snapArr()); }

function editCopy(cut) {
  const f = view.focus;
  if (f === 'roll') { if (copyNotes() && cut) deleteSelection(); return; }
  if (f === 'tracks') {
    const r = selRow();
    if (r?.kind === 't') setClipboard({ kind: 'track', track: JSON.parse(JSON.stringify(r.obj)) }, `track "${r.obj.name}"`);
    else if (r?.kind === 'r') setClipboard({ kind: 'return', ret: JSON.parse(JSON.stringify(r.obj)) }, `return track "${r.obj.name}"`);
    else return;
    if (cut) deleteSelection();
    return;
  }
  if (sel.range) { setClipboard(copyRange(), `${posText(sel.range.t0)} to ${posText(sel.range.t1)}`); if (cut) deleteSelection(); return; }
  const c = copyClips();
  if (c) { setClipboard(c, `${selectedClips().length} clip(s)`); if (cut) deleteSelection(); return; }
  status('Nothing selected to copy: click a clip, drag a time range, select notes or click a track header', true);
}
function editPaste() {
  if (!clipboard) { status('The clipboard is empty', true); return; }
  const k = clipboard.kind;
  if (k === 'notes') { pasteNotes(); return; }
  if (k === 'device') { pasteDevice(); return; }
  if (k === 'track') {
    if (song.tracks.length >= 16) { status('16 tracks is the most a DS song can play', true); return; }
    pushUndo();
    const t = fixTrack(JSON.parse(JSON.stringify(clipboard.track)));
    const at = sel.kind === 't' ? sel.track + 1 : song.tracks.length;
    song.tracks.splice(at, 0, t);
    if (view.arm >= at) view.arm++;
    sel.kind = 't';
    sel.track = at;
    sel.clip = t.clips.length ? 0 : -1;
    refreshAll();
    seqChanged();
    status(`Pasted track "${t.name}"`);
    return;
  }
  if (k === 'return') { addReturn(clipboard.ret, sel.kind === 'r' ? sel.ret + 1 : song.returns.length); return; }
  if (k === 'arr') {
    const base = sel.range ? rowsCache[sel.range.r0] : selRow();
    if (!base) { status('Select a track to paste onto', true); return; }
    pushUndo();
    const at = pasteAt();
    const { pasted, lastRow } = pasteArr(clipboard, at, base);
    sel.clips = pasted;
    sel.range = clipboard.clipsOnly ? null : { t0: at, t1: at + clipboard.span, r0: base.n, r1: lastRow };
    setPlayhead(at + clipboard.span);
    seqChanged();
    status(`Pasted at ${posText(at)}`);
  }
}
function editDuplicate() {
  const f = view.focus;
  if (f === 'roll') { duplicateNotes(); return; }
  if (f === 'tracks') {
    const r = selRow();
    if (r?.kind === 't') duplicateTrack(r.i);
    else if (r?.kind === 'r') addReturn(JSON.parse(JSON.stringify(r.obj)), r.i + 1);
    return;
  }
  if (sel.range) {
    const cb = copyRange(), base = rowsCache[sel.range.r0], at = sel.range.t1;
    pushUndo();
    const { pasted, lastRow } = pasteArr(cb, at, base);
    sel.clips = pasted;
    sel.range = { t0: at, t1: at + cb.span, r0: base.n, r1: lastRow };
    seqChanged();
    status(`Duplicated to ${posText(at)}`);
    return;
  }
  const cb = copyClips();
  if (!cb) { status('Select clips, a time range, notes or a track to duplicate', true); return; }
  pushUndo();
  const top = trackRow(Math.min(...selectedClips().map(([ti]) => ti)));
  const { pasted } = pasteArr(cb, cb.origin + cb.span, top);
  sel.clips = pasted;
  const first = [...pasted][0];
  const ti = song.tracks.findIndex(t => t.clips.includes(first));
  if (ti >= 0) selectTrack(ti, song.tracks[ti].clips.indexOf(first));
  seqChanged();
}
function duplicateTrack(i) {
  if (song.tracks.length >= 16) { status('16 tracks is the most a DS song can play', true); return; }
  pushUndo();
  const t = JSON.parse(JSON.stringify(song.tracks[i]));
  t.solo = false;
  song.tracks.splice(i + 1, 0, t);
  if (view.arm > i) view.arm++;
  sel.kind = 't';
  sel.track = i + 1;
  sel.clip = t.clips.length ? 0 : -1;
  refreshAll();
  seqChanged();
  status(`Duplicated "${t.name}"`);
}
function deleteSelection() {
  if (view.focus === 'roll' && sel.notes.size) {
    const c = curClip();
    pushUndo();
    c.notes = c.notes.filter(n => !sel.notes.has(n));
    sel.notes.clear();
    seqChanged();
    return;
  }
  if (view.focus === 'tracks') {
    const r = selRow();
    if (r?.kind === 't') deleteTrack(r.i);
    else if (r?.kind === 'r') deleteReturn(r.i);
    return;
  }
  if (sel.range) {
    pushUndo();
    const { t0, t1, r0, r1 } = sel.range;
    for (let n = r0; n <= r1; n++) {
      const r = rowsCache[n];
      if (!r || r.kind === 'add') continue;
      if (view.auto) { clearLaneRange(pointsOf(r, rowLaneKey(r), false), t0, t1); pruneLanes(r); }
      else if (r.kind === 't') clearTrackRange(r.obj, t0, t1);
    }
    sel.clips.clear();
    sel.clip = -1;
    syncRollTools();
    buildHeaders();
    seqChanged();
    status(view.auto ? 'Cleared the automation in the selection' : 'Cleared the selection');
    return;
  }
  const items = selectedClips();
  if (!items.length && curClip()) items.push([sel.track, curClip()]);
  if (!items.length) return;
  pushUndo();
  for (const [ti, c] of items) song.tracks[ti].clips.splice(song.tracks[ti].clips.indexOf(c), 1);
  sel.clips.clear();
  sel.clip = -1;
  sel.notes.clear();
  syncRollTools();
  seqChanged();
}
// cut the selected clips (or the current one) at the playhead
function editSplit() {
  const items = selectedClips();
  if (!items.length && curClip()) items.push([sel.track, curClip()]);
  const at = Math.round(playhead);
  const hits = items.filter(([, c]) => at > c.start && at < c.start + c.length);
  if (!hits.length) { status('Put the playhead inside a selected clip to split it (Ctrl+E)', true); return; }
  pushUndo();
  for (const [ti, c] of hits) {
    const t = song.tracks[ti], i = t.clips.indexOf(c);
    const a = sliceClip(c, c.start, at), b = sliceClip(c, at, c.start + c.length);
    a.start = c.start;
    b.start = at;
    t.clips.splice(i, 1, a, b);
  }
  sel.clips.clear();
  sel.clip = -1;
  syncRollTools();
  seqChanged();
  status(`Split ${hits.length} clip(s) at ${posText(at)}`);
}
function selectAll() {
  if (view.focus === 'roll') { const c = curClip(); if (c) { sel.notes = new Set(c.notes); draw(); } return; }
  sel.range = null;
  sel.clips = new Set(song.tracks.flatMap(t => t.clips));
  draw();
  status(`Selected all ${sel.clips.size} clips`);
}
function editTarget() {
  if (view.focus === 'roll') return sel.notes.size ? `${sel.notes.size} note(s)` : 'notes';
  if (view.focus === 'tracks') { const r = selRow(); return r && r.kind !== 'm' ? `track "${r.obj.name}"` : 'track'; }
  if (sel.range) return 'the time selection';
  const n = selectedClips().length;
  return n ? `${n} clip(s)` : 'selection';
}
function syncEditButtons() {
  const t = editTarget();
  $('#bCut').title = `Cut ${t} (Ctrl+X)`;
  $('#bCopy').title = `Copy ${t} (Ctrl+C)`;
  $('#bDup').title = `Duplicate ${t} (Ctrl+D)`;
  $('#bPaste').title = clipboard ? `Paste the copied ${clipboard.kind === 'arr' ? 'clips/range' : clipboard.kind} (Ctrl+V)` : 'Paste (Ctrl+V): nothing copied yet';
}
function copyDevice(o, di) { setClipboard({ kind: 'device', device: JSON.parse(JSON.stringify(o.devices[di])) }, `the ${devTypes[o.devices[di].type]?.label || 'effect'}`); }
// into the selected track's or return's chain, at the end
function pasteDevice() {
  const r = selRow();
  if (r?.kind !== 'r' && r?.kind !== 't') { status('Select a track or return track to paste the effect into', true); return; }
  r.obj.devices ||= [];
  if (r.obj.devices.length >= 8) { status('8 effects per track at most', true); return; }
  pushUndo();
  r.obj.devices.push(JSON.parse(JSON.stringify(clipboard.device)));
  refreshAll();
  mixChanged();
}

// ------------------------------------------------------------------------------------------------- context menus
function closeMenu() { const m = $('#ctx'); if (m) m.hidden = true; }
function menu(x, y, items) {
  const m = $('#ctx');
  m.textContent = '';
  for (const it of items) {
    if (it === '-') { m.append(el('div', { class: 'sep' })); continue; }
    if (it.colors) {
      const row = el('div', { class: 'cols' });
      for (const c of COLORS) row.append(el('span', { style: `background:${c}`, onclick: () => { closeMenu(); it.colors(c); } }));
      m.append(row);
      continue;
    }
    const d = el('div', { class: 'it' + (it.off ? ' off' : '') }, el('span', {}, it.label), el('span', { class: 'k' }, it.key || ''));
    if (!it.off) d.onclick = () => { closeMenu(); it.fn(); };
    m.append(d);
  }
  m.hidden = false;
  const w = m.offsetWidth, h = m.offsetHeight;
  m.style.left = `${clamp(x, 0, innerWidth - w - 4)}px`;
  m.style.top = `${clamp(y, 0, innerHeight - h - 4)}px`;
}
const editItems = () => [
  { label: 'Cut', key: 'Ctrl+X', fn: () => editCopy(true) },
  { label: 'Copy', key: 'Ctrl+C', fn: () => editCopy(false) },
  { label: 'Paste', key: 'Ctrl+V', fn: editPaste, off: !clipboard },
  { label: 'Duplicate', key: 'Ctrl+D', fn: editDuplicate },
  { label: 'Delete', key: 'Del', fn: deleteSelection },
];
function rowMenu(r, x, y) {
  view.focus = 'tracks';
  if (r.kind === 'm') {
    menu(x, y, [{ label: 'Show master volume automation', fn: () => showLane(r, 'volumeDb') }, { label: 'Song + master settings', fn: () => switchTab('master') }]);
    return;
  }
  const isT = r.kind === 't';
  menu(x, y, [
    { label: 'Rename', fn: () => { const n = $(`#theadsIn .th[data-row="${rowId(r)}"] .nm`); if (n) renameRow(r, n); } },
    ...editItems(),
    '-',
    isT ? { label: 'Insert track', key: '', fn: () => addTrack() } : { label: 'Insert return track', fn: () => addReturn('reverb', r.i + 1) },
    isT ? { label: 'Arm for recording', fn: () => { view.arm = r.i; buildHeaders(); } } : { label: 'Add effect...', fn: () => { switchTab('track'); } },
    { label: 'Show automation', key: 'A', fn: () => showLane(r, rowLaneKey(r)) },
    '-',
    { colors: c => { pushUndo(); r.obj.color = c; refreshAll(); autosave(); } },
  ]);
}
function clipMenu(x, y) {
  view.focus = 'arrange';
  menu(x, y, [
    ...editItems(),
    { label: 'Split at playhead', key: 'Ctrl+E', fn: editSplit },
    { label: 'Select all clips', key: 'Ctrl+A', fn: selectAll },
    '-',
    { label: 'Rename clip...', fn: () => { switchTab('roll'); $('#clipName').focus(); $('#clipName').select(); } },
    { colors: c => { pushUndo(); for (const [, cl] of selectedClips()) cl.color = c; draw(); autosave(); } },
  ]);
}
function arrangeContext(e) {
  e.preventDefault();
  const rc = acv.getBoundingClientRect(), x = e.clientX - rc.left, y = e.clientY - rc.top;
  const r = rowAtY(y);
  if (!r || r.kind === 'add' || y < RH) return;
  const t = atx(x);
  if (r.kind === 't') {
    const ci = clipAt(r.obj, x);
    if (ci >= 0) {
      const c = r.obj.clips[ci];
      if (!sel.clips.has(c)) { sel.clips = new Set([c]); sel.range = null; }
      selectTrack(r.i, ci);
      clipMenu(e.clientX, e.clientY);
      return;
    }
  }
  const inRange = sel.range && t >= sel.range.t0 && t <= sel.range.t1 && r.n >= sel.range.r0 && r.n <= sel.range.r1;
  selectRow(r);
  view.focus = 'arrange';
  const here = floorTo(Math.max(0, t), snapArr());
  menu(e.clientX, e.clientY, [
    ...(inRange ? editItems() : [{ label: `Paste here (${posText(here)})`, key: 'Ctrl+V', off: !clipboard || clipboard.kind !== 'arr', fn: () => { sel.range = null; setPlayhead(here); editPaste(); } }]),
    '-',
    ...(r.kind === 't' ? [{ label: 'Insert clip here', fn: () => { pushUndo(); const bar = tpBar(); r.obj.clips.push({ name: r.obj.name, color: '', start: floorTo(t, bar), length: bar, notes: [] }); selectTrack(r.i, r.obj.clips.length - 1); seqChanged(); } }] : []),
    { label: 'Select all clips', key: 'Ctrl+A', fn: selectAll },
    { label: view.auto ? 'Hide automation' : 'Show automation', key: 'A', fn: () => toggleAutoMode() },
  ]);
}
