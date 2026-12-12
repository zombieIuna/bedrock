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
  if (ev.type === 'recPart' && ev.state === 'inCloud') {
    notice(`Part ${ev.n} of the recording is in ${ev.remote}${ev.saved ? '' : ' - still recording'}`);
    if (ev.saved) { loadSessions().then(() => { if (['recordings', 'recgame', 'session'].includes(tab()?.view)) rerender(); renderSide(); }); return; }
  }
  if (ev.type === 'offloaded') { loadSessions().then(() => { if (['recordings', 'recgame', 'session'].includes(tab()?.view)) rerender(); renderSide(); }); return; }
  if (ev.type === 'recGame') notice(`Recording ${ev.game}${ev.how === 'joined' ? ' - picked up when you joined' : ''}`);
  if (ev.type === 'backedUp') { loadSessions().then(() => typeof refreshIndex === 'function' && refreshIndex()).then(() => { if (['recordings', 'recgame', 'session'].includes(tab()?.view)) rerender(); renderSide(); }); return; }
  loadRec().then(() => { if (['record', 'recordings', 'recgame', 'session'].includes(tab()?.view)) rerender(); if (S.sideMode === 'recordings') renderSide(); });
});
// keep the recording timer ticking in the status bar / page
setInterval(() => {
  if (!S.rec?.recording) return;
  const t = dur((Date.now() - new Date(S.rec.since)) / 1000);
  const a = $('#rec-clock'); if (a) a.textContent = t;
  const b = $('#rec-status'); if (b) b.textContent = 'REC ' + t;
  const pc = $('#pause-clock'); if (pc && S.rec.paused) pc.textContent = dur((Date.now() - new Date(S.rec.paused)) / 1000);
}, 500);

const _renderStatus = renderStatus;
renderStatus = function () {
  _renderStatus();
  const st = $('#status'); if (!st || !S.rec) return;
  if (S.rec.recording && S.rec.paused) st.insertAdjacentHTML('afterbegin', `<span class="si click" style="color:var(--warn);font-weight:600" data-act="go" data-arg="record">${ic('pause')}PAUSED</span>`);
  else if (S.rec.recording) st.insertAdjacentHTML('afterbegin', `<span class="si click rec-pill" data-act="go" data-arg="record"><i class="rec-dot"></i><span id="rec-status">REC ${dur((Date.now() - new Date(S.rec.since)) / 1000)}</span></span>`);
  if (S.rec.saving || S.rec.partStep) st.insertAdjacentHTML('afterbegin', `<span class="si" title="Finishing in the background">${ic('clock')}${esc(S.rec.partStep || `saving ${S.rec.saving}`)}…</span>`);
  if (!S.rec.recording && S.rec.running) st.insertAdjacentHTML('afterbegin', `<span class="si click" data-act="go" data-arg="record" title="Replay buffer is on">${ic('clock')}buffer ${dur(S.rec.bufferSec)}</span>`);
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
    <div class="acct"><div class="acct-head">${ic('drive')}<b>${esc(pc)}</b>${list[0].error ? `<span class="small" style="color:var(--warn)">${esc(list[0].error)}</span>` : `<span class="faint small">${list.length} · ${dur(list.reduce((a, s) => a + (+s.duration || 0), 0))} · right-click a video to download it</span>`}</div>
    ${list[0].error ? '' : libGroups(list).map(g => `<div class="small muted" style="margin:8px 0 6px">${esc(g.name)}</div><div class="vgrid">${sortSes(g.list).map(s => sesCard(s, true)).join('')}</div>`).join('')}</div>`).join('');
}
async function loadPeerThumbs() {
  for (const img of $$('img[data-pthumb]')) {
    const k = img.dataset.pthumb; if (peerThumbs[k] !== undefined) continue;
    peerThumbs[k] = '';
    const [peer, id] = k.split(':');
    try { peerThumbs[k] = await call('peerThumb', { peer, id }) || ''; img.src = peerThumbs[k]; } catch { }
  }
}

// ---------- organizing: game -> account -> recordings (oldest first unless you flip it) ----------
const when2 = s => new Date(s.started || s.created);
const recSort = () => S.settings.recSort || 'old';
const sortSes = list => list.slice().sort((a, b) => recSort() === 'old' ? when2(a) - when2(b) : when2(b) - when2(a));
const acctName = (key, list = []) => S.rec?.cfg?.accounts?.[key]?.name || list.find(s => s.username)?.username || (key ? 'Account ' + key.slice(0, 6).toUpperCase() : 'No account');
const gMeta = name => S.rec?.cfg?.gameMeta?.[name] || {};
const gLabel = name => gMeta(name).name || name;
function libGroups(list) {
  const games = {};
  for (const s of list) {
    const gm = s.filedUnder || s.game; const name = gm?.name || 'Desktop';
    const g = games[name] ||= { name, game: gm, list: [], accounts: {} };
    g.list.push(s); if (!g.game?.icon && gm?.icon) g.game = gm;
    (g.accounts[s.account || ''] ||= []).push(s);
  }
  return Object.values(games).sort((a, b) => a.name === 'Desktop' ? 1 : b.name === 'Desktop' ? -1 : gLabel(a.name).localeCompare(gLabel(b.name)));
}
const acctList = g => Object.entries(g.accounts).map(([key, list]) => ({ key, list: sortSes(list), label: acctName(key, list) }))
  .sort((a, b) => (a.key ? 0 : 1) - (b.key ? 0 : 1) || when2(a.list[0]) - when2(b.list[0]));
const sesTitle = s => s.title || MODE[s.mode] || 'Recording';
const sesWhen = s => when2(s).toLocaleString(undefined, { dateStyle: 'medium', timeStyle: 'short' });
const backedUp = s => !!s.rock && S.index?.some(e => e.id === s.rock);
function needSessions(t) {
  if (S.rec && S.sessionsLoaded) return false;
  S.sessionsLoaded = true; Promise.all([loadRec(), loadSessions()]).then(() => { if (tab() === t) rerender(); renderSide(); });
  return true;
}

// a big recording card: picture, title, description, when, how long, connection
function sesCard(s, remote) {
  const thumb = remote ? peerThumbs[s.peer + ':' + s.id] : media(s.thumb);
  const id = remote ? `peer:${s.peer}:${s.id}` : s.id;
  return `<div class="vcard" ${remote ? '' : 'draggable="true"'} data-act="session" data-arg="${esc(id)}" data-sid="${esc(id)}">
    <div class="vc-thumb">${thumb ? `<img src="${thumb}" alt="" loading="lazy">` : remote ? `<img data-pthumb="${esc(s.peer)}:${esc(s.id)}" alt="">` : ''}
      <span class="ses-dur">${dur(s.duration)}</span>
      ${s.mode === 'prerecord' ? `<span class="ses-badge">${ic('shield')}Verified</span>` : s.mode === 'clip' ? `<span class="ses-badge clip">Clip</span>` : ''}
      ${!remote && s.offloaded ? `<span class="vc-bk off" title="In ${esc(s.offloaded.remote)}, encrypted - opens from there">${ic('cloud')}in the cloud</span>` : !remote && backedUp(s) ? `<span class="vc-bk" title="Backed up, encrypted">${ic('cloud')}</span>` : ''}
    </div>
    <div class="vc-body">
      <div class="vc-t">${esc(sesTitle(s))}</div>
      ${s.description ? `<div class="vc-d">${esc(s.description)}</div>` : ''}
      <div class="vc-s">${esc(sesWhen(s))} · ${fmt(s.size)}${s.ping?.avg != null ? ` · <span class="${s.ping.avg < 60 ? 'good' : s.ping.avg < 120 ? 'warn' : 'bad'}">${s.ping.avg} ms</span>` : ''}${s.servers?.leaves ? ` · ${s.servers.leaves} rejoin${s.servers.leaves === 1 ? '' : 's'}` : ''}</div>
    </div>
  </div>`;
}
const gameIcon = (g, cls = '') => iconOf(g) ? `<img class="${cls}" src="${iconOf(g)}" alt="">` : `<div class="${cls} gi-ph">${ic(g?.name ? 'game' : 'monitor')}</div>`;

// ---------- Recordings: the library, like a folder of games ----------
VIEWS.recordings = {
  title: 'Recordings',
  render(t) {
    if (needSessions(t)) return `<div class="page wide"><h1 class="title">Recordings</h1><p class="muted">Loading…</p></div>`;
    const groups = libGroups(S.sessions); const st = S.rec; const c = st.cfg;
    const total = S.sessions.reduce((a, s) => a + (+s.size || 0), 0);
    return `<div class="page wide">
      <div class="crumbs">${ic('film')}Recordings</div>
      <div class="lib-head"><div class="grow"><h1 class="title" style="margin:0">Recordings</h1>
        <div class="small muted">${S.sessions.length} recording${S.sessions.length === 1 ? '' : 's'} · ${groups.length} game${groups.length === 1 ? '' : 's'} · ${fmt(total)} · ${recSort() === 'old' ? 'oldest first' : 'newest first'}</div></div>
        <button class="btn ghost" data-act="recSortFlip">${ic('layers')}${recSort() === 'old' ? 'Newest first' : 'Oldest first'}</button>
        <button class="btn ghost" data-act="reveal" data-arg="${esc(c.dir)}">${ic('folderopen')}Open folder</button>
        ${st.recording ? `${st.paused ? `<button class="btn primary" data-act="recResume">${ic('play')}Resume</button>` : `<button class="btn" data-act="recPause">${ic('pause')}Pause</button>`}<button class="btn danger" data-act="recStop"><i class="rec-dot"></i>Stop · <span id="rec-clock" class="mono">${dur((Date.now() - new Date(st.since)) / 1000)}</span></button>` : `<button class="btn primary" data-act="go" data-arg="record">${ic('play')}Record</button>`}
      </div>
      ${st.saving || st.partStep ? `<div class="callout info small" style="margin:10px 0">${ic('clock')} ${st.saving ? `Saving ${st.saving} recording${st.saving === 1 ? '' : 's'} in the background` : 'Long recording'}${st.partStep ? ` · ${esc(st.partStep)}` : ''}…</div>` : ''}
      ${groups.length ? [['Games', groups.filter(g => g.name !== 'Desktop')], ['Desktop & other apps', groups.filter(g => g.name === 'Desktop')]].filter(([, gs]) => gs.length).map(([h, gs]) => `<div class="lib-sec">${ic(h === 'Games' ? 'film' : 'monitor')}${h}<span class="faint small">${h === 'Games' ? 'drag a video onto a game to file it there' : ''}</span></div><div class="gfolders">${gs.map(g => { const accts = Object.keys(g.accounts).filter(Boolean).length; const last = sortSes(g.list).at(recSort() === 'old' ? -1 : 0);
        return `<div class="gfolder" data-act="recGame" data-arg="${esc(g.name)}" data-game="${esc(g.name)}" data-drop-game="${esc(g.name)}">
          ${gameIcon(g.game, 'gf-icon')}
          <div class="gf-name">${esc(gLabel(g.name))}</div>${gMeta(g.name).description ? `<div class="gf-s faint gf-desc" title="${esc(gMeta(g.name).description)}">${esc(gMeta(g.name).description)}</div>` : ''}
          <div class="gf-s">${g.list.length} video${g.list.length === 1 ? '' : 's'} · ${dur(g.list.reduce((a, s) => a + (+s.duration || 0), 0))}${accts > 1 ? ` · ${accts} accounts` : ''}</div>
          <div class="gf-s faint">last ${esc(when2(last).toLocaleDateString(undefined, { dateStyle: 'medium' }))}</div>
        </div>`; }).join('')}</div>`).join('')
      : `<div class="empty-lib">${ic('film')}<b>No recordings yet</b><span>Press <span class="kbd-hint">${esc(c.hkRecord)}</span> in a game, or turn on the replay buffer and press <span class="kbd-hint">${esc(c.hkClip)}</span> after something good happens.</span></div>`}
      ${peerSection(t)}
    </div>`;
  },
};

// one game: its accounts, each with its recordings
VIEWS.recgame = {
  title: t => gLabel(t.arg || 'Game'),
  render(t) {
    if (needSessions(t)) return `<div class="page wide"><p class="muted">Loading…</p></div>`;
    const g = libGroups(S.sessions).find(x => x.name === t.arg);
    if (!g) return `<div class="page wide"><div class="crumbs">${ic('film')}<a class="link" data-act="recLib">Recordings</a></div><h1 class="title">${esc(t.arg)}</h1><p class="muted">No recordings of this game any more.</p></div>`;
    const gm = g.game || {}; const accts = acctList(g);
    return `<div class="page wide">
      <div class="crumbs">${ic('film')}<a class="link" data-act="recLib">Recordings</a> / ${esc(gLabel(g.name))}</div>
      <div class="gpage-head" data-game="${esc(g.name)}">${gameIcon(gm, 'gp-icon')}
        <div class="grow"><h1 class="title" style="margin:0">${esc(gLabel(g.name))}</h1>
          ${gMeta(g.name).description ? `<p style="margin:4px 0;white-space:pre-wrap">${esc(gMeta(g.name).description)}</p>` : ''}
          ${gLabel(g.name) !== g.name ? `<div class="small faint">Recorded as ${esc(g.name)}</div>` : ''}
          <div class="small muted">${gm.platform === 'Roblox' ? `Roblox · place <span class="mono">${esc(gm.placeId)}</span>${gm.creator ? ' · by ' + esc(gm.creator) : ''} · ` : ''}${g.list.length} video${g.list.length === 1 ? '' : 's'} · ${dur(g.list.reduce((a, s) => a + (+s.duration || 0), 0))} · ${fmt(g.list.reduce((a, s) => a + (+s.size || 0), 0))}</div></div>
        <button class="btn ghost" data-act="gameEdit" data-arg="${esc(g.name)}">${ic('text')}Edit name & description</button>
        <button class="btn ghost" data-act="recSortFlip">${ic('layers')}${recSort() === 'old' ? 'Newest first' : 'Oldest first'}</button>
      </div>
      ${accts.map(a => `<div class="acct" data-acct="${esc(a.key)}">
        <div class="acct-head"><span class="acct-av">${esc((a.label.replace(/^Account /, '')[0] || '?').toUpperCase())}</span>
          <b>${esc(a.label)}</b><span class="faint small">${a.list.length} · ${dur(a.list.reduce((x, s) => x + (+s.duration || 0), 0))}</span>
          ${a.key ? `<a class="link small" data-act="acctRename" data-arg="${esc(a.key)}">Rename</a>` : ''}</div>
        <div class="vgrid">${a.list.map(s => sesCard(s)).join('')}</div>
      </div>`).join('')}
      ${accts.length > 1 ? `<p class="small faint">Accounts are told apart by their Roblox user id (kept only as a keyed hash on this PC), so a renamed account stays one account.</p>` : ''}
    </div>`;
  },
};

// ---------- Record: start recordings ----------
VIEWS.record = {
  title: 'Record',
  render(t) {
    const f = t.f; const st = S.rec;
    if (needSessions(t)) return `<div class="page"><h1 class="title">Record</h1><p class="muted">Loading…</p></div>`;
    const c = st.cfg; const g = f.game || st.game;
    f.username ??= c.username || st.roblox?.username || '';
    const hk = k => esc(c[k] || '');
    return `<div class="page wide">
      <div class="crumbs">${ic('film')}<a class="link" data-act="recLib">Recordings</a> / Record</div>
      <h1 class="title">Record</h1>
      ${!st.ffmpeg ? callout('warn', 'film', 'FFmpeg is needed for recording', `<button class="btn sm" data-act="install" data-arg="ffmpeg">Install FFmpeg</button>`) : ''}
      ${st.error && !st.running ? callout('bad', 'alert', 'The last capture stopped', `<span class="mono small">${esc(st.error.slice(0, 300))}</span>`) : ''}
      ${st.recording ? `<div class="rec-live"><i class="rec-dot big"></i><div class="grow"><div class="rl-t">${esc(MODE[st.mode] || 'Recording')} · <span id="rec-clock" class="mono">${dur((Date.now() - new Date(st.since)) / 1000)}</span></div>
          <div class="small muted">${esc(st.session?.game?.name || '')} · ${fmt(st.recBytes)} so far · ${esc(st.encoder || '')}</div></div>
          ${st.paused ? `<button class="btn primary big" data-act="recResume">${ic('play')}Resume <span class="kbd-hint" style="color:inherit">${hk('hkPause')}</span></button>` : `<button class="btn big" data-act="recPause">${ic('pause')}Pause <span class="kbd-hint">${hk('hkPause')}</span></button>`}
          <button class="btn danger big" data-act="recStop">${ic('stop')}Stop <span class="kbd-hint" style="color:inherit">${hk(st.mode === 'prerecord' ? 'hkPre' : 'hkRecord')}</span></button></div>
        ${st.paused ? `<div class="card pause-card"><div class="inrow"><i class="pause-dot"></i><b>Paused</b><span class="mono" id="pause-clock">${dur((Date.now() - new Date(st.paused)) / 1000)}</span><span class="grow"></span><span class="small muted">nothing is being recorded</span></div>
          <div class="field" style="margin:10px 0 0"><label>What's the break for? <span class="faint">(goes into the video as a chapter and into its proof)</span></label>
          <input class="in" id="break-reason" value="${esc(st.pauseReason === 'Break' ? '' : st.pauseReason || '')}" placeholder="Eating, phone call, bathroom…" maxlength="80"></div>
          <p class="small muted" style="margin:6px 0 0">While you're away Bedrock notes whether there was any keyboard or mouse input with the game in front (not which keys) and whether you stayed in the same server - so the proof can say no progress was made.</p></div>` : ''}` : ''}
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
        ${f.details === 'pre' ? `<p class="small muted">After you start: the verified panel appears on the right of your screen. Then open ${esc(g?.name || 'the game')}. Once the game has been in front for 20 seconds the panel shrinks to a small bar in the corner that keeps the clock on screen.</p>` : ''}
      </div>` : ''}
      <h2>Replay buffer</h2>
      <div class="buffer-row">
        ${sw('bufOn', st.running && c.buffer, `Keep the last ${c.bufferMin} minutes`, `Always recording into a rolling buffer (temp). Nothing is saved until you press ${hk('hkClip')}.`)}
        <div class="grow"></div>
        <button class="btn" data-act="recClip" ${st.running ? '' : 'disabled'}>${ic('download')}Save clip <span class="kbd-hint">${hk('hkClip')}</span></button>
      </div>
      ${st.running ? `<p class="small muted">${dur(st.bufferSec)} in the buffer · ${fmt(st.bufferBytes)} on disk · ${esc(st.encoder || '')}</p>` : ''}
      <p class="small muted" style="margin-top:18px">Hotkeys, quality, sound, where videos go and automatic backups are in <a class="link" data-act="recSettingsOpen">Settings → Recording</a>.</p>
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
  recStop: async () => { notice('Finishing the video…'); await call('recStop'); await loadRec(); await loadSessions(); rerender(); renderSide(); },
  recClip: async () => { notice('Saving clip…'); await call('recClip'); await loadSessions(); rerender(); renderSide(); },
  bufOn: () => recSettings({ buffer: !(S.rec.running && S.rec.cfg.buffer) }),
  session: id => go('session', id),
  recLib: () => {
    const hidden = $('#app').classList.contains('no-side');
    if (S.sideMode !== 'recordings') { S.sideMode = 'recordings'; S.filter = ''; $('#tree-filter').value = ''; call('settingsSave', { settings: { sideMode: 'recordings' } }); }
    if (hidden) ACT.toggleSide();
    go('recordings');
  },
  recGame: name => go('recgame', name),
  recSortFlip: () => { S.settings.recSort = recSort() === 'old' ? 'new' : 'old'; call('settingsSave', { settings: { recSort: S.settings.recSort } }); rerender(); renderSide(); },
  gameEdit: name => editGame(name),
  acctRename: async key => {
    const cur = S.rec?.cfg?.accounts?.[key]?.name || '';
    const v = await askText('Name this account', 'Shown only in your own lists (empty = automatic)', cur); if (v === null) return;
    S.rec = await call('accountName', { key, name: v }); rerender(); renderSide();
  },
  sesBringBack: () => { const s = S.sessions.find(x => x.id === tab().arg); if (s) bringBack(s); },
  sesPart: i => { const f = F(); f.part = +i; f.stream = null; f.autoplay = true; rerender(); },
  sesStream: async () => {
    const t = tab(), f = t.f; const s = S.sessions.find(x => x.id === t.arg); if (!s) return;
    const parts = partsOf(s); const part = parts ? parts[f.part ?? 0] : null;
    try {
      const r = await job('streamOpen', { id: s.id, part: part && !part.last ? part.idx : -1 }, m => { if (!f.streamJob) { f.streamJob = m.id; rerender(); } });
      f.stream = { ...r, key: parts ? 'p' + (f.part ?? 0) : 'all' };
    } catch (e) { fail(e); } finally { f.streamJob = null; if (tab() === t) rerender(); }
  },
  sesShare: () => { const s = S.sessions.find(x => x.id === tab().arg); if (s) shareBox(s); },
  shareCopy: url => copy(url, 'Link copied'),
  shareStop: async id => { if (!await confirmBox('Stop sharing?', 'The shared copy is deleted from the cloud, so the link stops working.', 'Stop sharing', true)) return; try { S.shares = await call('shareStop', { id }); notice('Link stopped', 'good'); rerender(); } catch (e) { fail(e); } },
  sesOffload: () => { const s = S.sessions.find(x => x.id === tab().arg); if (s) offload(s); },
  sesKeep: async () => { const s = S.sessions.find(x => x.id === tab().arg); if (!s) return; await call('sessionUpdate', { id: s.id, fields: { keepLocal: !s.keepLocal } }); await loadSessions(); rerender(); },
  offOn: () => recSettings({ offload: !(S.rec.cfg.offload ?? true) }),
  sesUnfile: async () => { await call('sessionFileUnder', { id: tab().arg, game: null }); await loadSessions(); renderSide(); rerender(); notice('Back under the recorded game', 'good'); },
  recPause: async () => { S.rec = { ...S.rec, ...(await call('recPause', { reason: '' })) }; notice('Paused - nothing is being recorded'); await loadRec(); rerender(); },
  recResume: async () => { const r = $('#break-reason')?.value; if (r != null) await call('recBreakNote', { reason: r }); await call('recResume'); notice('Recording again'); await loadRec(); rerender(); },
  recSettingsOpen: () => { go('settings'); setTimeout(() => ACT.jump('Recording'), 60); },
});
const _setAct = ACT.set;
ACT.set = (k, el) => {
  if (tab().view === 'settings' && ['bufMin', 'fps', 'quality'].includes(k)) return recSettings({ [k === 'bufMin' ? 'bufferMin' : k]: +el.dataset.v });
  if (tab().view === 'settings' && k === 'bkCopies') return bkSettings({ copies: +el.dataset.v });
  return _setAct(k, el);
};

// ---------- sidebar: Recordings folder (game > account > video) ----------
const _renderSide = renderSide;
renderSide = function () {
  if (S.sideMode !== 'recordings') return _renderSide();
  const el = $('#tree'); if (!el) return;
  $('#side-head').innerHTML = `<span class="side-title">RECORDINGS</span>
    <button class="ib sm" data-act="go" data-arg="record" title="Record">${ic('play')}</button>
    <button class="ib sm" data-act="recSortFlip" title="${recSort() === 'old' ? 'Oldest first (click: newest first)' : 'Newest first (click: oldest first)'}">${ic('layers')}</button>
    <button class="ib sm" data-act="reveal" data-arg="${esc(S.rec?.cfg?.dir || '')}" title="Open the folder">${ic('folderopen')}</button>`;
  $('#tree-filter').placeholder = 'Search games, titles, accounts';
  if (!S.sessionsLoaded || !S.rec) { el.innerHTML = '<div class="t-empty">Loading…</div>'; S.sessionsLoaded = true; Promise.all([loadRec(), loadSessions()]).then(() => { renderSide(); if (['recordings', 'recgame', 'record'].includes(tab()?.view)) rerender(); }); return; }
  const q = S.filter;
  const list = q ? S.sessions.filter(s => [s.game?.name, s.title, s.description, acctName(s.account), MODE[s.mode]].some(x => String(x || '').toLowerCase().includes(q))) : S.sessions;
  if (!list.length) { el.innerHTML = `<div class="t-empty">${q ? 'No match.' : `No recordings yet.<br><a class="link" data-act="go" data-arg="record">Record something</a>.`}</div>`; return; }
  const cur = tab()?.view === 'session' ? tab().arg : null;
  const item = s => `<div class="t-item ${s.id === cur ? 'on' : ''}" draggable="true" data-act="session" data-arg="${s.id}" data-sid="${s.id}" title="${esc(sesTitle(s) + ' · ' + sesWhen(s))}">${ic(s.mode === 'prerecord' ? 'shield' : s.mode === 'clip' ? 'clock' : 'film')}<span class="nm">${esc(s.title || when2(s).toLocaleString(undefined, { month: 'short', day: 'numeric', hour: '2-digit', minute: '2-digit' }))}</span><span class="meta">${dur(s.duration)}</span></div>`;
  el.innerHTML = libGroups(list).map(g => {
    const k = 'r:' + g.name; const closed = S.tree.closed[k] && !q; const accts = acctList(g);
    const inner = accts.map(a => {
      if (!a.key && accts.length === 1) return a.list.map(item).join('');
      const ak = k + '|' + a.key; const ac = S.tree.closed[ak] && !q;
      return `<div class="t-folder ${ac ? 'closed' : ''}" data-act="fold" data-arg="${esc(ak)}" data-acct="${esc(a.key)}">${ic('chev', 'chev')}<span class="nm">${ic('user')}${esc(a.label)}</span><span class="meta">${a.list.length}</span></div>
        <div class="t-kids ${ac ? 'closed' : ''}">${a.list.map(item).join('')}</div>`;
    }).join('');
    return `<div class="t-folder ${closed ? 'closed' : ''}" data-act="fold" data-arg="${esc(k)}" data-game="${esc(g.name)}" data-drop-game="${esc(g.name)}">${ic('chev', 'chev')}<span class="nm">${iconOf(g.game) ? `<img class="t-gi" src="${iconOf(g.game)}" alt="">` : ''}${esc(gLabel(g.name))}</span><span class="meta">${g.list.length}</span></div>
      <div class="t-kids ${closed ? 'closed' : ''}">${inner}</div>`;
  }).join('');
};
I.user = '<circle cx="12" cy="8" r="4"/><path d="M4 21a8 8 0 0 1 16 0"/>';
I.monitor = '<rect x="2" y="3" width="20" height="14" rx="2"/><path d="M8 21h8M12 17v4"/>';

// ---------- right-click on recordings ----------
async function saveCopy(s) {
  const to = await call('pickSave', { title: 'Save a copy of the video', name: `${s.game?.name || 'Recording'} - ${sesTitle(s)} - ${when2(s).toISOString().slice(0, 10)}.mp4`.replace(/[\\/:*?"<>|]/g, '_'), filter: 'MP4 video|*.mp4' });
  if (!to) return;
  notice('Saving a copy…');
  const r = s.peer ? await job('peerVideo', { peer: s.peer, id: s.id, pc: s.pc, to }) : await job('sessionCopy', { id: s.id, to });
  notice('Saved', 'good'); call('reveal', { path: r.path });
}
const proofOf = s => JSON.stringify({ bedrock: 'session/1', game: s.game?.name, placeId: s.game?.placeId, mode: s.mode, started: s.started, ended: s.ended, videoSha256: s.sha256, infoSha256: s.metaSha256, appsSha256: s.integrity?.snapshotSha256, player: s.username || (s.usernameSha256 ? 'sha256:' + s.usernameSha256 : undefined) }, null, 2);
function sesMenu(id) {
  const remote = id.startsWith('peer:');
  const s = remote ? (S.peerSes || []).find(x => 'peer:' + x.peer + ':' + x.id === id) : S.sessions.find(x => x.id === id);
  if (!s) return [];
  if (remote) return [
    { label: 'Open', icon: 'film', run: () => go('session', id) },
    { label: `Download to this PC…`, icon: 'download', run: () => saveCopy(s) },
    { label: 'Copy video SHA-256', icon: 'hash', run: () => copy(s.sha256, 'Hash copied') },
    { label: 'Copy proof', icon: 'copy', run: () => copy(proofOf(s), 'Proof copied') },
  ];
  return [
    { label: 'Open', icon: 'film', run: () => go('session', id) },
    { label: 'Open in new tab', icon: 'plus', run: () => go('session', id, { newTab: true }) },
    { label: 'Edit title & description…', icon: 'text', run: () => editSession(s) },
    { label: 'Play in Windows player', icon: 'play', run: () => call('openPath', { path: s.file }) },
    { label: 'Show in folder', icon: 'folderopen', run: () => call('reveal', { path: s.file }) },
    '-',
    ...(s.offloaded ? [{ label: `Bring back from ${s.offloaded.remote}`, icon: 'download', run: () => bringBack(s) }] : [
    { label: 'Save a copy…', icon: 'download', run: () => saveCopy(s) },
    { label: 'Move to the cloud (free up space)', icon: 'cloud', run: () => offload(s) }]),
    { label: backedUp(s) ? 'Backed up (encrypted) - back up again' : 'Back up now (encrypted)', icon: 'cloud', run: () => backupNow(s) },
    { label: 'Share a link…', icon: 'ext', run: () => shareBox(s) },
    { label: 'Copy video SHA-256', icon: 'hash', run: () => copy(s.sha256, 'Hash copied') },
    { label: 'Copy proof', icon: 'copy', run: () => copy(proofOf(s), 'Proof copied') },
    '-',
    { label: partsOf(s) ? `Delete the whole recording (${partsOf(s).length} parts)…` : 'Delete…', icon: 'trash', danger: true, run: () => delSession(s) },
  ];
}
async function offload(s) {
  if (!await confirmBox('Move it to the cloud?', `"${esc(sesTitle(s))}" (${fmt(s.size)}) is encrypted into your cloud with the most room, the copy there is checked, and then the video is deleted from this PC. It stays in the list - open it to bring it back.`, 'Move it')) return;
  notice('Moving to the cloud, encrypted…');
  try { await job('sessionOffload', { id: s.id }); await loadSessions(); notice('Moved - space freed', 'good'); rerender(); renderSide(); } catch (e) { fail(e); }
}
async function bringBack(s) {
  const size = +(s.offloaded.size || s.size) || 0, free = await call('diskFree', { path: s.file });
  if (free - size < 2 * 2 ** 30) return confirmBox('Not enough room', `It's ${fmt(size)} and this drive has ${fmt(free)} free (Bedrock keeps 2 GB spare). ${BIG(s) ? 'Play it from the cloud instead, or free' : 'Free'} some space first.`, 'OK');
  const mins = Math.max(1, Math.round(size / (8 * 2 ** 20) / 60));
  if (!await confirmBox('Download it back?', `${fmt(size)} from ${esc(s.offloaded.remote)} - roughly ${mins} min on a fast connection. This drive will have ${fmt(free - size)} free after.${(free - size) < 12 * 2 ** 30 ? ' That\'s getting low, so it may be moved to the cloud again later.' : ''}`, 'Download')) return;
  notice(`Bringing it back from ${s.offloaded.remote}…`);
  try { await job('sessionBringBack', { id: s.id }); await loadSessions(); notice('Back on this PC - SHA-256 matches', 'good'); rerender(); renderSide(); } catch (e) { fail(e); }
}
function shareBox(s) {
  const clouds = (S.remotes || []).filter(r => r.type !== 'alias');
  if (!clouds.length) return confirmBox('No cloud to share from', 'Connect Dropbox, MEGA or another cloud in Clouds first - the shared copy goes there.', 'OK');
  const total = (s.segments || []).reduce((a, x) => a + (+x.size || 0), +s.size || 0);
  modal(`<h2>${ic('ext')} Share a link</h2>
    <p class="muted">A copy of the video goes into a folder in your cloud, and anyone with the link can watch or download it until it ends. <b>This copy isn't encrypted</b> - that's what lets people watch it.</p>
    <div class="field"><label>From</label><select class="in" id="sh-remote">${clouds.map(r => `<option value="${esc(r.name)}">${esc(r.name)} (${esc(r.label || r.type)})</option>`).join('')}</select></div>
    <div class="field"><label>Link works for</label><div class="seg" id="sh-days">${[[1, '1 day'], [7, '1 week'], [30, '1 month'], [365, '1 year']].map(([d, l]) => `<button class="${d === 7 ? 'on' : ''}" data-d="${d}">${l}</button>`).join('')}</div></div>
    <label class="inrow small"><input type="checkbox" id="sh-proof" checked> Include the proof file (hashes, game, times${s.username ? ', <b>your username</b>' : ''}) so people can check it</label>
    <p class="small muted">${fmt(total)} to upload${(s.segments || []).length ? ` in ${(s.segments || []).length + 1} parts` : ''}${s.offloaded || (s.segments || []).some(x => x.rock) ? ' (parts in the cloud are decrypted on the way, nothing is saved here)' : ''}. When the time is up Bedrock deletes the copy, so the link stops working - if the PC is off then, it happens the next time Bedrock is unlocked.</p>
    <div class="btns" style="justify-content:flex-end"><button class="btn ghost" id="sh-no">Cancel</button><button class="btn primary" id="sh-go">${ic('upload')}Upload & make the link</button></div>`, root => {
    let days = 7;
    root.querySelectorAll('#sh-days button').forEach(b => b.onclick = () => { days = +b.dataset.d; root.querySelectorAll('#sh-days button').forEach(x => x.classList.toggle('on', x === b)); });
    root.querySelector('#sh-no').onclick = () => root.innerHTML = '';
    root.querySelector('#sh-go').onclick = async () => {
      const remote = root.querySelector('#sh-remote').value, proof = root.querySelector('#sh-proof').checked;
      root.innerHTML = '';
      notice('Uploading the shared copy…');
      try {
        const sh = await job('shareCreate', { id: s.id, remote, days, proof });
        S.shares = await call('shares');
        await navigator.clipboard.writeText(sh.url).catch(() => { });
        notice(`Link copied · works until ${new Date(sh.expires).toLocaleDateString()}`, 'good');
        if (tab()?.view === 'session') rerender();
      } catch (e) { fail(e); }
    };
  });
}
function sharesBlock(s, remote) {
  if (remote) return '';
  if (!S.shares) { call('shares').then(x => { S.shares = x; if (tab()?.view === 'session') rerender(); }).catch(() => { }); return ''; }
  const mine = S.shares.filter(x => x.session === s.id);
  return `<h2>Share links</h2>
    ${mine.length ? `<div class="list">${mine.map(x => `<div class="row static">${ic('ext')}<div class="grow"><div class="t mono small" style="word-break:break-all">${esc(x.url)}</div><div class="s">${esc(x.remote)} · until ${esc(new Date(x.expires).toLocaleString(undefined, { dateStyle: 'medium', timeStyle: 'short' }))}${x.proof ? ' · with proof' : ''}</div></div>
      <button class="btn sm" data-act="shareCopy" data-arg="${esc(x.url)}">${ic('copy')}Copy</button><button class="btn sm ghost danger" data-act="shareStop" data-arg="${esc(x.id)}">Stop</button></div>`).join('')}</div>` : '<p class="small muted">Not shared. A link lets anyone watch it for a day, a week, a month or a year.</p>'}
    <div class="btns"><button class="btn" data-act="sesShare">${ic('ext')}Share a link…</button></div>`;
}
async function backupNow(s) {
  notice('Backing up, encrypted…');
  try { await job('backupSession', { id: s.id }); await loadSessions(); await refreshIndex?.(); notice('Backed up', 'good'); rerender(); renderSide(); }
  catch (e) { fail(e); }
}
async function delSession(s) {
  // where the video itself lives in a cloud (moved there, or parts of a long recording), that copy goes too
  const cloudOnly = [s.lastDeleted ? null : s.offloaded?.rock, ...(s.segments || []).filter(x => !x.deleted).map(x => x.rock)].filter(Boolean);
  const parts = partsOf(s);
  const size = parts ? parts.reduce((a, x) => a + (+x.size || 0), 0) : +s.size || 0;
  const what = parts
    ? `<b>The whole recording</b> "${esc(sesTitle(s))}" from ${esc(sesWhen(s))}: <b>all ${parts.length} parts</b> (${parts.map(x => `part ${x.n}, ${fmt(x.size)}`).join(' · ')}) - ${fmt(size)} in total${cloudOnly.length ? `, including what's in the cloud` : ''}.<br><br>To delete just one part, cancel and right-click that part in the list of parts.`
    : `"${esc(sesTitle(s))}" from ${esc(sesWhen(s))} (${dur(s.duration)}, ${fmt(size)})${cloudOnly.length ? ', and its copy in the cloud (that\'s where the video was)' : ''}.`;
  if (!await confirmBox(parts ? 'Delete the whole recording?' : 'Delete this recording?', `${what}<br><br>It's deleted for good - this can't be undone.${backedUp(s) && !s.offloaded ? ' Its encrypted backup stays in the Vault.' : ''}`, parts ? `Delete all ${parts.length} parts` : 'Delete', true)) return;
  S.sessions = await call('sessionDelete', { id: s.id, files: true });
  for (const rock of cloudOnly) job('entryDelete', { id: rock }).catch(e => fail(e));
  const ti = S.tabs.findIndex(t => t.view === 'session' && t.arg === s.id); if (ti >= 0) closeTab(ti);
  rerender(); renderSide();
}
document.addEventListener('contextmenu', e => {
  const t = e.target;
  const ses = t.closest('[data-sid]'), acct = t.closest('[data-acct]'), game = t.closest('[data-game]');
  let items = null;
  const partEl = t.closest('.part[data-act="sesPart"]');
  if (partEl) {
    const s = curSes(); const x = s && partsOf(s)?.[+partEl.dataset.arg];
    if (x) items = [
      { label: `Play part ${x.n}`, icon: 'play', run: () => ACT.sesPart(partEl.dataset.arg) },
      ...(x.local ? [{ label: 'Show in folder', icon: 'folderopen', run: () => call('reveal', { path: x.file }) }] : []),
      '-',
      { label: `Delete part ${x.n} only…`, icon: 'trash', danger: true, run: () => delPart(s, x) },
    ];
  }
  else if (ses) items = sesMenu(ses.dataset.sid);
  else if (acct && acct.dataset.acct) items = [{ label: 'Rename account…', icon: 'text', run: () => ACT.acctRename(acct.dataset.acct) }];
  else if (game) { const name = game.dataset.game; const first = S.sessions.find(s => (s.game?.name || 'Desktop') === name);
    items = [{ label: 'Open', icon: 'files', run: () => go('recgame', name) }, { label: 'Edit name & description…', icon: 'text', run: () => editGame(name) }, ...(first ? [{ label: 'Show in folder', icon: 'folderopen', run: () => call('reveal', { path: first.file.replace(/[\\/][^\\/]+$/, '') }) }] : [])]; }
  if (!items) return;
  e.preventDefault(); e.stopImmediatePropagation();
  if (items.length) showMenu(e.clientX, e.clientY, items);
}, true);

// ---------- playing: from this PC, or straight from a cloud ----------
// Big recordings (1 GB+ or 15 min+) play from the cloud: about 20 s is loaded into memory first, then it plays
// while the rest streams in. Smaller ones are simply downloaded back (with a warning first); a download that
// wouldn't fit on the disk isn't offered.
const BIG = x => (+x.size || 0) >= (1 << 30) || (+x.duration || 0) >= 900;
function partsOf(s) {
  const segs = s.segments || [];
  if (!segs.length) return null;
  const last = { n: segs.length + 1, t: segs.reduce((a, x) => a + (x.duration || 0), 0), duration: s.lastPartDuration ?? s.duration, size: s.size, local: !s.offloaded, file: s.file, offloaded: !!s.offloaded, last: true, deleted: !!s.lastDeleted };
  return [...segs.map((x, i) => ({ ...x, idx: i, local: !x.rock && !!x.file })), last].filter(x => !x.deleted);
}
const goneParts = s => { const g = [...(s.segments || []).filter(x => x.deleted).map(x => x.n), ...(s.lastDeleted ? [(s.segments || []).length + 1] : [])]; return g.length ? `<p class="small faint" style="margin:4px 0 0">Deleted: part ${g.join(', part ')}</p>` : ''; };
async function delPart(s, x) {
  if (!await confirmBox(`Delete part ${x.n} only?`, `Part ${x.n} of "${esc(sesTitle(s))}" (${dur(x.t || 0)}–${dur((x.t || 0) + (x.duration || 0))}, ${fmt(x.size)}) is deleted for good${x.local ? ' from this PC' : `, including its encrypted copy in ${esc(x.remote || s.offloaded?.remote || 'the cloud')}`}. <b>The other parts stay.</b>`, `Delete part ${x.n}`, true)) return;
  try {
    const r = await call('sessionPartDelete', { id: s.id, n: x.last ? 0 : x.n });
    S.sessions = r.sessions; if (r.rock) job('entryDelete', { id: r.rock }).catch(e => fail(e));
    if (r.all) { const ti = S.tabs.findIndex(t => t.view === 'session' && t.arg === s.id); if (ti >= 0) closeTab(ti); notice('That was the last part - the recording is gone'); }
    else { const f = S.tabs.find(t => t.view === 'session' && t.arg === s.id)?.f; if (f) { f.part = 0; f.stream = null; } notice(`Part ${x.n} deleted`, 'good'); }
    rerender(); renderSide();
  } catch (e) { fail(e); }
}
function editGame(name) {
  const m = gMeta(name);
  modal(`<h2>Edit game</h2>
    <div class="field"><label>Name</label><input class="in" id="ge-name" value="${esc(m.name || '')}" placeholder="${esc(name)}"></div>
    <div class="field"><label>Description</label><textarea class="in" id="ge-desc" rows="4" placeholder="Anything about this game - shown on its page">${esc(m.description || '')}</textarea></div>
    <p class="small faint">Only how it's shown in your library. Each recording's proof keeps the game as it was recorded (${esc(name)}).</p>
    <div class="btns" style="justify-content:flex-end"><button class="btn ghost" id="ge-no">Cancel</button><button class="btn primary" id="ge-ok">Save</button></div>`, r => {
    const n = r.querySelector('#ge-name'); n.focus(); n.select();
    r.querySelector('#ge-no').onclick = () => { r.innerHTML = ''; };
    r.querySelector('#ge-ok').onclick = async () => {
      const name2 = n.value.trim(), desc = r.querySelector('#ge-desc').value.trim(); r.innerHTML = '';
      try { S.rec = await call('gameMeta', { game: name, name: name2 === name ? '' : name2, description: desc }); renderTabs(); rerender(); renderSide(); notice('Saved', 'good'); } catch (e) { fail(e); }
    };
  });
}
function editSession(s) {
  modal(`<h2>Edit recording</h2>
    <div class="field"><label>Title</label><input class="in" id="es-title" value="${esc(s.title || '')}" placeholder="${esc(MODE[s.mode] || 'Recording')}"></div>
    <div class="field"><label>Description</label><textarea class="in" id="es-desc" rows="4" placeholder="What happened, rules, anything a viewer should know">${esc(s.description || '')}</textarea></div>
    <div class="btns" style="justify-content:flex-end"><button class="btn ghost" id="es-no">Cancel</button><button class="btn primary" id="es-ok">Save</button></div>`, r => {
    const ti = r.querySelector('#es-title'); ti.focus(); ti.select();
    r.querySelector('#es-no').onclick = () => { r.innerHTML = ''; };
    r.querySelector('#es-ok').onclick = async () => {
      const title = ti.value.trim(), description = r.querySelector('#es-desc').value.trim(); r.innerHTML = '';
      try {
        S.sessions = await call('sessionUpdate', { id: s.id, fields: { title: title || null, description: description || null } });
        const f = S.tabs.find(t => t.view === 'session' && t.arg === s.id)?.f; if (f) { f.title = title; f.desc = description; }
        renderTabs(); rerender(); renderSide(); notice('Saved', 'good');
      } catch (e) { fail(e); }
    };
  });
}
function playerArea(s, f) {
  const parts = partsOf(s);
  const cur = parts ? parts[Math.min(f.part ?? 0, parts.length - 1)] : null;
  const inCloud = parts ? !cur.local : !!s.offloaded;
  const src = parts ? (cur.local ? media(cur.file) : null) : (s.offloaded ? null : media(s.file));
  const partList = parts ? `<div class="parts">${parts.map((x, i) => `<div class="part ${i === (f.part ?? 0) ? 'on' : ''}" data-act="sesPart" data-arg="${i}">
      <b>Part ${x.n}</b><span class="mono small">${dur(x.t)}–${dur((x.t || 0) + (x.duration || 0))}</span><span class="faint small">${x.local ? 'this PC' : 'cloud'} · ${fmt(x.size)}</span></div>`).join('')}</div>
      ${goneParts(s)}
      <p class="small muted" style="margin:4px 0 8px">Right-click a part to delete just that part. This was a long recording and the disk got low, so finished parts went to the cloud (encrypted) while it kept recording. Each part has its own SHA-256 in the proof.</p>` : '';
  if (f.stream?.url && f.stream.key === (parts ? 'p' + (f.part ?? 0) : 'all')) return partList + `<video class="ses-video" controls autoplay src="${f.stream.url}" data-next-part="${parts ? 1 : 0}"></video><div class="small muted">${ic('cloud')} Playing from ${esc(f.stream.remote)} · decrypted in memory only</div>`;
  if (!inCloud) return partList + `<video class="ses-video" controls preload="metadata" src="${src}" data-next-part="${parts ? 1 : 0}" ${f.autoplay ? 'autoplay' : ''}></video>`;
  const item = parts ? cur : s; const size = +(parts ? cur.size : (s.offloaded.size || s.size)) || 0;
  const where = parts ? 'the cloud' : s.offloaded.remote;
  const big = BIG(parts ? cur : s);
  const thumb = s.thumb ? `<img src="${media(s.thumb)}" alt="">` : '';
  const loading = f.streamJob ? `<div style="margin-top:8px">${jb(f.streamJob)}</div>` : '';
  return partList + `<div class="ses-remote">${thumb}<div>${ic('cloud')} ${parts ? `Part ${cur.n} is` : 'Moved'} in <b>${esc(where)}</b> (encrypted)${s.offloaded && !parts ? ` since ${esc(new Date(s.offloaded.at).toLocaleDateString())}` : ''} · ${fmt(size)}.
    <div class="btns" style="margin-top:8px">
      ${big ? `<button class="btn primary" data-act="sesStream" ${f.streamJob ? 'disabled' : ''}>${ic('play')}Play from the cloud</button>` : ''}
      ${parts && !cur.last ? '' : `<button class="btn ${big ? 'ghost' : 'primary'}" data-act="sesBringBack">${ic('download')}Download to this PC</button>`}
    </div>
    <div class="small muted">${big ? 'About 20 s is loaded into memory first, then it plays while the rest streams in. Nothing decrypted is saved to disk.' : 'Small enough to just bring back. Its SHA-256 is checked before it\'s put back.'}</div>${loading}</div></div>`;
}

// which game: picked up mid-recording, played most, or filed somewhere else by dragging
function gameNote(s, remote) {
  const ch = s.gameChanges || [], gt = s.gameTime || [];
  if (!ch.length && !s.filedUnder && gt.length < 2) return '';
  return `<h2>Game</h2><div class="list">
    ${ch.map(c => `<div class="row static">${ic('film')}<div class="grow"><div class="t">${esc(c.from)} → <b>${esc(c.to)}</b></div><div class="s">${c.how === 'joined' ? `picked up at ${dur(c.t)} when you joined` : 'played most of the recording'}</div></div></div>`).join('')}
    ${gt.length > 1 ? `<div class="row static">${ic('clock')}<div class="grow"><div class="t">Time per game</div><div class="s">${gt.map(x => `${esc(x.name)} ${dur(x.seconds)}`).join(' · ')}</div></div></div>` : ''}
    ${s.filedUnder ? `<div class="row static">${ic('folderopen')}<div class="grow"><div class="t">Filed under ${esc(s.filedUnder.name)}</div><div class="s">You moved it there. The recorded game (${esc(s.game?.name || 'Desktop')}) is unchanged in its proof.</div></div>${remote ? '' : `<button class="btn sm ghost" data-act="sesUnfile">Put back</button>`}</div>` : ''}
  </div>`;
}
// drag a video (library card or sidebar row) onto a game folder to file it there
let recDrag = null;
document.addEventListener('dragstart', e => {
  const v = e.target.closest?.('[data-sid]'); if (!v || v.dataset.sid.startsWith('peer:')) return;
  recDrag = v.dataset.sid; e.dataTransfer.setData('text/x-bedrock-session', recDrag); e.dataTransfer.effectAllowed = 'move';
  setTimeout(() => recDrag && v.classList.add('dragging'));
});
document.addEventListener('dragend', () => { recDrag = null; $$('.dragging,.drop-in').forEach(x => x.classList.remove('dragging', 'drop-in')); }, true);
document.addEventListener('dragover', e => {
  if (!recDrag) return;
  const t = e.target.closest('[data-drop-game]');
  $$('[data-drop-game].drop-in').forEach(x => x !== t && x.classList.remove('drop-in'));
  if (!t) return;
  e.preventDefault(); e.dataTransfer.dropEffect = 'move'; t.classList.add('drop-in');
}, true);
document.addEventListener('drop', async e => {
  if (!recDrag) return;
  const t = e.target.closest('[data-drop-game]'), id = recDrag; recDrag = null;
  $$('.dragging,.drop-in').forEach(x => x.classList.remove('dragging', 'drop-in'));
  if (!t) return;
  e.preventDefault(); e.stopImmediatePropagation();
  const s = S.sessions.find(x => x.id === id); if (!s) return;
  const to = libGroups(S.sessions).find(g => g.name === t.dataset.dropGame); if (!to) return;
  if ((s.filedUnder || s.game)?.name === to.name) return;
  try {
    await call('sessionFileUnder', { id, game: to.name === (s.game?.name || 'Desktop') ? null : (to.game || { name: 'Desktop' }) });
    await loadSessions(); renderSide(); rerender();
    notice(`Moved to ${to.name}`, 'good');
  } catch (err) { fail(err); }
}, true);

// breaks: where, why, and what happened meanwhile
function breaksBlock(s) {
  const bs = s.breaks; if (!bs?.length) return '';
  const total = bs.reduce((a, b) => a + (b.seconds || 0), 0);
  return `<h2>Breaks</h2>
    <p class="small muted">${bs.length} break${bs.length === 1 ? '' : 's'}, ${dur(total)} in total, cut out of the video (each is a chapter). Bedrock checked for keyboard/mouse input while you were away - only whether there was any and whether the game was in front, never which keys.</p>
    <div class="list">${bs.map(b => `<div class="row static brk-row"><span class="mono small" style="width:56px">${dur(b.t)}</span>
      <div class="grow"><div class="t">${esc(b.reason || 'Break')} <span class="faint small">· ${dur(b.seconds)} · ${esc(new Date(b.from).toLocaleTimeString([], { hour: '2-digit', minute: '2-digit' }))}–${esc(new Date(b.to).toLocaleTimeString([], { hour: '2-digit', minute: '2-digit' }))}</span></div>
      <div class="s">${b.noGameInput ? `<span style="color:var(--good)">${ic('check')} No input to the game the whole time</span>` : b.gameInputSeconds ? `<span style="color:var(--warn)">${ic('alert')} Input with the game in front for ${b.gameInputSeconds} s (first at ${dur(b.firstGameInput)} into the break)</span>` : 'Game not detected - input not checked'}${b.inputSeconds && !b.gameInputSeconds ? ` · ${b.inputSeconds} s of input in other apps` : ''}
        ${b.leaves || b.joins ? ` · <span style="color:var(--warn)">${b.leaves ? 'left the server' : ''}${b.leaves && b.joins ? ', ' : ''}${b.joins ? 'joined a server' : ''}</span>` : s.game?.platform === 'Roblox' ? ' · stayed in the same server' : ''}${b.gameRunningAtEnd === false ? ' · <span style="color:var(--warn)">game was closed</span>' : ''}</div></div></div>`).join('')}</div>`;
}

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
    ${sp.length ? `<div class="ping-spikes">${sp.map(k => `<span class="chip ${k.lost ? 'bad' : 'warn'}">${k.inBreak ? 'during a break' : dur(k.vt ?? k.t)} · ${k.lost ? 'lost' : k.ms + ' ms'}${k.len > 2 ? ` · ${k.len} s` : ''}</span>`).join('')}</div>` : '<p class="small" style="color:var(--good)">No spikes.</p>'}`;
}

// leaving and rejoining Roblox servers during the recording
function serversBlock(v) {
  if (!v?.events?.length) return '';
  const ev = v.events; let seenLeave = false;
  return `<h2>Servers</h2>
    <p class="small muted">${v.joins} join${v.joins === 1 ? '' : 's'} · ${v.leaves} leave${v.leaves === 1 ? '' : 's'}, from Roblox's own log. Gray in the graph above is time between servers.</p>
    <div class="srv-line">${ev.map(e => { const rej = e.event === 'join' && seenLeave; if (e.event === 'leave') seenLeave = true;
      return `<div class="srv ${e.event}${e.otherGame ? ' other' : ''}"><span class="mono">${dur(e.t)}${e.inBreak ? ' <span class="faint small">(on a break)</span>' : ''}</span><b>${e.event === 'leave' ? 'Left the server' : rej ? 'Rejoined' : 'Joined'}</b>${e.otherGame ? `<span class="chip warn">another game · place ${esc(e.placeId)}</span>` : e.event === 'join' && rej ? '<span class="faint small">same game, new server</span>' : ''}</div>`; }).join('')}</div>`;
}

// ---------- one recording ----------
VIEWS.session = {
  title: t => { const s = S.sessions.find(x => x.id === t.arg) || (S.peerSes || []).find(x => 'peer:' + x.peer + ':' + x.id === t.arg); return s ? sesTitle(s) : 'Recording'; },
  render(t) {
    if (needSessions(t)) return '<div class="page"><p class="muted">Loading…</p></div>';
    const remote = t.arg?.startsWith('peer:');
    const s = remote ? (S.peerSes || []).find(x => 'peer:' + x.peer + ':' + x.id === t.arg) : S.sessions.find(x => x.id === t.arg);
    if (!s) return `<div class="page"><div class="crumbs">${ic('film')}<a class="link" data-act="recLib">Recordings</a></div><h1 class="title">Recording not found</h1><p class="muted">It may have been deleted.</p></div>`;
    const f = t.f; f.title ??= s.title || ''; f.desc ??= s.description || '';
    const g = s.game || {}; const it = s.integrity;
    const rock = s.rock && S.index?.find(e => e.id === s.rock);
    const acct = s.account ? acctName(s.account, [s]) : s.username;
    return `<div class="page wide ses-page">
      <div class="crumbs">${ic('film')}<a class="link" data-act="recLib">Recordings</a> / ${remote ? esc(s.pc) + ' / ' : ''}<a class="link" data-act="recGame" data-arg="${esc((s.filedUnder || g).name || 'Desktop')}">${esc(gLabel((s.filedUnder || g).name || 'Desktop'))}</a>${acct ? ' / ' + esc(acct) : ''}</div>
      <div class="sp-head">${gameIcon(g, 'sp-icon')}
        <div class="grow" style="min-width:0">
          ${remote ? `<div class="sp-title">${esc(sesTitle(s))}</div>` : `<input class="in sp-title" data-m="title" value="${esc(f.title)}" placeholder="${esc(MODE[s.mode] || 'Recording')} - add a title">`}
          <div class="small muted">${esc(g.name || 'Desktop')} · ${esc(sesWhen(s))} · ${dur(s.duration)} · <span class="chip ${s.mode === 'prerecord' ? 'good' : ''}" style="vertical-align:1px">${esc(MODE[s.mode] || s.mode)}</span>${rock ? ` <span class="chip" title="Encrypted backup">${ic('cloud')}backed up</span>` : ''}</div>
        </div>
        ${remote ? `<button class="btn primary" data-act="sesDownload">${ic('download')}Download</button>` : `<button class="btn" data-act="sesSave">${ic('check')}Save</button>`}
      </div>
      ${remote ? `<div class="ses-remote">${peerThumbs[s.peer + ':' + s.id] ? `<img src="${peerThumbs[s.peer + ':' + s.id]}" alt="">` : ''}<div>${ic('drive')} Recorded on <b>${esc(s.pc)}</b>. <a class="link" data-act="sesDownload">Download it</a> to watch it here - its SHA-256 below proves the copy is the same video.</div></div>`
        : playerArea(s, f)}
      ${remote ? (s.description ? `<p style="white-space:pre-wrap">${esc(s.description)}</p>` : '') : `<textarea class="in sp-desc" data-m="desc" placeholder="Description - what happened, rules, anything a viewer should know">${esc(f.desc)}</textarea>`}
      ${remote ? '' : `<div class="btns">
        ${s.offloaded ? '' : `<button class="btn ghost" data-act="sesCopy">${ic('download')}Save a copy…</button>
        <button class="btn ghost" data-act="reveal" data-arg="${esc(s.file)}">${ic('folderopen')}Show in folder</button>
        <button class="btn ghost" data-act="sesOffload" title="Encrypt it into a cloud and delete it here; it stays in the list">${ic('cloud')}Move to the cloud</button>`}
        ${s.offloaded ? '' : `<label class="inrow small" title="Never moved to the cloud to free up space"><input type="checkbox" data-act="sesKeep" ${s.keepLocal ? 'checked' : ''}>Always keep on this PC</label>`}
        <button class="btn ghost" data-act="sesBackup">${ic('cloud')}${rock ? 'Back up again' : 'Back up (encrypted)'}</button>
        <button class="btn ghost" data-act="copy" data-copy="${esc(proofOf(s))}" data-what="Proof copied">${ic('copy')}Copy proof</button>
        <div class="grow"></div><button class="btn danger" data-act="sesDel">${ic('trash')}${partsOf(s) ? `Delete whole recording (${partsOf(s).length} parts)` : 'Delete'}</button></div>`}
      <div class="props" style="margin-top:14px">
        ${g.placeId ? prop('hash', 'Place id', `<span class="mono">${esc(g.placeId)}</span><span class="faint small">universe ${esc(g.universeId)}</span>`) : ''}
        ${g.placeIdSha256 ? prop('hash', 'Place id SHA-256', hashEl(g.placeIdSha256)) : ''}
        ${acct ? prop('user', 'Account', esc(acct)) : ''}
        ${s.username ? prop('key', 'Player', esc(s.username)) : s.usernameSha256 ? prop('key', 'Player (hashed)', `${hashEl(s.usernameSha256, 'Hash copied')}${remote ? '' : `<button class="btn sm ghost" data-act="copy" data-copy="${esc(JSON.stringify({ username: '(your username)', salt: s.usernameSalt, check: 'sha256(salt + \':\' + lowercase username) = ' + s.usernameSha256 }))}" data-what="Proof copied - add your username before sharing">Prove it's me</button>`}`) : ''}
        ${prop('clock', 'Recorded', `${esc(new Date(s.started || s.created).toLocaleString())} → ${s.ended ? esc(new Date(s.ended).toLocaleTimeString()) : ''}`)}
        ${prop('hash', 'Video SHA-256', hashEl(s.sha256, 'Video hash copied'))}
        ${prop('hash', 'Info file SHA-256', hashEl(s.metaSha256, 'Hash copied'))}
        ${prop('file', 'File', `<span class="mono small">${esc(remote ? s.file : (s.file || '').split(/[\\/]/).pop())}</span> · ${fmt(s.size)} · ${esc(s.encoder || '')} ${esc(s.fps || '')} fps`)}
        ${rock ? prop('cloud', 'Backup', `<a class="link" data-act="entry" data-arg="${esc(rock.id)}">${esc((rock.locations || []).map(l => l.kind === 'remote' ? l.remote : l.kind === 'device' ? l.name + (l.state === 'stored' ? '' : ' (waiting)') : 'this PC').join(', '))}</a>`) : ''}
      </div>
      ${sharesBlock(s, remote)}
      ${gameNote(s, remote)}
      ${breaksBlock(s)}
      ${pingBlock(s.ping)}
      ${serversBlock(s.servers)}
      ${it ? `<h2>Verified session</h2>
        <p class="small muted">These lists are exactly what the panel showed on screen at the start of the video. Apps hash ${hashEl(it.snapshotSha256)}</p>
        ${it.panel?.length ? `<p class="small">Panel on screen: <span class="mono">0:00</span> full panel${it.panel.map(x => ` → <span class="mono">${dur(x.t)}</span> ${x.view === 'hidden' ? '<b style="color:var(--warn)">hidden</b>' : esc(x.view)}`).join('')}</p>` : ''}
        <div class="grid2">
          <div><h3>Running when recording started</h3><div class="list">${it.snapshot.filter(x => !x.windows).map(x => `<div class="row static" style="min-height:30px"><span class="grow t">${esc(x.name)}</span><span class="chip ${x.signed ? '' : 'warn'}">${esc(x.publisher)}${x.signed ? '' : ' · not signed'}</span></div>`).join('') || '<p class="muted small">Only Windows itself.</p>'}</div>
            <p class="small faint">+ ${it.snapshot.filter(x => x.windows).length} Windows processes</p></div>
          <div><h3>Started or stopped during the session</h3><div class="list">${it.events.filter(x => !/^(svchost|conhost|RuntimeBroker|backgroundTaskHost|dllhost|SearchProtocolHost|WmiPrvSE)\.exe$/i.test(x.name)).map(x => `<div class="row static" style="min-height:30px"><span class="mono small" style="width:56px">${dur(x.t)}</span><span class="grow t">${x.event === 'start' ? '+' : '−'} ${esc(x.name)}</span><span class="faint small">${esc(x.publisher)}</span></div>`).join('') || '<p class="muted small">Nothing.</p>'}</div></div>
        </div>` : ''}
    </div>`;
  },
};
const curSes = () => { const a = tab().arg; return a?.startsWith('peer:') ? (S.peerSes || []).find(x => 'peer:' + x.peer + ':' + x.id === a) : S.sessions.find(x => x.id === a); };
Object.assign(ACT, {
  sesSave: async () => { const t = tab(); S.sessions = await call('sessionUpdate', { id: t.arg, fields: { title: t.f.title || null, description: t.f.desc || null } }); renderTabs(); renderSide(); notice('Saved', 'good'); },
  sesDel: () => delSession(curSes()),
  sesCopy: () => saveCopy(curSes()),
  sesDownload: () => saveCopy(curSes()),
  sesBackup: () => backupNow(curSes()),
});

// ---------- Settings → Recording ----------
// ---------- Settings → Encryption: which chain each job uses ----------
const defChain = () => (S.chains || []).find(c => c.id === S.settings.defaultChain) || (S.chains || [])[0];
const chainName = id => ((S.chains || []).find(c => c.id === id) || defChain())?.name || '—';
const isFast = c => (c.layers || []).every(l => l === 'aes256') && c.mac === 'hmac-sha512';
function encSection() {
  const ch = S.chains || [], def = defChain(), bk = S.backup || {};
  const opts = (sel, same) => (same ? `<option value="" ${!sel ? 'selected' : ''}>Same as default (${esc(def?.name || '—')})</option>` : '')
    + ch.map(c => `<option value="${c.id}" ${c.id === sel ? 'selected' : ''}>${esc(c.name)} - ${esc(chainText(c))}${isFast(c) ? ' (fast)' : ''}</option>`).join('');
  return `<h2 id="s-Encryption">Encryption</h2>
    <p class="small muted">A chain is the recipe Bedrock encrypts with: which ciphers, and how your password is turned into a key. Choose one for everything, or a different one for recordings.</p>
    <div class="set-grid">
      <span>Everything (default)</span><select class="in sm" data-m="enc.default" style="width:auto">${opts(def?.id, false)}</select>
      <span>Recordings<br><span class="small faint">backups, moving to the cloud, long-recording parts</span></span><select class="in sm" data-m="enc.rec" style="width:auto">${opts(ch.some(c => c.id === bk.chainId) ? bk.chainId : '', true)}</select>
    </div>
    <p class="small muted">Encrypting files uses the default, and you can still pick another chain on the encrypt page. Changing a chain only affects new encryptions - everything already encrypted still opens.</p>
    <div class="btns">${ch.some(isFast) ? '' : `<button class="btn sm" data-act="fastChain">${ic('plus')}Add the fast chain (AES-256)</button>`}<button class="btn sm ghost" data-act="go" data-arg="chains">${ic('link')}See and edit chains</button></div>`;
}
async function bkSettings(patch) { try { S.backup = await call('backupSettings', { settings: patch }); } catch (e) { notice("Couldn't change backups: " + e.message, 'bad'); } rerender(); }
function recSettingsSection(t) {
  const st = S.rec; if (!st) { loadRec().then(() => tab() === t && rerender()); return `<h2 id="s-Recording">Recording</h2><p class="muted">Loading…</p>`; }
  if (!S.backup) { S.backup = {}; call('backupState').then(b => { S.backup = b; if (tab() === t) rerender(); }).catch(() => { }); }
  const c = st.cfg, b = S.backup, f = t.f; f.r ??= {};
  const hk = k => esc(f.r[k] ?? c[k] ?? '');
  const spots = b.spots || [];
  const remotes = S.remotes || [];
  const pick = b.remotes; // null = every cloud
  return `<h2 id="s-Recording">Recording</h2>
    <div class="set-grid">
      <span>Save videos in</span><div class="inrow"><span class="mono small" style="flex:1;overflow:hidden;text-overflow:ellipsis">${esc(c.dir)}</span><button class="btn sm" data-act="recDir">${ic('folderopen')}Change</button></div>
      <span>Frame rate</span>${seg('fps', c.fps, [[30, '30 fps'], [60, '60 fps']])}
      <span>Quality</span>${seg('quality', c.quality, [[19, 'High'], [23, 'Balanced'], [28, 'Small files']])}
      <span>Encoder</span><select class="in sm" data-m="r.encoder" style="width:auto">${[['auto', 'Automatic (GPU first)'], ['h264_nvenc', 'NVIDIA NVENC'], ['h264_amf', 'AMD AMF'], ['h264_qsv', 'Intel Quick Sync'], ['libx264', 'CPU (x264)']].map(([v, l]) => `<option value="${v}" ${(f.r.encoder ?? c.encoder) === v ? 'selected' : ''}>${l}</option>`).join('')}</select>
      <span>Replay buffer length</span>${seg('bufMin', c.bufferMin, [[1, '1 min'], [2, '2 min'], [5, '5 min'], [10, '10 min']])}
      <span>Username in recordings</span>${seg('recUmode', c.usernameMode || 'show', [['show', 'Show'], ['hash', 'Hash'], ['hide', 'Hide']])}
    </div>
    ${sw('audDesk', c.desktopAudio, 'Record game and PC sound')}${sw('audMic', c.mic, 'Record my microphone too', 'Mixed into the same track.')}
    <h3>Hotkeys</h3>
    <div class="set-grid">
      <span>Save clip (replay buffer)</span><input class="in sm mono" data-m="r.hkClip" value="${hk('hkClip')}" style="width:170px">
      <span>Start / stop recording</span><input class="in sm mono" data-m="r.hkRecord" value="${hk('hkRecord')}" style="width:170px">
      <span>Verified pre-record</span><input class="in sm mono" data-m="r.hkPre" value="${hk('hkPre')}" style="width:170px">
      <span>Pause / resume</span><input class="in sm mono" data-m="r.hkPause" value="${hk('hkPause')}" style="width:170px">
      <span>Verified panel: full / bar / hidden</span><input class="in sm mono" data-m="r.hkPanel" value="${hk('hkPanel')}" style="width:170px">
      <span>Shrink the verified panel</span><select class="in sm" data-m="r.panelAuto" style="width:auto">${[[0, 'Start as the corner bar'], [10, 'When the game has been in front 10 s'], [20, 'When the game has been in front 20 s'], [60, 'When the game has been in front 1 min'], [-1, 'Only when I press the hotkey']].map(([v, l]) => `<option value="${v}" ${+(c.panelAuto ?? 20) === v ? 'selected' : ''}>${l}</option>`).join('')}</select>
    </div>
    ${Object.entries(st.hotkeys || {}).some(([, v]) => v === false) ? callout('warn', 'alert', 'A hotkey is taken', 'Another app already uses one of these key combos - pick a different one.') : ''}
    <div class="btns"><button class="btn" data-act="recSave">${ic('check')}Save hotkeys & encoder</button></div>

    <div class="card" style="margin:14px 0">
      <div class="lbl">Keep space free</div>
      <div class="switch ${c.offload ?? true ? 'on' : ''}" data-act="offOn"><span class="tg"></span><span class="sx"><span>Move old recordings to the cloud when the disk gets full</span><small>When less than the amount below is free, the oldest recordings are encrypted into your cloud with the most room, checked there, then deleted here. They stay in the list with their picture and proof - open one to bring it back. "Always keep on this PC" on a recording skips it.</small></span></div>
      ${c.offload ?? true ? `<div class="set-grid" style="margin-top:8px"><span>Keep at least</span><select class="in sm" data-m="r.offloadGb" style="width:auto">${[5, 10, 20, 50, 100].map(v => `<option value="${v}" ${+(c.offloadGb ?? 10) === v ? 'selected' : ''}>${v} GB free</option>`).join('')}</select></div>
      ${(S.remotes || []).length ? '' : `<p class="small" style="color:var(--warn)">No cloud connected yet - <a class="link" data-act="go" data-arg="clouds">add one</a> so there's somewhere to move them.</p>`}` : ''}
    </div>

    <div class="card" style="margin:14px 0">
      <div class="lbl">Automatic backups</div>
      ${sw('bkOn', b.on, 'Back up every recording, encrypted', 'Each new video is locked into a .rock with your chain and sent where there is room - your clouds and/or your phone. Nothing leaves this PC unencrypted.')}
      ${b.on ? `
      <div class="set-grid" style="margin-top:8px">
        <span>Copies</span>${seg('bkCopies', b.copies ?? 1, [[1, '1 place'], [2, '2 places'], [9, 'Everywhere']])}
      </div>
      <p class="small muted" style="margin-top:8px">Encrypted with <b>${esc(chainName(b.chainId))}</b> · <a class="link" data-act="jump" data-arg="Encryption">change</a></p>
      <h3 style="margin-top:12px">Where</h3>
      ${remotes.length ? remotes.map(r => { const on = !pick || pick.includes(r.name); const sp = spots.find(x => x.kind === 'remote' && x.id === r.name);
        return `<label class="pick-row"><input type="checkbox" data-act="bkRemote" data-arg="${esc(r.name)}" ${on ? 'checked' : ''}>${ic('cloud')}<span class="grow">${esc(r.name)} <span class="faint small">${esc(r.label || r.type || '')}</span></span><span class="small faint">${sp?.free != null ? fmt(sp.free) + ' free' : on ? 'free space unknown' : ''}</span></label>`; }).join('')
        : `<p class="small muted">No clouds yet - <a class="link" data-act="go" data-arg="clouds">add one</a>, or use your phone below.</p>`}
      ${sw('bkPhones', b.phones, 'Use my phone when it has more room', (b.devices || []).length ? (b.devices || []).map(d => `${esc(d.name)}: ${d.free != null ? fmt(d.free) + ' free' : 'hasn\'t reported yet (open Bedrock on it)'}`).join(' · ') : 'No phone paired yet.')}
      ${b.phones ? sw('bkKeep', b.keepPc, 'Keep a copy on this PC too after the phone has it') : ''}
      <p class="small muted">Bedrock picks the place${(b.copies ?? 1) > 1 ? 's' : ''} with the most free space each time (phones keep 3 GB for themselves). A phone downloads its copy over the pinned link the next time Bedrock is open on it, checks the hash, and only then is the PC's waiting copy removed.${b.outbox?.files ? ` Waiting for a phone now: ${b.outbox.files} · ${fmt(b.outbox.bytes)}.` : ''}</p>
      <div class="btns"><button class="btn sm ghost" data-act="bkShowKey">${ic('key')}Show the backup password</button></div>
      ${f.bkKey ? callout('warn', 'key', 'Keep this somewhere safe (not on this PC only)', `<div class="mono small" style="word-break:break-all;user-select:all">${esc(f.bkKey)}</div><div class="small" style="margin-top:4px">Bedrock fills it in itself. You need it (plus your chain, if it has a secret - export it in Keys) only to open a backup on another computer after losing this one.</div>`) : ''}` : ''}
    </div>`;
}
Object.assign(ACT, {
  recDir: async () => { const d = await call('pickFolder', { title: 'Save recordings in…' }); if (d) recSettings({ dir: d }); },
  recSave: () => { const r = F().r || {}; const p = {}; for (const k of ['encoder', 'hkClip', 'hkRecord', 'hkPre', 'hkPanel', 'hkPause']) if (r[k] != null) p[k] = r[k]; return recSettings(p).then(() => notice('Saved', 'good')); },
  audDesk: () => recSettings({ desktopAudio: !S.rec.cfg.desktopAudio }),
  audMic: () => recSettings({ mic: !S.rec.cfg.mic }),
  bkOn: () => bkSettings({ on: !S.backup.on }),
  bkPhones: () => bkSettings({ phones: !S.backup.phones }),
  bkKeep: () => bkSettings({ keepPc: !S.backup.keepPc }),
  bkRemote: (name, el) => { const all = (S.remotes || []).map(r => r.name); let cur = S.backup.remotes || all; cur = el.checked ? [...new Set([...cur, name])] : cur.filter(x => x !== name); return bkSettings({ remotes: cur.length === all.length ? null : cur }); },
  bkShowKey: async () => { F().bkKey = F().bkKey ? null : await call('backupKey'); rerender(); },
});
// switches (sw) all click as "toggle"; these ones change real settings, not a form field
const REC_SWITCHES = ['bufOn', 'audDesk', 'audMic', 'bkOn', 'bkPhones', 'bkKeep'];
const _toggleAct = ACT.toggle;
ACT.toggle = (k, el) => REC_SWITCHES.includes(k) ? ACT[k](el) : _toggleAct(k, el);
const _setRecUmode = ACT.set;
ACT.set = (k, el) => { if (k === 'recUmode') return recSettings({ usernameMode: el.dataset.v }); return _setRecUmode(k, el); };
const _settingsRender = VIEWS.settings.render;
VIEWS.settings.render = t => _settingsRender(t)
  .replace(`<a class="link" data-act="jump" data-arg="Notes">Notes</a>`, `<a class="link" data-act="jump" data-arg="Notes">Notes</a><a class="link" data-act="jump" data-arg="Recording">Recording</a>`)
  .replace(`<a class="link" data-act="jump" data-arg="Security">`, `<a class="link" data-act="jump" data-arg="Encryption">Encryption</a><a class="link" data-act="jump" data-arg="Security">`)
  .replace('<h2 id="s-Disk">', recSettingsSection(t) + '<h2 id="s-Disk">')
  .replace('<h2 id="s-Security">', encSection() + '<h2 id="s-Security">');
const _settingsChange = VIEWS.settings.onChange;
VIEWS.settings.onChange = (k, el) => {
  if (k === 'enc.rec') return bkSettings({ chainId: el.value || null });
  if (k === 'enc.default') return (async () => { S.settings.defaultChain = el.value; S.settings = await call('settingsSave', { settings: { defaultChain: el.value } }); notice('Default chain: ' + chainName(el.value), 'good'); rerender(); })();
  if (k === 'r.encoder') return recSettings({ encoder: el.value });
  if (k === 'r.panelAuto') return recSettings({ panelAuto: +el.value });
  if (k === 'r.offloadGb') return recSettings({ offloadGb: +el.value });
  return _settingsChange?.(k, el);
};

// ribbon + palette
COMMANDS.push(['Record (fast)', () => call('recStart', { mode: 'fast' }).then(loadRec), 'film'], ['Save clip', () => ACT.recClip(), 'download'], ['Recordings', () => ACT.recLib(), 'film'], ['Record…', () => go('record'), 'play']);
I.play = '<path d="M6 4l14 8-14 8z"/>';
I.pause = '<path d="M8 5v14M16 5v14"/>';
const _shell = shell;
shell = function () {
  _shell();
  $('.ribbon .rb[data-arg="vault"]')?.insertAdjacentHTML('afterend', `<button class="rb" data-act="recLib" data-arg="recordings" data-tip="Recordings">${ic('film')}</button>`);
};
const _renderTabs = renderTabs;
renderTabs = function () { _renderTabs(); $('.rb[data-act="recLib"]')?.classList.toggle('on', ['recordings', 'recgame', 'session', 'record'].includes(tab()?.view) || (S.sideMode === 'recordings' && !$('#app').classList.contains('no-side'))); };
loadRec().catch(() => { });
// the break's reason is saved as you type (so resuming with the hotkey keeps it)
let breakNoteT = null;
document.addEventListener('input', e => { if (e.target.id !== 'break-reason') return; clearTimeout(breakNoteT); const v = e.target.value; breakNoteT = setTimeout(() => call('recBreakNote', { reason: v }).catch(() => { }), 400); });

// long recordings: when a part ends, the next one starts (from this PC, or loaded from the cloud)
document.addEventListener('ended', e => {
  const v = e.target; if (!(v instanceof HTMLVideoElement) || v.dataset.nextPart !== '1') return;
  const t = tab(); if (t?.view !== 'session') return;
  const s = S.sessions.find(x => x.id === t.arg); const parts = s && partsOf(s); if (!parts) return;
  const i = (t.f.part ?? 0) + 1; if (i >= parts.length) return;
  t.f.part = i; t.f.stream = null; t.f.autoplay = true; rerender();
  if (!parts[i].local) ACT.sesStream();
}, true);
