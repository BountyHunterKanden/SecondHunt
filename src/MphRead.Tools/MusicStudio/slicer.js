'use strict';
// Slice editor (docs/MUSIC_MAKER.md "Slices"): cut one note out of a ROM sample and play it as an instrument of its own.
// The waveform shows the sample a key of the program plays, with the notes the server found in it (green = one clean
// pitch, orange = something else rings under it or the pitch moves). Pick a note or drag the markers: Start, End and,
// with Loop on, Loop start (the held part from Loop start to End repeats while a key is held, so the note lasts as long
// as you hold it, at any pitch). Root key + Tune put it on its note. Only these numbers go in the song.

const SW = 960, SH = 190, STRIP = 30;
const slicer = { open: false };

function sliceName(inst) {
  const s = inst.slice || {};
  if (s.name) return s.name;
  // "Results 04 slice D5": the program's bank title and number, then the note
  const p = progIndex.get(`${inst.bank}:${inst.program}`);
  const parts = p ? p.name.split(' ') : [inst.bank, String(inst.program)];
  const i = parts.findIndex(x => /^\d\d$/.test(x));
  return `${(i >= 0 ? parts.slice(0, i + 1) : parts).join(' ')} slice ${noteName(s.rootKey ?? 60)}`;
}

async function openSlicer(ti) {
  const t = song.tracks[ti];
  if (!t) return;
  const inst = t.instrument;
  if (inst.kind !== 'rom' && inst.kind !== 'slice') return;
  const s = inst.kind === 'slice' ? { ...inst.slice } : null;
  Object.assign(slicer, {
    open: true, ti, bank: inst.bank, program: inst.program, key: s ? s.sourceKey : auditionKey({ kind: 'rom', bank: inst.bank, program: inst.program }),
    data: null, rate: 0, regions: [], notes: [], m: null, drag: null, pick: -1,
    start: 0, end: 0, cutEnd: 0, loopOn: true, loopStart: -1, loopEnd: -1,
    rootKey: 60, tune: 0, fadeMs: 40, name: s?.name || '', fromSlice: s,
  });
  buildSlicer();
  await loadSlicerSource(slicer.key, !s);
  if (s) {
    slicer.start = s.start;
    slicer.end = slicer.cutEnd = s.end;
    slicer.loopOn = s.loopStart >= 0;
    slicer.loopStart = s.loopStart;
    slicer.loopEnd = s.loopStart >= 0 ? s.end : -1;
    slicer.rootKey = s.rootKey;
    slicer.tune = s.tune;
    slicer.fadeMs = s.fadeMs;
    syncSlicerFields();
    measureCut(false);
  }
}

async function loadSlicerSource(key, pickFirst) {
  const q = `bank=${encodeURIComponent(slicer.bank)}&program=${slicer.program}&key=${key}`;
  try {
    const [res, nj] = await Promise.all([api(`/api/slice/source?${q}`, undefined, true), api(`/api/slice/notes?${q}`)]);
    slicer.key = key;
    slicer.rate = +res.headers.get('X-Rate');
    slicer.regions = nj.regions || [];
    slicer.data = new Float32Array(await res.arrayBuffer());
    slicer.notes = nj.notes;
    slicer.m = null;
    slicer.pick = -1;
    fillRegionSelect();
    if (pickFirst) {
      const i = slicer.notes.findIndex(n => n.clean);
      if (i >= 0) pickNote(i, false);
      else { slicer.start = 0; slicer.end = slicer.cutEnd = slicer.data.length; slicer.loopOn = false; syncSlicerFields(); measureCut(true); }
    }
    drawSlicer();
  } catch (e) { report(e); }
}

function pickNote(i, play = true) {
  const n = slicer.notes[i];
  if (!n) return;
  slicer.pick = i;
  slicer.m = n;
  slicer.start = n.start;
  slicer.cutEnd = n.end;
  slicer.loopOn = n.loopStart >= 0;
  slicer.loopStart = n.loopStart;
  slicer.loopEnd = n.loopEnd;
  slicer.end = slicer.loopOn ? n.loopEnd : n.end;
  slicer.rootKey = n.key;
  slicer.tune = -Math.round(n.cents);
  syncSlicerFields();
  drawSlicer();
  if (play) playCut();
}

// pitch + purity of the current cut from the server; withLoop also finds a loop and takes its points and the pitch
async function measureCut(withLoop) {
  const end = slicer.loopOn ? Math.max(slicer.end, slicer.cutEnd) : slicer.end;
  const q = `bank=${encodeURIComponent(slicer.bank)}&program=${slicer.program}&key=${slicer.key}&start=${slicer.start}&end=${end}&loop=${withLoop ? 1 : 0}`;
  try {
    const m = await api(`/api/slice/measure?${q}`);
    slicer.m = m;
    if (withLoop) {
      slicer.rootKey = m.key;
      slicer.tune = -Math.round(m.cents);
      if (m.loopStart >= 0) { slicer.loopOn = true; slicer.loopStart = m.loopStart; slicer.loopEnd = slicer.end = m.loopEnd; }
      else status('No steady stretch long enough to loop in this cut: it plays once', true);
      syncSlicerFields();
    }
    showMeasure();
    drawSlicer();
  } catch (e) { report(e); }
}

function sliceInst() {
  const loop = slicer.loopOn && slicer.loopStart >= 0;
  return {
    kind: 'slice', bank: slicer.bank, program: slicer.program, duty: 4,
    slice: {
      sourceKey: slicer.key, start: Math.round(slicer.start), end: Math.round(loop ? slicer.end : slicer.cutEnd),
      loopStart: loop ? Math.round(slicer.loopStart) : -1, rootKey: slicer.rootKey, tune: slicer.tune, fadeMs: slicer.fadeMs,
      name: slicer.name,
    },
  };
}

// the raw cut, straight from the sample (no loop, no tuning), to hear what was cut
function playCut() {
  if (!slicer.data) return;
  ensureAudio();
  const a = Math.max(0, Math.round(slicer.start)), b = Math.min(slicer.data.length, Math.round(slicer.cutEnd || slicer.end));
  if (b - a < 8) return;
  const ab = ac.createBuffer(1, b - a, slicer.rate);
  ab.getChannelData(0).set(slicer.data.subarray(a, b));
  const src = ac.createBufferSource();
  src.buffer = ab;
  src.connect(outGain);
  src.start();
}

// the slice as the DS will play it, held for 'seconds' at a key (root + offset)
function playSlice(offset = 0, seconds = 2) {
  const t = defTrack(sliceInst());
  audition(t, clamp(slicer.rootKey + offset, 0, 127), 105, seconds, true);
}

function applySlice(asNew) {
  const inst = sliceInst();
  if (!inst.slice.name) inst.slice.name = sliceName(inst);
  if (asNew) {
    addTrack(inst);
    curTrack().name = inst.slice.name.slice(0, 24);
  } else {
    const t = song.tracks[slicer.ti];
    // a track still named after its sound takes the slice's name; a name the user typed stays
    const rename = t && (t.instrument.kind === 'slice' || t.name === shortName(t.instrument) || instName(t.instrument).startsWith(t.name));
    setInstrument(slicer.ti, inst);
    if (rename) song.tracks[slicer.ti].name = inst.slice.name.slice(0, 24);
  }
  refreshAll();
  autosave();
  slicer.open = false;
  closeModal();
  status(`Slice "${inst.slice.name}": plays any key; root ${noteName(inst.slice.rootKey)}${inst.slice.loopStart >= 0 ? ', holds while the key is held' : ', plays once'}`);
}

// ----------------------------------------------------------------------------------------------------------------- UI
function buildSlicer() {
  const p = progIndex.get(`${slicer.bank}:${slicer.program}`);
  const cv = el('canvas', { id: 'slcv' });
  const num = (id, min, max, step, title) => el('input', { id, type: 'number', min, max, step, title, style: 'width:64px' });
  const box = el('div', { id: 'slicer' },
    el('div', { class: 'note', style: 'max-width:none' }, `Cut one note out of ${p ? p.name : slicer.bank} and play it as its own instrument. Pick a note above the waveform (green = one clean pitch) or drag the markers. With Loop on, the part between the blue markers repeats while a key is held, so the note lasts as long as you hold it, at any pitch.`),
    el('div', { class: 'srow' }, el('span', {}, 'Sample'), el('select', { id: 'slreg', onchange: e => loadSlicerSource(+e.target.value, true) })),
    cv,
    el('div', { id: 'slinfo', class: 'srow' }),
    el('div', { class: 'srow' },
      el('span', {}, 'Root key'), num('slroot', 0, 127, 1, 'The key that plays the slice at its own pitch'), el('span', { id: 'slrootn', class: 'v' }),
      el('span', {}, 'Tune'), num('sltune', -100, 100, 1, 'Cents added to put it exactly on its key'), el('span', { class: 'v' }, 'cents'),
      el('label', { title: 'Repeat the held part while a key is held' }, el('input', { id: 'slloop', type: 'checkbox' }), ' Loop'),
      el('span', {}, 'Crossfade'), num('slfade', 0, 200, 5, 'How long the end of the loop blends into its start (ms)'), el('span', { class: 'v' }, 'ms')),
    el('div', { class: 'srow' },
      el('span', {}, 'Name'), el('input', { id: 'slname', placeholder: 'e.g. Results trumpet', style: 'width:220px' }),
      el('button', { onclick: () => measureCut(true), title: 'Read the pitch of the cut and find a loop in its held part' }, 'Find pitch + loop'),
      el('button', { onclick: playCut, title: 'The cut as it is in the sample' }, 'Play cut'),
      el('button', { onclick: () => playSlice(0), title: 'The slice at its root key, held 2 s' }, 'Play slice'),
      el('button', { onclick: () => playSlice(-12) }, '-12'), el('button', { onclick: () => playSlice(-5) }, '-5'),
      el('button', { onclick: () => playSlice(7) }, '+7'), el('button', { onclick: () => playSlice(12) }, '+12'),
      el('button', { onclick: () => playSlice(0, 6) }, 'Hold 6 s')),
    el('div', { class: 'btns' },
      el('button', { onclick: () => applySlice(true) }, 'Add as new track'),
      el('button', { class: 'on', onclick: () => applySlice(false) }, 'Use on this track')));
  modal('Slice a note', box);
  $('#modal .box').classList.add('wide');
  setupSlicerCanvas(cv);
  $('#slroot').onchange = e => { slicer.rootKey = clamp(+e.target.value | 0, 0, 127); syncSlicerFields(); };
  $('#sltune').onchange = e => { slicer.tune = clamp(+e.target.value | 0, -100, 100); syncSlicerFields(); };
  $('#slfade').onchange = e => { slicer.fadeMs = clamp(+e.target.value | 0, 0, 200); syncSlicerFields(); };
  $('#slname').onchange = e => { slicer.name = e.target.value.trim(); };
  $('#slloop').onchange = e => {
    slicer.loopOn = e.target.checked;
    if (slicer.loopOn && slicer.loopStart < 0) measureCut(true);
    else { slicer.end = slicer.loopOn ? slicer.loopEnd : slicer.cutEnd; drawSlicer(); }
  };
  const closeBtn = [...document.querySelectorAll('#modal .btns button')].find(b => b.textContent === 'Close');
  if (closeBtn) closeBtn.addEventListener('click', () => { slicer.open = false; });
}

function fillRegionSelect() {
  const s = $('#slreg');
  if (!s) return;
  s.textContent = '';
  for (const r of slicer.regions) {
    const label = `keys ${noteName(r.lowKey)}-${noteName(r.highKey)}: ${(r.frames / r.rate).toFixed(2)} s, ${r.loops ? 'loops' : 'one-shot'}`;
    s.append(el('option', { value: r.lowKey }, label));
  }
  const cur = slicer.regions.find(r => slicer.key >= r.lowKey && slicer.key <= r.highKey);
  if (cur) s.value = cur.lowKey;
  slicer.key = cur ? cur.lowKey : slicer.key;
}

function syncSlicerFields() {
  if (!$('#slroot')) return;
  $('#slroot').value = slicer.rootKey;
  $('#slrootn').textContent = noteName(slicer.rootKey);
  $('#sltune').value = slicer.tune;
  $('#slfade').value = slicer.fadeMs;
  $('#slloop').checked = slicer.loopOn && slicer.loopStart >= 0;
  $('#slname').value = slicer.name;
  showMeasure();
}

function showMeasure() {
  const box = $('#slinfo');
  if (!box) return;
  const m = slicer.m, r = slicer.rate || 1;
  const len = ((slicer.loopOn ? slicer.end : slicer.cutEnd) - slicer.start) / r;
  const cut = `Cut ${(slicer.start / r).toFixed(3)}-${((slicer.loopOn ? slicer.end : slicer.cutEnd) / r).toFixed(3)} s (${len.toFixed(2)} s)`;
  const loop = slicer.loopOn && slicer.loopStart >= 0 ? `, loop ${((slicer.end - slicer.loopStart) / r).toFixed(3)} s` : ', plays once';
  box.textContent = '';
  box.append(el('span', {}, cut + loop));
  if (m) {
    const txt = `${noteName(m.key)} ${m.cents >= 0 ? '+' : ''}${m.cents} c, ${Math.round(m.purity * 100)}% steady, other pitches ${m.strayDb <= -90 ? 'none' : m.strayDb + ' dB'}`;
    box.append(el('span', { class: m.clean ? 'ok' : 'warn' }, m.clean ? `${txt}: one clean note` : `${txt}: ${m.why}`));
  }
}

const sx = f => f / (slicer.data?.length || 1) * SW;
const sxf = x => clamp(Math.round(x / SW * (slicer.data?.length || 1)), 0, slicer.data?.length || 0);

function setupSlicerCanvas(cv) {
  const dpr = window.devicePixelRatio || 1;
  cv.width = SW * dpr; cv.height = SH * dpr;
  cv.style.width = SW + 'px'; cv.style.height = SH + 'px';
  cv.getContext('2d').setTransform(dpr, 0, 0, dpr, 0, 0);
  const markers = () => [['start', slicer.start], ['end', slicer.loopOn ? slicer.end : slicer.cutEnd], ...(slicer.loopOn && slicer.loopStart >= 0 ? [['loopStart', slicer.loopStart]] : [])];
  cv.addEventListener('pointerdown', e => {
    if (!slicer.data) return;
    const r = cv.getBoundingClientRect(), x = e.clientX - r.left, y = e.clientY - r.top;
    if (y < STRIP) {
      const i = slicer.notes.findIndex(n => x >= sx(n.start) && x <= sx(n.end));
      if (i >= 0) pickNote(i);
      return;
    }
    let best = null, bd = 8;
    for (const [k, f] of markers()) { const d = Math.abs(sx(f) - x); if (d < bd) { bd = d; best = k; } }
    if (best) { slicer.drag = best; try { cv.setPointerCapture(e.pointerId); } catch { } }
  });
  cv.addEventListener('pointermove', e => {
    const r = cv.getBoundingClientRect(), x = e.clientX - r.left;
    if (!slicer.drag) {
      cv.style.cursor = (e.clientY - r.top) < STRIP ? 'pointer' : markers().some(([, f]) => Math.abs(sx(f) - x) < 8) ? 'ew-resize' : 'default';
      return;
    }
    const f = sxf(x), min = Math.round(slicer.rate * 0.02);
    if (slicer.drag === 'start') slicer.start = clamp(f, 0, (slicer.loopOn && slicer.loopStart >= 0 ? slicer.loopStart : slicer.cutEnd) - min);
    else if (slicer.drag === 'loopStart') slicer.loopStart = clamp(f, slicer.start + min, slicer.end - min);
    else if (slicer.loopOn && slicer.loopStart >= 0) slicer.end = slicer.loopEnd = clamp(f, slicer.loopStart + min, slicer.data.length);
    else slicer.end = slicer.cutEnd = clamp(f, slicer.start + min, slicer.data.length);
    slicer.pick = -1;
    showMeasure();
    drawSlicer();
  });
  const up = () => { if (slicer.drag) { slicer.drag = null; measureCut(false); } };
  cv.addEventListener('pointerup', up);
  cv.addEventListener('pointercancel', up);
}

function drawSlicer() {
  const cv = $('#slcv');
  if (!cv) return;
  const g = cv.getContext('2d');
  g.fillStyle = '#1c1c1c';
  g.fillRect(0, 0, SW, SH);
  const d = slicer.data;
  if (!d) { g.fillStyle = '#888'; g.fillText('Loading the sample...', 10, 60); return; }
  const top = STRIP + 4, h = SH - top - 14, mid = top + h / 2;
  // the cut and the loop
  const a = sx(slicer.start), b = sx(slicer.loopOn ? slicer.end : slicer.cutEnd);
  g.fillStyle = 'rgba(224,165,79,.13)';
  g.fillRect(a, top, b - a, h);
  if (slicer.loopOn && slicer.loopStart >= 0) {
    g.fillStyle = 'rgba(79,163,224,.22)';
    g.fillRect(sx(slicer.loopStart), top, sx(slicer.end) - sx(slicer.loopStart), h);
  }
  // waveform: min/max per pixel
  g.strokeStyle = '#9fb7c9';
  g.beginPath();
  const per = d.length / SW;
  for (let x = 0; x < SW; x++) {
    let lo = 0, hi = 0;
    const i0 = Math.floor(x * per), i1 = Math.min(d.length, Math.floor((x + 1) * per) + 1);
    for (let i = i0; i < i1; i++) { const v = d[i]; if (v < lo) lo = v; if (v > hi) hi = v; }
    g.moveTo(x + 0.5, mid - hi * h / 2);
    g.lineTo(x + 0.5, mid - lo * h / 2 + 1);
  }
  g.stroke();
  // seconds
  g.fillStyle = '#777';
  g.font = '10px Consolas, monospace';
  const secs = d.length / slicer.rate;
  const stepS = secs > 6 ? 1 : secs > 2 ? 0.5 : 0.25;
  for (let s = 0; s <= secs; s += stepS) { const x = s / secs * SW; g.fillRect(x, SH - 12, 1, 4); g.fillText(`${s}s`, x + 2, SH - 3); }
  // the notes found
  g.font = '11px Segoe UI, sans-serif';
  slicer.notes.forEach((n, i) => {
    const x0 = sx(n.start), x1 = sx(n.end);
    g.fillStyle = n.clean ? (i === slicer.pick ? '#6fe0a5' : '#3f8f68') : (i === slicer.pick ? '#e0a54f' : '#8a6a38');
    g.fillRect(x0 + 1, 3, Math.max(2, x1 - x0 - 2), STRIP - 6);
    if (x1 - x0 > 22) { g.fillStyle = '#111'; g.fillText(noteName(n.key), x0 + 4, STRIP - 10); }
  });
  // markers
  const mark = (f, col, label) => {
    const x = sx(f);
    g.fillStyle = col;
    g.fillRect(x - 1, top, 2, h);
    g.fillRect(x - 5, top, 10, 5);
    g.fillText(label, x + 4, top + 14);
  };
  mark(slicer.start, '#6fe0a5', 'Start');
  if (slicer.loopOn && slicer.loopStart >= 0) { mark(slicer.loopStart, '#4fa3e0', 'Loop'); mark(slicer.end, '#4fa3e0', 'End'); }
  else mark(slicer.cutEnd, '#e05f4f', 'End');
}
