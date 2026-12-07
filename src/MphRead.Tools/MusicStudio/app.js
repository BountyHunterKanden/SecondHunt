// Second Hunt Music Studio (docs/MUSIC_MAKER.md): a DAW-style editor for MakerSong (.shsong). The server
// (MusicStudio.cs) plays the song with the game's own engine and streams PCM here; this page edits and draws.
'use strict';

const TPB = 48;                       // sequence ticks per quarter note
const RH = 30;                        // arrangement ruler height
let TH = 62;                          // a track row's height (daw.js trackH: grows with the column's sections)
const KW = 62, PRR = 20, KH = 12, VH = 58, AH = 78; // piano roll: keys width, ruler, key row, velocity, automation
const DUTY = ['12.5%', '25%', '37.5%', '50%', '62.5%', '75%', '87.5%'];
const COLORS = ['#e05f4f', '#4fa3e0', '#9b6fe0', '#e0a54f', '#6fe0a5', '#e06fb4', '#c8e04f', '#4fe0d8', '#e0844f', '#7f8ce0'];
const NOTE_NAMES = ['C', 'C#', 'D', 'D#', 'E', 'F', 'F#', 'G', 'G#', 'A', 'A#', 'B'];
const SNAPS = [['bar', 'Bar'], [96, '1/2'], [48, '1/4'], [24, '1/8'], [16, '1/8T'], [12, '1/16'], [8, '1/16T'], [6, '1/32'], [1, 'Off']];
const DELAY_BEATS = [[0.25, '1/16'], [1 / 3, '1/8 T'], [0.5, '1/8'], [0.75, '1/8 dotted'], [2 / 3, '1/4 T'], [1, '1/4'], [1.5, '1/4 dotted'], [2, '1/2'], [4, '1 bar']];
const KEYMAP = { a: 0, w: 1, s: 2, e: 3, d: 4, f: 5, t: 6, g: 7, y: 8, h: 9, u: 10, j: 11, k: 12, o: 13, l: 14, p: 15, ';': 16 };

const $ = (s, r = document) => r.querySelector(s);
const el = (tag, props = {}, ...kids) => {
  const e = document.createElement(tag);
  for (const [k, v] of Object.entries(props)) {
    if (k === 'class') e.className = v;
    else if (k === 'style') e.style.cssText = v;
    else if (k.startsWith('on')) e.addEventListener(k.slice(2), v);
    else if (k in e) e[k] = v;
    else e.setAttribute(k, v);
  }
  for (const c of kids.flat()) if (c != null) e.append(c);
  return e;
};
const clamp = (v, a, b) => Math.max(a, Math.min(b, v));
const noteName = k => NOTE_NAMES[((k % 12) + 12) % 12] + (Math.floor(k / 12) - 1);
const isBlack = k => [1, 3, 6, 8, 10].includes(((k % 12) + 12) % 12);

// ---------------------------------------------------------------------------------------------------------------- state
let lib = { banks: [] };
const progIndex = new Map();          // "BANK:n" -> program (+ bank)
let song = null;
// kind: what the track column has selected ('t' track, 'r' return, 'm' master); clips: selected clips (objects);
// range: a time selection { t0, t1, r0, r1 } over rows (rowsCache indices)
const sel = { kind: 't', track: 0, ret: 0, clip: -1, notes: new Set(), clips: new Set(), range: null };
let undoStack = [], redoStack = [];
const view = { ppt: 0.35, sx: 0, sy: 0, rppt: 1.6, rsx: 0, rsy: 0, mode: 'arrange', tab: 'roll', draw: false, follow: true, snap: 12, focus: 'arrange',
  showMix: true, showSends: true, auto: false, rowLane: {}, arm: -1, rollLane: 'volumeDb' };
let playhead = 0, playStart = 0;
const play = { on: false, gen: 0, id: 0, rate: 48000, nextTime: 0, chunks: [], sources: [], done: false, peaks: new Array(26).fill(0), voices: 0 };
const NMETER = 26;                    // 16 tracks, master L/R, 8 return tracks (MakerRenderer.PeakCount)
const meters = new Array(NMETER).fill(0);
const rec = { on: false, held: new Map(), pendingRestart: false };
const keys = { on: false, octave: 60, vel: 100, down: new Map(), phys: new Map() };
const pressed = new Set();
let ac = null, outGain = null;
let warnings = [];
let clipboard = null;

// ------------------------------------------------------------------------------------------------------------ helpers
async function api(path, body, raw) {
  const res = await fetch(path, body === undefined ? {} : { method: 'POST', body: typeof body === 'string' ? body : JSON.stringify(body) });
  if (!res.ok) throw new Error(`${path}: ${res.status} ${await res.text()}`);
  return raw ? res : res.json();
}
function status(msg, err) {
  const h = $('#hint');
  h.textContent = msg;
  h.className = err ? 'err' : '';
}
function report(e) {
  console.error(e);
  status(String(e.message || e), true);
  fetch('/api/log', { method: 'POST', body: `error: ${e.stack || e}` }).catch(() => { });
}
window.addEventListener('error', e => report(e.error || e.message));

const tpBar = () => song.beatsPerBar * TPB * 4 / song.beatUnit;
const tpBeat = () => TPB * 4 / song.beatUnit;
const snapTicks = () => view.snap === 'bar' ? tpBar() : view.snap;
const snapArr = () => Math.max(snapTicks(), tpBeat());
const snapTo = (t, s, free) => free || s <= 1 ? Math.round(t) : Math.round(t / s) * s;
const floorTo = (t, s, free) => free || s <= 1 ? Math.floor(t) : Math.floor(t / s) * s;
const curTrack = () => song.tracks[sel.track] || null;
const curClip = () => { const t = curTrack(); return t && sel.clip >= 0 ? t.clips[sel.clip] || null : null; };
const songExtent = () => Math.max(song.loopEnd, ...song.tracks.flatMap(t => t.clips.map(c => c.start + c.length)), 0) + 8 * tpBar();

function posText(t) {
  const bar = tpBar(), beat = tpBeat();
  const b = Math.floor(t / bar) + 1, bt = Math.floor((t % bar) / beat) + 1, s = Math.floor((t % beat) / (beat / 4)) + 1;
  return `${b}.${bt}.${s}`;
}
function instName(inst) {
  if (!inst) return '-';
  if (inst.kind === 'square') return `PSG pulse ${DUTY[clamp(inst.duty, 0, 6)]}`;
  if (inst.kind === 'noise') return 'PSG noise';
  if (inst.kind === 'slice') return `Slice: ${sliceName(inst)}`;
  const p = progIndex.get(`${inst.bank}:${inst.program}`);
  return p ? p.name : `${inst.bank} ${inst.program} (not in this import)`;
}
function instRange(inst) {
  if (inst?.kind === 'rom') {
    const p = progIndex.get(`${inst.bank}:${inst.program}`);
    if (p) return [p.lowKey, p.highKey, p.kind];
  }
  return [0, 127, inst?.kind || 'square'];
}
function auditionKey(inst) {
  const [lo, hi, kind] = instRange(inst);
  if (kind === 'drums' || kind === 'slices') return lo;
  if (inst.kind === 'rom') { const p = progIndex.get(`${inst.bank}:${inst.program}`); return clamp(p?.rootKey ?? 60, lo, hi); }
  if (inst.kind === 'slice') return clamp(inst.slice?.rootKey ?? 60, 0, 127);
  return 72;
}
function shortName(inst) {
  if (inst.kind === 'square') return 'Pulse';
  if (inst.kind === 'noise') return 'Noise';
  if (inst.kind === 'slice') return sliceName(inst).slice(0, 24);
  const p = progIndex.get(`${inst.bank}:${inst.program}`);
  if (!p) return 'Track';
  const parts = p.name.split(' ');
  const i = parts.findIndex(x => /^\d\d$/.test(x));
  return (i >= 0 ? parts.slice(i + 1).join(' ') : p.name).replace(/ \(x\d split\)/, '').slice(0, 18) || 'Track';
}
function defTrack(inst, name, color) {
  return {
    name: name || shortName(inst), color: color || COLORS[song ? song.tracks.length % COLORS.length : 0], instrument: { kind: 'square', bank: '', program: 0, duty: 4, ...inst },
    volumeDb: 0, pan: 0, mute: false, solo: false, sends: new Array(song?.returns?.length || 0).fill(0),
    eq: { low: 0, mid: 0, midHz: 1200, high: 0, lowCutHz: 0 }, devices: [],
    transpose: 0, bendRange: 2, priority: 64, attack: -1, decay: -1, sustain: -1, release: -1,
    vibratoDepth: 0, vibratoSpeed: 16, vibratoType: 0, vibratoRange: 1, vibratoDelay: 0,
    portamento: false, portamentoTime: 0, mono: false, clips: [], automation: { volume: [], pan: [], pitch: [], expression: [], mix: {} },
  };
}
// a track (from the song, the clipboard or another song) in today's shape, with a send per return track
function fixTrack(t, returns = song?.returns?.length || 0) {
  const d = defTrack(t.instrument || {}, t.name, t.color);
  for (const k of Object.keys(d)) if (t[k] === undefined || t[k] === null) t[k] = d[k];
  t.automation = { ...d.automation, ...t.automation };
  t.automation.mix ||= {};
  t.eq = { ...d.eq, ...t.eq };
  delete t.reverbSend; delete t.delaySend; delete t.chorusSend;
  t.sends = (t.sends || []).slice(0, returns);
  while (t.sends.length < returns) t.sends.push(0);
  for (const k of Object.keys(t.automation.mix)) if (k.startsWith('send:') && +k.slice(5) >= returns) delete t.automation.mix[k];
  for (const c of t.clips) c.notes ||= [];
  fixDevices(t.devices ||= []);
  return t;
}
function fixDevices(list) { for (const d of list) { d.params ||= {}; d.on ??= true; for (const p of devTypes[d.type]?.params || []) d.params[p.key] ??= p.def; } }
function fixSong(s) {
  s.version = 2;
  s.tracks ||= [];
  s.tempoPoints ||= [];
  s.master ||= {};
  s.master.automation ||= {};
  s.returns ||= JSON.parse(JSON.stringify(defaultReturns));
  s.loop ??= true;
  s.loopStart ??= 0;
  s.loopEnd ??= 16 * TPB;
  s.beatsPerBar ||= 4;
  s.beatUnit ||= 4;
  s.tempo ||= 120;
  const n = s.returns.length;
  for (const r of s.returns) {
    r.devices ||= [];
    r.automation ||= {};
    r.sends = (r.sends || []).slice(0, n);
    while (r.sends.length < n) r.sends.push(0);
    r.volumeDb ??= 0;
    r.pan ??= 0;
    r.solo ??= false;
    fixDevices(r.devices);
  }
  for (const t of s.tracks) fixTrack(t, n);
  return s;
}
// a song from before return tracks (version 1: fixed reverb/delay/chorus on the master) goes through the server's
// migration, so it keeps its effect settings as return tracks A-C
function isOldSong(s) {
  return !!s && ((s.version ?? 1) < 2 || !s.returns || ['reverbReturn', 'delayReturn', 'chorusReturn'].some(k => s.master?.[k] !== undefined)
    || s.tracks?.some(t => t.reverbSend !== undefined || t.delaySend !== undefined || t.chorusSend !== undefined));
}
async function upgradeSong(s) { return isOldSong(s) ? api('/api/normalize', s) : s; }

// --------------------------------------------------------------------------------------------------------- undo + edits
function pushUndo() {
  undoStack.push(JSON.stringify(song));
  if (undoStack.length > 300) undoStack.shift();
  redoStack = [];
}
function restore(json) {
  song = fixSong(JSON.parse(json));
  sel.notes.clear();
  sel.clips.clear(); // (the objects were replaced)
  if (sel.range && sel.range.r1 >= rowList().length) sel.range = null;
  if (sel.ret >= song.returns.length) { sel.ret = Math.max(0, song.returns.length - 1); if (!song.returns.length && sel.kind === 'r') sel.kind = 't'; }
  if (view.arm >= song.tracks.length) view.arm = -1;
  if (sel.track >= song.tracks.length) sel.track = Math.max(0, song.tracks.length - 1);
  const t = curTrack();
  if (!t || sel.clip >= t.clips.length) sel.clip = t && t.clips.length ? 0 : -1;
  refreshAll();
  seqChanged();
}
function doUndo() { if (!undoStack.length) return; redoStack.push(JSON.stringify(song)); restore(undoStack.pop()); status('Undo'); }
function doRedo() { if (!redoStack.length) return; undoStack.push(JSON.stringify(song)); restore(redoStack.pop()); status('Redo'); }

let saveTimer = 0, restartTimer = 0, mixTimer = 0;
function autosave() {
  clearTimeout(saveTimer);
  saveTimer = setTimeout(() => { try { localStorage.setItem('shMusicStudio.song', JSON.stringify(song)); } catch { } }, 600);
}
// notes, instruments, automation, tempo: the sequence changes, so playback restarts at the playhead
function seqChanged() {
  autosave();
  draw();
  if (!play.on) return;
  if (rec.on) { rec.pendingRestart = true; return; }
  clearTimeout(restartTimer);
  restartTimer = setTimeout(() => startPlay(playhead, true), 140);
}
// mixer and effects: applied live
function mixChanged() {
  autosave();
  if (!play.on) return;
  clearTimeout(mixTimer);
  mixTimer = setTimeout(() => api(`/api/mix?id=${play.id}`, song).catch(report), 30);
}

// -------------------------------------------------------------------------------------------------------------- audio
function ensureAudio() {
  if (!ac) {
    ac = new AudioContext({ latencyHint: 'interactive' });
    outGain = ac.createGain();
    outGain.connect(ac.destination);
  }
  if (ac.state === 'suspended') ac.resume();
}
function stopSources() {
  for (const s of play.sources) { try { s.stop(); } catch { } }
  play.sources = [];
  play.chunks = [];
}
async function startPlay(fromTick, restart) {
  ensureAudio();
  const gen = ++play.gen;
  try {
    const r = await api('/api/play', { song, fromTick: Math.max(0, Math.round(fromTick)) });
    if (gen !== play.gen) return;
    stopSources();
    play.on = true;
    play.id = r.id;
    play.rate = r.rate;
    play.done = false;
    play.nextTime = ac.currentTime + 0.06;
    play.startTick = r.tick;
    setWarnings(r.warnings);
    if (!restart) status(`Playing from ${posText(r.tick)}`);
    syncTransport();
    pump(gen);
  } catch (e) { report(e); }
}
async function pump(gen) {
  while (play.on && gen === play.gen) {
    if (play.done || play.nextTime - ac.currentTime > 0.3) {
      await new Promise(r => setTimeout(r, 25));
      if (play.done && gen === play.gen && ac.currentTime > play.nextTime + 0.05) { stopPlay(); return; }
      continue;
    }
    const frames = Math.round(play.rate * 0.1);
    let res;
    try { res = await fetch(`/api/pcm?id=${play.id}&frames=${frames}`); } catch (e) { report(e); return; }
    if (gen !== play.gen || !play.on) return;
    if (res.status === 410) return;
    const buf = await res.arrayBuffer();
    if (gen !== play.gen) return;
    const f = new Float32Array(buf), n = f.length / 2;
    const t0 = +res.headers.get('X-Tick-Start'), t1 = +res.headers.get('X-Tick-End');
    const peaks = (res.headers.get('X-Peaks') || '').split(',').map(Number);
    const voices = +res.headers.get('X-Voices');
    if (res.headers.get('X-Done') === '1') play.done = true;
    if (n > 0) {
      const ab = ac.createBuffer(2, n, play.rate);
      const L = ab.getChannelData(0), R = ab.getChannelData(1);
      for (let i = 0; i < n; i++) { L[i] = f[2 * i]; R[i] = f[2 * i + 1]; }
      const src = ac.createBufferSource();
      src.buffer = ab;
      src.connect(outGain);
      if (play.nextTime < ac.currentTime + 0.01) play.nextTime = ac.currentTime + 0.03;
      src.start(play.nextTime);
      play.sources.push(src);
      src.onended = () => { const i = play.sources.indexOf(src); if (i >= 0) play.sources.splice(i, 1); };
      play.chunks.push({ t: play.nextTime, dur: n / play.rate, t0, t1, peaks, voices });
      play.nextTime += n / play.rate;
    }
  }
}
function stopPlay() {
  const wasOn = play.on;
  play.on = false;
  play.gen++;
  stopSources();
  if (rec.on) endRecord();
  api('/api/stop', {}).catch(() => { });
  if (wasOn) playhead = playStart;
  else { playStart = 0; playhead = 0; }
  meters.fill(0);
  syncTransport();
  draw();
}
function togglePlay() { if (play.on) stopPlay(); else startPlay(playStart); }

// playhead from the chunk that is sounding now
function tickNow() {
  if (!play.on || !ac) return playhead;
  const now = ac.currentTime;
  while (play.chunks.length > 1 && play.chunks[1].t <= now) play.chunks.shift();
  const c = play.chunks[0];
  if (!c) return playhead;
  play.peaks = c.peaks;
  play.voices = c.voices;
  let span = c.t1 - c.t0;
  if (span < 0 && song.loop) span += song.loopEnd - song.loopStart;
  let t = c.t0 + clamp((now - c.t) / c.dur, 0, 1) * span;
  if (song.loop && t >= song.loopEnd) t = song.loopStart + (t - song.loopStart) % (song.loopEnd - song.loopStart);
  return now < c.t ? c.t0 : t;
}

const auditionCache = new Map();
function auditionTrackShape(t) {
  return {
    instrument: t.instrument, transpose: t.transpose, attack: t.attack, decay: t.decay, sustain: t.sustain, release: t.release,
    vibratoDepth: t.vibratoDepth, vibratoSpeed: t.vibratoSpeed, vibratoType: t.vibratoType, vibratoRange: t.vibratoRange,
    vibratoDelay: t.vibratoDelay, eq: t.eq, pan: t.pan, bendRange: t.bendRange,
  };
}
// one note on a track's sound; returns a handle whose release() fades it out (held keys). full: a one-shot sample
// plays to its end (and lets go of nothing on release), a held sound holds for seconds
// loop points inside the held part of a render (the server holds the note for `seconds`, then releases): the end sits
// late in the hold, the start is where the 10 ms before it best matches the 10 ms before the end (no click at the seam)
function findLoop(ab, seconds) {
  const rate = ab.sampleRate, L = ab.getChannelData(0);
  const holdN = Math.min(ab.length, Math.floor(seconds * rate)), W = Math.floor(rate * 0.01);
  const e = Math.floor(holdN * 0.9), s0 = Math.floor(holdN * 0.45), s1 = Math.floor(holdN * 0.75);
  if (s0 <= W || e <= s1) return null;
  let eb = 0;
  for (let i = 0; i < W; i++) eb += L[e - W + i] * L[e - W + i];
  let best = s0, bc = -2;
  for (let s = s0; s < s1; s += 2) {
    let dot = 0, ea = 0;
    for (let i = 0; i < W; i += 2) { const a = L[s - W + i]; dot += a * L[e - W + i]; ea += a * a; }
    const c = dot / Math.sqrt(ea * eb * 0.25 + 1e-12);
    if (c > bc) { bc = c; best = s; }
  }
  return [best / rate, e / rate];
}
async function audition(track, key, vel = 100, seconds = 0.45, full = false, hold = false) {
  if (!track) return null;
  ensureAudio();
  const shape = auditionTrackShape(track);
  const ck = JSON.stringify([shape, key, vel, seconds, full, song.master.quality]);
  let ab = auditionCache.get(ck);
  if (!ab) {
    try {
      const res = await api('/api/audition', { track: shape, key, velocity: vel, seconds, full, quality: song.master.quality }, true);
      const rate = +res.headers.get('X-Rate');
      const oneShot = res.headers.get('X-OneShot') === '1';
      const f = new Float32Array(await res.arrayBuffer());
      const n = f.length / 2;
      if (n === 0) return null;
      ab = ac.createBuffer(2, n, rate);
      const L = ab.getChannelData(0), R = ab.getChannelData(1);
      for (let i = 0; i < n; i++) { L[i] = f[2 * i]; R[i] = f[2 * i + 1]; }
      ab.oneShot = full && oneShot;
      if (auditionCache.size > 400) auditionCache.delete(auditionCache.keys().next().value);
      auditionCache.set(ck, ab);
    } catch (e) { report(e); return null; }
  }
  const src = ac.createBufferSource();
  const g = ac.createGain();
  g.gain.value = Math.pow(10, (track.volumeDb || 0) / 20) * 0.9;
  src.buffer = ab;
  // a held key on a sound that holds (a looping sample): loop the held part, so it sounds as long as the key is down
  if (hold && !ab.oneShot) {
    ab.loopPts ||= findLoop(ab, seconds);
    if (ab.loopPts) { src.loop = true; src.loopStart = ab.loopPts[0]; src.loopEnd = ab.loopPts[1]; }
  }
  src.connect(g);
  g.connect(outGain);
  src.start();
  return {
    src, // (the self-test checks a held key's loop)
    release() {
      if (ab.oneShot) return; // a one-shot rings out to the end of its sample, like a sampler's trigger mode
      const t = ac.currentTime;
      g.gain.setValueAtTime(g.gain.value, t);
      g.gain.linearRampToValueAtTime(0, t + 0.12);
      src.stop(t + 0.15);
    },
  };
}

// ---------------------------------------------------------------------------------------------- live note input + record
// the keys, MIDI and recording go to the armed track (the ● in its header), else to the selected one
const inputIndex = () => view.arm >= 0 && view.arm < song.tracks.length ? view.arm : sel.track;
const inputTrack = () => song.tracks[inputIndex()] || null;
async function noteOn(key, vel, source) {
  if (key < 0 || key > 127) return;
  pressed.add(key);
  const t = source === 'p' ? curTrack() : inputTrack(); // the roll's own keyboard plays the clip's track
  if (rec.on && play.on && t) rec.held.set(source + key, { key, vel, tick: tickNow() });
  const h = await audition(t, key, vel, 4, true, true);
  if (!pressed.has(key)) { h?.release(); return; }
  keys.down.set(source + key, h);
  draw();
}
function noteOff(key, source) {
  pressed.delete(key);
  const h = keys.down.get(source + key);
  keys.down.delete(source + key);
  h?.release();
  const r = rec.held.get(source + key);
  if (r) {
    rec.held.delete(source + key);
    let len = tickNow() - r.tick;
    if (len <= 0 && song.loop) len += song.loopEnd - song.loopStart;
    recordNote(r.key, r.vel, r.tick, Math.max(3, Math.round(len)));
  }
  draw();
}
function recordNote(key, vel, tick, len) {
  const ti = inputIndex(), t = song.tracks[ti];
  if (!t) return;
  tick = Math.round(tick);
  let ci = t.clips.findIndex(c => tick >= c.start && tick < c.start + c.length);
  if (ci < 0) {
    const bar = tpBar();
    t.clips.push({ name: 'Recorded', color: '', start: Math.floor(tick / bar) * bar, length: 4 * bar, notes: [] });
    ci = t.clips.length - 1;
  }
  const c = t.clips[ci];
  const note = { tick: tick - c.start, length: len, key, velocity: vel };
  c.notes.push(note);
  const bar = tpBar();
  if (note.tick + len > c.length) c.length = Math.ceil((note.tick + len) / bar) * bar;
  if (ti === sel.track) sel.clip = ci;
  autosave();
  draw();
}
function toggleRecord() {
  if (rec.on) { endRecord(); return; }
  if (!inputTrack()) { status('Add a track to record into', true); return; }
  pushUndo();
  rec.on = true;
  rec.pendingRestart = false;
  if (!keys.on) toggleKeys(true);
  if (!play.on) startPlay(playStart);
  status(`Recording into "${inputTrack().name}": play on the keys (A W S E D...) or a MIDI keyboard`);
  syncTransport();
}
function endRecord() {
  rec.on = false;
  rec.held.clear();
  syncTransport();
  if (rec.pendingRestart) { rec.pendingRestart = false; seqChanged(); }
}
function toggleKeys(force) {
  keys.on = force ?? !keys.on;
  status(keys.on ? `Computer keyboard on: A W S E D F T G Y H U J K play from ${noteName(keys.octave)}; Z/X octave, C/V velocity (${keys.vel})` : 'Computer keyboard off');
  syncTransport();
}
async function enableMidi() {
  if (!navigator.requestMIDIAccess) { status('This browser has no Web MIDI (try Chrome or Edge)', true); return; }
  try {
    const access = await navigator.requestMIDIAccess();
    const hook = () => {
      let n = 0;
      for (const input of access.inputs.values()) {
        n++;
        input.onmidimessage = m => {
          const [st, d1, d2] = m.data;
          const cmd = st & 0xF0;
          if (cmd === 0x90 && d2 > 0) noteOn(d1, d2, 'm');
          else if (cmd === 0x80 || (cmd === 0x90 && d2 === 0)) noteOff(d1, 'm');
        };
      }
      status(n ? `MIDI: ${n} input(s) connected` : 'MIDI: no keyboard found (plug one in)');
    };
    access.onstatechange = hook;
    hook();
    $('#bMidi').classList.add('on');
  } catch (e) { report(e); }
}

// ------------------------------------------------------------------------------------------------------------ browser
function buildBrowser() {
  const q = $('#search').value.trim().toLowerCase();
  const list = $('#blist');
  list.textContent = '';
  const item = (inst, label, kind, extra) => {
    const d = el('div', { class: `item kind-${kind}`, draggable: true, title: `${label}${extra ? ' - ' + extra : ''}` }, label);
    d.addEventListener('dragstart', e => { e.dataTransfer.setData('text/plain', JSON.stringify(inst)); e.dataTransfer.effectAllowed = 'copy'; });
    d.addEventListener('click', () => audition(defTrack(inst), auditionKey(inst), 105, 1, true));
    d.addEventListener('dblclick', () => setInstrument(sel.track, inst));
    return d;
  };
  const psg = el('div', { class: 'bank open' }, el('div', { class: 'bh' }, 'DS tone generators (PSG)'));
  const pitems = el('div', { class: 'items' });
  DUTY.forEach((d, i) => { const l = `PSG pulse ${d}`; if (!q || l.toLowerCase().includes(q) || 'psg square pulse'.includes(q)) pitems.append(item({ kind: 'square', duty: i }, l, 'pulse', 'any key, 6 voices at once')); });
  if (!q || 'psg noise hats'.includes(q)) pitems.append(item({ kind: 'noise' }, 'PSG noise', 'noise', 'hats and snares, 2 voices at once'));
  psg.querySelector('.bh').onclick = () => psg.classList.toggle('open');
  psg.append(pitems);
  if (pitems.childElementCount) list.append(psg);
  for (const b of lib.banks) {
    const songs = b.songs.join(', ');
    const bankHit = !q || b.title.toLowerCase().includes(q) || songs.toLowerCase().includes(q) || b.symbol.toLowerCase().includes(q);
    const progs = b.programs.filter(p => bankHit || p.name.toLowerCase().includes(q) || p.kind.includes(q));
    if (!progs.length) continue;
    const sec = el('div', { class: 'bank' + (q ? ' open' : '') }, el('div', { class: 'bh', title: `${b.symbol}: ${songs}` }, `${b.title}`));
    sec.querySelector('.bh').onclick = () => sec.classList.toggle('open');
    const items = el('div', { class: 'items' });
    for (const p of progs) {
      const nm = p.name.slice(b.title.length).trim() || p.name;
      const it = item({ kind: 'rom', bank: b.symbol, program: p.number }, nm, p.kind, `${b.symbol} ${p.number}, keys ${noteName(p.lowKey)}-${noteName(p.highKey)}, ${p.samples} sample(s)${p.sustains ? ', holds' : ', one-shot'}`);
      it.append(el('span', { class: 'k' }, `${noteName(p.lowKey)}-${noteName(p.highKey)}`));
      if (p.loop) {
        it.title += `. Not separate drums: one ${p.loop.tempo} BPM drum loop cut into ${p.loop.count} pieces, one per key; played in order on ${stepName(p.loop.stepTicks)} notes they join up again`;
        it.append(el('button', { class: 'lb', title: `A new track with the whole loop laid out: keys ${noteName(p.lowKey)} to ${noteName(p.highKey)} in order on ${stepName(p.loop.stepTicks)} notes, as the game plays it`,
          onclick: e => { e.stopPropagation(); addLoopTrack({ kind: 'rom', bank: b.symbol, program: p.number }); } }, '\u27F3 Loop'));
      }
      items.append(it);
    }
    sec.append(items);
    list.append(sec);
  }
}
function setInstrument(ti, inst) {
  const t = song.tracks[ti];
  if (!t) { addTrack(inst); return; }
  pushUndo();
  t.instrument = { kind: 'square', bank: '', program: 0, duty: 4, ...inst };
  refreshAll();
  seqChanged();
  status(`${t.name}: ${instName(t.instrument)}`);
}
function addTrack(inst) {
  if (song.tracks.length >= 16) { status('16 tracks is the most a DS song can play', true); return; }
  pushUndo();
  const t = defTrack(inst || { kind: 'square', duty: 2 });
  const bar = tpBar();
  t.clips.push({ name: t.name, color: '', start: floorTo(playhead, bar), length: 4 * bar, notes: [] });
  song.tracks.push(t);
  sel.track = song.tracks.length - 1;
  sel.clip = 0;
  sel.notes.clear();
  refreshAll();
  seqChanged();
}
// loop-slice kits (MakerLibrary.LoopSlices): the pieces in key order, one per step, which is how the game plays them
const stepName = t => ({ 96: '1/2', 48: '1/4', 32: '1/4T', 24: '1/8', 16: '1/8T', 12: '1/16', 8: '1/16T', 6: '1/32' })[t] || `${t} ticks`;
function loopOf(inst) { return inst?.kind === 'rom' ? progIndex.get(`${inst.bank}:${inst.program}`)?.loop || null : null; }
function loopClip(inst, start) {
  const p = progIndex.get(`${inst.bank}:${inst.program}`), L = p.loop, bar = tpBar();
  const notes = [];
  for (let i = 0; i < L.count; i++) notes.push({ tick: i * L.stepTicks, length: L.stepTicks, key: p.lowKey + i, velocity: 127 });
  return { name: 'Loop', color: '', start, length: Math.max(bar, Math.ceil(L.count * L.stepTicks / bar) * bar), notes };
}
function loopTempoHint(L) {
  return song.tempo === L.tempo ? 'the pieces join up at this tempo'
    : `it was made at ${L.tempo} BPM and the song is ${song.tempo} BPM, so the pieces ${song.tempo < L.tempo ? 'leave small gaps' : 'overlap'}: "Set song to ${L.tempo} BPM" in the track panel fixes that`;
}
function addLoopTrack(inst) {
  if (song.tracks.length >= 16) { status('16 tracks is the most a DS song can play', true); return; }
  const p = progIndex.get(`${inst.bank}:${inst.program}`);
  if (!p?.loop) return;
  pushUndo();
  const t = defTrack(inst, `${p.bank.title} ${String(p.number).padStart(2, '0')} loop`);
  t.clips.push(loopClip(inst, floorTo(playhead, tpBar())));
  song.tracks.push(t);
  sel.kind = 't';
  sel.track = song.tracks.length - 1;
  sel.clip = 0;
  sel.clips.clear();
  sel.notes.clear();
  refreshAll();
  seqChanged();
  status(`${t.name}: ${p.loop.count} pieces in order on ${stepName(p.loop.stepTicks)} notes; ${loopTempoHint(p.loop)}`);
}
// the loop again on this track, as a new clip after its last one
function layOutLoop(ti) {
  const t = song.tracks[ti], L = loopOf(t?.instrument);
  if (!L) return;
  pushUndo();
  const bar = tpBar();
  const end = t.clips.reduce((m, c) => Math.max(m, c.start + c.length), 0);
  t.clips.push(loopClip(t.instrument, Math.ceil(end / bar) * bar));
  sel.clip = t.clips.length - 1;
  sel.notes.clear();
  refreshAll();
  seqChanged();
  status(`${t.name}: the loop added at ${posText(t.clips[sel.clip].start)}; ${loopTempoHint(L)}`);
}
function setLoopTempo(L) {
  pushUndo();
  song.tempo = L.tempo;
  refreshAll();
  seqChanged();
  status(`Song tempo ${L.tempo} BPM: the loop's own tempo`);
}
function deleteTrack(i) {
  pushUndo();
  song.tracks.splice(i, 1);
  if (view.arm === i) view.arm = -1; else if (view.arm > i) view.arm--;
  sel.kind = 't';
  sel.clips.clear();
  sel.range = null;
  sel.track = clamp(sel.track, 0, Math.max(0, song.tracks.length - 1));
  sel.clip = curTrack()?.clips.length ? 0 : -1;
  sel.notes.clear();
  refreshAll();
  seqChanged();
}

// ------------------------------------------------------------------------------------------------------ track headers
// (the track column itself is daw.js: buildHeaders, headerFor, markHeaders)
function dropTarget(node, fn) {
  node.addEventListener('dragover', e => { e.preventDefault(); node.classList.add('drop'); });
  node.addEventListener('dragleave', () => node.classList.remove('drop'));
  node.addEventListener('drop', e => {
    e.preventDefault();
    node.classList.remove('drop');
    try { fn(JSON.parse(e.dataTransfer.getData('text/plain'))); } catch { }
  });
}
function selectTrack(i, clip) {
  const prevTrack = sel.track, prevClip = sel.clip, wasTrack = sel.kind === 't';
  sel.kind = 't';
  sel.track = i;
  const t = curTrack();
  if (clip !== undefined) sel.clip = clip;
  else if (i !== prevTrack || !t || sel.clip >= t.clips.length) sel.clip = t?.clips.length ? 0 : -1;
  if (i !== prevTrack || sel.clip !== prevClip) {
    sel.notes.clear();
    focusRollOnClip();
  }
  markHeaders();
  if (i !== prevTrack || !wasTrack) { buildDevice(); buildMixerIfShown(); buildRollLanes(); }
  syncRollTools();
  draw();
}
// -------------------------------------------------------------------------------------------------- canvases + sizing
function setupCanvas(cv) {
  const ctx = cv.getContext('2d');
  const fit = () => {
    const r = cv.getBoundingClientRect(), d = window.devicePixelRatio || 1;
    cv.width = Math.max(1, Math.round(r.width * d));
    cv.height = Math.max(1, Math.round(r.height * d));
    cv.W = r.width;
    cv.H = r.height;
    ctx.setTransform(d, 0, 0, d, 0, 0);
    draw();
  };
  new ResizeObserver(fit).observe(cv);
  cv.g = ctx;
  return cv;
}
let acv, rcv;
let drawQueued = false;
function draw() {
  if (drawQueued) return;
  drawQueued = true;
  // (the canvases' resize observer can ask for a draw before boot has loaded the song)
  requestAnimationFrame(() => { drawQueued = false; if (!song) return; drawArrange(); drawRoll(); });
}

// -------------------------------------------------------------------------------------------------------- arrangement
const ax = t => (t - view.sx) * view.ppt;
const atx = x => x / view.ppt + view.sx;
function hexA(hex, a) {
  const n = parseInt((hex || '#888888').slice(1), 16);
  return `rgba(${(n >> 16) & 255},${(n >> 8) & 255},${n & 255},${a})`;
}
let drag = null;
function capture(cv, e) { try { cv.setPointerCapture(e.pointerId); } catch { } }
function setPlayhead(t) {
  playhead = Math.max(0, Math.round(t));
  playStart = playhead;
  syncTransport();
  draw();
}

// --------------------------------------------------------------------------------------------------------- piano roll
const rx = rel => KW + (rel - view.rsx) * view.rppt;
const rtx = x => (x - KW) / view.rppt + view.rsx;
const ky = key => PRR + (127 - key) * KH - view.rsy;
const keyAt = y => 127 - Math.floor((y - PRR + view.rsy) / KH);
function rollRegions() {
  const H = rcv.H;
  const notesBottom = H - VH - AH;
  return { notesBottom, velTop: notesBottom, autoTop: notesBottom + VH, H };
}
// the roll's automation lane: any lane of the clip's track (daw.js laneDefs: mixer lanes play live, DS lanes are
// compiled into the sequence, tempo is the song's); points sit on song ticks, so a lane spans the clips
function rollRow() { return trackRow(sel.track) || { kind: 't', i: sel.track, obj: curTrack(), n: 0, y: 0, h: TH }; }
function rollLaneKey(r) { return laneDefs(r).some(l => l.key === view.rollLane) ? view.rollLane : 'volumeDb'; }
function buildRollLanes() {
  const s = $('#autoLane');
  if (!s || !song) return;
  s.textContent = '';
  if (!curTrack()) return;
  const r = rollRow();
  let group = null, og = null;
  for (const l of laneDefs(r)) {
    if (l.group !== group) { group = l.group; og = el('optgroup', { label: group }); s.append(og); }
    og.append(el('option', { value: l.key }, (automated(r, l.key) ? '● ' : '') + l.label));
  }
  s.value = rollLaneKey(r);
}
function focusRollOnClip() {
  const c = curClip();
  if (!c || !rcv?.W) return;
  const { notesBottom } = rollRegions();
  const keysIn = c.notes.map(n => n.key);
  const mid = keysIn.length ? (Math.min(...keysIn) + Math.max(...keysIn)) / 2 : auditionKey(curTrack().instrument);
  view.rsy = clamp((127 - mid) * KH - (notesBottom - PRR) / 2, 0, 128 * KH - (notesBottom - PRR));
  view.rsx = 0;
  view.rppt = clamp((rcv.W - KW - 20) / Math.max(c.length, TPB), 0.2, 12);
}
function drawRoll() {
  if (!rcv?.W || view.tab !== 'roll') return;
  const g = rcv.g, W = rcv.W;
  const { notesBottom, velTop, autoTop, H } = rollRegions();
  g.fillStyle = '#1c1c1c';
  g.fillRect(0, 0, W, H);
  const t = curTrack(), c = curClip();
  if (!t || !c) {
    g.fillStyle = '#888';
    g.font = '13px Segoe UI, sans-serif';
    g.fillText(t ? 'Select a clip, or double-click an empty spot on the track to make one.' : 'Add a track to start (drag an instrument from the left).', KW + 20, 50);
    return;
  }
  const [lo, hi, kind] = instRange(t.instrument);
  const col = c.color || t.color;
  // key rows
  g.save(); g.beginPath(); g.rect(0, PRR, W, notesBottom - PRR); g.clip();
  for (let k = 0; k < 128; k++) {
    const y = ky(k);
    if (y > notesBottom || y + KH < PRR) continue;
    const out = k + t.transpose < lo || k + t.transpose > hi;
    g.fillStyle = out ? '#151515' : isBlack(k) ? '#222' : '#292929';
    g.fillRect(KW, y, W - KW, KH);
    if (k % 12 === 0) { g.fillStyle = '#333'; g.fillRect(KW, y + KH - 1, W - KW, 1); }
  }
  // grid
  const bar = tpBar(), beat = tpBeat();
  let step = snapTicks();
  while (step * view.rppt < 6) step *= 2;
  for (let tt = Math.floor(view.rsx / step) * step; rx(tt) < W; tt += step) {
    if (tt < 0) continue;
    const x = Math.round(rx(tt)) + 0.5;
    const songT = c.start + tt;
    g.strokeStyle = songT % bar === 0 ? '#444' : songT % beat === 0 ? '#333' : '#2a2a2a';
    g.beginPath(); g.moveTo(x, PRR); g.lineTo(x, notesBottom); g.stroke();
  }
  // beyond the clip
  g.fillStyle = 'rgba(0,0,0,0.45)';
  const xe = rx(c.length);
  if (xe < W) g.fillRect(xe, PRR, W - xe, notesBottom - PRR);
  // notes
  for (const n of c.notes) {
    const x0 = rx(n.tick), x1 = rx(n.tick + n.length), y = ky(n.key);
    if (x1 < KW || x0 > W || y > notesBottom || y + KH < PRR) continue;
    const s = sel.notes.has(n);
    g.fillStyle = s ? '#ffe2b0' : hexA(col, 0.45 + n.velocity / 254);
    g.fillRect(x0 + 0.5, y + 1, Math.max(2, x1 - x0 - 1), KH - 2);
    g.strokeStyle = s ? '#fff' : 'rgba(0,0,0,0.6)';
    g.strokeRect(x0 + 0.5, y + 1.5, Math.max(2, x1 - x0 - 1), KH - 3);
  }
  if (drag?.type === 'marquee') {
    g.strokeStyle = '#e0a54f';
    g.fillStyle = 'rgba(224,165,79,0.12)';
    const x = Math.min(drag.x0, drag.x1), y = Math.min(drag.y0, drag.y1);
    g.fillRect(x, y, Math.abs(drag.x1 - drag.x0), Math.abs(drag.y1 - drag.y0));
    g.strokeRect(x + 0.5, y + 0.5, Math.abs(drag.x1 - drag.x0), Math.abs(drag.y1 - drag.y0));
  }
  // playhead
  const ph = playhead - c.start;
  if (ph >= 0 && ph <= c.length) { const x = Math.round(rx(ph)) + 0.5; g.strokeStyle = '#fff'; g.beginPath(); g.moveTo(x, PRR); g.lineTo(x, notesBottom); g.stroke(); }
  // keyboard
  g.font = '9px Segoe UI, sans-serif';
  for (let k = 0; k < 128; k++) {
    const y = ky(k);
    if (y > notesBottom || y + KH < PRR) continue;
    const out = k + t.transpose < lo || k + t.transpose > hi;
    g.fillStyle = pressed.has(k) ? '#e0a54f' : isBlack(k) ? (out ? '#0c0c0c' : '#111') : (out ? '#555' : '#ddd');
    g.fillRect(0, y, KW - 1, KH - 0.5);
    if (k % 12 === 0 || ((kind === 'drums' || kind === 'slices') && !out)) {
      g.fillStyle = isBlack(k) || out ? '#888' : '#333';
      g.fillText(noteName(k), 4, y + KH - 3);
    }
  }
  g.restore();
  // ruler
  g.fillStyle = '#2a2a2a';
  g.fillRect(0, 0, W, PRR);
  g.fillStyle = '#aaa';
  g.font = '10px Segoe UI, sans-serif';
  let lstep = beat;
  while (lstep * view.rppt < 36) lstep *= 2;
  for (let tt = Math.max(0, Math.floor(view.rsx / lstep) * lstep); rx(tt) < W; tt += lstep) {
    const x = rx(tt);
    if (x < KW) continue;
    g.fillRect(x, PRR - 6, 1, 6);
    g.fillText(posText(c.start + tt).split('.').slice(0, 2).join('.'), x + 2, PRR - 6);
  }
  g.fillStyle = '#888';
  g.fillText(kind === 'drums' ? 'drum kit' : kind === 'slices' ? 'loop slices' : `${noteName(lo)}-${noteName(hi)}`, 4, PRR - 6);
  // velocity lane
  g.fillStyle = '#202020';
  g.fillRect(0, velTop, W, VH);
  g.strokeStyle = '#111';
  g.beginPath(); g.moveTo(0, velTop + 0.5); g.lineTo(W, velTop + 0.5); g.stroke();
  g.fillStyle = '#888';
  g.fillText('Velocity', 4, velTop + 14);
  g.save(); g.beginPath(); g.rect(KW, velTop, W - KW, VH); g.clip();
  for (const n of c.notes) {
    const x = rx(n.tick), h = (n.velocity / 127) * (VH - 8);
    if (x < KW - 4 || x > W) continue;
    g.fillStyle = sel.notes.has(n) ? '#ffe2b0' : col;
    g.fillRect(x, velTop + VH - h, 3, h);
    g.fillRect(x - 2, velTop + VH - h, 7, 2);
  }
  g.restore();
  // automation lane
  const r = rollRow(), key = rollLaneKey(r), d = laneDef(r, key), pts = pointsOf(r, key, false) || [];
  const vy = v => autoTop + 6 + (1 - clamp(laneNorm(d, v), 0, 1)) * (AH - 12);
  g.fillStyle = '#1e1e1e';
  g.fillRect(0, autoTop, W, AH);
  g.strokeStyle = '#111';
  g.beginPath(); g.moveTo(0, autoTop + 0.5); g.lineTo(W, autoTop + 0.5); g.stroke();
  g.fillStyle = '#888';
  g.fillText(d.label.slice(0, 12), 4, autoTop + 14);
  g.fillText(d.seq ? '(sequence)' : '(mixer)', 4, autoTop + 26);
  if (!pts.length) { g.fillText('no points:', 4, autoTop + 40); g.fillText(view.draw ? 'drag to paint' : 'click to add', 4, autoTop + 52); }
  g.save(); g.beginPath(); g.rect(KW, autoTop, W - KW, AH); g.clip();
  g.strokeStyle = key === 'tempo' ? '#4fa3e0' : pts.length ? '#ff6b5e' : hexA(col, 0.7);
  g.lineWidth = 1.5;
  if (!pts.length) g.setLineDash([4, 3]);
  g.beginPath();
  for (let x = KW; x <= W; x += 3) {
    const y = vy(laneValue(r, key, c.start + rtx(x)));
    if (x === KW) g.moveTo(x, y); else g.lineTo(x, y);
  }
  g.stroke();
  g.setLineDash([]);
  g.lineWidth = 1;
  for (const p of pts) {
    const x = rx(p.tick - c.start), y = vy(p.value);
    g.fillStyle = drag?.point === p ? '#fff' : '#ff6b5e';
    g.fillRect(x - 3, y - 3, 6, 6);
  }
  g.restore();
}
function tempoAt(tick) {
  let tempo = song.tempo;
  for (const p of [...song.tempoPoints].sort((a, b) => a.tick - b.tick)) if (p.tick <= tick && p.tick > 0) tempo = Math.round(p.value);
  return tempo;
}
function noteAt(c, x, y) {
  const k = keyAt(y), rel = rtx(x);
  for (let i = c.notes.length - 1; i >= 0; i--) {
    const n = c.notes[i];
    if (n.key === k && rel >= n.tick && rel <= n.tick + n.length) return n;
  }
  return null;
}
// Select mode (default): click a note to select and drag it, drag empty space for a box selection, double-click to add
// or remove a note. Draw mode (B): drag paints notes along the grid at one pitch, a click on a note erases it, the
// velocity lane and the automation lane paint too.
function rollDown(e) {
  view.focus = 'roll';
  closeMenu();
  if (e.button === 2) return; // the context menu
  const t = curTrack(), c = curClip();
  if (!t || !c) return;
  const rc = rcv.getBoundingClientRect(), x = e.clientX - rc.left, y = e.clientY - rc.top;
  const { notesBottom, autoTop } = rollRegions();
  const free = e.altKey, s = snapTicks();
  capture(rcv, e);
  if (y < PRR) {
    if (x > KW) { setPlayhead(c.start + Math.max(0, snapTo(rtx(x), s, free))); drag = { type: 'rscrub' }; }
    return;
  }
  if (y < notesBottom) {
    if (x < KW) { const k = keyAt(y); drag = { type: 'key', key: k }; noteOn(k, +$('#newVel').value || 100, 'p'); return; }
    const n = noteAt(c, x, y);
    if (view.draw && !e.shiftKey) {
      pushUndo();
      if (n) { // draw mode: a click on a note erases it (and dragging on erases what it crosses)
        c.notes.splice(c.notes.indexOf(n), 1);
        sel.notes.delete(n);
        drag = { type: 'nErase', moved: true };
        draw();
        return;
      }
      drag = { type: 'nPaint', key: keyAt(y), vel: clamp(+$('#newVel').value || 100, 1, 127), moved: false };
      paintNote(drag, c, rtx(x), free);
      return;
    }
    if (n) {
      if (e.shiftKey) { if (sel.notes.has(n)) sel.notes.delete(n); else sel.notes.add(n); }
      else if (!sel.notes.has(n)) { sel.notes.clear(); sel.notes.add(n); }
      pushUndo();
      if (e.ctrlKey) { // ctrl-drag copies the selected notes
        const copies = [...sel.notes].map(o => ({ ...o }));
        c.notes.push(...copies);
        sel.notes = new Set(copies);
      }
      const grab = e.ctrlKey ? [...sel.notes].find(o => o.key === n.key && o.tick === n.tick) || n : n;
      const orig = [...sel.notes].map(o => ({ n: o, tick: o.tick, key: o.key, length: o.length }));
      const edge = x > rx(n.tick + n.length) - 5 && rx(n.tick + n.length) - rx(n.tick) > 8;
      drag = { type: edge ? 'nResize' : 'nMove', grab, orig, rel0: rtx(x), key0: grab.key, lastKey: grab.key, moved: e.ctrlKey };
      auditionNote(t, grab);
      draw();
      return;
    }
    if (!e.shiftKey) sel.notes.clear();
    drag = { type: 'marquee', x0: x, y0: y, x1: x, y1: y, base: new Set(sel.notes) };
    draw();
    return;
  }
  if (y < autoTop) {
    if (view.draw) { // draw mode: paint the velocity of every note the pointer crosses
      pushUndo();
      drag = { type: 'velPaint', moved: false };
      rollMove(e);
      return;
    }
    // velocity: grab the nearest note bar (prefer the selected)
    let best = null, bd = 8;
    for (const n of c.notes) { const d = Math.abs(rx(n.tick) - x) - (sel.notes.has(n) ? 2 : 0); if (d < bd) { bd = d; best = n; } }
    if (!best) return;
    pushUndo();
    if (!sel.notes.has(best)) { sel.notes.clear(); sel.notes.add(best); }
    drag = { type: 'vel', grab: best };
    rollMove(e);
    return;
  }
  // automation
  const r = rollRow(), key = rollLaneKey(r), d = laneDef(r, key);
  const vy = v => autoTop + 6 + (1 - clamp(laneNorm(d, v), 0, 1)) * (AH - 12);
  const valAt = yy => laneDenorm(d, 1 - (yy - autoTop - 6) / (AH - 12));
  const old = pointsOf(r, key, false) || [];
  const hit = old.find(p => Math.abs(rx(p.tick - c.start) - x) < 6 && Math.abs(vy(p.value) - y) < 6);
  pushUndo();
  if (hit) { drag = { type: 'auto', point: hit, pts: old, valAt, r, key, d }; draw(); return; }
  const pts = pointsOf(r, key, true);
  if (view.draw) {
    drag = { type: 'autoPaint', r, key, d, pts, last: null };
    autoPaint(drag, c.start + rtx(x), valAt(y), free);
    draw();
    return;
  }
  const point = { tick: Math.max(0, c.start + snapTo(rtx(x), s, free)), value: valAt(y) };
  pts.push(point);
  pts.sort((a, b) => a.tick - b.tick);
  drag = { type: 'auto', point, pts, valAt, r, key, d, created: true };
  draw();
}
// draw mode: a note on each grid step the pointer crosses, at the pitch the stroke started on
function paintNote(dr, c, rel, free) {
  const s = Math.max(1, snapTicks()), cell = Math.max(0, floorTo(rel, s, free));
  if (dr.last === cell) return;
  const lo = dr.last === undefined ? cell : Math.min(dr.last, cell), hi = dr.last === undefined ? cell : Math.max(dr.last, cell);
  for (let tk = lo; tk <= hi; tk += s) {
    if (c.notes.some(n => n.key === dr.key && tk >= n.tick && tk < n.tick + n.length)) continue;
    const note = { tick: tk, length: s, key: dr.key, velocity: dr.vel };
    c.notes.push(note);
    if (!dr.moved) { sel.notes = new Set(); auditionNote(curTrack(), note); }
    sel.notes.add(note);
    dr.moved = true;
  }
  dr.last = cell;
  const bar = tpBar(), end = Math.max(0, ...c.notes.map(n => n.tick + n.length));
  if (end > c.length) c.length = Math.ceil(end / bar) * bar;
  draw();
}
// a double-click (the browser's own): Select mode adds a note on empty space or removes the one clicked; on the
// automation lane it removes a point
function rollDbl(e) {
  const t = curTrack(), c = curClip();
  if (!t || !c) return;
  const rc = rcv.getBoundingClientRect(), x = e.clientX - rc.left, y = e.clientY - rc.top;
  const { notesBottom, autoTop } = rollRegions();
  if (y > PRR && y < notesBottom && x > KW) {
    if (view.draw) return;
    const n = noteAt(c, x, y);
    pushUndo();
    if (n) { c.notes.splice(c.notes.indexOf(n), 1); sel.notes.delete(n); seqChanged(); return; }
    const s = snapTicks(), tick = Math.max(0, floorTo(rtx(x), s, e.altKey));
    const note = { tick, length: Math.max(1, s), key: keyAt(y), velocity: clamp(+$('#newVel').value || 100, 1, 127) };
    c.notes.push(note);
    sel.notes = new Set([note]);
    const bar = tpBar();
    if (tick + note.length > c.length) c.length = Math.ceil((tick + note.length) / bar) * bar;
    auditionNote(t, note);
    seqChanged();
    return;
  }
  if (y >= autoTop) {
    const r = rollRow(), key = rollLaneKey(r), d = laneDef(r, key), pts = pointsOf(r, key, false) || [];
    const vy = v => autoTop + 6 + (1 - clamp(laneNorm(d, v), 0, 1)) * (AH - 12);
    const hit = pts.find(p => Math.abs(rx(p.tick - c.start) - x) < 6 && Math.abs(vy(p.value) - y) < 6);
    if (!hit) return;
    pushUndo();
    pts.splice(pts.indexOf(hit), 1);
    pruneLanes(r);
    buildRollLanes();
    if (view.auto) buildHeaders();
    laneChanged(key);
  }
}
// a note's own length (what the song plays), then its own release
function auditionNote(t, n, cap = 4) { audition(t, n.key, n.velocity, Math.min(cap, Math.max(0.15, n.length * 60 / song.tempo / TPB))); }
function rollMove(e) {
  const c = curClip();
  const rc = rcv.getBoundingClientRect(), x = e.clientX - rc.left, y = e.clientY - rc.top;
  if (!drag) {
    if (!c) return;
    const { notesBottom, autoTop } = rollRegions();
    let cur = 'default';
    if (y > PRR && x > KW) {
      if (y < notesBottom) {
        const n = noteAt(c, x, y);
        cur = view.draw ? (n ? 'not-allowed' : 'crosshair') : n ? (x > rx(n.tick + n.length) - 5 ? 'ew-resize' : 'move') : 'default';
      } else cur = view.draw ? 'crosshair' : y >= autoTop ? 'pointer' : 'ns-resize';
    }
    rcv.style.cursor = cur;
    return;
  }
  const free = e.altKey, s = snapTicks();
  switch (drag.type) {
    case 'rscrub': setPlayhead(c.start + Math.max(0, snapTo(rtx(x), s, free))); break;
    case 'key': {
      const k = keyAt(y);
      if (k !== drag.key) { noteOff(drag.key, 'p'); drag.key = k; noteOn(k, +$('#newVel').value || 100, 'p'); }
      break;
    }
    case 'nPaint': paintNote(drag, c, rtx(x), free); break;
    case 'nErase': {
      const n = noteAt(c, x, y);
      if (n) { c.notes.splice(c.notes.indexOf(n), 1); sel.notes.delete(n); }
      break;
    }
    case 'nMove': {
      const dt = snapTo(rtx(x) - drag.rel0, s, free), dk = keyAt(y) - drag.key0;
      const minTick = Math.min(...drag.orig.map(o => o.tick)), minKey = Math.min(...drag.orig.map(o => o.key)), maxKey = Math.max(...drag.orig.map(o => o.key));
      const ddt = Math.max(-minTick, dt), ddk = clamp(dk, -minKey, 127 - maxKey);
      for (const o of drag.orig) { o.n.tick = o.tick + ddt; o.n.key = o.key + ddk; }
      if (drag.grab.key !== drag.lastKey) { drag.lastKey = drag.grab.key; auditionNote(curTrack(), drag.grab, 0.6); } // short while dragging across keys
      if (ddt || ddk) drag.moved = true;
      break;
    }
    case 'nResize': {
      const g0 = drag.orig.find(o => o.n === drag.grab);
      const end = snapTo(rtx(x), s, free);
      const newLen = Math.max(free ? 1 : Math.max(1, s), end - g0.tick);
      const d = newLen - g0.length;
      for (const o of drag.orig) o.n.length = Math.max(1, o.length + d);
      drag.moved = true;
      break;
    }
    case 'marquee': {
      drag.x1 = x; drag.y1 = y;
      const t0 = rtx(Math.min(drag.x0, x)), t1 = rtx(Math.max(drag.x0, x));
      const k0 = keyAt(Math.max(drag.y0, y)), k1 = keyAt(Math.min(drag.y0, y));
      sel.notes = new Set(drag.base);
      for (const n of c.notes) if (n.tick + n.length >= t0 && n.tick <= t1 && n.key >= k0 && n.key <= k1) sel.notes.add(n);
      break;
    }
    case 'vel': case 'velPaint': {
      const { velTop } = rollRegions();
      const v = clamp(Math.round((1 - (y - velTop - 8) / (VH - 8)) * 127), 1, 127);
      if (drag.type === 'vel') { for (const n of sel.notes) n.velocity = v; drag.moved = true; }
      else for (const n of c.notes) if (Math.abs(rx(n.tick) + 1 - x) < 5) { n.velocity = v; drag.moved = true; }
      status(`Velocity ${v}`);
      break;
    }
    case 'auto': {
      drag.point.tick = Math.max(0, c.start + snapTo(rtx(x), s, free));
      drag.point.value = drag.valAt(y);
      status(`${drag.d.label}: ${(drag.d.fmt || String)(drag.point.value)} at ${posText(drag.point.tick)}`);
      drag.moved = true;
      break;
    }
    case 'autoPaint': {
      const { autoTop } = rollRegions();
      autoPaint(drag, c.start + rtx(x), laneDenorm(drag.d, 1 - (y - autoTop - 6) / (AH - 12)), free);
      break;
    }
  }
  draw();
}
function rollUp() {
  if (!drag) return;
  const d = drag;
  drag = null;
  if (d.type === 'key') { noteOff(d.key, 'p'); return; }
  if (d.type === 'rscrub') { if (play.on) startPlay(playhead, true); return; }
  if (d.type === 'marquee') { draw(); syncEditButtons(); return; }
  if (d.type === 'auto' || d.type === 'autoPaint') {
    d.pts.sort((a, b) => a.tick - b.tick);
    if (!d.moved && !d.created) { undoStack.pop(); pruneLanes(d.r); draw(); return; }
    buildRollLanes();
    if (view.auto) buildHeaders();
    laneChanged(d.key);
    return;
  }
  if (d.moved || d.created) seqChanged();
  else undoStack.pop();
  draw();
}

// ------------------------------------------------------------------------------------------------------ note commands
function selectedOrAll(c) { return sel.notes.size ? [...sel.notes] : c.notes; }
function quantize() {
  const c = curClip();
  if (!c) return;
  pushUndo();
  const s = snapTicks();
  for (const n of selectedOrAll(c)) { n.tick = Math.max(0, Math.round(n.tick / s) * s); n.length = Math.max(s, Math.round(n.length / s) * s); }
  status(`Quantized to ${SNAPS.find(x => x[0] === view.snap)?.[1]}`);
  seqChanged();
}
function transpose(d) {
  const c = curClip();
  if (!c || !sel.notes.size) return;
  pushUndo();
  const ns = [...sel.notes];
  const lo = Math.min(...ns.map(n => n.key)), hi = Math.max(...ns.map(n => n.key));
  d = clamp(d, -lo, 127 - hi);
  for (const n of ns) n.key += d;
  auditionNote(curTrack(), ns[0], 0.6);
  seqChanged();
}
function nudge(d) {
  const c = curClip();
  if (!c || !sel.notes.size) return;
  pushUndo();
  const ns = [...sel.notes];
  d = Math.max(d, -Math.min(...ns.map(n => n.tick)));
  for (const n of ns) n.tick += d;
  seqChanged();
}
// the notes clipboard: copies keep their offsets from the first note; a paste lands at the insert marker (the playhead
// inside this clip) or, without one, right after where the notes came from
function notesClip() {
  const c = curClip();
  if (!c || !sel.notes.size) return null;
  const ns = [...sel.notes];
  const t0 = Math.min(...ns.map(n => n.tick)), t1 = Math.max(...ns.map(n => n.tick + n.length));
  const s = snapTicks();
  return { kind: 'notes', origin: t0, span: Math.max(s, Math.ceil((t1 - t0) / s) * s), notes: ns.map(n => ({ ...n, tick: n.tick - t0 })) };
}
function copyNotes() {
  const cb = notesClip();
  if (!cb) { status('Select notes to copy (drag a box around them, or Ctrl+A)', true); return false; }
  setClipboard(cb, `${cb.notes.length} note(s)`);
  return true;
}
function placeNotes(cb, at) {
  const c = curClip();
  if (!c) return;
  pushUndo();
  const added = cb.notes.map(n => ({ ...n, tick: n.tick + at }));
  c.notes.push(...added);
  sel.notes = new Set(added);
  const bar = tpBar();
  const end = Math.max(...added.map(n => n.tick + n.length));
  if (end > c.length) c.length = Math.ceil(end / bar) * bar;
  seqChanged();
}
function pasteNotes(at) {
  const c = curClip();
  if (!c) { status('Select a clip to paste the notes into', true); return; }
  if (clipboard?.kind !== 'notes') { status('No notes copied', true); return; }
  if (at === undefined) {
    const ph = playhead - c.start;
    at = ph >= 0 && ph < c.length && !play.on && !clipboard.placed ? floorTo(ph, snapTicks()) : clipboard.origin + clipboard.span;
  }
  placeNotes(clipboard, at);
  clipboard.origin = at; // the next paste follows this one
  clipboard.placed = true;
  status(`Pasted ${clipboard.notes.length} note(s) at ${posText(c.start + at)}`);
}
// Ctrl+D on notes: a copy right after them, and the clipboard stays as it was
function duplicateNotes() {
  const cb = notesClip();
  if (!cb) return;
  placeNotes(cb, cb.origin + cb.span);
  status(`Duplicated ${cb.notes.length} note(s)`);
}

// ---------------------------------------------------------------------------------------------------- device panels
function fmtDb(v) { return v <= -60 ? '-inf' : `${v > 0 ? '+' : ''}${(+v).toFixed(1)} dB`; }
function fmtPan(v) { const p = Math.round(v * 100); return p === 0 ? 'C' : p < 0 ? `L${-p}` : `R${p}`; }
function fmtPct(v) { return `${Math.round(v * 100)}%`; }
// a slider row bound to obj[prop]; kind 'seq' recompiles, 'mix' applies live
function slider(label, obj, prop, min, max, step, fmt, kind, tip) {
  const v = el('span', { class: 'v' }, fmt(obj[prop]));
  const r = el('input', { type: 'range', min, max, step, value: obj[prop], title: tip || label });
  let pushed = false;
  r.addEventListener('pointerdown', () => { pushUndo(); pushed = true; });
  r.addEventListener('input', () => {
    if (!pushed) { pushUndo(); pushed = true; }
    obj[prop] = +r.value;
    v.textContent = fmt(obj[prop]);
    if (kind === 'mix') { mixChanged(); refreshMixerValues(); }
    else seqChanged();
  });
  r.addEventListener('change', () => { pushed = false; });
  return el('div', { class: 'row', title: tip || '' }, el('span', {}, label), r, v);
}
function check(label, obj, prop, kind, tip, after) {
  const c = el('input', { type: 'checkbox', checked: !!obj[prop] });
  c.onchange = () => { pushUndo(); obj[prop] = c.checked; kind === 'mix' ? mixChanged() : seqChanged(); after?.(); };
  return el('div', { class: 'row chk', title: tip || '' }, el('span', {}, label), el('label', {}, c));
}
function choose(label, obj, prop, options, kind, tip, num = true) {
  const s = el('select', { title: tip || label });
  for (const [v, l] of options) s.append(el('option', { value: v }, l));
  s.value = String(obj[prop]);
  if (s.selectedIndex < 0 && num) { // nearest option
    let best = 0;
    options.forEach(([v], i) => { if (Math.abs(+v - obj[prop]) < Math.abs(+options[best][0] - obj[prop])) best = i; });
    s.selectedIndex = best;
  }
  s.onchange = () => { pushUndo(); obj[prop] = num ? +s.value : s.value; kind === 'mix' ? mixChanged() : seqChanged(); refreshAll(); };
  return el('div', { class: 'row chk', title: tip || '' }, el('span', {}, label), s);
}
// an envelope stage: the instrument's own value (-1) or a set one
function envRow(label, t, prop, tip) {
  const own = t[prop] < 0;
  const v = el('span', { class: 'v' }, own ? 'inst.' : String(t[prop]));
  const r = el('input', { type: 'range', min: 0, max: 127, step: 1, value: own ? 100 : t[prop], disabled: own });
  const c = el('input', { type: 'checkbox', checked: !own, title: 'Off: the instrument\'s own envelope' });
  let pushed = false;
  c.onchange = () => { pushUndo(); t[prop] = c.checked ? +r.value : -1; r.disabled = !c.checked; v.textContent = c.checked ? r.value : 'inst.'; seqChanged(); };
  r.addEventListener('pointerdown', () => { pushUndo(); pushed = true; });
  r.addEventListener('input', () => { if (!pushed) { pushUndo(); pushed = true; } t[prop] = +r.value; v.textContent = r.value; seqChanged(); });
  r.addEventListener('change', () => { pushed = false; });
  return el('div', { class: 'row', title: tip }, el('label', {}, c, label), r, v);
}
// a mixer or effect slider: normalised (a log knob moves evenly), automatable. While its lane has points the slider
// follows the lane and is locked (the lane plays it); its A button opens that lane in the arrangement either way
const asliders = [];
function aslider(label, r, key, obj, prop, spec, tip) {
  const v = el('span', { class: 'v' });
  const inp = el('input', { type: 'range', min: 0, max: 1000, step: 1 });
  const lane = el('button', { class: 'lanebtn' }, 'A');
  const row = el('div', { class: 'row arow', title: tip || '' }, el('span', {}, label), inp, v, lane);
  return bindA({ label, r, key, obj, prop, spec, row, inp, v, lane });
}
function bindA(a) {
  const { inp, obj, prop, spec } = a;
  asliders.push(a);
  updateAslider(a);
  let pushed = false;
  inp.addEventListener('pointerdown', () => { if (!inp.disabled) { pushUndo(); pushed = true; } });
  inp.addEventListener('input', () => {
    if (!pushed) { pushUndo(); pushed = true; }
    obj[prop] = laneDenorm(spec, +inp.value / 1000);
    a.v.textContent = (spec.fmt || String)(obj[prop]);
    mixChanged();
    refreshMinis();
  });
  inp.addEventListener('change', () => { pushed = false; refreshAsliders(); });
  inp.addEventListener('dblclick', () => { if (inp.disabled) return; pushUndo(); obj[prop] = spec.def; updateAslider(a); mixChanged(); refreshMinis(); });
  a.lane.onclick = e => { e.stopPropagation(); showLane(a.r, a.key); };
  return a.row;
}
function updateAslider(a) {
  const auto = automated(a.r, a.key);
  const val = auto ? laneValue(a.r, a.key, playhead) : a.obj[a.prop];
  a.inp.disabled = auto;
  a.inp.value = String(Math.round(clamp(laneNorm(a.spec, val), 0, 1) * 1000));
  a.v.textContent = (a.spec.fmt || String)(val);
  a.row.classList.toggle('auto', auto);
  a.lane.classList.toggle('on', auto);
  a.inp.title = auto ? `${a.label} follows its automation lane: click A to edit the lane` : `${a.label}: drag (double-click resets)`;
  a.lane.title = auto ? `${a.label} is automated: show its lane in the arrangement` : `Automate ${a.label}: show its lane in the arrangement`;
}
function refreshAsliders(onlyAuto) {
  for (let i = asliders.length - 1; i >= 0; i--) {
    const a = asliders[i];
    if (!a.row.isConnected) { asliders.splice(i, 1); continue; }
    if (!onlyAuto || a.inp.disabled) updateAslider(a);
  }
}
// while playing: the knobs that follow a lane show its value at the playhead
function refreshAutomated() {
  for (const m of minis) if (m.box.isConnected && m.box.classList.contains('auto')) updateMini(m);
  refreshAsliders(true);
}
const rowRef = (kind, i) => kind === 'm' ? { kind: 'm', obj: song.master } : { kind, i, obj: kind === 't' ? song.tracks[i] : song.returns[i] };
const volSpec = def => ({ min: -60, max: 6, def, fmt: fmtDb });
const panSpec = { min: -1, max: 1, def: 0, fmt: fmtPan };
const sendSpec = { min: 0, max: 1, def: 0, fmt: fmtPct };

function buildDevice() {
  const box = $('#dtrack');
  box.textContent = '';
  if (sel.kind === 'r' && song.returns[sel.ret]) { buildReturnPanel(box, sel.ret); return; }
  if (sel.kind === 'm') { box.append(masterOutSec(), el('div', { class: 'note' }, 'The master output. Song settings are in the Master + song tab.')); return; }
  const t = curTrack();
  if (!t) { box.append(el('div', { class: 'note' }, 'No track selected.')); return; }
  const rr = rowRef('t', sel.track);
  const inst = el('div', { class: 'sec' }, el('h4', {}, 'Instrument'),
    el('div', { class: 'row chk' }, el('span', {}, 'Name'), el('input', { value: t.name, onchange: e => { pushUndo(); t.name = e.target.value; buildHeaders(); buildMixerIfShown(); autosave(); } })),
    el('div', { class: 'row chk' }, el('span', {}, 'Colour'), el('input', { type: 'color', value: t.color, onchange: e => { pushUndo(); t.color = e.target.value; buildHeaders(); buildMixerIfShown(); draw(); autosave(); } })),
    el('div', { class: 'row chk' }, el('span', {}, 'Sound'), el('span', { title: 'Drag another one from the browser on the left to swap' }, instName(t.instrument))));
  if (t.instrument.kind === 'square')
    inst.append(choose('Pulse width', t.instrument, 'duty', DUTY.map((d, i) => [i, d]), 'seq', 'PSG pulse duty cycle: thin (12.5%) to square (50%)'));
  const [lo, hi, kind] = instRange(t.instrument);
  const sl = t.instrument.slice;
  inst.append(el('div', { class: 'note' }, t.instrument.kind === 'rom'
    ? `${t.instrument.bank} program ${t.instrument.program}: ${kind}, plays ${noteName(lo)}-${noteName(hi)}.` : t.instrument.kind === 'slice'
      ? `One note cut from ${t.instrument.bank} program ${t.instrument.program} (its ${noteName(sl.sourceKey)} sample), root ${noteName(sl.rootKey)}${sl.tune ? ` ${sl.tune > 0 ? '+' : ''}${sl.tune} c` : ''}; ${sl.loopStart >= 0 ? 'holds while a key is held' : 'plays once'}. Plays any key.`
      : t.instrument.kind === 'noise'
        ? 'PSG noise: 2 voices at once (voices 14-15). Higher keys sound brighter.' : 'PSG pulse: 6 voices at once (voices 8-13).'));
  const L = loopOf(t.instrument);
  if (L)
    inst.append(el('div', { class: 'note' }, `Not separate drums: one ${L.tempo} BPM drum loop cut into ${L.count} pieces of ${Math.round(L.seconds * 1000)} ms, one per key. A key on its own plays just its piece; keys ${noteName(lo)} to ${noteName(hi)} in order on ${stepName(L.stepTicks)} notes play the whole loop${L.fromSong ? ' (as the game\'s song does)' : ''}.`),
      el('div', { class: 'row chk' }, el('span', {}),
        el('button', { id: 'loopbtn', onclick: () => layOutLoop(sel.track), title: 'A clip with every piece in order, after the last clip on this track' }, 'Lay out the loop'),
        song.tempo !== L.tempo ? el('button', { id: 'looptempo', onclick: () => setLoopTempo(L), title: `The pieces join up seamlessly only at the loop's own tempo` }, `Set song to ${L.tempo} BPM`) : ''));
  if (t.instrument.kind === 'rom' && ['split', 'tone', 'hit'].includes(kind) || t.instrument.kind === 'slice')
    inst.append(el('div', { class: 'row chk' }, el('span', {}),
      el('button', { id: 'slicebtn', onclick: () => openSlicer(sel.track), title: 'Cut one note out of this sound and play it as its own instrument: same speed at every key, held as long as the key is held' },
        t.instrument.kind === 'slice' ? 'Edit slice...' : 'Slice a note...')));
  if (t.instrument.kind === 'slice')
    inst.append(el('div', { class: 'row chk' }, el('span', {}),
      el('button', { onclick: () => setInstrument(sel.track, { kind: 'rom', bank: t.instrument.bank, program: t.instrument.program }), title: 'Back to the whole sample, as the game plays it' }, 'Use the whole sound')));
  const seq = el('div', { class: 'sec' }, el('h4', {}, 'Play'),
    slider('Transpose', t, 'transpose', -24, 24, 1, v => `${v > 0 ? '+' : ''}${v} st`, 'seq', 'Shift every note in semitones'),
    slider('Bend range', t, 'bendRange', 0, 24, 1, v => `${v} st`, 'seq', 'How far a full pitch bend goes'),
    slider('Priority', t, 'priority', 0, 127, 1, v => String(v), 'seq', 'When all 16 voices are busy, higher priority keeps its notes'),
    check('Mono', t, 'mono', 'seq', 'One note at a time; touching notes play legato'),
    check('Portamento', t, 'portamento', 'seq', 'Glide from one note to the next'),
    slider('Glide time', t, 'portamentoTime', 0, 255, 1, v => v === 0 ? 'note' : String(v), 'seq', '0 = over the length of the note'));
  const env = el('div', { class: 'sec' }, el('h4', {}, 'Envelope'),
    envRow('Attack', t, 'attack', 'Higher = faster attack (127 = instant)'),
    envRow('Decay', t, 'decay', 'Higher = faster decay to the sustain level'),
    envRow('Sustain', t, 'sustain', 'Level held while the note is held'),
    envRow('Release', t, 'release', 'Higher = shorter release after the note ends'),
    el('div', { class: 'note' }, 'Tick a stage to set it; unticked uses the instrument\'s own envelope.'));
  const vib = el('div', { class: 'sec' }, el('h4', {}, 'Vibrato (DS LFO)'),
    choose('Target', t, 'vibratoType', [[0, 'Pitch'], [1, 'Volume (tremolo)'], [2, 'Pan (auto-pan)']], 'seq'),
    slider('Depth', t, 'vibratoDepth', 0, 127, 1, v => v ? String(v) : 'off', 'seq'),
    slider('Speed', t, 'vibratoSpeed', 0, 127, 1, String, 'seq'),
    slider('Range', t, 'vibratoRange', 0, 16, 1, String, 'seq'),
    slider('Delay', t, 'vibratoDelay', 0, 192, 1, v => `${v} ticks`, 'seq', 'How long after a note starts before the vibrato kicks in (48 ticks = a beat)'));
  const eq = el('div', { class: 'sec' }, el('h4', {}, 'EQ'),
    aslider('Low cut', rr, 'eq.lowCutHz', t.eq, 'lowCutHz', { min: 0, max: 2000, def: 0, fmt: v => v > 0 ? `${Math.round(v)} Hz` : 'off' }, 'High-pass filter'),
    aslider('Low', rr, 'eq.low', t.eq, 'low', { min: -24, max: 24, def: 0, fmt: fmtSignedDb }, 'Shelf at 250 Hz'),
    aslider('Mid', rr, 'eq.mid', t.eq, 'mid', { min: -24, max: 24, def: 0, fmt: fmtSignedDb }, 'Bell at the mid frequency'),
    aslider('Mid freq', rr, 'eq.midHz', t.eq, 'midHz', { min: 100, max: 10000, def: 1200, log: true, fmt: v => `${Math.round(v)} Hz` }),
    aslider('High', rr, 'eq.high', t.eq, 'high', { min: -24, max: 24, def: 0, fmt: fmtSignedDb }, 'Shelf at 5 kHz'));
  const fx = el('div', { class: 'sec trackfx' }, el('h4', {}, 'Effects'),
    el('div', { class: 'note' }, t.devices.length
      ? 'This track\'s own effects, top to bottom, after the EQ and before the volume and sends.'
      : 'None: this track plays dry. Add an effect for this track only (a filter sweep, a distorted lead\'s echo); for one reverb or delay shared by many tracks, turn up a send to a return track instead.'));
  const mix = el('div', { class: 'sec' }, el('h4', {}, 'Mix'),
    aslider('Volume', rr, 'volumeDb', t, 'volumeDb', volSpec(0)),
    aslider('Pan', rr, 'pan', t, 'pan', panSpec, 'Balance'),
    ...song.returns.map((x, j) => aslider(`Send ${letter(j)}`, rr, `send:${j}`, t.sends, j, sendSpec, `How much goes to return track ${letter(j)} (${x.name})`)),
    el('div', { class: 'note' }, song.returns.length
      ? 'Sends feed the return tracks (the rows under the tracks). A lights up when a knob is automated; click it to edit the lane.'
      : 'No return tracks: add one with "+ Return" in the track column to get reverb, delay and more.'));
  box.append(inst, seq, env, vib, eq, fx);
  t.devices.forEach((d, di) => box.append(deviceSec(rr, t, di)));
  box.append(addDeviceSec(rr), mix);
}

// ----------------------------------------------------------------------------------------- return track panel
function buildReturnPanel(box, ri) {
  const ret = song.returns[ri], rr = rowRef('r', ri);
  const head = el('div', { class: 'sec' }, el('h4', {}, `Return ${letter(ri)}`),
    el('div', { class: 'row chk' }, el('span', {}, 'Name'), el('input', { value: ret.name, onchange: e => { pushUndo(); ret.name = e.target.value || ret.name; buildHeaders(); buildMixerIfShown(); autosave(); } })),
    el('div', { class: 'row chk' }, el('span', {}, 'Colour'), el('input', { type: 'color', value: ret.color, onchange: e => { pushUndo(); ret.color = e.target.value; buildHeaders(); buildMixerIfShown(); draw(); autosave(); } })),
    aslider('Volume', rr, 'volumeDb', ret, 'volumeDb', volSpec(0), 'How loud the effect comes back'),
    aslider('Pan', rr, 'pan', ret, 'pan', panSpec, 'Balance'),
    check('Mute', ret, 'mute', 'mix', 'Silence this return', () => { buildHeaders(); buildMixerIfShown(); }),
    el('div', { class: 'row chk', title: 'Hear only this return\'s effect: the tracks\' own sound goes quiet but they keep sending to it (S in the track column; Ctrl+click there to solo more than one)' },
      el('span', {}, 'Solo'), el('label', {}, el('input', { type: 'checkbox', id: 'retSolo', checked: !!ret.solo, onchange: e => toggleSolo(ret, { ctrlKey: true }) }))),
    ...song.returns.map((x, j) => j === ri ? null : aslider(`Send ${letter(j)}`, rr, `send:${j}`, ret.sends, j, sendSpec, `Feed return ${letter(j)} (${x.name}) too; a send that would make a loop is ignored`)),
    el('div', { class: 'row chk' }, el('span', {}),
      el('span', { class: 'btns' },
        el('button', { title: 'A copy of this return track after it (Ctrl+D)', onclick: () => addReturn(JSON.parse(JSON.stringify(ret)), ri + 1) }, 'Duplicate'),
        el('button', { title: 'Remove this return track (the tracks\' sends to it go too)', onclick: () => deleteReturn(ri) }, 'Delete'))));
  box.append(head);
  ret.devices.forEach((d, di) => box.append(deviceSec(rr, ret, di)));
  box.append(addDeviceSec(rr));
}
// add / paste an effect at the end of a track's or return's chain
function addDeviceSec(rr) {
  const o = rr.obj, isT = rr.kind === 't';
  const pick = el('select', { title: 'Which effect to add' });
  for (const [type, ty] of Object.entries(devTypes)) pick.append(el('option', { value: type, title: ty.help }, ty.label));
  const full = o.devices.length >= 8;
  return el('div', { class: 'sec adddev' }, el('h4', {}, isT ? 'Add an effect to this track' : 'Add an effect'),
    el('div', { class: 'row chk' }, el('span', {}, 'Effect'), pick),
    el('div', { class: 'row chk' }, el('span', {}),
      el('span', { class: 'btns' },
        el('button', { id: 'bAddDev', disabled: full, title: 'Add it at the end of the chain', onclick: () => addDevice(rr, pick.value) }, 'Add'),
        el('button', { disabled: full || clipboard?.kind !== 'device', title: clipboard?.kind === 'device' ? `Paste the copied ${devTypes[clipboard.device.type]?.label || 'effect'} (Ctrl+V with this ${isT ? 'track' : 'return'} selected)` : 'Copy an effect first (its ⧉ button)', onclick: pasteDevice }, 'Paste effect'))),
    el('div', { class: 'note' }, isT
      ? 'Reverb, delay and chorus start part wet here, so the track keeps its own sound (Dry/wet sets it). Any knob can be automated: click its A.'
      : 'Effects run top to bottom. Any knob can be automated: click its A, or pick the lane in the track column with automation on (A key).'));
}
function deviceSec(rr, ret, di) {
  const d = ret.devices[di], ty = devTypes[d.type];
  const on = el('input', { type: 'checkbox', checked: d.on !== false, title: 'Effect on/off (off: the sound passes straight through)' });
  const btn = (txt, tip, fn, off) => el('button', { class: 'dbtn', title: tip, disabled: !!off, onclick: fn }, txt);
  const sec = el('div', { class: 'sec dev' + (d.on === false ? ' off' : ''), 'data-dev': di },
    el('h4', {}, el('label', {}, on, `${di + 1}. ${ty?.label || d.type}`),
      el('span', { class: 'dbtns' },
        btn('↑', 'Move earlier in the chain', () => moveDevice(rr, di, di - 1), di === 0),
        btn('↓', 'Move later in the chain', () => moveDevice(rr, di, di + 1), di === ret.devices.length - 1),
        btn('⧉', 'Copy this effect (paste it into any track or return track)', () => { copyDevice(ret, di); buildDevice(); }),
        btn('✕', 'Remove this effect', () => removeDevice(rr, di)))));
  on.onchange = () => { pushUndo(); d.on = on.checked; sec.classList.toggle('off', !d.on); mixChanged(); };
  if (!ty) { sec.append(el('div', { class: 'note' }, `Unknown effect "${d.type}"`)); return sec; }
  for (const p of ty.params) {
    if (p.kind === 'toggle') {
      const c = el('input', { type: 'checkbox', checked: (d.params[p.key] ?? p.def) >= 0.5 });
      c.onchange = () => { pushUndo(); d.params[p.key] = c.checked ? 1 : 0; mixChanged(); };
      sec.append(el('div', { class: 'row chk' }, el('span', {}, p.label), el('label', {}, c)));
    } else if (p.kind === 'choice') {
      const s = el('select', { title: p.label });
      for (const [v, l] of p.choices) s.append(el('option', { value: v }, l));
      const cur = d.params[p.key] ?? p.def;
      s.selectedIndex = Math.max(0, p.choices.findIndex(c => Math.abs(c[0] - cur) < 1e-6));
      s.onchange = () => { pushUndo(); d.params[p.key] = +s.value; mixChanged(); };
      sec.append(el('div', { class: 'row chk' }, el('span', {}, p.label), s));
    } else {
      sec.append(aslider(p.label, rr, `dev:${di}:${p.key}`, d.params, p.key, { min: p.min, max: p.max, def: p.def, log: p.log, fmt: v => fmtParam(p, v) }, `${ty.label} ${p.label}`));
    }
  }
  return sec;
}
function devicesChanged() { buildDevice(); buildHeaders(); buildMixerIfShown(); mixChanged(); draw(); }
// a chain's owner: a return's index (as before) or a track's / return's row
const chainRow = x => typeof x === 'number' ? rowRef('r', x) : x;
const chainWhere = rr => rr.kind === 't' ? `track "${rr.obj.name}"` : `return ${letter(rr.i)}`;
function addDevice(x, type) {
  const rr = chainRow(x), o = rr.obj;
  if (!o) return;
  if (o.devices.length >= 8) { status('8 effects per track at most', true); return; }
  const d = newDevice(type, rr.kind === 't');
  if (!d) return;
  pushUndo();
  o.devices.push(d);
  devicesChanged();
  status(`${devTypes[type].label} added to ${chainWhere(rr)}`);
}
function moveDevice(x, from, to) {
  const rr = chainRow(x), o = rr.obj;
  if (!o || to < 0 || to >= o.devices.length) return;
  pushUndo();
  const [d] = o.devices.splice(from, 1);
  o.devices.splice(to, 0, d);
  moveDeviceLanes(rr, from, to);
  devicesChanged();
}
function removeDevice(x, di) {
  const rr = chainRow(x), o = rr.obj;
  if (!o) return;
  pushUndo();
  o.devices.splice(di, 1);
  moveDeviceLanes(rr, di, null);
  devicesChanged();
}
function masterOutSec() {
  const m = song.master;
  return el('div', { class: 'sec' }, el('h4', {}, 'Master'),
    aslider('Volume', rowRef('m'), 'volumeDb', m, 'volumeDb', volSpec(-3)),
    check('Limiter', m, 'limiter', 'mix', 'Catches peaks so the song never clips', () => buildHeaders()),
    check('DC block', m, 'dcBlock', 'mix'),
    choose('Quality', m, 'quality', [['hq', 'HQ 48 kHz (smooth)'], ['ds', 'DS 32 kHz (as the DS plays it)']], 'seq', '', false));
}
function buildMaster() {
  const box = $('#dmaster');
  box.textContent = '';
  const songSec = el('div', { class: 'sec' }, el('h4', {}, 'Song'),
    el('div', { class: 'row chk' }, el('span', {}, 'Author'), el('input', { value: song.author || '', onchange: e => { pushUndo(); song.author = e.target.value; autosave(); } })),
    slider('Tempo', song, 'tempo', 20, 400, 1, v => `${v} BPM`, 'seq'),
    check('Loop', song, 'loop', 'seq', 'The game loops music; off = the song ends', syncTransport),
    el('div', { class: 'note' }, `Loop: ${posText(song.loopStart)} to ${posText(song.loopEnd)} (drag the brace on the ruler). Tempo changes: the master row's or a track's "Song tempo" lane.`));
  const fx = el('div', { class: 'sec' }, el('h4', {}, 'Effects'),
    el('div', { class: 'note' }, `Reverb, delay, chorus, filter and EQ live on return tracks (${song.returns.length ? song.returns.map((r, i) => `${letter(i)} ${r.name}`).join(', ') : 'none yet'}): the rows under the tracks. Click one to edit its effects; each track's sends feed them.`),
    el('div', { class: 'row chk' }, el('span', {}), el('button', { disabled: song.returns.length >= maxReturns, onclick: () => { addReturn('reverb'); switchTab('track'); } }, '+ Return track')));
  box.append(songSec, masterOutSec(), fx);
}

// ------------------------------------------------------------------------------------------------------------- mixer
function buildMixerIfShown() { if (view.mode === 'mixer') buildMixer(); }
// a vertical fader for volumeDb, automatable like the sliders (locked while its lane has points)
function afader(r, obj, def) {
  const db = el('div', { class: 'db' });
  const inp = el('input', { type: 'range', min: 0, max: 1000, step: 1 });
  const lane = el('button', { class: 'lanebtn' }, 'A');
  const wrap = el('div', { class: 'fwrap' }, inp);
  bindA({ label: 'Volume', r, key: 'volumeDb', obj, prop: 'volumeDb', spec: volSpec(def), row: wrap, inp, v: db, lane });
  return { inp: wrap, db, lane };
}
function stripMinis(r, o, isR) {
  const out = [];
  song.returns.forEach((x, j) => { if (!(isR && j === r.i)) out.push(mini(letter(j), r, `send:${j}`, o.sends, j, sendSpec, `Send to ${letter(j)} ${x.name}`)); });
  return out;
}
function buildMixer() {
  const box = $('#mixer');
  box.textContent = '';
  for (let i = minis.length - 1; i >= 0; i--) if (!minis[i].box.isConnected) minis.splice(i, 1);
  song.tracks.forEach((t, i) => {
    const r = rowRef('t', i), f = afader(r, t, 0);
    const m = el('button', { class: t.mute ? 'on' : '', title: 'Mute' }, 'M');
    const s = el('button', { class: 's' + (t.solo ? ' on' : ''), title: 'Solo (Ctrl+click: add to the soloed tracks)' }, 'S');
    m.onclick = () => { pushUndo(); t.mute = !t.mute; buildMixer(); buildHeaders(); mixChanged(); };
    s.onclick = e => toggleSolo(t, e);
    const ins = instName(t.instrument) + (t.devices.length ? `  ›  ${chainName(t)}` : '');
    const strip = el('div', { class: 'strip' + (sel.kind === 't' && i === sel.track ? ' sel' : ''), 'data-strip': `t${i}` },
      el('div', { class: 'top', style: `background:${t.color}` }),
      el('div', { class: 'nm', title: t.name }, t.name),
      el('div', { class: 'ins', title: ins }, ins),
      el('div', { class: 'kn' }, ...stripMinis(r, t, false)),
      el('div', { class: 'kn one' },
        mini('Lo', r, 'eq.low', t.eq, 'low', { min: -24, max: 24, def: 0, fmt: fmtSignedDb }, 'EQ low shelf (250 Hz)'),
        mini('Mid', r, 'eq.mid', t.eq, 'mid', { min: -24, max: 24, def: 0, fmt: fmtSignedDb }, 'EQ mid bell'),
        mini('Hi', r, 'eq.high', t.eq, 'high', { min: -24, max: 24, def: 0, fmt: fmtSignedDb }, 'EQ high shelf (5 kHz)'),
        mini('Pan', r, 'pan', t, 'pan', panSpec, 'Balance')),
      el('div', { class: 'fz' }, f.inp, el('div', { class: 'vmeter' }, el('div', { id: `mm${i}` }))),
      el('div', { class: 'dbrow' }, f.db, f.lane), el('div', { class: 'ms' }, m, s));
    strip.addEventListener('pointerdown', e => { if (e.target.tagName === 'DIV' || e.target.tagName === 'SPAN' && !e.target.closest('.mini')) selectTrack(i); });
    dropTarget(strip, inst => setInstrument(i, inst));
    box.append(strip);
  });
  song.returns.forEach((x, i) => {
    const r = rowRef('r', i), f = afader(r, x, 0);
    const m = el('button', { class: x.mute ? 'on' : '', title: 'Mute this return' }, 'M');
    m.onclick = () => { pushUndo(); x.mute = !x.mute; buildMixer(); buildHeaders(); mixChanged(); };
    const s = el('button', { class: 's' + (x.solo ? ' on' : ''), title: 'Solo this return: hear only its effect, the tracks keep sending to it (Ctrl+click: add to the soloed ones)' }, 'S');
    s.onclick = e => toggleSolo(x, e);
    const strip = el('div', { class: 'strip ret' + (sel.kind === 'r' && i === sel.ret ? ' sel' : ''), 'data-strip': `r${i}` },
      el('div', { class: 'top', style: `background:${x.color}` }),
      el('div', { class: 'nm', title: x.name }, `${letter(i)} ${x.name}`),
      el('div', { class: 'ins', title: 'Its effects (click to edit them)' }, x.devices.map(d => devTypes[d.type]?.label || d.type).join(' › ') || 'no effects'),
      el('div', { class: 'kn' }, ...stripMinis(r, x, true)),
      el('div', { class: 'kn one' }, mini('Pan', r, 'pan', x, 'pan', panSpec, 'Balance')),
      el('div', { class: 'fz' }, f.inp, el('div', { class: 'vmeter' }, el('div', { id: `mm${18 + i}` }))),
      el('div', { class: 'dbrow' }, f.db, f.lane), el('div', { class: 'ms' }, m, s));
    strip.addEventListener('pointerdown', e => {
      if (e.target.tagName !== 'DIV' && (e.target.tagName !== 'SPAN' || e.target.closest('.mini'))) return;
      sel.kind = 'r'; sel.ret = i; markHeaders(); buildDevice(); switchTab('track'); buildMixer();
    });
    box.append(strip);
  });
  const mr = rowRef('m'), mf = afader(mr, song.master, -3);
  const ms = el('div', { class: 'strip master' + (sel.kind === 'm' ? ' sel' : ''), 'data-strip': 'm' },
    el('div', { class: 'top', style: 'background:#e0a54f' }),
    el('div', { class: 'nm' }, 'Master'),
    el('div', { class: 'ins' }, song.master.limiter ? 'limiter on' : 'limiter off'),
    el('div', { class: 'fz' }, mf.inp, el('div', { class: 'vmeter' }, el('div', { id: 'mm16' })), el('div', { class: 'vmeter' }, el('div', { id: 'mm17' }))),
    el('div', { class: 'dbrow' }, mf.db, mf.lane));
  box.append(ms);
}
function refreshMixerValues() { refreshMinis(); }

// ------------------------------------------------------------------------------------------------------- top-level UI
function switchTab(tab) {
  view.tab = tab;
  for (const b of document.querySelectorAll('#dtabs > button')) b.classList.toggle('on', b.dataset.tab === tab);
  $('#droll').hidden = tab !== 'roll';
  $('#dtrack').hidden = tab !== 'track';
  $('#dmaster').hidden = tab !== 'master';
  $('#rolltools').style.visibility = tab === 'roll' ? 'visible' : 'hidden';
  if (tab === 'track') buildDevice();
  if (tab === 'master') buildMaster();
  draw();
}
function switchView(mode) {
  view.mode = mode ?? (view.mode === 'arrange' ? 'mixer' : 'arrange');
  $('#arrange').hidden = view.mode !== 'arrange';
  $('#mixer').hidden = view.mode !== 'mixer';
  $('#bView').textContent = view.mode === 'arrange' ? 'Mixer' : 'Arrange';
  if (view.mode === 'mixer') buildMixer();
  draw();
}
function syncTransport() {
  $('#bPlay').classList.toggle('on', play.on);
  $('#bRec').classList.toggle('on', rec.on);
  $('#bLoop').classList.toggle('on', !!song.loop);
  $('#bFollow').classList.toggle('on', view.follow);
  $('#bDraw').classList.toggle('on', view.draw);
  $('#bSelect').classList.toggle('on', !view.draw);
  $('#bAuto').classList.toggle('on', view.auto);
  $('#bKeys').classList.toggle('on', keys.on);
  if (document.activeElement !== $('#tempo')) $('#tempo').value = song.tempo;
  $('#sigN').value = song.beatsPerBar;
  $('#sigD').value = song.beatUnit;
  $('#quality').value = song.master.quality || 'hq';
  if (document.activeElement !== $('#title')) $('#title').value = song.title;
  $('#pos').textContent = posText(playhead);
}
function syncRollTools() {
  const c = curClip();
  $('#clipName').value = c ? c.name : '';
  $('#clipName').disabled = !c;
}
function setWarnings(list) {
  warnings = list || [];
  const w = $('#warn');
  w.hidden = !warnings.length;
  w.textContent = `⚠ ${warnings.length}`;
  w.title = warnings.join('\n');
}
function refreshAll() {
  buildHeaders();
  buildDevice();
  if (view.tab === 'master') buildMaster();
  buildMixerIfShown();
  buildRollLanes();
  syncTransport();
  syncRollTools();
  syncEditButtons();
  draw();
}

// ------------------------------------------------------------------------------------------------------------ dialogs
function modal(title, ...content) {
  const m = $('#modal'), box = $('.box', m);
  box.textContent = '';
  box.append(el('h3', {}, title), ...content, el('div', { class: 'btns' }, el('button', { onclick: closeModal }, 'Close')));
  m.hidden = false;
}
function closeModal() { $('#modal').hidden = true; }
async function loadSong(s, label) {
  try { s = await upgradeSong(s); } catch (e) { report(e); return; }
  pushUndo();
  if (play.on) stopPlay();
  song = fixSong(s);
  sel.kind = 't';
  sel.track = 0;
  sel.clip = song.tracks[0]?.clips.length ? 0 : -1;
  sel.notes.clear();
  sel.clips.clear();
  sel.range = null;
  view.arm = -1;
  playhead = playStart = 0;
  view.sx = 0;
  view.sy = 0;
  refreshAll();
  focusRollOnClip();
  autosave();
  api('/api/check', song).then(r => setWarnings(r.warnings)).catch(() => { });
  status(label || `Loaded "${song.title}"`);
}
async function newDialog() {
  const list = el('div', { class: 'list' });
  for (const t of await api('/api/templates')) {
    list.append(el('div', { onclick: async () => { closeModal(); loadSong(await api(`/api/template?id=${t.id}`), `New song from "${t.name}" (Ctrl+Z goes back)`); } }, el('span', {}, t.name)));
  }
  modal('New song', list);
}
async function openDialog() {
  const r = await api('/api/songs');
  const list = el('div', { class: 'list' });
  for (const s of r.songs) list.append(el('div', { onclick: async () => { closeModal(); loadSong(await api(`/api/load?name=${encodeURIComponent(s.name)}`)); } }, el('span', {}, s.name), el('span', { class: 'd' }, s.modified)));
  if (!r.songs.length) list.append(el('div', { class: 'd' }, 'No saved songs yet.'));
  const file = el('input', { type: 'file', accept: '.shsong,.json' });
  file.onchange = async () => { const f = file.files[0]; if (!f) return; closeModal(); try { loadSong(JSON.parse(await f.text()), `Loaded ${f.name}`); } catch (e) { report(e); } };
  modal('Open song', el('div', { class: 'note' }, `Saved in ${r.folder}`), list, el('div', { style: 'margin-top:10px' }, 'Or a .shsong file: ', file));
}
async function saveSong() {
  try {
    const r = await api(`/api/save?name=${encodeURIComponent(song.title || 'Untitled')}`, song);
    status(`Saved ${r.path}`);
  } catch (e) { report(e); }
}
async function exportWav() {
  status('Rendering WAV...');
  try {
    const res = await api('/api/export?loops=2', song, true);
    const blob = await res.blob();
    const a = el('a', { href: URL.createObjectURL(blob), download: `${song.title || 'song'}.wav` });
    document.body.append(a);
    a.click();
    a.remove();
    status(`Exported ${(blob.size / 1048576).toFixed(1)} MB WAV (the loop plays twice, then fades)`);
  } catch (e) { report(e); }
}

// ----------------------------------------------------------------------------------------------------------- keyboard
function typing(e) { const t = e.target; return t && (t.tagName === 'INPUT' && t.type !== 'range' && t.type !== 'checkbox' || t.tagName === 'SELECT' || t.tagName === 'TEXTAREA'); }
// Select / Draw (B, or the switch in the transport): one mode for the piano roll, the arrangement and the lanes
function setDraw(on) {
  view.draw = on ?? !view.draw;
  syncTransport();
  draw();
  status(view.draw
    ? 'Draw mode (B): drag to paint notes, click a note to erase it; the velocity and automation lanes paint too; drag on a track to draw a clip'
    : 'Select mode (B): click or box-select notes and clips, drag to move, double-click to add a note; drag empty arrangement space for a time selection');
}
function clearSelection() {
  sel.notes.clear();
  sel.clips.clear();
  sel.range = null;
  closeMenu();
  syncEditButtons();
  draw();
}
document.addEventListener('keydown', e => {
  if (!$('#modal').hidden) { if (e.key === 'Escape') closeModal(); return; }
  if (typing(e)) return;
  const k = e.key.toLowerCase(), ctrl = e.ctrlKey || e.metaKey;
  if (ctrl) {
    const map = {
      z: () => (e.shiftKey ? doRedo() : doUndo()), y: doRedo, s: saveSong, u: quantize,
      c: () => editCopy(false), x: () => editCopy(true), v: editPaste, d: editDuplicate, e: editSplit, a: selectAll,
      l: () => { pushUndo(); song.loop = !song.loop; syncTransport(); seqChanged(); },
    };
    if (map[k]) { e.preventDefault(); map[k](); syncEditButtons(); }
    return;
  }
  if (keys.on && k in KEYMAP && !e.altKey) {
    e.preventDefault();
    if (!e.repeat && !keys.phys.has(k)) { keys.phys.set(k, keys.octave + KEYMAP[k]); noteOn(keys.octave + KEYMAP[k], keys.vel, 'k'); }
    return;
  }
  if (keys.on && (k === 'z' || k === 'x')) { keys.octave = clamp(keys.octave + (k === 'z' ? -12 : 12), 0, 120); status(`Keys from ${noteName(keys.octave)}`); return; }
  if (keys.on && (k === 'c' || k === 'v')) { keys.vel = clamp(keys.vel + (k === 'c' ? -20 : 20), 1, 127); status(`Key velocity ${keys.vel}`); return; }
  switch (e.key) {
    case ' ': e.preventDefault(); togglePlay(); break;
    case 'Tab': e.preventDefault(); switchView(); break;
    case 'Delete': case 'Backspace': e.preventDefault(); deleteSelection(); break;
    case 'F9': e.preventDefault(); toggleRecord(); break;
    case 'Home': setPlayhead(0); break;
    case 'Escape': clearSelection(); break;
    case 'ArrowUp': case 'ArrowDown': if (view.focus === 'roll') { e.preventDefault(); transpose((e.key === 'ArrowUp' ? 1 : -1) * (e.shiftKey ? 12 : 1)); } break;
    case 'ArrowLeft': case 'ArrowRight': if (view.focus === 'roll') { e.preventDefault(); nudge((e.key === 'ArrowRight' ? 1 : -1) * snapTicks()); } break;
    default:
      if (k === 'b') setDraw();
      else if (k === 'a') toggleAutoMode();
      else if (k === 'm' && curTrack()) { pushUndo(); curTrack().mute = !curTrack().mute; buildHeaders(); buildMixerIfShown(); mixChanged(); }
  }
});
document.addEventListener('keyup', e => {
  const k = e.key.toLowerCase();
  if (keys.phys.has(k)) { const n = keys.phys.get(k); keys.phys.delete(k); noteOff(n, 'k'); }
});
window.addEventListener('blur', () => { for (const n of keys.phys.values()) noteOff(n, 'k'); keys.phys.clear(); for (const id of [...keys.down.keys()]) noteOff(+id.slice(1), id[0]); });

// -------------------------------------------------------------------------------------------------------------- frame
let frameN = 0;
function frame() {
  if (play.on) {
    playhead = tickNow();
    if (view.follow && acv?.W && view.mode === 'arrange') {
      const x = ax(playhead);
      if (x > acv.W * 0.92 || x < 0) view.sx = Math.max(0, playhead - 2 * tpBar());
    }
    $('#pos').textContent = posText(playhead);
    $('#voices').textContent = `${play.voices}/16 voices`;
    for (let i = 0; i < NMETER; i++) meters[i] = Math.max(play.peaks[i] || 0, meters[i] * 0.88);
    if (++frameN % 6 === 0) refreshAutomated();
    draw();
  } else {
    for (let i = 0; i < NMETER; i++) meters[i] *= 0.8;
  }
  for (let i = 0; i < NMETER; i++) {
    const db = meters[i] > 0 ? 20 * Math.log10(meters[i]) : -90;
    const pct = clamp((db + 48) / 48 * 100, 0, 100);
    const tm = document.getElementById(`tm${i}`);
    if (tm) tm.style.width = `${pct}%`;
    const mm = document.getElementById(`mm${i}`);
    if (mm) mm.style.height = `${pct}%`;
  }
  requestAnimationFrame(frame);
}

// --------------------------------------------------------------------------------------------------------------- wire
function wire() {
  acv = setupCanvas($('#acv'));
  rcv = setupCanvas($('#rcv'));
  acv.addEventListener('pointerdown', arrangeDown);
  acv.addEventListener('pointermove', arrangeMove);
  acv.addEventListener('pointerup', arrangeUp);
  rcv.addEventListener('pointerdown', rollDown);
  rcv.addEventListener('pointermove', rollMove);
  rcv.addEventListener('pointerup', rollUp);
  rcv.addEventListener('dblclick', e => { e.preventDefault(); rollDbl(e); });
  acv.addEventListener('dblclick', e => { e.preventDefault(); arrangeDbl(e); });
  acv.addEventListener('contextmenu', arrangeContext);
  rcv.addEventListener('contextmenu', e => {
    e.preventDefault();
    view.focus = 'roll';
    if (!curClip()) return;
    menu(e.clientX, e.clientY, [...editItems(),
      '-',
      { label: 'Select all notes', key: 'Ctrl+A', fn: selectAll },
      { label: 'Quantize', key: 'Ctrl+U', fn: quantize },
      { label: view.draw ? 'Select mode' : 'Draw mode', key: 'B', fn: () => setDraw() }]);
  });
  document.addEventListener('pointerdown', e => { if (!e.target.closest?.('#ctx')) closeMenu(); }, true);
  acv.addEventListener('wheel', e => {
    e.preventDefault();
    if (e.ctrlKey) {
      const x = e.offsetX, t = atx(x);
      view.ppt = clamp(view.ppt * (e.deltaY < 0 ? 1.15 : 1 / 1.15), 0.02, 8);
      view.sx = Math.max(0, t - x / view.ppt);
    } else if (e.shiftKey || Math.abs(e.deltaX) > Math.abs(e.deltaY)) view.sx = Math.max(0, view.sx + (e.deltaX || e.deltaY) / view.ppt);
    else view.sy = clamp(view.sy + e.deltaY, 0, scrollMax());
    $('#theadsIn').style.transform = `translateY(${-view.sy}px)`;
    draw();
  }, { passive: false });
  $('#theads').addEventListener('wheel', e => {
    view.sy = clamp(view.sy + e.deltaY, 0, scrollMax());
    $('#theadsIn').style.transform = `translateY(${-view.sy}px)`;
    draw();
  }, { passive: true });
  rcv.addEventListener('wheel', e => {
    e.preventDefault();
    const { notesBottom } = rollRegions();
    if (e.ctrlKey) {
      const x = e.offsetX, t = rtx(x);
      view.rppt = clamp(view.rppt * (e.deltaY < 0 ? 1.15 : 1 / 1.15), 0.1, 24);
      view.rsx = Math.max(0, t - (x - KW) / view.rppt);
    } else if (e.shiftKey || Math.abs(e.deltaX) > Math.abs(e.deltaY)) view.rsx = Math.max(0, view.rsx + (e.deltaX || e.deltaY) / view.rppt);
    else view.rsy = clamp(view.rsy + e.deltaY, 0, 128 * KH - (notesBottom - PRR));
    draw();
  }, { passive: false });
  // drop an instrument on the arrangement: onto a track swaps it, anywhere else adds a track
  const aw = $('#awrap');
  aw.addEventListener('dragover', e => { e.preventDefault(); });
  aw.addEventListener('drop', e => {
    e.preventDefault();
    let inst;
    try { inst = JSON.parse(e.dataTransfer.getData('text/plain')); } catch { return; }
    const rc = acv.getBoundingClientRect(), r = rowAtY(e.clientY - rc.top);
    if (r?.kind === 't') setInstrument(r.i, inst); else addTrack(inst);
  });

  $('#bPlay').onclick = () => { if (!play.on) startPlay(playStart); };
  $('#bStop').onclick = stopPlay;
  $('#bRec').onclick = toggleRecord;
  $('#bLoop').onclick = () => { pushUndo(); song.loop = !song.loop; syncTransport(); seqChanged(); };
  $('#bFollow').onclick = () => { view.follow = !view.follow; syncTransport(); };
  $('#bDraw').onclick = () => setDraw(true);
  $('#bSelect').onclick = () => setDraw(false);
  $('#bAuto').onclick = () => toggleAutoMode();
  $('#bCut').onclick = () => { editCopy(true); syncEditButtons(); };
  $('#bCopy').onclick = () => { editCopy(false); syncEditButtons(); };
  $('#bPaste').onclick = () => { editPaste(); syncEditButtons(); };
  $('#bDup').onclick = () => { editDuplicate(); syncEditButtons(); };
  // (the edit buttons act on what was focused before the click)
  for (const id of ['#bCut', '#bCopy', '#bPaste', '#bDup']) $(id).addEventListener('pointerdown', e => e.preventDefault());
  for (const b of document.querySelectorAll('#thbar button[data-sec]')) b.onclick = () => {
    const k = b.dataset.sec;
    if (k === 'auto') { toggleAutoMode(); return; }
    view[k] = !view[k];
    buildHeaders();
    draw();
  };
  $('#bZoomIn').onclick = () => { view.ppt = clamp(view.ppt * 1.4, 0.02, 8); view.rppt = clamp(view.rppt * 1.4, 0.1, 24); draw(); };
  $('#bZoomOut').onclick = () => { view.ppt = clamp(view.ppt / 1.4, 0.02, 8); view.rppt = clamp(view.rppt / 1.4, 0.1, 24); draw(); };
  $('#bUndo').onclick = doUndo;
  $('#bRedo').onclick = doRedo;
  $('#bKeys').onclick = () => toggleKeys();
  $('#bMidi').onclick = enableMidi;
  $('#bView').onclick = () => switchView();
  $('#bNew').onclick = () => newDialog().catch(report);
  $('#bOpen').onclick = () => openDialog().catch(report);
  $('#bSave').onclick = saveSong;
  $('#bExport').onclick = exportWav;
  $('#warn').onclick = () => modal('Warnings', el('ul', {}, warnings.map(w => el('li', {}, w))));
  $('#modal').addEventListener('pointerdown', e => { if (e.target.id === 'modal') closeModal(); });
  $('#tempo').onchange = e => { pushUndo(); song.tempo = clamp(Math.round(+e.target.value || 120), 20, 400); syncTransport(); seqChanged(); };
  $('#title').onchange = e => { pushUndo(); song.title = e.target.value || 'Untitled'; autosave(); };
  for (let i = 1; i <= 16; i++) $('#sigN').append(el('option', { value: i }, String(i)));
  for (const d of [2, 4, 8, 16]) $('#sigD').append(el('option', { value: d }, String(d)));
  $('#sigN').onchange = e => { pushUndo(); song.beatsPerBar = +e.target.value; seqChanged(); };
  $('#sigD').onchange = e => { pushUndo(); song.beatUnit = +e.target.value; seqChanged(); };
  for (const [v, l] of SNAPS) $('#snap').append(el('option', { value: v }, l));
  $('#snap').value = String(view.snap);
  $('#snap').onchange = e => { view.snap = e.target.value === 'bar' ? 'bar' : +e.target.value; draw(); };
  $('#quality').onchange = e => { pushUndo(); song.master.quality = e.target.value; auditionCache.clear(); seqChanged(); if (view.tab === 'master') buildMaster(); };
  $('#autoLane').onchange = e => { view.rollLane = e.target.value; draw(); };
  $('#bQuant').onclick = quantize;
  $('#clipName').onchange = e => { const c = curClip(); if (c) { pushUndo(); c.name = e.target.value; draw(); autosave(); } };
  for (const b of document.querySelectorAll('#dtabs > button')) b.onclick = () => switchTab(b.dataset.tab);
  $('#search').oninput = buildBrowser;
  document.addEventListener('mouseover', e => { const t = e.target.closest?.('[title]'); if (t && t.title) status(t.title.split('\n')[0]); });
  // detail panel splitter
  $('#split').addEventListener('pointerdown', e => {
    const sp = $('#split'), det = $('#detail'), y0 = e.clientY, h0 = det.getBoundingClientRect().height;
    sp.setPointerCapture(e.pointerId);
    const mv = ev => { det.style.height = `${clamp(h0 - (ev.clientY - y0), 120, window.innerHeight - 200)}px`; };
    sp.addEventListener('pointermove', mv);
    sp.addEventListener('pointerup', () => sp.removeEventListener('pointermove', mv), { once: true });
  });
}

async function boot() {
  wire();
  try {
    lib = await api('/api/library');
    for (const b of lib.banks) for (const p of b.programs) progIndex.set(`${b.symbol}:${p.number}`, { ...p, bank: b });
  } catch (e) { report(e); }
  // the effect devices return tracks can hold (MakerDevices): their knobs, ranges and defaults
  try {
    const d = await api('/api/devices');
    devTypes = Object.fromEntries(d.types.map(t => [t.type, t]));
    defaultReturns = d.defaultReturns || [];
    maxReturns = d.maxReturns || 8;
  } catch (e) { report(e); }
  loadClipboard();
  buildBrowser();
  let saved = null;
  try { saved = JSON.parse(localStorage.getItem('shMusicStudio.song') || 'null'); } catch { }
  try { if (saved) saved = await upgradeSong(saved); } catch (e) { report(e); saved = null; }
  song = fixSong(saved || await api('/api/template?id=demo'));
  sel.clip = song.tracks[0]?.clips.length ? 0 : -1;
  undoStack = [];
  switchTab('roll');
  switchView('arrange');
  refreshAll();
  setTimeout(focusRollOnClip, 50);
  api('/api/check', song).then(r => setWarnings(r.warnings)).catch(() => { });
  status(saved ? `Restored "${song.title}" from the last session. Space plays.` : 'Demo song loaded. Space plays; Tab shows the mixer; drag instruments from the left.');
  requestAnimationFrame(frame);
  if (new URLSearchParams(location.search).has('selftest')) document.head.append(el('script', { src: 'selftest.js' }));
}
boot();
