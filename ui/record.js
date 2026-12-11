'use strict';
// Record page + session pages (loaded after notes.js).
S.rec = null; S.sessions = [];
const media = p => { const base = (S.rec?.cfg?.dir || '').replace(/[\\/]+$/, ''); if (!p || !base || !p.toLowerCase().startsWith(base.toLowerCase())) return ''; return 'https://media.bedrock/' + p.slice(base.length + 1).split(/[\\/]/).map(encodeURIComponent).join('/'); };
const iconOf = g => g?.icon ? 'https://thumbs.bedrock/' + encodeURIComponent(g.icon.split(/[\\/]/).pop()) : '';
const dur = s => { s = Math.round(+s || 0); const h = Math.floor(s / 3600), m = Math.floor(s / 60) % 60, x = s % 60; return (h ? h + ':' + String(m).padStart(2, '0') : m) + ':' + String(x).padStart(2, '0'); };
const MODE = { fast: 'Fast record', detailed: 'Session', prerecord: 'Verified', clip: 'Clip' };
let recTimer = null;

async function loadRec() { S.rec = await call('recState'); renderStatus(); return S.rec; }
async function loadSessions() { S.sessions = await call('sessions'); }
wv?.addEventListener('message', e => {
  const m = e.data;
  if (m.type === 'locked') { S.sessions = []; S.sessionsLoaded = false; S.peerSes = null; S.peers = null; return; } // decrypted list leaves memory with the lock
  if (m.type !== 'rec' || !S.unlocked) return;
  const ev = m.event;
  if (ev.type === 'recSaved') { S.sessions.unshift(ev.session); }
  loadRec().then(() => { if (['record', 'session'].includes(tab()?.view)) rerender(); });
});
// keep the recording timer ticking in the status bar / page
setInterval(() => {
  if (!S.rec?.recording) return;
  const t = dur((Date.now() - new Date(S.rec.since)) / 1000);
  const a = $('#rec-clock'); if (a) a.textContent = t;
  const b = $('#rec-status'); if (b) b.textContent = 'REC ' + t;
}, 500);

const _renderStatus = renderStatus;
renderStatus = function () {
  _renderStatus();
  const st = $('#status'); if (!st || !S.rec) return;
  if (S.rec.recording) st.insertAdjacentHTML('afterbegin', `<span class="si click rec-pill" data-act="go" data-arg="record"><i class="rec-dot"></i><span id="rec-status">REC ${dur((Date.now() - new Date(S.rec.since)) / 1000)}</span></span>`);
  else if (S.rec.running) st.insertAdjacentHTML('afterbegin', `<span class="si click" data-act="go" data-arg="record" title="Replay buffer is on">${ic('clock')}buffer ${dur(S.rec.bufferSec)}</span>`);
};

function gameCard(g, f) {
  const r = S.rec?.roblox || {};
  return `<div class="game-card">
    ${iconOf(g) ? `<img src="${iconOf(g)}" alt="">` : `<div class="gc-ph">${ic('game')}</div>`}
    <div class="grow">
      <div class="gc-name">${esc(g?.name || 'Desktop')}</div>
      <div class="small muted">${g?.platform === 'Roblox' ? `Roblox · place <span class="mono">${esc(g.placeId)}</span>${g.creator ? ' · by ' + esc(g.creator) : ''}` : g?.version ? esc(g.platform || '') + ' ' + esc(g.version) : 'whatever is in front when you record'}</div>
      ${g?.platform === 'Roblox' ? `<div class="small faint">${r.running ? 'Detected from the running Roblox client' : 'Last game Roblox logged'}</div>` : ''}
    </div>
    <div class="gc-set"><input class="in sm mono" data-m="placeId" value="${esc(f.placeId || '')}" placeholder="Roblox place id" style="width:150px"><button class="btn sm" data-act="setPlace">${ic('search')}Set</button>${f.game ? `<button class="btn sm ghost" data-act="autoGame">Auto</button>` : ''}</div>
  </div>`;
}

// recordings made on linked computers: info + hashes + picture, the video stays there
S.peerSes = null; const peerThumbs = {};
function peerSection(t) {
  if (S.peerSes === null) { S.peerSes = []; call('peerSessions').then(r => { S.peerSes = r; if (tab() === t) rerender(); }).catch(() => { }); return ''; }
  if (!S.peerSes.length) return '';
  const byPc = {}; for (const s of S.peerSes) (byPc[s.pc] ||= []).push(s);
  queueMicrotask(loadPeerThumbs);
  return `<h2>On your other computers</h2>` + Object.entries(byPc).map(([pc, list]) => `
    <div class="ses-group"><div class="sg-head">${ic('drive')}<b>${esc(pc)}</b>${list[0].error ? `<span class="small" style="color:var(--warn)">${esc(list[0].error)}</span>` : `<span class="faint small">${list.length} · ${dur(list.reduce((a, s) => a + (+s.duration || 0), 0))}</span>`}</div>
    ${list[0].error ? '' : `<div class="ses-grid">${list.map(s => `<div class="ses" data-act="session" data-arg="peer:${esc(s.peer)}:${esc(s.id)}">
      <div class="ses-thumb"><img data-pthumb="${esc(s.peer)}:${esc(s.id)}" ${peerThumbs[s.peer + ':' + s.id] ? `src="${peerThumbs[s.peer + ':' + s.id]}"` : ''} alt=""><span class="ses-dur">${dur(s.duration)}</span>${s.mode === 'prerecord' ? `<span class="ses-badge">${ic('shield')}Verified</span>` : ''}</div>
      <div class="ses-t">${esc(s.title || (s.game?.name || '') + ' · ' + (MODE[s.mode] || 'Recording'))}</div>
      <div class="ses-s">${esc(new Date(s.started || s.created).toLocaleString(undefined, { dateStyle: 'medium', timeStyle: 'short' }))} · ${fmt(s.size)}</div></div>`).join('')}</div>`}</div>`).join('');
}
async function loadPeerThumbs() {
  for (const img of $$('img[data-pthumb]')) {
    const k = img.dataset.pthumb; if (peerThumbs[k] !== undefined) continue;
    peerThumbs[k] = '';
    const [peer, id] = k.split(':');
    try { peerThumbs[k] = await call('peerThumb', { peer, id }) || ''; img.src = peerThumbs[k]; } catch { }
  }
}

VIEWS.record = {
  title: 'Record',
  render(t) {
    const f = t.f; const st = S.rec;
    if (!st || !S.sessionsLoaded) { S.sessionsLoaded = true; Promise.all([loadRec(), loadSessions()]).then(() => tab() === t && rerender()); return `<div class="page"><h1 class="title">Record</h1><p class="muted">Loading…</p></div>`; }
    const c = st.cfg; const g = f.game || st.game;
    f.username ??= c.username || st.roblox?.username || '';
    const hk = k => esc(c[k] || '');
    const groups = {}; for (const s of S.sessions) (groups[s.game?.name || 'Desktop'] ||= []).push(s);
    return `<div class="page wide">
      <div class="crumbs">${ic('film')}Record</div>
      <h1 class="title">Record</h1>
      ${!st.ffmpeg ? callout('warn', 'film', 'FFmpeg is needed for recording', `<button class="btn sm" data-act="install" data-arg="ffmpeg">Install FFmpeg</button>`) : ''}
      ${st.error && !st.running ? callout('bad', 'alert', 'The last capture stopped', `<span class="mono small">${esc(st.error.slice(0, 300))}</span>`) : ''}
      ${st.recording ? `<div class="rec-live"><i class="rec-dot big"></i><div class="grow"><div class="rl-t">${esc(MODE[st.mode] || 'Recording')} · <span id="rec-clock" class="mono">${dur((Date.now() - new Date(st.since)) / 1000)}</span></div>
          <div class="small muted">${esc(st.session?.game?.name || '')} · ${fmt(st.recBytes)} so far · ${esc(st.encoder || '')}</div></div>
          <button class="btn danger big" data-act="recStop">${ic('stop')}Stop <span class="kbd-hint" style="color:inherit">${hk(st.mode === 'prerecord' ? 'hkPre' : 'hkRecord')}</span></button></div>` : ''}
      ${gameCard(g, f)}
      <div class="grid3" style="margin-top:4px">
        <div class="field"><label>Username <span class="faint">(optional)</span></label><input class="in" data-m="username" value="${esc(f.username)}" placeholder="${st.roblox?.username ? '' : 'your account name'}"></div>
        <div class="field"><label>In recordings</label>${seg('umode', f.umode ?? c.usernameMode ?? 'show', [['show', 'Show'], ['hash', 'Hash'], ['hide', 'Hide']])}<div class="hint">Hash proves it's your account without showing the name.</div></div>
      </div>
      ${st.recording ? '' : `<div class="rec-actions">
        <div class="act-card" data-act="recGo" data-arg="fast"><div class="ic">${ic('play')}</div><b>Fast record</b><span>Just the game - nothing to fill in. Game, version and account are picked up automatically.</span><span class="kbd-hint">${hk('hkRecord')}</span></div>
        <div class="act-card" data-act="recDetails"><div class="ic">${ic('text')}</div><b>Record with details</b><span>Add a title, what you're doing and notes - stored with the video and its hashes.</span></div>
        <div class="act-card" data-act="recPre"><div class="ic">${ic('shield')}</div><b>Verified pre-record</b><span>Start <b>before</b> opening the game. The video shows every running app, a live clock and the account - proof nothing ran first.</span><span class="kbd-hint">${hk('hkPre')}</span></div>
      </div>`}
      ${f.details && !st.recording ? `<div class="card" style="margin:12px 0">
        <div class="field"><label>Title</label><input class="in" data-m="title" value="${esc(f.title || '')}" placeholder="${esc(g?.name || 'Session')} run"></div>
        <div class="field"><label>Description</label><textarea class="in" data-m="desc" placeholder="What you're doing, rules, anything a viewer should know">${esc(f.desc || '')}</textarea></div>
        <div class="btns"><button class="btn primary" data-act="recGo" data-arg="${f.details === 'pre' ? 'prerecord' : 'detailed'}">${ic(f.details === 'pre' ? 'shield' : 'play')}${f.details === 'pre' ? 'Start verified pre-record' : 'Start recording'}</button><button class="btn ghost" data-act="set" data-arg="details" data-v="">Cancel</button></div>
        ${f.details === 'pre' ? `<p class="small muted">After you start: the verified panel appears on the right of your screen. Then open ${esc(g?.name || 'the game')}. Once the game has been in front for 20 seconds the panel shrinks to a small badge in the corner that keeps the clock on screen.</p>` : ''}
      </div>` : ''}
      <h2>Replay buffer</h2>
      <div class="buffer-row">
        ${sw('bufOn', st.running && c.buffer, 'Keep the last few minutes', `Always recording into a rolling buffer on ${esc((c.dir || '').slice(0, 2))} (temp). Nothing is saved until you press ${hk('hkClip')}.`)}
        <div class="grow"></div>
        ${seg('bufMin', c.bufferMin, [[1, '1 min'], [2, '2 min'], [5, '5 min'], [10, '10 min']])}
        <button class="btn" data-act="recClip" ${st.running ? '' : 'disabled'}>${ic('download')}Save clip <span class="kbd-hint">${hk('hkClip')}</span></button>
      </div>
      ${st.running ? `<p class="small muted">${dur(st.bufferSec)} in the buffer · ${fmt(st.bufferBytes)} on disk · ${esc(st.encoder || '')}</p>` : ''}
      <h2>Sessions</h2>
      ${S.sessions.length ? Object.entries(groups).map(([name, list]) => `
        <div class="ses-group"><div class="sg-head">${iconOf(list[0].game) ? `<img src="${iconOf(list[0].game)}" alt="">` : ic('game')}<b>${esc(name)}</b><span class="faint small">${list.length} · ${dur(list.reduce((a, s) => a + (+s.duration || 0), 0))}</span></div>
        <div class="ses-grid">${list.map(s => `<div class="ses" data-act="session" data-arg="${s.id}">
          <div class="ses-thumb">${s.thumb ? `<img src="${media(s.thumb)}" alt="" loading="lazy">` : ''}<span class="ses-dur">${dur(s.duration)}</span>${s.mode === 'prerecord' ? `<span class="ses-badge">${ic('shield')}Verified</span>` : ''}</div>
          <div class="ses-t">${esc(s.title || MODE[s.mode] || 'Recording')}</div>
          <div class="ses-s">${esc(new Date(s.started || s.created).toLocaleString(undefined, { dateStyle: 'medium', timeStyle: 'short' }))} · ${fmt(s.size)}${s.ping?.avg != null ? ` · ${s.ping.avg} ms` : ''}</div></div>`).join('')}</div></div>`).join('')
        : `<p class="muted">Nothing recorded yet. Press ${hk('hkRecord')} in a game, or turn on the replay buffer and press ${hk('hkClip')} after something good happens.</p>`}
      ${peerSection(t)}
      <h2>Recording settings</h2>
      <div class="set-grid" style="max-width:640px">
        <span>Save to</span><div class="inrow"><span class="mono small" style="flex:1;overflow:hidden;text-overflow:ellipsis">${esc(c.dir)}</span><button class="btn sm" data-act="recDir">${ic('folderopen')}Change</button></div>
        <span>Frame rate</span>${seg('fps', c.fps, [[30, '30'], [60, '60']])}
        <span>Quality</span>${seg('quality', c.quality, [[19, 'High'], [23, 'Balanced'], [28, 'Small files']])}
        <span>Encoder</span><select class="in sm" data-m="encoder" style="width:auto">${[['auto', 'Automatic (GPU first)'], ['h264_nvenc', 'NVIDIA NVENC'], ['h264_amf', 'AMD AMF'], ['h264_qsv', 'Intel Quick Sync'], ['libx264', 'CPU (x264)']].map(([v, l]) => `<option value="${v}" ${c.encoder === v ? 'selected' : ''}>${l}</option>`).join('')}</select>
        <span>Save clip</span><input class="in sm mono" data-m="hkClip" value="${hk('hkClip')}" style="width:150px">
        <span>Start / stop</span><input class="in sm mono" data-m="hkRecord" value="${hk('hkRecord')}" style="width:150px">
        <span>Verified pre-record</span><input class="in sm mono" data-m="hkPre" value="${hk('hkPre')}" style="width:150px">
      </div>
      ${sw('audDesk', c.desktopAudio, 'Record game and PC sound')}${sw('audMic', c.mic, 'Record my microphone too', 'Mixed into the same track.')}
      ${Object.entries(st.hotkeys || {}).some(([, v]) => v === false) ? callout('warn', 'alert', 'A hotkey is taken', 'Another app already uses one of these key combos - pick a different one.') : ''}
      <div class="btns"><button class="btn" data-act="recSave">${ic('check')}Save settings</button></div>
    </div>`;
  },
};

async function recSettings(patch) { S.rec = await call('recSettings', { settings: patch }); renderStatus(); rerender(); }
Object.assign(ACT, {
  setPlace: async () => { const f = F(); const id = (f.placeId || '').trim(); if (!/^\d+$/.test(id)) throw new Error('A place id is a number, like 1234567890 (it is in the web address of the game page).'); notice('Looking it up on Roblox…'); f.game = await call('robloxPlace', { placeId: id }); rerender(); },
  autoGame: () => { F().game = null; F().placeId = ''; rerender(); },
  recDetails: () => { F().details = 'details'; rerender(); },
  recPre: () => { F().details = 'pre'; rerender(); },
  recGo: async mode => {
    const f = F(); const st = S.rec;
    const game = f.game || st.game;
    const meta = { username: (f.username || '').trim() || null, usernameMode: f.umode ?? st.cfg.usernameMode ?? 'show', title: f.title || null, description: f.desc || null };
    if (meta.username) call('recSettings', { settings: { username: meta.username, usernameMode: meta.usernameMode } });
    notice(mode === 'prerecord' ? 'Verified pre-record started - now open the game' : 'Recording');
    await call('recStart', { mode, game, meta });
    f.details = null; f.title = f.desc = '';
    await loadRec(); rerender();
  },
  recStop: async () => { notice('Finishing the video…'); await call('recStop'); await loadRec(); await loadSessions(); rerender(); },
  recClip: async () => { notice('Saving clip…'); await call('recClip'); await loadSessions(); rerender(); },
  bufOn: () => recSettings({ buffer: !(S.rec.running && S.rec.cfg.buffer) }),
  audDesk: () => recSettings({ desktopAudio: !S.rec.cfg.desktopAudio }),
  audMic: () => recSettings({ mic: !S.rec.cfg.mic }),
  recDir: async () => { const d = await call('pickFolder', { title: 'Save recordings in…' }); if (d) recSettings({ dir: d }); },
  recSave: () => { const f = F(); const p = {}; for (const k of ['encoder', 'hkClip', 'hkRecord', 'hkPre']) if (f[k] != null) p[k] = f[k]; return recSettings(p).then(() => notice('Saved', 'good')); },
  session: id => go('session', id),
});
// segmented controls on the Record page save straight away
const _setAct = ACT.set;
ACT.set = (k, el) => {
  if (tab().view === 'record' && ['bufMin', 'fps', 'quality'].includes(k)) return recSettings({ [k === 'bufMin' ? 'bufferMin' : k]: +el.dataset.v });
  return _setAct(k, el);
};

// ping during the recording: numbers, a small graph and the spikes (times are from the start of the video)
function pingBlock(p) {
  if (!p) return '';
  const tone = v => v == null ? '' : v < 60 ? 'good' : v < 120 ? 'warn' : 'bad';
  const stat = (label, v, unit = ' ms', t = tone(v)) => `<div class="ping-stat"><span>${label}</span><b class="${t}">${v ?? '–'}${v != null ? unit : ''}</b></div>`;
  let graph = '';
  const ser = p.series || [];
  if (ser.length > 1) {
    const ok = ser.filter(v => v >= 0), hi = Math.max(60, ...ok) * 1.1, W = 600, H = 90, x = i => (i / (ser.length - 1) * W).toFixed(1), y = v => (H - v / hi * H).toFixed(1);
    let d = '', pen = false;
    ser.forEach((v, i) => { if (v < 0) { pen = false; return; } d += (pen ? 'L' : 'M') + x(i) + ' ' + y(v) + ' '; pen = true; });
    const lost = ser.map((v, i) => v === -1 ? `<rect x="${x(i) - 2}" y="0" width="4" height="${H}" class="lost"/>` : v === -2 ? `<rect x="${x(i) - 2}" y="0" width="4" height="${H}" class="gap"/>` : '').join('');
    const avgY = p.avg != null ? `<line x1="0" x2="${W}" y1="${y(p.avg)}" y2="${y(p.avg)}" class="avg"/>` : '';
    const dots = (p.spikes || []).filter(k => !k.lost).map(k => { const i = Math.min(ser.length - 1, Math.round(k.t / (p.seriesEvery || 2))); return `<circle cx="${x(i)}" cy="${y(Math.min(k.ms, hi))}" r="3.5" class="spike"/>`; }).join('');
    graph = `<svg class="ping-graph" viewBox="0 0 ${W} ${H}" preserveAspectRatio="none">${lost}${avgY}<path d="${d}"/>${dots}</svg>`;
  }
  const sp = p.spikes || [];
  return `<h2>Connection</h2>
    <p class="small muted">Measured every ${p.every || 2} s to the ${esc(p.target === 'Roblox game server' ? 'Roblox game server you were on' : 'internet (1.1.1.1)')}.</p>
    <div class="ping-stats">${stat('Average', p.avg)}${stat('Typical worst (95%)', p.p95)}${stat('Best', p.min)}${stat('Worst', p.max)}${stat('Lost', p.loss, '%', p.loss > 2 ? 'bad' : p.loss > 0 ? 'warn' : 'good')}${stat('Spikes', sp.length, '', sp.length > 5 ? 'warn' : 'good')}</div>
    ${graph}
    ${sp.length ? `<div class="ping-spikes">${sp.map(k => `<span class="chip ${k.lost ? 'bad' : 'warn'}">${dur(k.t)} · ${k.lost ? 'lost' : k.ms + ' ms'}${k.len > 2 ? ` · ${k.len} s` : ''}</span>`).join('')}</div>` : '<p class="small" style="color:var(--good)">No spikes.</p>'}`;
}

// leaving and rejoining Roblox servers during the recording
function serversBlock(v) {
  if (!v?.events?.length) return '';
  const ev = v.events; let seenLeave = false;
  return `<h2>Servers</h2>
    <p class="small muted">${v.joins} join${v.joins === 1 ? '' : 's'} · ${v.leaves} leave${v.leaves === 1 ? '' : 's'}, from Roblox's own log. Gray in the graph above is time between servers.</p>
    <div class="srv-line">${ev.map(e => { const rej = e.event === 'join' && seenLeave; if (e.event === 'leave') seenLeave = true;
      return `<div class="srv ${e.event}${e.otherGame ? ' other' : ''}"><span class="mono">${dur(e.t)}</span><b>${e.event === 'leave' ? 'Left the server' : rej ? 'Rejoined' : 'Joined'}</b>${e.otherGame ? `<span class="chip warn">another game · place ${esc(e.placeId)}</span>` : e.event === 'join' && rej ? '<span class="faint small">same game, new server</span>' : ''}</div>`; }).join('')}</div>`;
}

VIEWS.session = {
  title: t => { const s = S.sessions.find(x => x.id === t.arg) || (S.peerSes || []).find(x => 'peer:' + x.peer + ':' + x.id === t.arg); return s ? (s.title || MODE[s.mode] || 'Recording') : 'Session'; },
  render(t) {
    if (!S.sessionsLoaded) { S.sessionsLoaded = true; loadSessions().then(() => tab() === t && rerender()); return '<div class="page"><p class="muted">Loading…</p></div>'; }
    const remote = t.arg?.startsWith('peer:');
    const s = remote ? (S.peerSes || []).find(x => 'peer:' + x.peer + ':' + x.id === t.arg) : S.sessions.find(x => x.id === t.arg);
    if (!s) return `<div class="page"><h1 class="title">Session not found</h1></div>`;
    const f = t.f; f.title ??= s.title || ''; f.desc ??= s.description || '';
    const g = s.game || {}; const it = s.integrity;
    return `<div class="page wide">
      <div class="crumbs">${ic('film')}<a class="link" data-act="go" data-arg="record">Record</a> / ${esc(g.name || 'Desktop')}</div>
      <input class="in" data-m="title" value="${esc(f.title)}" placeholder="${esc(MODE[s.mode] || 'Recording')}" style="font-size:26px;font-weight:700;height:46px;background:none;padding:0;margin-bottom:8px">
      ${remote ? `<div class="ses-remote">${peerThumbs[s.peer + ':' + s.id] ? `<img src="${peerThumbs[s.peer + ':' + s.id]}" alt="">` : ''}<div>${ic('drive')} Recorded on <b>${esc(s.pc)}</b> - the video stays on that PC. Its hashes below let anyone check a copy of it.</div></div>` : `<video class="ses-video" controls preload="metadata" src="${media(s.file)}"></video>`}
      <div class="props" style="margin-top:14px">
        ${prop('game', 'Game', `${iconOf(g) ? `<img src="${iconOf(g)}" class="gi" alt="">` : ''}<span>${esc(g.name || 'Desktop')}</span>${g.platform ? `<span class="chip">${esc(g.platform)}</span>` : ''}${g.version ? `<span class="chip">v${esc(g.version)}</span>` : ''}`)}
        ${g.placeId ? prop('hash', 'Place id', `<span class="mono">${esc(g.placeId)}</span><span class="faint small">universe ${esc(g.universeId)}</span>`) : ''}
        ${g.placeIdSha256 ? prop('hash', 'Place id SHA-256', hashEl(g.placeIdSha256)) : ''}
        ${s.username ? prop('key', 'Player', esc(s.username)) : s.usernameSha256 ? prop('key', 'Player (hashed)', `${hashEl(s.usernameSha256, 'Hash copied')}<button class="btn sm ghost" data-act="copy" data-copy="${esc(JSON.stringify({ username: '(your username)', salt: s.usernameSalt, check: 'sha256(salt + \':\' + lowercase username) = ' + s.usernameSha256 }))}" data-what="Proof copied - add your username before sharing">Prove it's me</button>`) : ''}
        ${prop('shield', 'Type', `<span class="chip ${s.mode === 'prerecord' ? 'good' : ''}">${esc(MODE[s.mode] || s.mode)}</span>`)}
        ${prop('clock', 'Recorded', `${esc(new Date(s.started || s.created).toLocaleString())} · ${dur(s.duration)}`)}
        ${prop('hash', 'Video SHA-256', hashEl(s.sha256, 'Video hash copied'))}
        ${prop('hash', 'Info file SHA-256', hashEl(s.metaSha256, 'Hash copied'))}
        ${prop('file', 'File', `<span class="mono small">${esc(s.file)}</span> · ${fmt(s.size)} · ${esc(s.encoder || '')} ${esc(s.fps || '')} fps`)}
      </div>
      ${remote ? '' : `
      <div class="field"><label>Description</label><textarea class="in" data-m="desc" placeholder="What happened, rules, anything a viewer should know">${esc(f.desc)}</textarea></div>
      <div class="btns"><button class="btn" data-act="sesSave">${ic('check')}Save</button><button class="btn ghost" data-act="reveal" data-arg="${esc(s.file)}">${ic('folderopen')}Show in folder</button><button class="btn ghost" data-act="sesLock">${ic('lock')}Lock into a rock…</button><button class="btn ghost" data-act="copy" data-copy="${esc(JSON.stringify({ bedrock: 'session/1', game: g.name, placeId: g.placeId, mode: s.mode, started: s.started, ended: s.ended, videoSha256: s.sha256, infoSha256: s.metaSha256, appsSha256: it?.snapshotSha256, player: s.username || (s.usernameSha256 ? 'sha256:' + s.usernameSha256 : undefined) }, null, 2))}" data-what="Proof copied">${ic('copy')}Copy proof</button><button class="btn danger" data-act="sesDel">${ic('trash')}Delete</button></div>`}
      ${pingBlock(s.ping)}
      ${serversBlock(s.servers)}
      ${it ? `<h2>Verified session</h2>
        <p class="small muted">These lists are exactly what the panel showed on screen at the start of the video. Apps hash ${hashEl(it.snapshotSha256)}</p>
        <div class="grid2">
          <div><h3>Running when recording started</h3><div class="list">${it.snapshot.filter(x => !x.windows).map(x => `<div class="row static" style="min-height:30px"><span class="grow t">${esc(x.name)}</span><span class="chip ${x.signed ? '' : 'warn'}">${esc(x.publisher)}${x.signed ? '' : ' · not signed'}</span></div>`).join('') || '<p class="muted small">Only Windows itself.</p>'}</div>
            <p class="small faint">+ ${it.snapshot.filter(x => x.windows).length} Windows processes</p></div>
          <div><h3>Started or stopped during the session</h3><div class="list">${it.events.filter(x => !/^(svchost|conhost|RuntimeBroker|backgroundTaskHost|dllhost|SearchProtocolHost|WmiPrvSE)\.exe$/i.test(x.name)).map(x => `<div class="row static" style="min-height:30px"><span class="mono small" style="width:56px">${dur(x.t)}</span><span class="grow t">${x.event === 'start' ? '+' : '−'} ${esc(x.name)}</span><span class="faint small">${esc(x.publisher)}</span></div>`).join('') || '<p class="muted small">Nothing.</p>'}</div></div>
        </div>` : ''}
    </div>`;
  },
};
Object.assign(ACT, {
  sesSave: async () => { const t = tab(); S.sessions = await call('sessionUpdate', { id: t.arg, fields: { title: t.f.title || null, description: t.f.desc || null } }); renderTabs(); notice('Saved', 'good'); },
  sesDel: async () => {
    const id = tab().arg;
    if (!await confirmBox('Delete this recording?', 'Removes it from Bedrock and deletes the video and its info file.', 'Delete', true)) return;
    S.sessions = await call('sessionDelete', { id, files: true }); closeTab(S.active);
  },
  sesLock: () => { const s = S.sessions.find(x => x.id === tab().arg); go('game', null, { fresh: true }); ACT.useVideo(s.file); },
});

// ribbon + palette
COMMANDS.push(['Record (fast)', () => call('recStart', { mode: 'fast' }).then(loadRec), 'film'], ['Save clip', () => ACT.recClip(), 'download'], ['Recordings', () => go('record'), 'film']);
I.play = '<path d="M6 4l14 8-14 8z"/>';
const _shell = shell;
shell = function () {
  _shell();
  $('.ribbon .rb[data-arg="vault"]')?.insertAdjacentHTML('afterend', `<button class="rb" data-act="go" data-arg="record" data-tip="Record">${ic('film')}</button>`);
};
loadRec().catch(() => { });
