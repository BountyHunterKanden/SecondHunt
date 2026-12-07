// Studio self-test (open /?selftest, e.g. in a headless, muted browser): drives the page's own functions and synthetic
// pointer events, checks the song after each step, and writes PASS/FAIL lines to <pre id="selftest"> and the console.
(async () => {
  const out = [];
  let fails = 0;
  const ok = (cond, what) => { out.push(`${cond ? 'PASS' : 'FAIL'} ${what}`); if (!cond) fails++; };
  const wait = ms => new Promise(r => setTimeout(r, ms));
  const ptr = (cv, type, x, y, extra = {}) => {
    const r = cv.getBoundingClientRect();
    cv.dispatchEvent(new PointerEvent(type, { clientX: r.left + x, clientY: r.top + y, bubbles: true, pointerId: 1, button: 0, buttons: 1, ...extra }));
  };
  const click = (cv, x, y, extra) => { ptr(cv, 'pointerdown', x, y, extra); ptr(cv, 'pointerup', x, y, extra); };
  const drag = (cv, x0, y0, x1, y1, extra) => {
    ptr(cv, 'pointerdown', x0, y0, extra);
    for (let i = 1; i <= 4; i++) ptr(cv, 'pointermove', x0 + (x1 - x0) * i / 4, y0 + (y1 - y0) * i / 4, extra);
    ptr(cv, 'pointerup', x1, y1, extra);
  };
  // a real double-click: two clicks, then the browser's own dblclick event
  const dbl = (cv, x, y) => {
    click(cv, x, y);
    click(cv, x, y);
    const r = cv.getBoundingClientRect();
    cv.dispatchEvent(new MouseEvent('dblclick', { clientX: r.left + x, clientY: r.top + y, bubbles: true, button: 0, detail: 2 }));
  };
  const key = (k, extra = {}) => document.dispatchEvent(new KeyboardEvent('keydown', { key: k, bubbles: true, ...extra }));
  const errors = [];
  window.addEventListener('error', e => errors.push(String(e.message)));
  window.addEventListener('unhandledrejection', e => errors.push(String(e.reason)));
  try {
    await wait(300);
    ok(lib.banks.length > 30, `library: ${lib.banks.length} banks, ${progIndex.size} programs`);
    ok(document.querySelectorAll('#blist .item').length > 250, `browser lists ${document.querySelectorAll('#blist .item').length} instruments`);
    ok(song && song.version === 2 && song.tracks.length > 0, `song "${song.title}" (v${song.version}) with ${song.tracks.length} tracks, ${song.returns.length} returns`);
    ok(song.tracks.every(t => t.sends.length === song.returns.length), 'every track has a send per return');
    ok(document.querySelectorAll('#theadsIn .th[data-i]').length === song.tracks.length, 'a header per track');
    ok(document.querySelectorAll('#theadsIn .th[data-r]').length === song.returns.length, 'a header per return track');
    ok($('#theads').getBoundingClientRect().left > $('#awrap').getBoundingClientRect().left + 100, 'the track column is right of the arrangement');

    // search narrows the browser
    $('#search').value = 'noise';
    buildBrowser();
    const hits = document.querySelectorAll('#blist .item').length;
    $('#search').value = '';
    buildBrowser();
    ok(hits >= 1 && hits < 50, `search "noise": ${hits} hit(s)`);

    // Select | Draw switch: B toggles it, the two buttons show which
    setDraw(false);
    ok($('#bSelect').classList.contains('on') && !$('#bDraw').classList.contains('on'), 'Select mode lit by default');
    key('b');
    ok(view.draw && $('#bDraw').classList.contains('on') && !$('#bSelect').classList.contains('on'), 'B switches to Draw');
    $('#bSelect').click();
    ok(!view.draw, 'the Select button switches back');

    // piano roll, Select mode: a double-click on empty space adds a note; undo / redo it
    selectTrack(1, 0);
    switchTab('roll');
    await wait(50);
    focusRollOnClip();
    const c = curClip();
    const before = c.notes.length;
    const k0 = keyAt(PRR + (rollRegions().notesBottom - PRR) / 2), x = rx(5 * TPB) + 3, y = ky(k0) + KH / 2;
    c.notes = c.notes.filter(n => !(n.key === k0 && n.tick < 9 * TPB)); // a clear row to work in
    const base = c.notes.length;
    click(rcv, x, y);
    ok(c.notes.length === base, 'Select mode: a single click on empty space adds nothing');
    dbl(rcv, x, y);
    ok(c.notes.length === base + 1 && c.notes.some(n => n.key === k0 && n.tick === 5 * TPB), `double-click adds a note at beat 6, key ${noteName(k0)}`);
    doUndo();
    ok(curClip().notes.length === base, 'undo removes it');
    doRedo();
    ok(curClip().notes.length === base + 1, 'redo puts it back');

    // drag the new note up 2 keys and right one beat
    const n = curClip().notes.find(q => q.key === k0 && q.tick === 5 * TPB);
    const nx = rx(n.tick) + 4, ny = ky(n.key) + KH / 2;
    drag(rcv, nx, ny, nx + TPB * view.rppt, ny - 2 * KH);
    ok(n.key === k0 + 2 && n.tick === 6 * TPB, `drag the note: now ${noteName(n.key)} at tick ${n.tick}`);

    // box select: drag on empty space around the note
    sel.notes.clear();
    drag(rcv, rx(5 * TPB) + 2, ky(k0 + 3) + 2, rx(8 * TPB) - 2, ky(k0 + 1) + KH - 2);
    ok(sel.notes.size === 1 && sel.notes.has(n), `box select picks the note (${sel.notes.size} selected)`);

    // Draw mode: a drag paints a note on each grid step at one pitch; a click on a note erases it
    setDraw(true);
    const s = snapTicks(), pk = k0 - 2, py = ky(pk) + KH / 2, paint0 = curClip().notes.length;
    curClip().notes = curClip().notes.filter(q => !(q.key === pk && q.tick < 9 * TPB));
    const p0 = curClip().notes.length;
    drag(rcv, rx(2 * TPB) + 1, py, rx(2 * TPB + 3 * s) + 1, py);
    const painted = curClip().notes.filter(q => q.key === pk && q.tick >= 2 * TPB && q.tick < 2 * TPB + 4 * s);
    ok(painted.length === 4 && curClip().notes.length === p0 + 4, `Draw mode: a drag paints ${painted.length} notes (grid ${s} ticks, ${paint0} -> ${curClip().notes.length})`);
    click(rcv, rx(painted[1].tick) + 2, py);
    ok(curClip().notes.length === p0 + 3 && !curClip().notes.includes(painted[1]), 'Draw mode: a click on a note erases it');
    // Draw mode velocity lane: paint over a note's bar
    const { velTop } = rollRegions();
    const vn = painted[0];
    vn.velocity = 40;
    click(rcv, rx(vn.tick) + 1, velTop + 6);
    ok(vn.velocity > 100, `Draw mode: the velocity lane paints (${vn.velocity})`);
    setDraw(false);

    // copy + paste, duplicate (Ctrl+D) in the roll
    view.focus = 'roll';
    const cnt = curClip().notes.length;
    sel.notes = new Set(curClip().notes);
    editCopy(false);
    ok(clipboard?.kind === 'notes' && clipboard.notes.length === cnt, `copy ${cnt} notes`);
    editPaste();
    ok(curClip().notes.length === cnt * 2, `paste: ${cnt} -> ${curClip().notes.length} notes`);
    const sel2 = sel.notes.size;
    key('d', { ctrlKey: true });
    ok(curClip().notes.length === cnt * 2 + sel2, `Ctrl+D duplicates the ${sel2} pasted notes after them`);
    quantize();
    ok(curClip().notes.every(q => q.tick % snapTicks() === 0), 'quantize to the grid');

    // velocity lane (Select mode): drag the selection's velocity
    sel.notes = new Set([n]);
    click(rcv, rx(n.tick) + 1, velTop + 10);
    ok(n.velocity > 110, `velocity drag sets ${n.velocity}`);

    // the roll's automation lane list comes from the track's lanes: mixer pan plays live, a DS lane recompiles
    const rr = rollRow();
    ok(document.querySelectorAll('#autoLane option').length === laneDefs(rr).length && laneDefs(rr).some(l => l.key.startsWith('send:')) === song.returns.length > 0,
      `roll lane list: ${document.querySelectorAll('#autoLane option').length} lanes (mixer, sends, EQ, DS, tempo)`);
    $('#autoLane').value = 'pan';
    $('#autoLane').dispatchEvent(new Event('change'));
    const { autoTop } = rollRegions();
    const mixPan = () => curTrack().automation.mix.pan?.length || 0;
    const pts0 = mixPan();
    click(rcv, rx(TPB * 2), autoTop + 20);
    ok(mixPan() === pts0 + 1, `roll: mixer pan automation point added (${curTrack().automation.mix.pan?.at(-1)?.value})`);
    $('#autoLane').value = 'ds:pitch';
    $('#autoLane').dispatchEvent(new Event('change'));
    const dp0 = curTrack().automation.pitch.length;
    click(rcv, rx(TPB * 3), autoTop + 20);
    ok(curTrack().automation.pitch.length === dp0 + 1, 'roll: DS pitch-bend point added');
    $('#autoLane').value = 'volumeDb';
    $('#autoLane').dispatchEvent(new Event('change'));

    // arrangement: a double-click on an empty spot makes a clip there; drag it; Ctrl+D duplicates; Delete
    view.sx = 0;
    view.sy = 0;
    addTrack({ kind: 'square', duty: 2 }); // an empty track to work on
    const ti = sel.track, tr = song.tracks[ti];
    ok(tr.clips.length === 1 && tr.clips[0].length === 4 * tpBar(), 'a new track starts with a 4-bar clip');
    tr.clips.length = 0;
    draw();
    const rowY = i => rowTop(trackRow(i)) + TH / 2;
    const bar = tpBar();
    ok(ax(9 * bar) < acv.W, `bars 1-9 fit on the arrangement (${Math.round(acv.W)} px)`);
    const ex = ax(4 * bar) + 5, ey = rowY(ti);
    dbl(acv, ex, ey);
    ok(tr.clips.length === 1 && tr.clips[0].start === 4 * bar, `double-click makes a clip at bar 5 (${tr.clips[0]?.start})`);
    const made = tr.clips[0];
    switchTab('track');
    drag(acv, ax(made.start) + 10, ey, ax(made.start + bar) + 10, ey);
    ok(made.start === 5 * bar, `drag the clip a bar later (${made.start / bar + 1})`);
    view.focus = 'arrange';
    sel.clips = new Set([made]);
    editDuplicate();
    ok(tr.clips.length === 2 && tr.clips.some(q => q !== made && q.start === made.start + made.length), 'Ctrl+D places a copy after it');
    deleteSelection();
    ok(tr.clips.length === 1, 'Delete removes the copy');

    // Draw mode in the arrangement: a drag on a track draws a clip
    setDraw(true);
    drag(acv, ax(1 * bar) + 2, ey, ax(3 * bar) - 2, ey);
    ok(tr.clips.length === 2 && tr.clips.some(q => q.start === 1 * bar && q.length === 2 * bar), 'Draw mode: a drag on a track draws a 2-bar clip');
    setDraw(false);
    const drawn = tr.clips.find(q => q.start === 1 * bar);
    drawn.notes.push({ tick: 0, length: 24, key: 60, velocity: 100 }, { tick: bar + 48, length: 24, key: 64, velocity: 100 });

    // time selection: drag empty space across both clips' bars, copy, paste at bar 12 (lanes come along)
    pointsOf(trackRow(ti), 'volumeDb', true).push({ tick: 2 * bar, value: -12 });
    drag(acv, ax(0) + 3, ey, ax(7 * bar) - 2, ey);
    ok(sel.range && sel.range.t0 === 0 && sel.range.t1 === 7 * bar, `drag on empty space selects a time range (${sel.range ? posText(sel.range.t0) + ' - ' + posText(sel.range.t1) : 'none'})`);
    editCopy(false);
    ok(clipboard?.kind === 'arr' && clipboard.rows[0]?.clips.length === 2, `copy the range: ${clipboard?.rows?.[0]?.clips?.length} clips`);
    setPlayhead(12 * bar);
    sel.range = null;
    editPaste();
    const atBar = q => tr.clips.find(o => o.start === q * bar);
    ok(atBar(13) && atBar(13).notes.length === 2 && atBar(17), `paste at bar 13: clips at bars ${tr.clips.map(q => q.start / bar + 1).sort((a, b) => a - b).join(', ')}`);
    ok(tr.automation.mix.volumeDb.some(p => p.tick === 14 * bar && p.value === -12), 'the range\'s volume automation pasted with it');

    // several clips on two tracks: Ctrl+D copies them all after the span
    addTrack({ kind: 'square', duty: 1 });
    const t2 = sel.track, tr2 = song.tracks[t2];
    tr2.clips.length = 0;
    tr2.clips.push({ name: 'b', color: '', start: 2 * bar, length: bar, notes: [{ tick: 0, length: 24, key: 67, velocity: 100 }] });
    sel.clips = new Set([drawn, tr2.clips[0]]);
    sel.range = null;
    view.focus = 'arrange';
    editDuplicate();
    ok(tr.clips.some(q => q.start === 3 * bar && q.notes.length === 2) && tr2.clips.some(q => q.start === 4 * bar), 'multi-clip duplicate: both clips copied after the span (bars 4 and 5)');

    // track duplicate (Ctrl+D on a track header)
    const nt = song.tracks.length;
    selectTrack(ti);
    view.focus = 'tracks';
    key('d', { ctrlKey: true });
    ok(song.tracks.length === nt + 1 && song.tracks[ti + 1].name === tr.name && song.tracks[ti + 1].clips.length === tr.clips.length, `duplicate track "${tr.name}" with its ${tr.clips.length} clips`);
    deleteTrack(ti + 1);

    // return tracks: add one, give it a second effect, move it (its lanes follow), the server builds it
    const nr = song.returns.length;
    addReturn('delay');
    const ri = song.returns.length - 1, ret = song.returns[ri];
    ok(song.returns.length === nr + 1 && song.tracks.every(t => t.sends.length === nr + 1) && song.returns.every(x => x.sends.length === nr + 1),
      `add return ${letter(ri)} "${ret.name}": every track and return has a send to it`);
    ok(document.querySelectorAll(`#theadsIn .th[data-r="${ri}"]`).length === 1, 'its row shows in the track column');
    switchTab('track');
    ok(document.querySelectorAll('#dtrack .sec.dev').length === 1 && !!$('#bAddDev'), 'the device panel shows its effect and "Add an effect"');
    addDevice(ri, 'filter');
    ok(ret.devices.length === 2 && ret.devices[1].type === 'filter' && document.querySelectorAll('#dtrack .sec.dev').length === 2, 'add a filter after the delay');
    pointsOf(rowRef('r', ri), 'dev:1:cutoffHz', true).push({ tick: 0, value: 400 }, { tick: 4 * bar, value: 4000 });
    moveDevice(ri, 1, 0);
    ok(ret.devices[0].type === 'filter' && ret.automation['dev:0:cutoffHz']?.length === 2 && !ret.automation['dev:1:cutoffHz'], 'move the filter first: its cutoff automation follows it');
    ret.devices[1].on = false;
    const chkR = await api('/api/check', song);
    ok(Array.isArray(chkR.warnings), `server builds the returns (${chkR.warnings.length} warning(s))`);
    ret.devices[1].on = true;
    copyDevice(ret, 0);
    addReturn('reverb');
    pasteDevice();
    ok(song.returns.at(-1).devices.at(-1)?.type === 'filter', 'copy the filter and paste it into another return');
    deleteReturn(song.returns.length - 1);

    // track effects: none at first; the same units as a return's, added in the track's panel, part wet, automatable,
    // reordered with their lanes, shown in the header, copied to a return; the server builds them
    selectTrack(ti);
    switchTab('track');
    const tref = rowRef('t', ti);
    ok(tr.devices.length === 0 && !!$('#dtrack .trackfx') && document.querySelectorAll('#dtrack .sec.dev').length === 0, 'a track starts with no effects; its panel has an Effects section');
    addDevice(tref, 'reverb');
    ok(tr.devices.length === 1 && Math.abs(tr.devices[0].params.mix - 0.3) < 1e-9 && document.querySelectorAll('#dtrack .sec.dev').length === 1, `add a reverb to the track: it starts ${Math.round(tr.devices[0]?.params.mix * 100)}% wet`);
    addDevice(tref, 'filter');
    pointsOf(tref, 'dev:1:cutoffHz', true).push({ tick: 0, value: 500 }, { tick: 4 * bar, value: 5000 });
    ok(laneDefs(trackRow(ti)).some(l => l.key === 'dev:1:cutoffHz'), "the filter's cutoff is in the track's automation lanes");
    moveDevice(tref, 1, 0);
    ok(tr.devices[0].type === 'filter' && tr.automation.mix['dev:0:cutoffHz']?.length === 2 && !tr.automation.mix['dev:1:cutoffHz'], 'move the filter first on the track: its cutoff lane follows');
    const thIns = $(`#theadsIn .th[data-i="${ti}"] .ins`)?.textContent || '';
    ok(thIns.includes('Filter › Reverb'), `the track header lists its effects ("${thIns}")`);
    const chkT = await api('/api/check', song);
    ok(Array.isArray(chkT.warnings), `server builds a song with track effects (${chkT.warnings.length} warning(s))`);
    if (song.returns.length) {
      copyDevice(tr, 0);
      sel.kind = 'r'; sel.ret = 0;
      const nd = song.returns[0].devices.length;
      pasteDevice();
      ok(song.returns[0].devices.length === nd + 1 && song.returns[0].devices.at(-1).type === 'filter', "copy the track's filter and paste it into return A");
      song.returns[0].devices.pop();
      selectTrack(ti);
    }
    removeDevice(tref, 0);
    removeDevice(tref, 0);
    ok(tr.devices.length === 0 && !Object.keys(tr.automation.mix).some(k => k.startsWith('dev:')), 'remove both: the track is dry again, its effect lanes gone');

    // return solo: S on a return's header and mixer strip; a click solos it alone (tracks' solos go too), Ctrl+click
    // adds another, a click on a soloed one clears it
    if (song.returns.length >= 2) {
      tr.solo = true;
      buildHeaders();
      $('#theadsIn .th[data-r="0"] button.s')?.click();
      ok(song.returns[0].solo && !song.returns[1].solo && song.tracks.every(t => !t.solo), 'S on return A solos it alone (the track solo goes)');
      $('#theadsIn .th[data-r="1"] button.s')?.dispatchEvent(new MouseEvent('click', { ctrlKey: true, bubbles: true }));
      ok(song.returns[0].solo && song.returns[1].solo, 'Ctrl+click S on return B solos it too');
      buildMixer();
      ok(document.querySelectorAll('#mixer [data-strip="r0"] .ms button.s.on, #mixer [data-strip="r1"] .ms button.s.on').length === 2, 'the mixer strips show both soloed');
      ok(JSON.parse(JSON.stringify(song)).returns[0].solo === true, 'the solo is saved with the song');
      $('#theadsIn .th[data-r="0"] button.s')?.click();
      ok(song.returns.every(r => !r.solo), 'a click on soloed A clears every solo');
    }

    // automation in the arrangement: a send lane on a track (A on its knob), the knob locks to the lane
    selectTrack(ti);
    const trow = rowRef('t', ti);
    showLane(trackRow(ti), `send:${ri}`);
    ok(view.auto && $('#bAuto').classList.contains('on'), 'show lane turns automation mode on');
    draw();
    const ar = trackRow(ti), sd = laneDef(ar, `send:${ri}`);
    const sy = envY(ar, sd, laneValue(ar, `send:${ri}`, 6 * bar));
    click(acv, ax(6 * bar), sy);
    const sendPts = tr.automation.mix[`send:${ri}`];
    ok(sendPts?.length === 1, `click the send line: a send automation point (${sendPts?.[0]?.value})`);
    drag(acv, ax(6 * bar), sy, ax(6 * bar), sy - 10);
    ok(sendPts?.[0]?.value > 0, `drag the point up: send ${sendPts?.[0]?.value}`);
    switchTab('track');
    const autoRows = [...document.querySelectorAll('#dtrack .row.arow.auto')];
    ok(autoRows.length >= 2 && autoRows.every(r => r.querySelector('input').disabled), `automated sliders lock to their lanes (${autoRows.length}: volume, send)`);
    toggleAutoMode(false);

    // send knobs in the track column: shown by default (as in Ableton), the Sends toggle hides them, a drag sends the
    // track to a return
    if (song.returns.length) {
      const sbtn = $('#thbar [data-sec="showSends"]');
      ok(view.showSends && sbtn.classList.contains('on') && document.querySelectorAll('#theadsIn .sends .mini').length > 0,
        `send knobs shown in the track column by default (${document.querySelectorAll('#theadsIn .sends .mini').length}), Sends lit`);
      sbtn.click();
      ok(!view.showSends && !document.querySelector('#theadsIn .sends'), 'Sends toggle hides them');
      sbtn.click();
      const sk = document.querySelector('#theadsIn .th[data-i="0"] .sends .mini');
      ok(view.showSends && !!sk, 'and shows them again');
      if (sk) {
        song.tracks[0].sends[0] = 0;
        const kr = sk.getBoundingClientRect();
        drag(sk, 4, kr.height / 2, 64, kr.height / 2);
        ok(song.tracks[0].sends[0] > 0.2, `drag the A knob: track 1 sends ${Math.round(song.tracks[0].sends[0] * 100)}% to ${song.returns[0].name}`);
        song.tracks[0].sends[0] = 0;
      }
    }

    // loop-slice kits: labelled, the Loop button lays the pieces out in key order on their grid, tempo match
    const loopKits = [...progIndex.values()].filter(p => p.loop);
    ok(loopKits.length === 5 && loopKits.every(p => p.kind === 'slices' && /Loop slices/.test(p.name)), `loop-slice kits: ${loopKits.map(p => p.name).join('; ')}`);
    $('#search').value = 'escape';
    buildBrowser();
    const lbs = [...document.querySelectorAll('#blist .item.kind-slices .lb')];
    ok(lbs.length === 2, `browser: a Loop button on the ${lbs.length} Escape loop kits`);
    {
      const nTracks = song.tracks.length, oldTempo = song.tempo;
      song.tempo = 120;
      if (nTracks < 16 && lbs[0]) {
        lbs[0].click();
        const t = song.tracks[song.tracks.length - 1], c = t?.clips[0];
        const inOrder = c?.notes.length === 16 && c.notes.every((n, i) => n.key === 60 + i && n.tick === i * 24 && n.length === 24);
        ok(song.tracks.length === nTracks + 1 && /Escape 0\d loop/.test(t.name) && inOrder && c.length === 2 * tpBar(),
          `Loop button: track "${t?.name}", ${c?.notes.length} notes C4..D#5 on 1/8 notes, clip ${c ? c.length / tpBar() : '?'} bars`);
        ok(/120 BPM/.test($('#hint').textContent) && !!$('#looptempo') && !!$('#loopbtn'), `tempo hint + "${$('#looptempo')?.textContent}" button`);
        $('#looptempo')?.click();
        ok(song.tempo === 128 && !$('#looptempo'), `Set song to 128 BPM: tempo ${song.tempo}, button gone`);
        $('#loopbtn').click();
        const t2 = song.tracks[song.tracks.length - 1];
        ok(t2.clips.length === 2 && t2.clips[1].start === t2.clips[0].start + t2.clips[0].length && t2.clips[1].notes.length === 16, `Lay out the loop: a second clip right after (${t2.clips.map(x => posText(x.start)).join(', ')})`);
        doUndo(); doUndo(); doUndo();
        ok(song.tracks.length === nTracks && song.tempo === 120, `undo x3: back to ${song.tracks.length} tracks, ${song.tempo} BPM`);
      }
      song.tempo = oldTempo;
    }
    $('#search').value = '';
    buildBrowser();

    // mixer: a strip per track and return plus the master; the master tab has no old effect sections
    switchView('mixer');
    ok(document.querySelectorAll('#mixer .strip').length === song.tracks.length + song.returns.length + 1 && document.querySelectorAll('#mixer .strip.ret').length === song.returns.length,
      `mixer: ${document.querySelectorAll('#mixer .strip').length} strips (tracks, returns, master)`);
    ok(!!$(`#mm${18 + ri}`) && document.querySelectorAll(`#mixer [data-strip="t${ti}"] .mini`).length >= song.returns.length + 4, 'mixer strips have sends, EQ, pan and return meters');
    switchView('arrange');
    switchTab('master');
    const heads = [...document.querySelectorAll('#dmaster .sec h4')].map(h => h.textContent);
    ok(!heads.some(h => /reverb|delay|chorus/i.test(h)) && heads.length >= 2, `master tab: ${heads.join(', ')}`);

    // a held key on a looping sound keeps looping while held
    let holdInst = null;
    for (const b of lib.banks) for (const p of b.programs) if (p.sustains && (!holdInst || /magma/i.test(b.title) && !/magma/i.test(holdInst.t))) holdInst = { t: b.title + ' ' + p.name, inst: { kind: 'rom', bank: b.symbol, program: p.number }, key: Math.round((p.lowKey + p.highKey) / 2) };
    if (holdInst) {
      const h = await audition(defTrack(holdInst.inst), holdInst.key, 100, 4, true, true);
      ok(h?.src?.loop && h.src.loopEnd > h.src.loopStart, `held key on "${holdInst.t}" loops ${h?.src?.loopStart?.toFixed(2)}-${h?.src?.loopEnd?.toFixed(2)} s`);
      h?.release();
      const h2 = await audition(defTrack(holdInst.inst), holdInst.key, 100, 0.5, true, false);
      ok(h2 && !h2.src.loop, 'a click (not held) plays once');
      h2?.release();
    } else ok(false, 'no holding sound in the library');

    deleteTrack(t2);
    deleteTrack(ti);
    switchTab('roll');

    // slice editor: cut Results 04's first trumpet note (D5) out of its phrase sample and play it as a track's sound
    if (progIndex.has('BANK_RESULTS:4')) {
      addTrack({ kind: 'rom', bank: 'BANK_RESULTS', program: 4 });
      const st = sel.track;
      switchTab('track');
      ok(!!$('#slicebtn'), 'track devices offer "Slice a note..." for a sampled sound');
      $('#slicebtn').click();
      for (let i = 0; i < 60 && !(slicer.data && slicer.notes.length && slicer.m); i++) await wait(100);
      const first = slicer.notes[0];
      ok(slicer.open && slicer.notes.length >= 5 && first && first.key === 74 && first.clean && slicer.pick === 0,
        `slicer: ${slicer.notes.length} notes found, first ${first ? noteName(first.key) + (first.clean ? ' clean' : ' ' + first.why) : 'none'}, picked`);
      ok(slicer.loopOn && slicer.loopStart >= 0 && slicer.rootKey === 74, `picked note loops ${(slicer.loopStart / slicer.rate).toFixed(3)}-${(slicer.end / slicer.rate).toFixed(3)} s, root ${noteName(slicer.rootKey)} ${slicer.tune} c`);
      const cv = $('#slcv'), s0 = slicer.start, x0 = sx(s0);
      ptr(cv, 'pointerdown', x0, 100);
      ptr(cv, 'pointermove', x0 + 30, 100);
      ptr(cv, 'pointerup', x0 + 30, 100);
      ok(slicer.start > s0, `drag the Start marker: ${s0} -> ${slicer.start} frames`);
      ptr(cv, 'pointerdown', sx(first.start) + 2, 12); // click the note's block: back to it
      ptr(cv, 'pointerup', sx(first.start) + 2, 12);
      ok(slicer.start === first.start && slicer.pick === 0, 'click the note above the waveform picks it again');
      await measureCut(true);
      ok(slicer.m && slicer.m.key === 74 && slicer.loopStart >= 0, `Find pitch + loop: ${slicer.m ? noteName(slicer.m.key) : '-'}, loop from ${slicer.loopStart}`);
      applySlice(false);
      const si = song.tracks[st]?.instrument;
      ok($('#modal').hidden && si?.kind === 'slice' && si.slice.rootKey === 74 && si.slice.loopStart >= 0 && song.tracks[st].name.endsWith('D5'), `Use on this track: "${song.tracks[st]?.name}" plays the slice`);
      const h = await audition(song.tracks[st], 62, 100, 1, true);
      const ab = [...auditionCache.values()].pop();
      ok(h && ab && ab.duration > 1, `slice audition at D4: ${ab ? ab.duration.toFixed(2) : 0} s of sound`);
      const chk2 = await api('/api/check', song);
      ok(!chk2.warnings.some(w => w.includes(song.tracks[st].name)), `server builds the slice track (${chk2.warnings.length} warning(s))`);
      deleteTrack(st);
    } else ok(false, 'BANK_RESULTS 04 not in this import');

    // server agrees with the edited song
    const chk = await api('/api/check', song);
    ok(Array.isArray(chk.warnings), `server check: ${chk.warnings.length} warning(s), ${chk.maxVoices} voices at most`);

    // playback: chunks arrive, the playhead moves, an edit restarts at the playhead, a mix change and a mix lane apply
    // live (no restart), returns meter
    selectTrack(0, 0);
    if (song.returns.length) song.tracks[0].sends[0] = 0.6;
    await startPlay(0);
    await wait(1200);
    const ph1 = tickNow();
    ok(play.on && ph1 > 50, `playing: playhead at tick ${Math.round(ph1)} after 1.2 s (${posText(ph1)})`);
    ok(play.peaks[16] > 0.01 || play.peaks[17] > 0.01, `master meter ${play.peaks[16]?.toFixed(3)}`);
    ok(!song.returns.length || play.peaks.slice(18).some(v => v > 0.0005), `return meters ${play.peaks.slice(18, 18 + song.returns.length).map(v => v.toFixed(3)).join(' ')}`);
    const id1 = play.id;
    pushUndo();
    curClip().notes.push({ tick: 0, length: 12, key: 60, velocity: 90 });
    seqChanged();
    await wait(600);
    ok(play.on && play.id > id1, `edit while playing restarts at the playhead (session ${id1} -> ${play.id})`);
    const id2 = play.id;
    song.tracks[0].volumeDb = -20;
    mixChanged();
    await wait(200);
    pointsOf(rowRef('t', 0), 'volumeDb', true).push({ tick: 0, value: -6 }, { tick: 8 * bar, value: -30 });
    laneChanged('volumeDb');
    await wait(300);
    ok(play.on && play.id === id2, `a mix change and a mix lane apply live, no restart (session ${play.id})`);
    if (song.returns.length) {
      toggleSolo(song.returns[0]);
      song.tracks[0].devices.push(newDevice('filter', true));
      mixChanged();
      await wait(400);
      ok(play.on && play.id === id2, `soloing a return and adding a track effect apply live, no restart (session ${play.id})`);
      toggleSolo(song.returns[0]);
      song.tracks[0].devices.length = 0;
      mixChanged();
    }
    stopPlay();
    ok(!play.on, 'stop');

    ok(errors.length === 0, `no page errors${errors.length ? ': ' + errors.join(' | ') : ''}`);
  } catch (e) {
    ok(false, `exception: ${e.stack || e}`);
  }
  out.push(fails ? `STUDIO SELFTEST FAIL (${fails})` : 'STUDIO SELFTEST PASS');
  console.log(out.join('\n'));
  await fetch('/api/log', { method: 'POST', body: '\n' + out.join('\n') }).catch(() => { });
  document.body.append(Object.assign(document.createElement('pre'), { id: 'selftest', textContent: out.join('\n') }));
  try { localStorage.removeItem('shMusicStudio.song'); localStorage.removeItem('shMusicStudio.clipboard'); } catch { }
})();
