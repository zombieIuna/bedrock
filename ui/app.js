'use strict';
// ============================================================ helpers
const $ = (s, r = document) => r.querySelector(s);
const $$ = (s, r = document) => [...r.querySelectorAll(s)];
const esc = s => String(s ?? '').replace(/[&<>"']/g, c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c]));
const fmt = b => b == null ? '' : b >= 1 << 30 ? (b / (1 << 30)).toFixed(b >= 10 * (1 << 30) ? 0 : 1) + ' GB' : b >= 1 << 20 ? (b / (1 << 20)).toFixed(0) + ' MB' : b >= 1024 ? (b / 1024).toFixed(0) + ' KB' : b + ' B';
const when = iso => { if (!iso) return ''; const d = new Date(iso); const s = (Date.now() - d) / 1000; if (s < 60) return 'just now'; if (s < 3600) return Math.floor(s / 60) + ' min ago'; if (s < 86400) return Math.floor(s / 3600) + ' h ago'; if (s < 86400 * 7) return Math.floor(s / 86400) + ' d ago'; return d.toLocaleDateString(undefined, { year: 'numeric', month: 'short', day: 'numeric' }); };
const full = iso => iso ? new Date(iso).toLocaleString(undefined, { dateStyle: 'medium', timeStyle: 'short' }) : '';
const tc = t => { t = Math.max(0, Math.round(t)); const h = Math.floor(t / 3600), m = Math.floor(t / 60) % 60, s = t % 60; return (h ? h + ':' + String(m).padStart(2, '0') : m) + ':' + String(s).padStart(2, '0'); };
const parseTc = s => { const p = String(s).trim().split(':').map(Number); if (p.some(isNaN)) return null; return p.reduce((a, b) => a * 60 + b, 0); };
const short = h => h ? h.slice(0, 12) + '…' + h.slice(-6) : '';
const debounce = (f, ms) => { let t; return (...a) => { clearTimeout(t); t = setTimeout(() => f(...a), ms); }; };

const I = {
  files: '<path d="M4 20h16a2 2 0 0 0 2-2V8a2 2 0 0 0-2-2h-7.9a2 2 0 0 1-1.7-.9L9.6 3.9A2 2 0 0 0 7.9 3H4a2 2 0 0 0-2 2v13a2 2 0 0 0 2 2Z"/>',
  file: '<path d="M14.5 2H6a2 2 0 0 0-2 2v16a2 2 0 0 0 2 2h12a2 2 0 0 0 2-2V7.5L14.5 2z"/><path d="M14 2v6h6"/>',
  rock: '<path d="M3 17 7.5 8 12 10l3.5-5L21 17z"/><path d="M3 17h18"/>',
  film: '<rect x="3" y="3" width="18" height="18" rx="2"/><path d="M7 3v18M17 3v18M3 7.5h4M3 12h18M3 16.5h4M17 7.5h4M17 16.5h4"/>',
  game: '<rect x="2" y="6" width="20" height="12" rx="6"/><path d="M6 12h4M8 10v4"/><path d="M15 13h.01M18 11h.01"/>',
  cloud: '<path d="M17.5 19H9a7 7 0 1 1 6.71-9h1.79a4.5 4.5 0 1 1 0 9Z"/>',
  link: '<path d="M10 13a5 5 0 0 0 7.54.54l3-3a5 5 0 0 0-7.07-7.07l-1.72 1.71"/><path d="M14 11a5 5 0 0 0-7.54-.54l-3 3a5 5 0 0 0 7.07 7.07l1.71-1.71"/>',
  key: '<circle cx="7.5" cy="15.5" r="5.5"/><path d="m21 2-9.6 9.6M15.5 7.5l3 3L22 7l-3-3"/>',
  phone: '<rect x="5" y="2" width="14" height="20" rx="2"/><path d="M12 18h.01"/>',
  settings: '<path d="M4 21v-7M4 10V3M12 21v-9M12 8V3M20 21v-5M20 12V3M1 14h6M9 8h6M17 16h6"/>',
  search: '<circle cx="11" cy="11" r="7"/><path d="m20 20-3.5-3.5"/>',
  plus: '<path d="M12 5v14M5 12h14"/>',
  x: '<path d="M18 6 6 18M6 6l12 12"/>',
  chev: '<path d="m6 9 6 6 6-6"/>',
  right: '<path d="m9 18 6-6-6-6"/>',
  up: '<path d="m18 15-6-6-6 6"/>',
  down: '<path d="m6 9 6 6 6-6"/>',
  lock: '<rect x="3" y="11" width="18" height="11" rx="2"/><path d="M7 11V7a5 5 0 0 1 10 0v4"/>',
  unlock: '<rect x="3" y="11" width="18" height="11" rx="2"/><path d="M7 11V7a5 5 0 0 1 9.9-1"/>',
  copy: '<rect x="9" y="9" width="13" height="13" rx="2"/><path d="M5 15H4a2 2 0 0 1-2-2V4a2 2 0 0 1 2-2h9a2 2 0 0 1 2 2v1"/>',
  trash: '<path d="M3 6h18M19 6v14a2 2 0 0 1-2 2H7a2 2 0 0 1-2-2V6M8 6V4a2 2 0 0 1 2-2h4a2 2 0 0 1 2 2v2"/>',
  upload: '<path d="M21 15v4a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2v-4M17 8l-5-5-5 5M12 3v12"/>',
  download: '<path d="M21 15v4a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2v-4M7 10l5 5 5-5M12 15V3"/>',
  shield: '<path d="M12 22s8-4 8-10V5l-8-3-8 3v7c0 6 8 10 8 10z"/>',
  hash: '<path d="M4 9h16M4 15h16M10 3 8 21M16 3l-2 18"/>',
  clock: '<circle cx="12" cy="12" r="10"/><path d="M12 6v6l4 2"/>',
  ext: '<path d="M18 13v6a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2V8a2 2 0 0 1 2-2h6M15 3h6v6M10 14 21 3"/>',
  check: '<path d="M20 6 9 17l-5-5"/>',
  alert: '<path d="m21.73 18-8-14a2 2 0 0 0-3.48 0l-8 14A2 2 0 0 0 4 21h16a2 2 0 0 0 1.73-3Z"/><path d="M12 9v4M12 17h.01"/>',
  info: '<circle cx="12" cy="12" r="10"/><path d="M12 16v-4M12 8h.01"/>',
  dice: '<rect x="3" y="3" width="18" height="18" rx="3"/><path d="M8 8h.01M16 8h.01M12 12h.01M8 16h.01M16 16h.01"/>',
  refresh: '<path d="M21 12a9 9 0 0 0-9-9 9.75 9.75 0 0 0-6.74 2.74L3 8"/><path d="M3 3v5h5M3 12a9 9 0 0 0 9 9 9.75 9.75 0 0 0 6.74-2.74L21 16"/><path d="M16 16h5v5"/>',
  home: '<path d="m3 9 9-7 9 7v11a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2z"/><path d="M9 22V12h6v10"/>',
  layers: '<path d="m12 2 10 5-10 5L2 7z"/><path d="m2 17 10 5 10-5M2 12l10 5 10-5"/>',
  eye: '<path d="M2 12s3-7 10-7 10 7 10 7-3 7-10 7-10-7-10-7Z"/><circle cx="12" cy="12" r="3"/>',
  drive: '<path d="M22 12H2M5.45 5.11 2 12v6a2 2 0 0 0 2 2h16a2 2 0 0 0 2-2v-6l-3.45-6.89A2 2 0 0 0 16.76 4H7.24a2 2 0 0 0-1.79 1.11z"/><path d="M6 16h.01M10 16h.01"/>',
  panel: '<rect x="3" y="3" width="18" height="18" rx="2"/><path d="M9 3v18"/>',
  min: '<path d="M5 12h14"/>', max: '<rect x="5" y="5" width="14" height="14" rx="1"/>',
  folderopen: '<path d="m6 14 1.45-2.9A2 2 0 0 1 9.24 10H20a2 2 0 0 1 1.94 2.5l-1.55 6a2 2 0 0 1-1.94 1.5H4a2 2 0 0 1-2-2V5c0-1.1.9-2 2-2h3.93a2 2 0 0 1 1.66.9l.82 1.2a2 2 0 0 0 1.66.9H18a2 2 0 0 1 2 2v2"/>',
  tag: '<path d="M12 2H2v10l9.29 9.29a1 1 0 0 0 1.41 0l8.59-8.59a1 1 0 0 0 0-1.41z"/><path d="M7 7h.01"/>',
  text: '<path d="M17 6.1H3M21 12.1H3M15.1 18H3"/>',
  mouse: '<rect x="6" y="3" width="12" height="18" rx="6"/><path d="M12 7v4"/>',
  stop: '<rect x="6" y="6" width="12" height="12" rx="2"/>',
};
const ic = (n, cls = '') => `<svg class="i ${cls}" viewBox="0 0 24 24">${I[n] || ''}</svg>`;
const LV = { good: 'check', warn: 'alert', bad: 'alert', info: 'info', strong: 'alert', weak: 'info' };

// ============================================================ bridge
let seq = 0; const pending = new Map(); const jobState = new Map(); const jobWait = new Map();
const wv = window.chrome?.webview;
function call(cmd, args = {}) { return new Promise((res, rej) => { const id = ++seq; pending.set(id, { res, rej }); wv.postMessage({ ...args, cmd, _rid: id }); }); }
function send(cmd, args = {}) { wv.postMessage({ cmd, ...args }); }
function droppedPaths(files) { return new Promise((res, rej) => { const id = ++seq; pending.set(id, { res, rej }); wv.postMessageWithAdditionalObjects({ cmd: 'dropped', _rid: id }, files); }); }
/** start a background job and wait for it; onUpdate gets every progress message */
async function job(cmd, args, onUpdate) {
  const { job: id } = await call(cmd, args);
  return new Promise((res, rej) => {
    jobWait.set(id, { res, rej, onUpdate });
    const st = jobState.get(id); if (st) jobMsg(st);
  });
}
function jobMsg(m) {
  jobState.set(m.id, m);
  const w = jobWait.get(m.id);
  if (w?.onUpdate) w.onUpdate(m);
  $$(`[data-job="${m.id}"]`).forEach(el => { if (el.isConnected) el.outerHTML = jobBox(m); });
  if (m.state !== 'running') {
    if (w) { jobWait.delete(m.id); m.state === 'done' ? w.res(m.result) : w.rej(new Error(m.state === 'cancelled' ? 'Cancelled.' : m.error)); }
    setTimeout(() => { jobState.delete(m.id); renderStatus(); }, m.state === 'done' ? 1500 : 4000);
  }
  renderStatus();
}
wv?.addEventListener('message', e => {
  const m = e.data;
  if (m.type === 'reply') { const p = pending.get(m.id); if (!p) return; pending.delete(m.id); m.ok ? p.res(m.data) : p.rej(new Error(m.error)); }
  else if (m.type === 'job') jobMsg(m);
  else if (m.type === 'open') openPath(m.path);
  else if (m.type === 'bench') { S.bench = m.bench; S.settings.bench = m.bench; }
  else if (m.type === 'max') document.body.classList.toggle('maxed', m.max);
});

const jb = id => { const st = jobState.get(id); return st ? jobBox(st) : `<div class="jobbox" data-job="${id}"><div class="jt"><span>Starting</span></div><div class="bar ind"><div></div></div></div>`; };
function jobBox(m) {
  if (!m) return '';
  const pct = m.total > 0 ? Math.min(100, m.done / m.total * 100) : 0;
  const ind = m.state === 'running' && !(m.total > 0);
  const st = m.state === 'error' ? `<span style="color:var(--bad)">${esc(m.error)}</span>` : m.state === 'done' ? 'Done' : m.state === 'cancelled' ? 'Cancelled' : esc(m.stage || 'Working');
  return `<div class="jobbox" data-job="${m.id}"><div class="jt"><span>${st}</span><span class="faint">${m.total > 0 ? fmt(m.done) + ' / ' + fmt(m.total) + ' · ' + pct.toFixed(0) + '%' : ''}
  ${m.state === 'running' ? ` <a class="link" data-act="cancel" data-arg="${m.id}">Cancel</a>` : ''}</span></div>
  <div class="bar ${ind ? 'ind' : ''}"><div style="width:${m.state === 'done' ? 100 : pct}%"></div></div></div>`;
}

// ============================================================ state
const S = { tabs: [], active: 0, tree: { closed: {} }, filter: '' };
let tabSeq = 0;
const VIEWS = {};
function tab() { return S.tabs[S.active]; }
function F() { return tab().f; }

function go(view, arg = null, opts = {}) {
  const same = S.tabs.findIndex(t => t.view === view && t.arg === arg);
  if (same >= 0 && !opts.fresh) { S.active = same; if (opts.f) Object.assign(S.tabs[same].f, opts.f); }
  else {
    const t = { id: ++tabSeq, view, arg, f: opts.f || {} };
    if (opts.newTab || !S.tabs.length) { S.tabs.push(t); S.active = S.tabs.length - 1; }
    else S.tabs[S.active] = t;
  }
  renderTabs(); renderView(); renderSide();
}
function closeTab(i) {
  S.tabs.splice(i, 1);
  if (!S.tabs.length) { S.tabs.push({ id: ++tabSeq, view: 'home', arg: null, f: {} }); S.active = 0; }
  else if (S.active >= S.tabs.length) S.active = S.tabs.length - 1;
  else if (i < S.active) S.active--;
  renderTabs(); renderView(); renderSide();
}
function title(t) { const v = VIEWS[t.view]; return typeof v?.title === 'function' ? v.title(t) : v?.title || t.view; }

function notice(text, kind = '') {
  const n = document.createElement('div');
  n.className = 'notice ' + kind; n.innerHTML = (kind ? ic(kind === 'bad' ? 'alert' : 'check') : '') + `<span>${esc(text)}</span>`;
  $('#notices').appendChild(n);
  setTimeout(() => { n.style.transition = 'opacity .3s'; n.style.opacity = 0; setTimeout(() => n.remove(), 300); }, kind === 'bad' ? 7000 : 3200);
}
const fail = e => notice(String(e?.message || e).replace(/^NEEDCHAIN:/, ''), 'bad');
async function copy(text, what = 'Copied') { await call('copy', { text }); notice(what, 'good'); }

// ============================================================ shell
function shell() {
  $('#app').innerHTML = `
  <nav class="ribbon">
    <div class="logo" data-act="go" data-arg="home" title="Bedrock"><img src="pickaxe.svg" alt=""></div>
    <button class="rb" data-act="side" data-arg="notes" data-tip="Notes">${ic('text')}</button>
    <button class="rb" data-act="side" data-arg="vault" data-tip="Vault (rocks)">${ic('files')}</button>
    <button class="rb" data-act="go" data-arg="lookup" data-tip="Look up a hash">${ic('hash')}</button>
    <button class="rb" data-act="go" data-arg="keys" data-tip="Keys, chains & randomness">${ic('key')}</button>
    <button class="rb" data-act="go" data-arg="clouds" data-tip="Clouds & drives">${ic('cloud')}</button>
    <button class="rb" data-act="go" data-arg="phone" data-tip="Devices">${ic('phone')}</button>
    <div class="grow"></div>
    <button class="rb" data-act="lockNow" data-tip="Lock (Ctrl+L)">${ic('lock')}</button>
    <button class="rb" data-act="palette" data-tip="Commands (Ctrl+P)">${ic('search')}</button>
    <button class="rb" data-act="go" data-arg="settings" data-tip="Settings">${ic('settings')}</button>
  </nav>
  <aside class="side">
    <div class="side-head drag" id="side-head"></div>
    <div class="side-search">${ic('search')}<input id="tree-filter" spellcheck="false"></div>
    <div class="tree" id="tree"></div>
  </aside>
  <main class="main">
    <div class="titlebar drag"><div class="tabs drag" id="tabs"></div>
      <div class="winbtns"><button data-act="win" data-arg="min">${ic('min')}</button><button data-act="win" data-arg="max">${ic('max')}</button><button class="close" data-act="win" data-arg="close">${ic('x')}</button></div></div>
    <div class="view" id="view"></div>
  </main>
  <footer class="status" id="status"></footer>`;
  $('#tree-filter').addEventListener('input', e => { S.filter = e.target.value.toLowerCase(); renderSide(); });
  $('#tree-filter').addEventListener('keydown', e => { if (e.key === 'Escape') { e.target.value = ''; S.filter = ''; renderSide(); } });
  applyTheme();
  if (S.settings.sidebar === false) $('#app').classList.add('no-side');
}
function applyTheme() { document.documentElement.dataset.theme = S.settings.theme || 'dark'; }

function renderTabs() {
  $('#tabs').innerHTML = S.tabs.map((t, i) => `<div class="tab ${i === S.active ? 'on' : ''}" data-act="tab" data-arg="${i}"><span class="tl">${esc(title(t))}</span><span class="x" data-act="closeTab" data-arg="${i}">${ic('x')}</span></div>`).join('')
    + `<button class="ib sm tab-new" data-act="newTab" title="New tab">${ic('plus')}</button>`;
  $$('.rb').forEach(b => b.classList.toggle('on', b.dataset.act === 'side' ? b.dataset.arg === S.sideMode && !$('#app').classList.contains('no-side') : b.dataset.arg === tab().view || (b.dataset.arg === 'keys' && ['chain', 'chains'].includes(tab().view))));
}

function groupIndex() {
  const q = S.filter;
  const list = S.index.filter(e => !e.replacedBy || q).filter(e => !q || [e.name, e.id, e.meta?.plainSha256, e.meta?.game?.title, e.meta?.description, ...(e.meta?.tags || [])].some(x => String(x || '').toLowerCase().includes(q)));
  const root = { kids: {}, items: [] };
  for (const e of list) {
    const parts = (e.collection || 'files').split('/');
    let n = root;
    for (const p of parts) n = n.kids[p] ||= { kids: {}, items: [] };
    n.items.push(e);
  }
  return root;
}
function renderSide() {
  const el = $('#tree'); if (!el) return;
  const head = $('#side-head');
  if (S.sideMode === 'notes') {
    head.innerHTML = `<span class="side-title">NOTES</span>
      <button class="ib sm" data-act="newNote" title="New note (Ctrl+N)">${ic('plus')}</button>
      <button class="ib sm" data-act="newFolder" title="New folder">${ic('files')}</button>
      ${typeof PL === 'function' && PL().daily ? `<button class="ib sm" data-act="dailyNote" title="Today's note">${ic('clock')}</button>` : ''}
      <button class="ib sm" data-act="importNotes" title="Import (Notesnook, Notion, Obsidian, Markdown)">${ic('download')}</button>
      <button class="ib sm" data-act="collapseAll" title="Collapse all">${ic('layers')}</button>`;
    $('#tree-filter').placeholder = 'Search notes, #tags';
    return renderNotesSide(el);
  }
  head.innerHTML = `<span class="side-title">VAULT</span>
      <button class="ib sm" data-act="go" data-arg="new" title="New rock">${ic('plus')}</button>
      <button class="ib sm" data-act="go" data-arg="open" title="Open a .rock">${ic('unlock')}</button>
      <button class="ib sm" data-act="go" data-arg="game" title="Game recording">${ic('film')}</button>
      <button class="ib sm" data-act="collapseAll" title="Collapse all">${ic('layers')}</button>`;
  $('#tree-filter').placeholder = 'Search name, game or hash';
  if (!S.index.length) { el.innerHTML = `<div class="t-empty">Nothing here yet.<br>Drop files on the window, or start with <a class="link" data-act="go" data-arg="new">a new rock</a> or <a class="link" data-act="go" data-arg="game">a game recording</a>.</div>`; return; }
  const cur = tab()?.view === 'entry' ? tab().arg : null;
  const label = k => k === 'files' ? 'Files' : k === 'games' ? 'Games' : k;
  const node = (n, path, depth) => Object.entries(n.kids).sort(([a], [b]) => a === 'files' ? -1 : b === 'files' ? 1 : a.localeCompare(b)).map(([k, c]) => {
    const p = path ? path + '/' + k : k; const closed = S.tree.closed[p] && !S.filter;
    const count = countItems(c);
    return `<div class="t-folder ${closed ? 'closed' : ''}" data-act="fold" data-arg="${esc(p)}">${ic('chev', 'chev')}<span class="nm">${esc(label(k))}</span><span class="meta">${count}</span></div>
      <div class="t-kids ${closed ? 'closed' : ''}">${node(c, p, depth + 1)}${c.items.map(e => item(e)).join('')}</div>`;
  }).join('');
  const item = e => `<div class="t-item ${e.id === cur ? 'on' : ''}" data-act="entry" data-arg="${e.id}" title="${esc(e.name)}">${ic(e.meta?.game ? 'film' : e.kind === 'folder' ? 'files' : 'file')}<span class="nm">${esc(e.name)}</span>${e.meta?.analysis ? `<span class="dot v-${esc(e.meta.analysis.verdict)}"></span>` : ''}${e.replacedBy ? '<span class="meta">old</span>' : ''}</div>`;
  const g = groupIndex();
  el.innerHTML = node(g, '', 0) || `<div class="t-empty">No match.</div>`;
}
const countItems = n => n.items.length + Object.values(n.kids).reduce((a, c) => a + countItems(c), 0);

function renderStatus() {
  const el = $('#status'); if (!el) return;
  const running = [...jobState.values()].filter(j => j.state === 'running');
  const j = running[0];
  const c = (S.disks || []).find(d => d.name.startsWith('C'));
  el.innerHTML = (j ? `<span class="si">${ic('refresh', 'spin')}${esc(j.title)} · ${esc(j.stage || '')}${j.total > 0 ? `<span class="sbar"><div style="width:${(j.done / j.total * 100).toFixed(0)}%"></div></span>` : ''}${running.length > 1 ? ` +${running.length - 1}` : ''}</span>` : '')
    + `<span class="si click" data-act="go" data-arg="keys" title="Randomness pool events">${ic('mouse')}${S.entropy || 0}</span>`
    + `<span class="si click" data-act="go" data-arg="clouds">${ic('cloud')}${(S.remotes || []).length} cloud${(S.remotes || []).length === 1 ? '' : 's'}</span>`
    + (c ? `<span class="si" title="Free space on C:" style="${c.free < 10 * (1 << 30) ? 'color:var(--warn)' : ''}">${ic('drive')}C: ${fmt(c.free)} free</span>` : '')
    + `<span class="si">${S.index.length} rock${S.index.length === 1 ? '' : 's'}</span>`;
}

function renderView() {
  const t = tab(); const v = VIEWS[t.view];
  const el = $('#view');
  const keep = el.dataset.tab == t.id ? el.scrollTop : 0;
  const ae = document.activeElement; const fk = el.dataset.tab == t.id && el.contains(ae) ? ae.dataset?.m : null;
  let sel = null; try { sel = [ae.selectionStart, ae.selectionEnd]; } catch { }
  el.dataset.tab = t.id;
  el.innerHTML = v.render(t);
  el.scrollTop = keep;
  if (fk) { const n = el.querySelector(`[data-m="${fk}"]`); if (n) { n.focus({ preventScroll: true }); try { if (sel && sel[0] != null) n.setSelectionRange(sel[0], sel[1]); } catch { } } }
  v.after?.(t);
}
function rerender() { renderView(); }

// ============================================================ events
const ACT = {};
document.addEventListener('click', e => {
  const a = e.target.closest('[data-act]'); if (!a) return;
  const f = ACT[a.dataset.act]; if (!f) return;
  e.preventDefault(); e.stopPropagation();
  Promise.resolve(f(a.dataset.arg, a, e)).catch(fail);
});
document.addEventListener('input', e => {
  const el = e.target; const k = el.dataset.m; if (!k) return;
  setPath(F(), k, el.type === 'checkbox' ? el.checked : el.value);
  VIEWS[tab().view].onInput?.(k, el);
});
document.addEventListener('change', e => {
  const el = e.target; const k = el.dataset.m; if (!k || el.tagName !== 'SELECT') return;
  VIEWS[tab().view].onChange?.(k, el);
});
function setPath(o, path, v) { const p = path.split('.'); while (p.length > 1) { const k = p.shift(); o = o[k] ??= {}; } o[p[0]] = v; }
function getPath(o, path) { return path.split('.').reduce((a, k) => a?.[k], o); }

document.addEventListener('mousedown', e => {
  if (e.button !== 0) return;
  const t = e.target;
  if (t.closest('.drag') && !t.closest('[data-act], input, button, .tab')) { e.preventDefault(); send('drag'); }
});
document.addEventListener('dblclick', e => { if (e.target.closest('.titlebar') && !e.target.closest('.tab, button')) send('max'); });
document.addEventListener('keydown', e => {
  if (e.ctrlKey && (e.key === 'p' || e.key === 'P')) { e.preventDefault(); palette('cmd'); }
  else if (e.ctrlKey && (e.key === 'o' || e.key === 'O')) { e.preventDefault(); palette('find'); }
  else if (e.ctrlKey && e.shiftKey && (e.key === 'N' || e.key === 'n')) { e.preventDefault(); go('new', null, { newTab: true }); }
  else if (e.ctrlKey && e.key === 'n') { e.preventDefault(); ACT.newNote(); }
  else if (e.ctrlKey && (e.key === 'l' || e.key === 'L')) { e.preventDefault(); ACT.lockNow(); }
  else if (e.ctrlKey && e.shiftKey && (e.key === 'F' || e.key === 'f')) { e.preventDefault(); if (S.sideMode !== 'notes') ACT.side('notes'); $('#tree-filter').focus(); }
  else if (e.ctrlKey && e.key === 'w') { e.preventDefault(); closeTab(S.active); }
  else if (e.ctrlKey && e.key === 't') { e.preventDefault(); go('home', null, { newTab: true, fresh: true }); }
  else if (e.ctrlKey && e.key === 'Tab') { e.preventDefault(); S.active = (S.active + (e.shiftKey ? S.tabs.length - 1 : 1)) % S.tabs.length; renderTabs(); renderView(); renderSide(); }
  else if (e.key === 'Escape') $('#modal-root').innerHTML = '';
});

// drag and drop: files anywhere; a drop zone decides what they're for
document.addEventListener('dragover', e => { e.preventDefault(); const z = e.target.closest('.drop'); $$('.drop.over').forEach(d => d !== z && d.classList.remove('over')); z?.classList.add('over'); });
document.addEventListener('dragleave', e => { if (!e.relatedTarget) $$('.drop.over').forEach(d => d.classList.remove('over')); });
document.addEventListener('drop', async e => {
  e.preventDefault(); $$('.drop.over').forEach(d => d.classList.remove('over'));
  if (!e.dataTransfer.files.length) return;
  const paths = await droppedPaths(e.dataTransfer.files);
  const zone = e.target.closest('.drop')?.dataset.drop;
  const v = VIEWS[tab().view];
  if (zone && v.onDrop) return v.onDrop(paths, zone);
  if (paths.length === 1) return openPath(paths[0]);
  go('new', null, { f: { sources: paths } });
  VIEWS.new.sourcesChanged();
});

async function openPath(p) {
  if (!p) return;
  const low = p.toLowerCase();
  if (low.endsWith('.rock')) { go('open', null, { fresh: true, f: { path: p } }); VIEWS.open.peek(); }
  else if (low.endsWith('.chain')) { const c = await call('chainImport', { path: p }); S.chains = await call('chains'); notice('Chain imported: ' + c.name, 'good'); go('chain', c.id); }
  else { go('new', null, { fresh: true, f: { sources: [p] } }); VIEWS.new.sourcesChanged(); }
}

Object.assign(ACT, {
  go: v => go(v, null),
  entry: id => go('entry', id),
  tab: i => { S.active = +i; renderTabs(); renderView(); renderSide(); },
  closeTab: i => closeTab(+i),
  newTab: () => go('home', null, { newTab: true, fresh: true }),
  win: a => send(a),
  toggleSide: () => { const on = !$('#app').classList.toggle('no-side'); S.settings.sidebar = on; call('settingsSave', { settings: { sidebar: on } }); renderTabs(); },
  side: mode => {
    const hidden = $('#app').classList.contains('no-side');
    if (S.sideMode === mode && !hidden) return ACT.toggleSide();
    S.sideMode = mode; S.filter = ''; $('#tree-filter').value = '';
    if (hidden) ACT.toggleSide();
    call('settingsSave', { settings: { sideMode: mode } });
    renderSide(); renderTabs();
    if (mode === 'notes' && !['note'].includes(tab().view)) openLastNote();
  },
  fold: p => { S.tree.closed[p] = !S.tree.closed[p]; renderSide(); },
  collapseAll: () => { for (const e of S.index) { const parts = (e.collection || 'files').split('/'); parts.forEach((_, i) => S.tree.closed[parts.slice(0, i + 1).join('/')] = true); } renderSide(); },
  cancel: id => call('cancel', { job: id }),
  copy: (t, el) => copy(el.dataset.copy ?? t, el.dataset.what || 'Copied'),
  reveal: p => call('reveal', { path: p }),
  openPath: p => call('openPath', { path: p }),
  openUrl: u => call('openUrl', { url: u }),
  palette: () => palette('cmd'),
  set: (k, el) => { setPath(F(), k, el.dataset.v === 'true' ? true : el.dataset.v === 'false' ? false : el.dataset.v); VIEWS[tab().view].onInput?.(k, el); rerender(); },
  toggle: k => { setPath(F(), k, !getPath(F(), k)); VIEWS[tab().view].onInput?.(k); rerender(); },
});

// ============================================================ palette (Ctrl+P commands, Ctrl+O find)
const COMMANDS = [
  ['New rock (encrypt files or folders)', () => go('new'), 'lock'], ['Open a .rock (decrypt)', () => go('open'), 'unlock'],
  ['Add a game recording', () => go('game'), 'game'], ['Look up a hash', () => go('lookup'), 'hash'],
  ['Chains', () => go('chains'), 'link'], ['New chain', () => ACT.newChain(), 'plus'], ['Keys & randomness', () => go('keys'), 'key'],
  ['Clouds & drives', () => go('clouds'), 'cloud'], ['Back up the index', () => go('clouds', null, { f: { scrollTo: 'backup' } }), 'upload'],
  ['Phone link', () => go('phone'), 'phone'], ['Settings', () => go('settings'), 'settings'], ['Home', () => go('home'), 'home'],
  ['Toggle sidebar', () => ACT.toggleSide(), 'panel'],
  ['Theme: dark', () => setTheme('dark'), 'eye'], ['Theme: light', () => setTheme('light'), 'eye'], ['Theme: mixed (dark sidebar, white page)', () => setTheme('mixed'), 'eye'],
];
function setTheme(t) { S.settings.theme = t; applyTheme(); call('settingsSave', { settings: { theme: t } }); if (tab().view === 'settings') rerender(); }
function palette(mode) {
  const root = $('#modal-root');
  root.innerHTML = `<div class="scrim" data-close><div class="palette"><input id="pal" placeholder="${mode === 'cmd' ? 'Type a command…' : 'Find a note or a rock…'}" spellcheck="false"><div class="pl-list" id="pal-list"></div>
    <div class="foot"><span><kbd>↑↓</kbd> move</span><span><kbd>Enter</kbd> open</span><span><kbd>Esc</kbd> close</span><span>${mode === 'cmd' ? '<kbd>Ctrl O</kbd> find rocks' : '<kbd>Ctrl P</kbd> commands'}</span></div></div></div>`;
  let sel = 0, items = [];
  const draw = () => {
    const q = $('#pal').value.toLowerCase().trim();
    if (mode === 'cmd') items = COMMANDS.filter(c => c[0].toLowerCase().includes(q)).map(c => ({ t: c[0], icon: c[2], run: c[1] }));
    else items = [
      ...S.notes.filter(n => !q || (n.title || '').toLowerCase().includes(q) || (n.tags || []).some(t => t.toLowerCase().includes(q))).sort((a, b) => b.updated - a.updated).slice(0, 40)
        .map(n => ({ t: n.title || 'Untitled', s: n.folder || 'note', icon: 'text', run: () => openNote(n.id) })),
      ...S.index.filter(e => !q || [e.name, e.id, e.meta?.plainSha256, e.meta?.game?.title].some(x => String(x || '').toLowerCase().includes(q))).slice(0, 30)
        .map(e => ({ t: e.name, s: (e.meta?.game?.title ? e.meta.game.title + ' · ' : '') + short(e.id), icon: e.meta?.game ? 'film' : 'file', run: () => go('entry', e.id) }))];
    sel = Math.min(sel, Math.max(0, items.length - 1));
    $('#pal-list').innerHTML = items.map((it, i) => `<div class="pi ${i === sel ? 'on' : ''}" data-i="${i}">${ic(it.icon)}<span class="grow">${esc(it.t)}</span>${it.s ? `<span class="faint mono">${esc(it.s)}</span>` : ''}</div>`).join('') || `<div class="pi">No match</div>`;
    $('#pal-list .pi.on')?.scrollIntoView({ block: 'nearest' });
  };
  draw();
  const inp = $('#pal'); inp.focus();
  inp.addEventListener('input', () => { sel = 0; draw(); });
  inp.addEventListener('keydown', e => {
    if (e.key === 'ArrowDown') { sel = Math.min(items.length - 1, sel + 1); draw(); e.preventDefault(); }
    else if (e.key === 'ArrowUp') { sel = Math.max(0, sel - 1); draw(); e.preventDefault(); }
    else if (e.key === 'Enter') { const it = items[sel]; root.innerHTML = ''; it?.run(); }
    else if (e.key === 'Escape') root.innerHTML = '';
    else if (e.ctrlKey && (e.key === 'o' || e.key === 'p')) { e.preventDefault(); e.stopPropagation(); palette(e.key === 'o' ? 'find' : 'cmd'); }
  });
  root.querySelector('.scrim').addEventListener('mousedown', e => { if (e.target.dataset.close !== undefined) root.innerHTML = ''; });
  $('#pal-list').addEventListener('click', e => { const p = e.target.closest('.pi'); if (!p || p.dataset.i == null) return; const it = items[+p.dataset.i]; root.innerHTML = ''; it?.run(); });
}
function modal(html, bind) {
  const root = $('#modal-root');
  root.innerHTML = `<div class="scrim" data-close><div class="modal">${html}</div></div>`;
  root.querySelector('.scrim').addEventListener('mousedown', e => { if (e.target.dataset.close !== undefined) root.innerHTML = ''; });
  bind?.(root);
}
function confirmBox(title, text, ok = 'Continue', danger = false) {
  return new Promise(res => modal(`<h2>${esc(title)}</h2><p class="muted">${text}</p><div class="btns" style="justify-content:flex-end"><button class="btn ghost" id="cb-no">Cancel</button><button class="btn ${danger ? 'danger' : 'primary'}" id="cb-ok">${esc(ok)}</button></div>`, r => {
    r.querySelector('#cb-no').onclick = () => { r.innerHTML = ''; res(false); };
    r.querySelector('#cb-ok').onclick = () => { r.innerHTML = ''; res(true); };
  }));
}

// ============================================================ small UI pieces
const sw = (key, on, label, sub = '') => `<div class="switch ${on ? 'on' : ''}" data-act="toggle" data-arg="${key}"><span class="tg"></span><span class="sx"><span>${label}</span>${sub ? `<small>${sub}</small>` : ''}</span></div>`;
const chk = (act, arg, on, body) => `<div class="check ${on ? 'on' : ''}" data-act="${act}" data-arg="${esc(arg)}"><span class="bx"><svg viewBox="0 0 24 24">${I.check}</svg></span>${body}</div>`;
const seg = (key, val, opts) => `<div class="seg">${opts.map(([v, l]) => `<button class="${String(val) === String(v) ? 'on' : ''}" data-act="set" data-arg="${key}" data-v="${v}">${l}</button>`).join('')}</div>`;
const hashEl = (h, what = 'Hash copied') => h ? `<span class="hash mono" data-act="copy" data-copy="${esc(h)}" data-what="${esc(what)}" title="Click to copy"><span class="full">${esc(h)}</span>${ic('copy')}</span>` : '<span class="faint">—</span>';
const prop = (icon, k, v) => `<div class="prop"><div class="k">${ic(icon)}${k}</div><div class="v">${v}</div></div>`;
const callout = (kind, icon, title, body) => `<div class="callout ${kind}">${ic(icon)}<div>${title ? `<div class="ct">${title}</div>` : ''}${body || ''}</div></div>`;
const verdictKind = v => v === 'clean' ? 'good' : v === 'check' ? 'warn' : 'bad';
const levelChip = l => `<span class="chip ${l === 'safe' ? 'good' : l === 'unsafe' ? 'bad' : 'warn'}">${ic(l === 'safe' ? 'shield' : 'alert')}${l === 'safe' ? 'Safe to share' : l === 'unsafe' ? 'Leaks your identity' : 'Check before sharing'}</span>`;
const kdfText = k => k.algo === 'argon2id' ? `Argon2id ${k.memoryMiB} MiB ×${k.iterations}` : k.algo === 'scrypt' ? `scrypt 2^${k.logN}` : `${k.algo === 'pbkdf2-sha512' ? 'PBKDF2-SHA512' : 'PBKDF2-Streebog'} ${Number(k.iterations).toLocaleString()}`;
const cipherName = id => S.ciphers.find(c => c.id === id)?.name || id;
const chainText = c => c ? `${(c.kdf || []).map(kdfText).join(' → ')} → ${(c.layers || []).map(cipherName).join(' + ')}` : '';
const scoreColor = s => s < 25 ? 'var(--bad)' : s < 50 ? 'var(--warn)' : s < 70 ? 'var(--info)' : 'var(--good)';

function timeline(duration, markers) {
  if (!duration) return '';
  const ticks = markers.map(m => `<div class="tk ${m.user ? 'user' : esc(m.sev)}" style="left:${Math.min(100, m.t / duration * 100)}%" title="${tc(m.t)} — ${esc(m.text)}"></div>`).join('');
  return `<div class="timeline">${ticks}</div><div class="tl-scale"><span>0:00</span><span>${tc(duration / 4)}</span><span>${tc(duration / 2)}</span><span>${tc(duration * 3 / 4)}</span><span>${tc(duration)}</span></div>`;
}

// ============================================================ shared: the lock form (chain, keys, destinations)
function lockForm(f, opts = {}) {
  f.chainId ??= S.settings.defaultChain && S.chains.some(c => c.id === S.settings.defaultChain) ? S.settings.defaultChain : S.chains[0]?.id;
  f.keyfiles ??= []; f.targets ??= {};
  if (f.targetsInit === undefined) { for (const t of S.settings.defaultTargets || []) if (S.remotes.some(r => r.name === t)) f.targets[t] = true; if (!S.remotes.length) { f.useLocal = true; } f.targetsInit = true; }
  const chain = S.chains.find(c => c.id === f.chainId);
  const remotes = S.remotes.map(r => chk('target', r.name, f.targets[r.name], `<div class="grow"><div>${esc(r.name)} <span class="faint small">${esc(r.label)}</span></div>${r.type === 'alias' ? `<div class="s faint small mono">${esc(r.path || '')}</div>` : ''}</div>${r.type === 'alias' ? `<span class="chip">${ic('drive')}Disk</span>` : levelChip(r.share === 'na' ? 'caution' : r.share)}`)).join('');
  return `
  <h2>Lock it</h2>
  <div class="field"><label>Chain</label><div class="inrow"><select class="in" data-m="chainId">${S.chains.map(c => `<option value="${c.id}" ${c.id === f.chainId ? 'selected' : ''}>${esc(c.name)}</option>`).join('')}</select><button class="btn ghost" data-act="go" data-arg="chains">${ic('link')}Edit chains</button></div>
    <div class="hint">${esc(chainText(chain))}${chain?.detached ? ' · detached' : ''}${chain?.hasPepper ? ' · holds a secret' : ''}</div></div>
  <div id="ratebox">${f.rate ? rateLine(f.rate) : ''}</div>
  ${chain?.needPassword !== false ? `<div class="grid2">
    <div class="field"><label>Password</label><div class="pw"><input class="in" type="${f.showPw ? 'text' : 'password'}" data-m="password" value="${esc(f.password || '')}" autocomplete="off" spellcheck="false"><button class="ib sm eye" data-act="toggle" data-arg="showPw" title="Show">${ic('eye')}</button></div>
      <div class="meter"><div id="pwmeter" style="width:${Math.min(100, (f.pwBits || 0) / 1.2)}%;background:${scoreColor((f.pwBits || 0) / 1.2)}"></div></div><div class="hint" id="pwhint">${f.password ? `~${f.pwBits || 0} bits (rough)` : 'Long and unique. A passphrase of 6+ random words is ideal.'}</div></div>
    <div class="field"><label>Again</label><input class="in" type="${f.showPw ? 'text' : 'password'}" data-m="password2" value="${esc(f.password2 || '')}" autocomplete="off"><div class="hint"><a class="link" data-act="genPass">${ic('dice')} Generate a passphrase</a></div></div>
  </div>` : ''}
  <div class="field"><label>Keyfiles ${chain?.needKeyfiles ? `<span class="faint">(this chain needs ${chain.needKeyfiles})</span>` : '<span class="faint">(optional)</span>'}</label>
    ${f.keyfiles.map((k, i) => `<div class="row static">${ic('key')}<span class="grow t mono small">${esc(k)}</span><button class="ib sm" data-act="rmKeyfile" data-arg="${i}">${ic('x')}</button></div>`).join('')}
    <div class="btns" style="margin:4px 0"><button class="btn sm" data-act="addKeyfile">${ic('plus')}Add keyfile</button><button class="btn sm ghost" data-act="go" data-arg="keys">${ic('dice')}Make a new keyfile</button></div></div>
  <h2>Where it goes</h2>
  ${S.remotes.length ? `<div class="list">${remotes}</div>` : callout('info', 'cloud', 'No clouds connected yet', `<a class="link" data-act="go" data-arg="clouds">Connect Google Drive, MEGA, a USB drive…</a>`)}
  ${chk('toggleLocal', '', f.useLocal, `<div class="grow"><div>A folder on this PC or a USB drive</div><div class="s faint small mono">${esc(f.localDir || 'pick a folder')}</div></div><button class="btn sm" data-act="pickLocal">${ic('folderopen')}Pick</button>`)}
  <div id="diskplan">${diskPlan(f, opts)}</div>
  ${opts.prior ? sw('replace', f.replace, 'Update old files?', `Encrypted before (${when(opts.prior.created)}). On: the old version is deleted from the clouds this one goes to. Off: a new timestamped copy is added and the old one stays.`) : ''}
  ${opts.game ? sw('notarize', f.notarize, 'Trusted timestamp', 'Sends only the recording\'s SHA-256 to a public timestamp server (RFC 3161), so anyone can check it existed at this moment and wasn\'t changed after.') : ''}
  <div class="field"><label>Description</label><textarea class="in" data-m="description" placeholder="${opts.game ? 'What happened in this run, seed, category, anything worth remembering' : 'Optional - stored inside the encrypted file'}">${esc(f.description || '')}</textarea></div>
  <div class="field"><label>Tags</label><input class="in" data-m="tags" value="${esc(f.tags || '')}" placeholder="comma separated"></div>
  <div class="btns"><button class="btn primary big" data-act="${opts.go || 'encrypt'}" ${f.busy ? 'disabled' : ''}>${ic('lock')}Encrypt${Object.values(f.targets).some(Boolean) ? ' & upload' : ''}</button><span class="faint small">Ctrl+Enter</span></div>
  ${f.job ? `${jb(f.job)}` : ''}
  ${f.done ? callout('good', 'check', 'Locked', `<a class="link" data-act="entry" data-arg="${f.done.id}">Open its page</a> · Rock ID ${hashEl(f.done.id)}${(f.done.errors || []).length ? `<div style="color:var(--warn)">${f.done.errors.map(esc).join('<br>')}</div>` : ''}`) : ''}`;
}
function rateLine(r) {
  return `<div class="callout ${r.score >= 70 ? 'good' : r.score >= 50 ? 'info' : r.score >= 25 ? 'warn' : 'bad'}">${ic('shield')}<div><div class="ct">${esc(r.label)} · ${r.score}/100</div>
    <div class="small">Guessing it: <b>${esc(r.crack)}</b> for ${esc(r.attacker)}. Speed here ~${r.speedMBs} MB/s, unlock ~${r.unlockSec} s.</div></div></div>`;
}
function diskPlan(f, opts) {
  const size = opts.size || 0; if (!size) return '';
  const rock = size * 1.06 + 1e6;
  const clouds = Object.values(f.targets).filter(Boolean).length;
  const lines = [];
  if (f.useLocal && f.localDir) {
    const d = (S.disks || []).find(x => f.localDir.toUpperCase().startsWith(x.name.toUpperCase()));
    lines.push(`Writes ~${fmt(rock)} to <span class="mono">${esc(f.localDir)}</span>${d ? ` (${fmt(d.free)} free${d.free < rock ? ' - <b style="color:var(--bad)">not enough</b>' : ''})` : ''}.`);
  }
  if (clouds) lines.push(`Streams straight to ${clouds} cloud${clouds > 1 ? 's' : ''} in one pass - nothing is written to your disk${f.useLocal ? ' for those' : ''}. (A few providers buffer in the temp folder: <span class="mono">${esc(S.settings.tempDir)}</span>.)`);
  if (!lines.length) return '';
  return callout('info', 'drive', `Disk plan · ${fmt(size)} in`, lines.join('<br>'));
}
const rateNow = debounce(async () => {
  const t = tab(); const f = t.f; const chain = S.chains.find(c => c.id === f.chainId); if (!chain) return;
  try {
    f.rate = await call('rate', { chain: stripChain(chain), password: chain.needPassword !== false && f.password ? f.password : null, keyfiles: (f.keyfiles || []).length, apart: true });
    if (tab() === t) { const el = $('#ratebox'); if (el) el.innerHTML = rateLine(f.rate); }
  } catch { }
}, 250);
const pwNow = debounce(async () => {
  const f = F(); f.pwBits = await call('pwBits', { password: f.password || '' });
  const m = $('#pwmeter'); if (m) { m.style.width = Math.min(100, f.pwBits / 1.2) + '%'; m.style.background = scoreColor(f.pwBits / 1.2); }
  const h = $('#pwhint'); if (h) h.textContent = f.password ? `~${f.pwBits} bits (rough)` : '';
}, 150);
function lockInput(k) {
  if (k === 'password') { pwNow(); rateNow(); }
  if (k === 'chainId') { rateNow(); rerender(); }
}
Object.assign(ACT, {
  target: name => { F().targets[name] = !F().targets[name]; rerender(); },
  toggleLocal: async (_, el, e) => { if (e.target.closest('[data-act="pickLocal"]')) return; const f = F(); f.useLocal = !f.useLocal; if (f.useLocal && !f.localDir) await ACT.pickLocal(); rerender(); },
  pickLocal: async () => { const d = await call('pickFolder', { title: 'Where should the .rock go?' }); if (d) { F().localDir = d; F().useLocal = true; S.disks = await call('disks'); } rerender(); },
  addKeyfile: async () => { const p = await call('pickFiles', { multi: true, title: 'Keyfiles (any file works - it must never change)' }); F().keyfiles.push(...p); rateNow(); rerender(); },
  rmKeyfile: i => { F().keyfiles.splice(+i, 1); rateNow(); rerender(); },
  genPass: async () => { const r = await call('passGen', { kind: 'words', n: 6 }); const f = F(); f.password = f.password2 = r.text; f.showPw = true; f.pwBits = r.bits; rateNow(); rerender(); notice(`6-word passphrase (${r.bits} bits). Save it in your password manager.`); },
});
function lockArgs(f) {
  const chain = S.chains.find(c => c.id === f.chainId);
  if (!chain) throw new Error('Pick a chain.');
  if (chain.needPassword !== false) {
    if (!f.password) throw new Error('Type a password.');
    if (f.password !== f.password2) throw new Error("The passwords don't match.");
  }
  if ((f.keyfiles || []).length < (chain.needKeyfiles || 0)) throw new Error(`This chain needs ${chain.needKeyfiles} keyfile(s).`);
  const targets = Object.entries(f.targets).filter(([, v]) => v).map(([remote]) => ({ kind: 'remote', remote }));
  if (f.useLocal) { if (!f.localDir) throw new Error('Pick the local folder.'); targets.push({ kind: 'local', dir: f.localDir }); }
  if (!targets.length) throw new Error('Pick where it goes (a cloud or a folder).');
  return { chainId: f.chainId, password: f.password || '', keyfiles: f.keyfiles, targets, replace: !!f.replace };
}
async function runEncrypt(t, args) {
  const f = t.f; f.busy = true; f.done = null; rerender();
  try {
    const r = await job('encrypt', args, m => { if (!f.job) { f.job = m.id; if (tab() === t) rerender(); } });
    f.done = r; f.password = f.password2 = '';
    await refreshIndex();
    notice('Locked: ' + r.name, 'good');
  } catch (e) { fail(e); } finally { f.busy = false; f.job = null; if (tab() === t) rerender(); }
}
async function refreshIndex() { S.index = await call('index'); renderSide(); renderStatus(); }
document.addEventListener('keydown', e => { if (e.ctrlKey && e.key === 'Enter') { const b = $('#view .btn.primary.big'); b?.click(); } });

const stripChain = c => { const o = { ...c }; delete o.hasPepper; return o; };

// ============================================================ HOME
VIEWS.home = {
  title: 'Home',
  render() {
    const total = S.index.reduce((a, e) => a + (e.size || 0), 0);
    const c = (S.disks || []).find(d => d.name.startsWith('C'));
    const warn = [];
    if (!S.tools.rclone) warn.push(callout('warn', 'cloud', 'rclone is missing', `Bedrock uses it for every cloud. <a class="link" data-act="install" data-arg="rclone">Install it</a>.`));
    if (!S.tools.ffprobe) warn.push(callout('warn', 'film', 'ffprobe is missing', `Needed to check recordings for cuts. <a class="link" data-act="install" data-arg="ffmpeg">Install FFmpeg</a>.`));
    if (c && c.free < 10 * (1 << 30)) warn.push(callout('warn', 'drive', `C: has only ${fmt(c.free)} free`, `Bedrock streams uploads without writing a copy, and checks space before it writes anything. For local copies pick another drive or a USB stick.`));
    if (S.index.length && (!S.settings.lastIndexBackup || Date.now() - new Date(S.settings.lastIndexBackup) > 7 * 864e5)) warn.push(callout('accent', 'upload', 'Back up your index', `The index (names, hashes, where everything is) lives only on this PC. <a class="link" data-act="go" data-arg="clouds">Put an encrypted copy in your clouds</a> so a new PC or a reinstall doesn't lose track.`));
    const recent = S.index.filter(e => !e.replacedBy).slice(0, 8);
    return `<div class="page">
      <div class="crumbs">${ic('home')}Bedrock</div>
      <h1 class="title">Bedrock</h1>
      <p class="muted">Encrypted with a chain you design, stored on as many clouds and drives as you want, found again by its hash.</p>
      <div class="stats"><div class="stat"><b>${S.index.length}</b><span>rocks</span></div><div class="stat"><b>${fmt(total) || '0 B'}</b><span>protected</span></div><div class="stat"><b>${S.remotes.length}</b><span>clouds & drives</span></div><div class="stat"><b>${S.chains.length}</b><span>chains</span></div></div>
      ${warn.join('')}
      <div class="cards">
        <div class="act-card" data-act="go" data-arg="new"><div class="ic">${ic('lock')}</div><b>New rock</b><span>Encrypt files or folders and send them out.</span></div>
        <div class="act-card" data-act="go" data-arg="open"><div class="ic">${ic('unlock')}</div><b>Open a .rock</b><span>Decrypt from disk or straight from a cloud.</span></div>
        <div class="act-card" data-act="go" data-arg="game"><div class="ic">${ic('game')}</div><b>Game recording</b><span>Check for cuts, tag the game, timestamp it.</span></div>
        <div class="act-card" data-act="go" data-arg="lookup"><div class="ic">${ic('hash')}</div><b>Look up a hash</b><span>Find any rock by its ID, here or in the clouds.</span></div>
        <div class="act-card" data-act="go" data-arg="chains"><div class="ic">${ic('link')}</div><b>Chains</b><span>Design and rate your encryption.</span></div>
        <div class="act-card" data-act="go" data-arg="clouds"><div class="ic">${ic('cloud')}</div><b>Clouds & drives</b><span>Google Drive, MEGA, USB drives and more.</span></div>
      </div>
      ${recent.length ? `<h2>Recent</h2><div class="list">${recent.map(entryRow).join('')}</div>` : ''}
      <p class="kbd-hint" style="margin-top:30px"><kbd>Ctrl P</kbd> commands · <kbd>Ctrl O</kbd> find a rock · <kbd>Ctrl N</kbd> new note · <kbd>Ctrl Shift N</kbd> new rock · drop files anywhere</p>
    </div>`;
  }
};
const entryRow = e => `<div class="row" data-act="entry" data-arg="${e.id}">${ic(e.meta?.game ? 'film' : e.kind === 'folder' ? 'files' : 'file')}<div class="grow"><div class="t">${esc(e.name)}</div><div class="s">${e.meta?.game?.title ? esc(e.meta.game.title) + ' · ' : ''}${fmt(e.size)} · ${(e.locations || []).length} place${(e.locations || []).length === 1 ? '' : 's'} · <span class="mono">${short(e.id)}</span></div></div>${e.meta?.analysis ? `<span class="chip ${verdictKind(e.meta.analysis.verdict)}">${esc(e.meta.analysis.verdict)}</span>` : ''}<span class="faint small">${when(e.created)}</span></div>`;
ACT.install = async what => { notice('Installing with winget…'); const r = await job('install', { what }); S.tools = r; rerender(); notice(r[what === 'ffmpeg' ? 'ffprobe' : 'rclone'] ? 'Installed' : 'Install didn\'t finish - try winget in a terminal', r ? 'good' : 'bad'); };

// ============================================================ ENTRY (a rock's note page)
VIEWS.entry = {
  title: t => S.index.find(e => e.id === t.arg)?.name || 'Rock',
  render(t) {
    const e = S.index.find(x => x.id === t.arg);
    if (!e) return `<div class="page"><h1 class="title">Not found</h1><p class="muted">This rock isn't in the index any more.</p></div>`;
    const f = t.f; const m = e.meta || {}; const g = m.game; const a = m.analysis;
    f.from ??= 0; f.dest ??= 'temp'; f.keyfiles ??= [];
    if (f.chainId === undefined) f.chainId = (e.chain?.detached || e.chain?.pepper) && S.chains.some(c => c.id === e.chain.id) ? e.chain.id : '';
    const locs = e.locations || [];
    const allMarkers = [...(m.markers || []).map(x => ({ ...x, user: true, sev: 'user' })), ...(a?.markers || [])];
    return `<div class="page">
      <div class="crumbs">${ic('files')}${esc((e.collection || 'files').split('/').join(' / '))}</div>
      <h1 class="title">${esc(e.name)}</h1>
      ${e.replacedBy ? callout('info', 'refresh', 'Replaced by a newer version', `<a class="link" data-act="entry" data-arg="${e.replacedBy}">Open the newer one</a>`) : ''}
      <div class="props">
        ${prop('hash', 'Rock ID', hashEl(e.id, 'Rock ID copied'))}
        ${m.plainSha256 ? prop('film', 'Original SHA-256', hashEl(m.plainSha256, 'Original hash copied')) : ''}
        ${prop(e.kind === 'folder' ? 'files' : 'file', 'Contents', `${e.kind === 'folder' ? `Folder · ${m.files ?? ''} files` : 'File'} · ${fmt(e.size)} <span class="faint">→ ${fmt(e.rockSize)} locked</span>`)}
        ${prop('clock', 'Locked', esc(full(e.created)))}
        ${prop('link', 'Chain', `<span>${esc(e.chain?.name || '')}</span>${(e.chain?.layers || []).map(l => `<span class="chip accent">${esc(cipherName(l))}</span>`).join('')}${e.chain?.detached ? '<span class="chip">detached</span>' : ''}${e.chain?.pepper ? '<span class="chip warn">needs .chain</span>' : ''}`)}
        ${g ? prop('game', 'Game', `<span class="chip accent">${esc(g.title)}</span>${g.mode ? `<span class="chip">${esc(g.mode)}</span>` : ''}${g.version ? `<span class="chip">v${esc(g.version)}</span>` : ''}${g.loader ? `<span class="chip">${esc(g.loader)}</span>` : ''}`) : ''}
        ${a ? prop('shield', 'Integrity', `<span class="chip ${verdictKind(a.verdict)}">${esc(a.verdictText)}</span>`) : ''}
        ${m.tsa ? prop('clock', 'Trusted time', `${esc(new Date(m.tsa.time).toLocaleString())} <span class="faint small">${esc(m.tsa.tsa)}</span>`) : m.tsaError ? prop('clock', 'Trusted time', `<span class="faint">${esc(m.tsaError)}</span>`) : ''}
        ${(m.tags || []).length ? prop('tag', 'Tags', m.tags.map(x => `<span class="chip">${esc(x)}</span>`).join('')) : ''}
        ${e.previous ? prop('refresh', 'Earlier version', `<a class="link" data-act="entry" data-arg="${e.previous}">${short(e.previous)}</a>`) : ''}
      </div>
      ${m.description ? `<p style="white-space:pre-wrap">${esc(m.description)}</p>` : ''}
      <h2>Where it's stored</h2>
      ${locs.length ? `<div class="list">${locs.map((l, i) => `
        <div class="row static">${ic(l.kind === 'remote' ? (l.type === 'alias' ? 'drive' : 'cloud') : l.kind === 'device' ? 'phone' : 'drive')}
          <div class="grow"><div class="t">${l.kind === 'remote' ? esc(l.remote) + ` <span class="faint small">${esc(S.remotes.find(r => r.name === l.remote)?.label || l.type || '')}</span>` : l.kind === 'device' ? esc(l.name) + ` <span class="faint small">${l.state === 'stored' ? 'on the phone since ' + esc(full(l.stored)) : l.state === 'gone' ? 'deleted on the phone' : 'waiting for the phone to fetch it'}</span>` : 'This PC'}</div><div class="s mono">${l.kind === 'device' ? '' : esc(l.path)}</div></div>
          ${l.kind === 'remote' && l.type !== 'alias' ? `<button class="btn sm" data-act="mkLink" data-arg="${i}">${ic('link')}${l.link ? 'New link' : 'Share link'}</button>` : ''}
          ${l.kind === 'local' ? `<button class="btn sm ghost" data-act="reveal" data-arg="${esc(l.path)}">${ic('folderopen')}Show</button>` : ''}
        </div>
        ${l.link ? `<div class="callout ${l.link.safety.level === 'safe' ? 'good' : l.link.safety.level === 'unsafe' ? 'bad' : 'warn'}" style="margin:2px 0 10px 34px">${ic('link')}<div style="min-width:0;flex:1">
           <div class="inrow" style="gap:6px"><span class="mono small" style="word-break:break-all;flex:1">${esc(l.link.url)}</span><button class="btn sm" data-act="copy" data-copy="${esc(l.link.url)}" data-what="Link copied">${ic('copy')}Copy</button></div>
           <div style="margin-top:6px">${levelChip(l.link.safety.level)}</div><div class="small muted" style="margin-top:4px">${l.link.safety.why.map(esc).join('<br>')}</div></div></div>` : ''}`).join('')}</div>` : `<p class="muted">No copies are recorded. (It may have been deleted.)</p>`}
      ${a ? `<h2>Recording check</h2>
        <div class="small muted">${[a.duration ? tc(a.duration) : '', a.video, a.audio ? 'audio ' + a.audio : '', a.frames ? a.frames.toLocaleString() + ' frames' : ''].filter(Boolean).map(esc).join(' · ')}</div>
        ${timeline(a.duration, allMarkers)}
        ${(a.flags || []).map(x => `<div class="find ${x.sev === 'strong' ? 'bad' : x.sev}" style="margin:6px 0">${ic(LV[x.sev] || 'info')}<span>${esc(x.text)}</span></div>`).join('')}
        ${allMarkers.length ? `<h3>Moments</h3><div class="list markers">${allMarkers.sort((x, y) => x.t - y.t).slice(0, 80).map(x => `<div class="row static"><span class="mono small" style="width:64px">${tc(x.t)}</span><span class="dot ${x.user ? '' : x.sev === 'strong' ? 'v-edited' : 'v-check'}" style="${x.user ? 'background:var(--accent)' : ''}"></span><span class="grow small">${esc(x.text)}</span></div>`).join('')}</div>` : ''}` : ''}
      ${g?.mods?.length ? `<h3>Mods in the instance</h3><div class="btns">${g.mods.map(x => `<span class="chip">${esc(x)}</span>`).join('')}</div>` : ''}
      <h2>Open it</h2>
      <div class="grid2">
        <div class="field"><label>From</label><select class="in" data-m="from">${locs.map((l, i) => `<option value="${i}" ${+f.from === i ? 'selected' : ''} ${l.kind === 'device' ? 'disabled' : ''}>${l.kind === 'remote' ? esc(l.remote) + ' (streamed, no download copy)' : l.kind === 'device' ? esc(l.name) + ' (on the phone)' : 'This PC: ' + esc(l.path)}</option>`).join('')}</select></div>
        <div class="field"><label>To</label>${seg('dest', f.dest, [['temp', 'Temp folder'], ['pick', 'Pick a folder']])}${f.dest === 'pick' ? `<div class="hint mono">${esc(f.destDir || '')} <a class="link" data-act="pickDest">pick</a></div>` : `<div class="hint">${esc(S.settings.tempDir)}\\out</div>`}</div>
      </div>
      ${e.meta?.autoKey ? callout('good', 'key', 'An automatic recording backup', 'Bedrock fills in its password for you - just press Decrypt.') : decryptKeys(f, e.chain)}
      <div class="btns"><button class="btn primary" data-act="entryDecrypt" ${f.busy ? 'disabled' : ''}>${ic('unlock')}Decrypt</button><button class="btn" data-act="entryInfo" ${f.busy ? 'disabled' : ''}>${ic('eye')}Just read what's inside</button></div>
      ${f.job ? `${jb(f.job)}` : ''}
      ${f.result ? resultBox(f.result) : ''}
      <hr class="sep">
      <div class="btns"><button class="btn ghost" data-act="proof">${ic('copy')}Copy proof (hashes, game, timestamp)</button><button class="btn ghost" data-act="forget">${ic('x')}Forget (keep files)</button><button class="btn danger" data-act="delEntry">${ic('trash')}Delete everywhere</button></div>
    </div>`;
  },
  onInput(k) { if (k === 'from' || k === 'chainId') rerender(); },
};
function decryptKeys(f, chainInfo) {
  const needChain = chainInfo?.detached || chainInfo?.pepper || f.needChain;
  return `<div class="grid2">
    <div class="field"><label>Password</label><div class="pw"><input class="in" type="${f.showPw ? 'text' : 'password'}" data-m="password" value="${esc(f.password || '')}" autocomplete="off"><button class="ib sm eye" data-act="toggle" data-arg="showPw">${ic('eye')}</button></div></div>
    <div class="field"><label>Chain ${needChain ? '<span style="color:var(--warn)">(needed)</span>' : '<span class="faint">(read from the file)</span>'}</label><select class="in" data-m="chainId"><option value="">${needChain ? 'Pick the .chain…' : 'Automatic'}</option>${S.chains.map(c => `<option value="${c.id}" ${c.id === f.chainId ? 'selected' : ''}>${esc(c.name)}</option>`).join('')}</select></div>
  </div>
  <div class="field"><label>Keyfiles</label>${(f.keyfiles || []).map((k, i) => `<div class="row static">${ic('key')}<span class="grow t mono small">${esc(k)}</span><button class="ib sm" data-act="rmKeyfile" data-arg="${i}">${ic('x')}</button></div>`).join('')}<button class="btn sm" data-act="addKeyfile">${ic('plus')}Add keyfile</button></div>`;
}
function resultBox(r) {
  if (r.out) return callout('good', 'check', 'Decrypted', `<div class="mono small" style="word-break:break-all">${esc(r.out)}</div>
    <div class="btns" style="margin:8px 0 2px"><button class="btn sm" data-act="openPath" data-arg="${esc(r.out)}">${ic('ext')}Open</button><button class="btn sm" data-act="reveal" data-arg="${esc(r.out)}">${ic('folderopen')}Show in folder</button></div>
    <div class="small">${r.verified === true ? `${ic('shield')} The downloaded file matches its Rock ID exactly.` : r.verified === false ? `<span style="color:var(--bad)">The file's hash doesn't match the index - it's a different version.</span>` : `Rock ID ${hashEl(r.id)}`}${r.temp ? ' · in the temp folder (Settings → clear temp)' : ''}</div>`);
  const m = r.meta || {};
  return callout('accent', 'eye', 'Inside', `<div class="small">${esc(m.name)} · ${fmt(m.size)} · locked ${esc(full(m.created))}${m.game ? ' · ' + esc(m.game.title) + (m.game.version ? ' v' + esc(m.game.version) : '') : ''}</div>${m.description ? `<div class="small" style="white-space:pre-wrap;margin-top:4px">${esc(m.description)}</div>` : ''}<div class="small faint" style="margin-top:4px">${esc(chainText(r.chain))}</div>`);
}
async function runDecrypt(t, args, body) {
  const f = t.f; f.busy = true; f.result = null; rerender();
  try {
    const r = await job(body ? 'decrypt' : 'unlockInfo', args, m => { if (!f.job) { f.job = m.id; if (tab() === t) rerender(); } });
    f.result = r; f.needChain = false;
    if (body) notice('Decrypted ' + (r.meta?.name || ''), 'good');
  } catch (e) {
    if (String(e.message).startsWith('NEEDCHAIN:')) f.needChain = true;
    fail(e);
  } finally { f.busy = false; f.job = null; if (tab() === t) rerender(); }
}
Object.assign(ACT, {
  pickDest: async () => { const d = await call('pickFolder', { title: 'Decrypt into…' }); if (d) F().destDir = d; rerender(); },
  entryDecrypt: () => entryOpen(true),
  entryInfo: () => entryOpen(false),
  mkLink: async i => {
    const t = tab(); const e = S.index.find(x => x.id === t.arg); const l = e.locations[+i];
    if (l.type === 'drive' && !await confirmBox('Google Drive link', 'Anyone who opens a Drive link sees the owner\'s <b>name, profile picture and Gmail address</b>. The file itself stays encrypted. Make the link anyway?', 'Make link')) return;
    notice('Making a link on ' + l.remote + '…');
    l.link = await call('link', { id: e.id, remote: l.remote });
    rerender();
  },
  proof: async () => {
    const e = S.index.find(x => x.id === tab().arg); const m = e.meta || {};
    const p = { bedrock: 'proof/1', name: e.name, rockId: e.id, originalSha256: m.plainSha256, game: m.game ? { title: m.game.title, mode: m.game.mode, version: m.game.version } : undefined, locked: e.created, integrity: m.analysis ? { verdict: m.analysis.verdictText, flags: (m.analysis.flags || []).map(f => f.text) } : undefined, trustedTimestamp: m.tsa ? { time: m.tsa.time, authority: m.tsa.tsa, serial: m.tsa.serial } : undefined, description: m.description };
    await copy(JSON.stringify(p, null, 2), 'Proof copied - paste it anywhere');
  },
  forget: async () => { if (!await confirmBox('Forget this rock?', 'It leaves the index; the files in the clouds stay where they are (you can find them again with Look up).', 'Forget')) return; await call('entryForget', { id: tab().arg }); await refreshIndex(); closeTab(S.active); },
  delEntry: async () => {
    const e = S.index.find(x => x.id === tab().arg);
    if (!await confirmBox('Delete everywhere?', `Deletes all ${(e.locations || []).length} copies (clouds and this PC) and removes it from the index. This can't be undone.`, 'Delete', true)) return;
    const r = await job('entryDelete', { id: e.id });
    if (r.errors.length) fail(r.errors.join('; ')); else { notice('Deleted', 'good'); await refreshIndex(); closeTab(S.active); }
  },
});
function entryOpen(body) {
  const t = tab(); const f = t.f; const e = S.index.find(x => x.id === t.arg);
  const l = f.from != null ? e.locations[+f.from] : e.locations.find(x => x.kind !== 'device'); if (!l) throw new Error('No copy to open.');
  if (l.kind === 'device') throw new Error(`That copy is on ${l.name} - pick one on this PC or a cloud.`);
  const from = l.kind === 'remote' ? { remote: l.remote, path: l.path } : { path: l.path };
  if (body && f.dest === 'pick' && !f.destDir) throw new Error('Pick a folder (or use Temp).');
  return runDecrypt(t, { from, expect: e.id, password: f.password || '', keyfiles: f.keyfiles || [], chainId: f.chainId || null, dest: body && f.dest === 'pick' ? f.destDir : null }, body);
}

// ============================================================ NEW ROCK
VIEWS.new = {
  title: 'New rock',
  render(t) {
    const f = t.f; f.sources ??= [];
    return `<div class="page">
      <div class="crumbs">${ic('lock')}New rock</div>
      <h1 class="title">New rock</h1>
      <div class="drop" data-drop="sources">${ic('upload')}<b>Drop files or folders here</b><span class="small">or <a class="link" data-act="pickSrc" data-arg="files">pick files</a> · <a class="link" data-act="pickSrc" data-arg="folder">pick a folder</a></span></div>
      ${f.sources.length ? `<div class="list" style="margin-top:10px">${f.sources.map((s, i) => `<div class="row static">${ic('file')}<span class="grow t mono small">${esc(s)}</span><button class="ib sm" data-act="rmSrc" data-arg="${i}">${ic('x')}</button></div>`).join('')}</div>
        <div class="small muted" style="margin:4px 10px">${f.size != null ? `${fmt(f.size)} in ${f.files} file${f.files === 1 ? '' : 's'}` : 'Measuring…'}</div>
        <div class="field"><label>Name</label><input class="in" data-m="name" value="${esc(f.name || '')}"><div class="hint">Shown in Bedrock only. Cloud copies are named by time + hash, so the name never leaks.</div></div>
        ${lockForm(f, { size: f.size, prior: f.prior })}` : ''}
    </div>`;
  },
  onInput: lockInput,
  onDrop(paths) { F().sources.push(...paths); this.sourcesChanged(); },
  async sourcesChanged() {
    const t = tab(); const f = t.f;
    f.size = null; if (!f.name) f.name = f.sources.length === 1 ? f.sources[0].split('\\').pop() : `${f.sources.length} items`;
    rerender(); rateNow();
    if (!f.sources.length) return;
    const r = await call('sizeOf', { paths: f.sources }); f.size = r.size; f.files = r.files;
    const key = f.sources.map(s => s.toLowerCase()).join('|');
    f.prior = S.index.find(e => e.sourceKey === key && !e.replacedBy) || null;
    if (f.prior && f.replace === undefined) f.replace = !!S.settings.replaceOld;
    if (tab() === t) rerender();
  },
};
Object.assign(ACT, {
  pickSrc: async kind => {
    const p = kind === 'folder' ? [await call('pickFolder', { title: 'Folder to encrypt' })].filter(Boolean) : await call('pickFiles', { multi: true, title: 'Files to encrypt' });
    if (!p.length) return; F().sources.push(...p); VIEWS.new.sourcesChanged();
  },
  rmSrc: i => { F().sources.splice(+i, 1); F().name = ''; VIEWS.new.sourcesChanged(); },
  encrypt: () => {
    const t = tab(); const f = t.f;
    const args = lockArgs(f);
    runEncrypt(t, { ...args, sources: f.sources, name: f.name, collection: 'files', meta: { description: f.description || null, tags: splitTags(f.tags) } });
  },
});
const splitTags = s => (s || '').split(',').map(x => x.trim()).filter(Boolean);

// ============================================================ GAME RECORDING
const GAMES = ['Minecraft', 'Minecraft: Bedrock Edition', 'BedWars', 'Hypixel BedWars', 'Roblox', 'Fortnite', 'Valorant', 'Counter-Strike 2', 'Rocket League', 'Apex Legends', 'Geometry Dash'];
VIEWS.game = {
  title: 'Game recording',
  render(t) {
    const f = t.f; f.markers ??= []; f.notarize ??= S.settings.notarize !== false;
    if (!f.path) {
      if (!f.recent) { f.recent = []; call('recent').then(r => { f.recent = r; if (tab() === t) rerender(); }).catch(fail); }
      return `<div class="page"><div class="crumbs">${ic('game')}Game recording</div><h1 class="title">Game recording</h1>
        <p class="muted">Bedrock checks the recording for cuts and edits, notes which game and version it was, hashes the original, can get a trusted timestamp, then locks it into your clouds.</p>
        <div class="drop" data-drop="video">${ic('film')}<b>Drop a recording</b><span class="small">or <a class="link" data-act="pickVideo">pick one</a></span></div>
        <h2>Recent recordings</h2>
        ${f.recent.length ? `<div class="list">${f.recent.map(r => `<div class="row" data-act="useVideo" data-arg="${esc(r.path)}">${ic('film')}<div class="grow"><div class="t">${esc(r.name)}</div><div class="s">${esc(r.folder)}</div></div><span class="faint small">${fmt(r.size)}</span><span class="faint small" style="width:90px;text-align:right">${when(r.time)}</span></div>`).join('')}</div>` : `<p class="muted">Looking in your OBS recording folders…</p>`}
      </div>`;
    }
    const a = f.an?.analysis; const d = f.an?.detect;
    const markers = [...f.markers.map(m => ({ ...m, user: true })), ...(a?.markers || [])];
    return `<div class="page">
      <div class="crumbs">${ic('game')}Game recording</div>
      <h1 class="title">${esc(f.path.split('\\').pop())}</h1>
      <div class="small muted">${esc(f.path)} · <a class="link" data-act="changeVideo">change</a></div>
      ${f.ajob ? `${jb(f.ajob)}` : ''}
      ${a ? `
        ${callout(verdictKind(a.verdict), a.verdict === 'clean' ? 'shield' : 'alert', esc(a.verdictText), `<div class="small">${[a.duration ? tc(a.duration) : '', a.video, a.audio ? 'audio ' + a.audio : '', a.frames ? a.frames.toLocaleString() + ' frames' : '', a.keyframeEvery ? 'keyframe every ' + a.keyframeEvery + ' s' : ''].filter(Boolean).map(esc).join(' · ')}</div>`)}
        ${timeline(a.duration, markers)}
        <div style="margin:10px 0">${(a.flags || []).map(x => `<div class="find ${x.sev === 'strong' ? 'bad' : x.sev}" style="margin:6px 0">${ic(LV[x.sev] || 'info')}<span>${esc(x.text)}</span></div>`).join('')}</div>
        <div class="props">${prop('film', 'Original SHA-256', hashEl(f.an.sha256, 'Original hash copied'))}${prop('clock', 'Recorded', esc(full(a.started)) + ' → ' + esc(new Date(a.ended).toLocaleTimeString()))}</div>
        <h2>The game</h2>
        ${(d?.found || []).length ? `<div class="btns">${d.found.map((g, i) => `<button class="btn sm ${f.picked === i ? 'primary' : ''}" data-act="pickGame" data-arg="${i}">${ic('game')}${esc(g.game)}${g.version ? ' ' + esc(g.version) : ''}</button>`).join('')}</div><div class="small muted">${d.found.map(g => esc(g.source)).join(' · ')}</div>` : `<p class="small muted">Nothing was running that Bedrock recognises at that time - type it in.</p>`}
        <div class="grid3">
          <div class="field"><label>Game</label><input class="in" list="gamelist" data-m="game.title" value="${esc(f.game?.title || '')}" placeholder="Minecraft, BedWars…"><datalist id="gamelist">${GAMES.map(g => `<option value="${g}">`).join('')}</datalist></div>
          <div class="field"><label>Mode / category</label><input class="in" data-m="game.mode" value="${esc(f.game?.mode || '')}" placeholder="Any% RSG, Solos…"></div>
          <div class="field"><label>Version</label><input class="in" data-m="game.version" value="${esc(f.game?.version || '')}" placeholder="1.16.1"></div>
        </div>
        <h3>Moments</h3>
        <div class="list markers">${f.markers.map((m, i) => `<div class="row static"><span class="mono small" style="width:64px">${tc(m.t)}</span><span class="grow small">${esc(m.text)}</span><button class="ib sm" data-act="rmMarker" data-arg="${i}">${ic('x')}</button></div>`).join('')}</div>
        <div class="inrow"><input class="in sm mono" style="max-width:100px" data-m="mt" value="${esc(f.mt || '')}" placeholder="12:34"><input class="in sm" data-m="mtext" value="${esc(f.mtext || '')}" placeholder="what happened (nether enter, final kill…)"><button class="btn sm" data-act="addMarker">${ic('plus')}Add</button></div>
        ${lockForm(f, { size: f.an.size, game: true, go: 'encryptGame' })}` : ''}
    </div>`;
  },
  onInput(k) { lockInput(k); },
  onDrop(paths) { ACT.useVideo(paths[0]); },
};
Object.assign(ACT, {
  pickVideo: async () => { const p = await call('pickFiles', { multi: false, title: 'Recording', filter: 'Videos|*.mkv;*.mp4;*.mov;*.flv;*.ts;*.webm;*.avi|All files|*.*' }); if (p[0]) ACT.useVideo(p[0]); },
  changeVideo: () => { const f = F(); f.path = null; f.an = null; f.recent = null; rerender(); },
  useVideo: async p => {
    const t = tab(); const f = t.f; f.path = p; f.an = null; f.game = {}; f.markers = []; f.picked = null; rerender();
    try {
      f.an = await job('analyze', { path: p }, m => { if (!f.ajob) { f.ajob = m.id; if (tab() === t) rerender(); } });
      const g = f.an.detect?.found?.[0];
      if (g) { f.picked = 0; f.game = { title: g.game, version: g.version || '', platform: g.platform, placeId: g.placeId, loader: g.loader, mods: g.mods }; }
      rateNow();
    } catch (e) { fail(e); } finally { f.ajob = null; if (tab() === t) rerender(); }
  },
  pickGame: i => { const f = F(); const g = f.an.detect.found[+i]; f.picked = +i; f.game = { title: g.game, version: g.version || '', platform: g.platform, placeId: g.placeId, loader: g.loader, mods: g.mods, mode: f.game?.mode }; rerender(); },
  addMarker: () => { const f = F(); const t = parseTc(f.mt); if (t == null || !f.mtext) throw new Error('Time like 12:34 and a note.'); f.markers.push({ t, text: f.mtext }); f.markers.sort((a, b) => a.t - b.t); f.mt = f.mtext = ''; rerender(); },
  rmMarker: i => { F().markers.splice(+i, 1); rerender(); },
  encryptGame: () => {
    const t = tab(); const f = t.f;
    if (!f.game?.title) throw new Error('Which game is it?');
    const args = lockArgs(f);
    const a = f.an.analysis;
    if (f.game.placeId && f.an.detect.found[f.picked]?.game !== f.game.title) call('learnPlace', { placeId: f.game.placeId, game: f.game.title });
    runEncrypt(t, {
      ...args, sources: [f.path], name: f.path.split('\\').pop(), collection: 'games/' + f.game.title.replace(/[\\/]/g, '-'),
      meta: {
        description: f.description || null, tags: splitTags(f.tags), notarize: !!f.notarize, plainSha256: f.an.sha256,
        game: { title: f.game.title, mode: f.game.mode || null, version: f.game.version || null, platform: f.game.platform || null, placeId: f.game.placeId || null, loader: f.game.loader || null, mods: f.game.mods || null },
        markers: f.markers,
        analysis: { verdict: a.verdict, verdictText: a.verdictText, flags: a.flags, markers: a.markers, duration: a.duration, video: a.video, audio: a.audio, frames: a.frames, keyframeEvery: a.keyframeEvery, container: a.container, started: a.started, ended: a.ended },
      },
    });
  },
});

// ============================================================ OPEN (decrypt)
VIEWS.open = {
  title: 'Open a .rock',
  render(t) {
    const f = t.f; f.dest ??= 'temp'; f.keyfiles ??= [];
    const src = f.from ? `${f.from.remote}: ${f.from.path}` : f.path;
    const p = f.peek;
    return `<div class="page">
      <div class="crumbs">${ic('unlock')}Open a .rock</div>
      <h1 class="title">Open a .rock</h1>
      ${!src ? `<div class="drop" data-drop="rock">${ic('rock')}<b>Drop a .rock file</b><span class="small">or <a class="link" data-act="pickRock">pick one</a> · in a cloud? <a class="link" data-act="go" data-arg="lookup">look it up</a></span></div>` : `
      <div class="row static">${ic(f.from ? 'cloud' : 'file')}<div class="grow"><div class="t mono small">${esc(src)}</div>${p ? `<div class="s">${fmt(p.size)} · ${p.detached ? 'detached chain - needs its .chain' : `${(p.public.kdf || []).map(kdfText).join(' → ')}`}${p.public?.needChain ? ' · needs its .chain' : ''}${p.public?.needKeyfiles ? ` · ${p.public.needKeyfiles} keyfile(s)` : ''}</div>` : ''}</div><button class="btn sm ghost" data-act="clearRock">${ic('x')}Other file</button></div>
      ${p?.known ? callout('accent', 'hash', 'Already in your index', `<a class="link" data-act="entry" data-arg="${p.known}">Open its page</a>`) : ''}
      ${decryptKeys(f, { detached: p?.detached, pepper: p?.public?.needChain })}
      <div class="field"><label>To</label>${seg('dest', f.dest, [['temp', 'Temp folder'], ['pick', 'Pick a folder']])}${f.dest === 'pick' ? `<div class="hint mono">${esc(f.destDir || '')} <a class="link" data-act="pickDest">pick</a></div>` : ''}</div>
      <div class="btns"><button class="btn primary big" data-act="openDecrypt" ${f.busy ? 'disabled' : ''}>${ic('unlock')}Decrypt</button><button class="btn" data-act="openInfo" ${f.busy ? 'disabled' : ''}>${ic('eye')}Just read what's inside</button></div>
      ${f.job ? `${jb(f.job)}` : ''}
      ${f.result ? resultBox(f.result) : ''}`}
    </div>`;
  },
  onDrop(paths) { const f = F(); f.path = paths[0]; f.from = null; this.peek(); },
  onInput(k) { if (k === 'chainId') rerender(); },
  async peek() { const t = tab(); const f = t.f; f.peek = null; f.result = null; rerender(); if (f.path) { try { f.peek = await call('peek', { path: f.path }); } catch (e) { fail(e); f.path = null; } } if (tab() === t) rerender(); },
};
Object.assign(ACT, {
  pickRock: async () => { const p = await call('pickFiles', { multi: false, title: 'A .rock file', filter: 'Bedrock files|*.rock|All files|*.*' }); if (p[0]) { F().path = p[0]; F().from = null; VIEWS.open.peek(); } },
  clearRock: () => { const f = F(); f.path = null; f.from = null; f.peek = null; f.result = null; rerender(); },
  openDecrypt: () => openRun(true), openInfo: () => openRun(false),
});
function openRun(body) {
  const t = tab(); const f = t.f;
  if (body && f.dest === 'pick' && !f.destDir) throw new Error('Pick a folder (or use Temp).');
  return runDecrypt(t, { from: f.from || { path: f.path }, password: f.password || '', keyfiles: f.keyfiles, chainId: f.chainId || null, dest: body && f.dest === 'pick' ? f.destDir : null }, body);
}

// ============================================================ LOOKUP
VIEWS.lookup = {
  title: 'Look up',
  render(t) {
    const f = t.f; f.clouds ??= true; const r = f.res;
    return `<div class="page">
      <div class="crumbs">${ic('hash')}Look up</div>
      <h1 class="title">Look up</h1>
      <p class="muted">Paste a Rock ID or an original SHA-256 (the first 8+ characters are enough), or type a name or game. With clouds on, Bedrock also searches the file names in every cloud - that's how you find rocks on a new PC.</p>
      <div class="inrow"><input class="in mono" id="lq" data-m="q" value="${esc(f.q || '')}" placeholder="9f3a1c… or Minecraft" style="height:40px;font-size:14px" spellcheck="false"><button class="btn primary" style="height:40px" data-act="lookupGo">${ic('search')}Search</button></div>
      ${sw('clouds', f.clouds, 'Also search the clouds', 'Lists Bedrock/ on each cloud (slower)')}
      ${f.busy ? `<div class="jobbox"><div class="jt"><span>Searching…</span></div><div class="bar ind"><div></div></div></div>` : ''}
      ${r ? `<h2>In your index <span class="faint small">${r.local.length}</span></h2>${r.local.length ? `<div class="list">${r.local.map(entryRow).join('')}</div>` : '<p class="muted">Nothing.</p>'}
        ${f.clouds ? `<h2>In the clouds <span class="faint small">${r.cloud.length}</span></h2>${r.cloud.length ? `<div class="list">${r.cloud.map((c, i) => `<div class="row" data-act="openCloud" data-arg="${i}">${ic('cloud')}<div class="grow"><div class="t mono small">${esc(c.path)}</div><div class="s">${esc(c.remote)} · ${fmt(c.size)} · ${when(c.time)}</div></div><span class="btn sm">${ic('unlock')}Open</span></div>`).join('')}</div>` : '<p class="muted">Nothing (cloud search needs 6+ hex characters of a Rock ID).</p>'}` : ''}` : ''}
    </div>`;
  },
  after() { const q = $('#lq'); q?.focus(); q?.addEventListener('keydown', e => { if (e.key === 'Enter') ACT.lookupGo(); }); },
};
Object.assign(ACT, {
  lookupGo: async () => { const t = tab(); const f = t.f; f.busy = true; rerender(); try { f.res = await call('lookup', { q: f.q || '', clouds: f.clouds }); } catch (e) { fail(e); } f.busy = false; if (tab() === t) rerender(); },
  openCloud: i => { const c = F().res.cloud[+i]; go('open', null, { fresh: true, f: { from: { remote: c.remote, path: c.path } } }); },
});

// ============================================================ CHAINS
VIEWS.chains = {
  title: 'Chains',
  render(t) {
    const f = t.f;
    if (!f.scores) { f.scores = {}; for (const c of S.chains) call('rate', { chain: stripChain(c), password: null, keyfiles: 0, apart: true }).then(r => { f.scores[c.id] = r; if (tab() === t) rerender(); }).catch(() => { }); }
    return `<div class="page">
      <div class="crumbs">${ic('link')}Chains</div>
      <h1 class="title">Chains</h1>
      <p class="muted">A chain is your recipe: how the password is stretched, which ciphers run in which order, how every chunk is sealed. You build it from published, tested standards (Russian GOST by default) - the arrangement and every setting is yours. What keeps the data safe is the key, never the secrecy of the recipe.</p>
      <div class="btns"><button class="btn primary" data-act="newChain">${ic('plus')}New chain</button><button class="btn" data-act="fastChain" title="AES-256 + HMAC-SHA-512: the standard banks use, hardware accelerated - several times faster than GOST">${ic('plus')}New fast chain (AES-256)</button><button class="btn" data-act="importChain">${ic('download')}Import .chain</button></div>
      <div class="list">${S.chains.map(c => { const r = f.scores[c.id]; return `<div class="row" data-act="chain" data-arg="${c.id}">${ic('link')}<div class="grow"><div class="t">${esc(c.name)}${c.id === S.settings.defaultChain ? ' <span class="chip accent">default</span>' : ''}</div><div class="s">${esc(chainText(c))} · ${esc(S.macs[c.mac] || c.mac)}${c.detached ? ' · detached' : ''}${c.hasPepper ? ' · holds a secret' : ''}</div></div>${r ? `<span class="chip" style="color:${scoreColor(r.score)}">${esc(r.label)} ${r.score}</span>` : ''}</div>`; }).join('')}</div>
    </div>`;
  }
};
Object.assign(ACT, {
  chain: id => go('chain', id),
  newChain: async () => {
    const c = { name: 'My chain', notes: '', kdf: [{ algo: 'argon2id', memoryMiB: 256, iterations: 3, parallelism: 4, logN: 17, r: 8 }], layers: ['kuznyechik'], mac: 'hmac-streebog512', chunkKiB: 1024, saltBytes: 32, padding: 'padme', detached: false, needPassword: true, needKeyfiles: 0, format: 'bedrock-chain/1', id: Math.random().toString(16).slice(2, 18) };
    S.chains = await call('chainSave', { chain: c, pepper: 'none' });
    go('chain', c.id);
  },
  // AES-256 (AES-NI) + HMAC-SHA-512: the world standard, ~7x faster here than Kuznyechik + HMAC-Streebog
  fastChain: async () => {
    const c = { name: 'Fast (AES-256)', notes: 'AES-256 with HMAC-SHA-512 - the standard banks use, hardware accelerated.', kdf: [{ algo: 'argon2id', memoryMiB: 256, iterations: 3, parallelism: 4, logN: 17, r: 8 }], layers: ['aes256'], mac: 'hmac-sha512', chunkKiB: 1024, saltBytes: 32, padding: 'padme', detached: false, needPassword: true, needKeyfiles: 0, format: 'bedrock-chain/1', id: Math.random().toString(16).slice(2, 18) };
    S.chains = await call('chainSave', { chain: c, pepper: 'none' });
    if (tab().view === 'chains') { notice('Fast chain added - pick it when you encrypt, or for backups in Settings → Recording', 'good'); rerender(); }
    return c.id;
  },
  importChain: async () => { const p = await call('pickFiles', { multi: false, title: 'A .chain file', filter: 'Bedrock chains|*.chain|All files|*.*' }); if (p[0]) openPath(p[0]); },
});

// ============================================================ CHAIN EDITOR
const GRIP = '<svg class="i" viewBox="0 0 24 24"><circle cx="9" cy="6" r="1.4" fill="currentColor" stroke="none"/><circle cx="15" cy="6" r="1.4" fill="currentColor" stroke="none"/><circle cx="9" cy="12" r="1.4" fill="currentColor" stroke="none"/><circle cx="15" cy="12" r="1.4" fill="currentColor" stroke="none"/><circle cx="9" cy="18" r="1.4" fill="currentColor" stroke="none"/><circle cx="15" cy="18" r="1.4" fill="currentColor" stroke="none"/></svg>';
// drag a step by its grip onto another step of the same list
let stepDrag = null;
document.addEventListener('dragstart', e => { const g = e.target.closest?.('.grip'); if (!g) return; const st = g.closest('.step'); stepDrag = { list: st.dataset.list, i: +st.dataset.i }; e.dataTransfer.effectAllowed = 'move'; e.dataTransfer.setData('text/x-bedrock-step', '1'); e.dataTransfer.setDragImage(st, 20, 20); st.classList.add('dragging'); });
document.addEventListener('dragover', e => { if (!stepDrag) return; const st = e.target.closest('.step[data-list]'); $$('.step.drop-to').forEach(x => x !== st && x.classList.remove('drop-to')); if (st && st.dataset.list === stepDrag.list) { e.preventDefault(); st.classList.add('drop-to'); } }, true);
document.addEventListener('dragend', () => { stepDrag = null; $$('.step.dragging,.step.drop-to').forEach(x => x.classList.remove('dragging', 'drop-to')); });
document.addEventListener('drop', e => {
  if (!stepDrag) return; const st = e.target.closest('.step[data-list]'); e.preventDefault(); e.stopImmediatePropagation();
  if (!st || st.dataset.list !== stepDrag.list) return;
  const a = F().c[stepDrag.list]; const from = stepDrag.i, to = +st.dataset.i;
  if (from !== to) { const [x] = a.splice(from, 1); a.splice(to, 0, x); F().dirty = true; rateChain(); rerender(); }
  stepDrag = null;
}, true);
const KDFS = [['argon2id', 'Argon2id (memory-hard, recommended)'], ['scrypt', 'scrypt (memory-hard)'], ['pbkdf2-streebog512', 'PBKDF2-Streebog-512 (GOST R 50.1.111)'], ['pbkdf2-sha512', 'PBKDF2-SHA-512']];
VIEWS.chain = {
  title: t => S.chains.find(c => c.id === t.arg)?.name || 'Chain',
  render(t) {
    const f = t.f;
    const src = S.chains.find(c => c.id === t.arg);
    if (!src) return `<div class="page"><h1 class="title">Chain not found</h1></div>`;
    if (!f.c) { f.c = JSON.parse(JSON.stringify(src)); f.pepper = src.hasPepper ? 'keep' : 'none'; setTimeout(rateChain); }
    const c = f.c; const r = f.rate;
    const num = (path, min, max, step = 1) => `<input class="in sm" type="number" min="${min}" max="${max}" step="${step}" data-m="${path}" value="${esc(getPath(f, path))}">`;
    const kdf = c.kdf.map((k, i) => `
      <div class="step" data-list="kdf" data-i="${i}"><div class="sh"><span class="grip" draggable="true" title="Drag to reorder">${GRIP}</span><span class="n">${i + 1}</span><b>Stretch the key</b><span class="faint">${i === 0 ? 'password + keyfiles in' : 'output of step ' + i + ' in'}</span>
        <button class="ib sm" data-act="mv" data-arg="kdf:${i}:-1" title="Up">${ic('up')}</button><button class="ib sm" data-act="mv" data-arg="kdf:${i}:1" title="Down">${ic('down')}</button><button class="ib sm" data-act="rmStep" data-arg="kdf:${i}" title="Remove">${ic('x')}</button></div>
        <select class="in sm" data-m="c.kdf.${i}.algo">${KDFS.map(([v, l]) => `<option value="${v}" ${k.algo === v ? 'selected' : ''}>${l}</option>`).join('')}</select>
        <div class="grid3" style="margin-top:8px">${k.algo === 'argon2id' ? `<div><span class="lbl small">Memory MiB</span>${num(`c.kdf.${i}.memoryMiB`, 8, 4096, 8)}</div><div><span class="lbl small">Passes</span>${num(`c.kdf.${i}.iterations`, 1, 64)}</div><div><span class="lbl small">Lanes</span>${num(`c.kdf.${i}.parallelism`, 1, 16)}</div>`
          : k.algo === 'scrypt' ? `<div><span class="lbl small">N = 2^</span>${num(`c.kdf.${i}.logN`, 10, 22)}</div><div><span class="lbl small">r</span>${num(`c.kdf.${i}.r`, 1, 32)}</div><div class="small muted" style="align-self:end">${((128 * k.r * 2 ** k.logN) / 1048576).toFixed(0)} MiB</div>`
          : `<div style="grid-column:span 2"><span class="lbl small">Iterations</span>${num(`c.kdf.${i}.iterations`, 1000, 50000000, 1000)}</div>`}</div>
      </div><div class="link-v"></div>`).join('');
    const layers = c.layers.map((l, i) => { const ci = S.ciphers.find(x => x.id === l); return `
      <div class="step" data-list="layers" data-i="${i}"><div class="sh"><span class="grip" draggable="true" title="Drag to reorder">${GRIP}</span><span class="n">${c.kdf.length + i + 1}</span><b>Encrypt</b><span class="faint">layer ${i + 1}, own key</span>
        <button class="ib sm" data-act="mv" data-arg="layers:${i}:-1">${ic('up')}</button><button class="ib sm" data-act="mv" data-arg="layers:${i}:1">${ic('down')}</button><button class="ib sm" data-act="rmStep" data-arg="layers:${i}">${ic('x')}</button></div>
        <select class="in sm" data-m="c.layers.${i}">${S.ciphers.map(x => `<option value="${x.id}" ${x.id === l ? 'selected' : ''}>${esc(x.name)} — ${esc(x.origin)}</option>`).join('')}</select>
        <div class="origin" style="margin-top:6px">${esc(ci?.note || '')}${S.bench?.cipher?.[l] ? ` · ~${S.bench.cipher[l]} MB/s per core here` : ''}</div>
      </div><div class="link-v"></div>`; }).join('');
    return `<div class="page wide">
      <div class="crumbs">${ic('link')}<a class="link" data-act="go" data-arg="chains">Chains</a> /</div>
      <input class="in" data-m="c.name" value="${esc(c.name)}" style="font-size:26px;font-weight:700;height:46px;background:none;padding:0;margin-bottom:12px">
      <div class="chain-wrap"><div>
        <div class="flow">
          <div class="step kind-key"><div class="sh"><b>What unlocks it</b></div>
            ${sw('c.needPassword', c.needPassword, 'Password')}
            <div class="inrow" style="margin:4px 0 8px"><span class="small" style="flex:1">Keyfiles required</span>${seg('c.needKeyfiles', c.needKeyfiles, [[0, 'None'], [1, '1'], [2, '2'], [3, '3']])}</div>
            <div class="inrow" style="margin:4px 0"><span class="small" style="flex:1">Chain secret (pepper)</span>${seg('pepper', f.pepper, [['none', 'None'], ...(src.hasPepper ? [['keep', 'Keep']] : []), ['new', src.hasPepper ? 'Replace' : 'Add']])}</div>
            <div class="origin">${f.pepper === 'none' ? 'The .chain file is just a recipe.' : 'The .chain file carries a random 256-bit secret: your rocks need the password AND this .chain. Keep a backup of the .chain - lose it and the rocks are gone.'}</div>
            ${sw('c.detached', c.detached, 'Detached', 'The .rock shows nothing about how it was made; you pick the .chain when opening.')}
          </div><div class="link-v"></div>
          ${kdf}<button class="btn sm ghost addstep" data-act="addKdf">${ic('plus')}Stretch step</button><div class="link-v"></div>
          ${layers}<button class="btn sm ghost addstep" data-act="addLayer">${ic('plus')}Cipher layer</button><div class="link-v"></div>
          <div class="step kind-mac"><div class="sh"><b>Seal every chunk</b><span class="faint">detects any change, cut or swap</span></div>
            <select class="in sm" data-m="c.mac">${Object.entries(S.macs).map(([k, v]) => `<option value="${k}" ${k === c.mac ? 'selected' : ''}>${esc(v)}</option>`).join('')}</select>
            ${S.bench?.mac?.[c.mac] ? `<div class="origin" style="margin-top:6px">~${S.bench.mac[c.mac]} MB/s per core here</div>` : ''}</div><div class="link-v"></div>
          <div class="step kind-out"><div class="sh"><b>The .rock file</b></div>
            <div class="inrow" style="margin:4px 0"><span class="small" style="flex:1">Chunk size</span>${seg('c.chunkKiB', c.chunkKiB, [[256, '256 KiB'], [1024, '1 MiB'], [4096, '4 MiB']])}</div>
            <div class="inrow" style="margin:4px 0"><span class="small" style="flex:1">Salt</span>${seg('c.saltBytes', c.saltBytes, [[16, '128 bit'], [32, '256 bit'], [64, '512 bit']])}</div>
            <div class="inrow" style="margin:4px 0"><span class="small" style="flex:1">Hide the exact size</span>${seg('c.padding', c.padding, [['none', 'Off'], ['padme', 'Padmé']])}</div>
          </div>
        </div>
        <div class="field"><label>Notes</label><textarea class="in" data-m="c.notes">${esc(c.notes || '')}</textarea></div>
        <div class="btns"><button class="btn primary" data-act="saveChain">${ic('check')}Save</button><button class="btn" data-act="exportChain">${ic('upload')}Export .chain</button><button class="btn" data-act="defaultChain">${ic('check')}Make default</button><button class="btn ghost" data-act="dupChain">${ic('copy')}Duplicate</button><button class="btn danger" data-act="delChain">${ic('trash')}Delete</button></div>
        ${f.dirty ? '<div class="small" style="color:var(--warn)">Unsaved changes</div>' : ''}
      </div>
      <div class="rate-panel">${r ? `
        <div class="ring"><svg viewBox="0 0 36 36"><circle cx="18" cy="18" r="15.9" fill="none" stroke="var(--page-3)" stroke-width="3"/><circle cx="18" cy="18" r="15.9" fill="none" stroke="${scoreColor(r.score)}" stroke-width="3" stroke-linecap="round" stroke-dasharray="${r.score} 100"/></svg>
          <div class="rv"><div><b>${r.score}</b><span style="color:${scoreColor(r.score)}">${esc(r.label)}</span></div></div></div>
        <div class="small" style="text-align:center;margin-bottom:10px">Guessing it: <b>${esc(r.crack)}</b><br><span class="faint">${esc(r.attacker)}</span></div>
        <div class="kv"><span>Speed here</span><b>~${r.speedMBs ?? '?'} MB/s</b></div><div class="kv"><span>Unlock time</span><b>~${r.unlockSec ?? '?'} s</b></div><div class="kv"><span>Key strength</span><b>${r.bits} bits</b></div>
        <div class="finds">${(r.findings || []).map(x => `<div class="find ${x.level}">${ic(LV[x.level] || 'info')}<span>${esc(x.text)}</span></div>`).join('')}</div>` : '<div class="muted small">Rating…</div>'}</div>
      </div></div>`;
  },
  onInput(k, el) {
    const f = F();
    if (/^c\.kdf\.\d+\.(memoryMiB|iterations|parallelism|logN|r)$/.test(k) || /^c\.(needKeyfiles|chunkKiB|saltBytes)$/.test(k)) setPath(f, k, Number(getPath(f, k)));
    f.dirty = true; rateChain();
    if (el?.tagName === 'SELECT') rerender();
  },
  onChange() { rerender(); },
};
const rateChain = debounce(async () => {
  const t = tab(); const f = t.f; if (t.view !== 'chain' || !f.c) return;
  try { f.rate = await call('rate', { chain: stripChain(f.c), pepper: f.pepper === 'keep' ? undefined : f.pepper, password: null, keyfiles: f.c.needKeyfiles, apart: true }); }
  catch (e) { f.rate = { score: 0, label: 'Invalid', crack: '-', attacker: '', bits: 0, findings: [{ level: 'bad', text: e.message }] }; }
  if (tab() === t) rerender();
}, 200);
Object.assign(ACT, {
  mv: arg => { const [list, i, d] = arg.split(':'); const a = F().c[list]; const j = +i + +d; if (j < 0 || j >= a.length) return; [a[i], a[j]] = [a[j], a[i]]; F().dirty = true; rateChain(); rerender(); },
  rmStep: arg => { const [list, i] = arg.split(':'); const a = F().c[list]; if (a.length <= 1) throw new Error('A chain needs at least one of these.'); a.splice(+i, 1); F().dirty = true; rateChain(); rerender(); },
  addKdf: () => { F().c.kdf.push({ algo: 'pbkdf2-streebog512', memoryMiB: 256, iterations: 200000, parallelism: 4, logN: 17, r: 8 }); F().dirty = true; rateChain(); rerender(); },
  addLayer: () => { const used = F().c.layers; F().c.layers.push(['serpent', 'aes256', 'chacha20', 'magma', 'twofish', 'camellia', 'kuznyechik'].find(x => !used.includes(x)) || 'aes256'); F().dirty = true; rateChain(); rerender(); },
  saveChain: async () => {
    const t = tab(); const f = t.f;
    if (f.pepper === 'new' && !await confirmBox('This chain will hold a secret', 'Every rock made with it will need <b>this exact .chain file</b> as well as the password. Export a backup right after saving (USB stick, phone, a second cloud). Without it those rocks can never be opened.', 'Save')) return;
    S.chains = await call('chainSave', { chain: stripChain(f.c), pepper: f.pepper });
    const saved = S.chains.find(c => c.id === f.c.id); f.c = JSON.parse(JSON.stringify(saved)); f.pepper = saved.hasPepper ? 'keep' : 'none'; f.dirty = false;
    notice('Chain saved', 'good'); renderTabs(); rerender();
    if (saved.hasPepper && f.wasNew !== false) { f.wasNew = false; ACT.exportChain(); }
  },
  exportChain: async () => {
    const c = F().c; if (F().dirty) await ACT.saveChain();
    const p = await call('pickSave', { name: c.name.replace(/[\\/:*?"<>|]/g, '_') + '.chain', filter: 'Bedrock chain|*.chain' });
    if (!p) return; await call('chainExport', { id: c.id, path: p }); notice('Exported ' + p.split('\\').pop() + (c.hasPepper ? ' - it holds a secret, keep it private' : ''), 'good');
  },
  defaultChain: async () => { S.settings.defaultChain = F().c.id; await call('settingsSave', { settings: { defaultChain: F().c.id } }); notice('Default chain set', 'good'); },
  dupChain: async () => { const c = { ...stripChain(F().c), id: Math.random().toString(16).slice(2, 18), name: F().c.name + ' copy' }; S.chains = await call('chainSave', { chain: c, pepper: 'none' }); go('chain', c.id); },
  delChain: async () => {
    const c = F().c; const used = S.index.filter(e => e.chain?.id === c.id).length;
    if (!await confirmBox('Delete this chain?', used ? `${used} rock(s) were made with it.${c.hasPepper || c.detached ? ' <b>They can\'t be opened without this chain</b> - export it first.' : ' They can still be opened (their recipe is in the file).'}` : 'No rocks use it.', 'Delete', true)) return;
    S.chains = await call('chainDelete', { id: c.id }); closeTab(S.active);
  },
});

// ============================================================ KEYS & RANDOMNESS
VIEWS.keys = {
  title: 'Keys & randomness',
  render(t) {
    const f = t.f; f.kb ??= 64; f.pk ??= 'words'; f.pn ??= f.pk === 'words' ? 6 : 24;
    return `<div class="page">
      <div class="crumbs">${ic('key')}Keys & randomness</div>
      <h1 class="title">Keys & randomness</h1>
      <p class="muted">Every salt, nonce, keyfile and generated password comes from Windows' cryptographic generator <i>mixed with</i> this pool through Streebog, like VeraCrypt's mouse screen. Mouse noise adds to the randomness; it's never the only source, so nothing gets weaker if you skip it.</p>
      <h2>Move your mouse here</h2>
      <div class="pad" id="pad"><canvas id="padc"></canvas><div class="pl" id="padl">${S.entropy} events in the pool</div></div>
      <h2>New keyfile</h2>
      <p class="muted small">A keyfile is a second key: rocks need the password AND the keyfile. Keep it off the cloud the rocks live in (USB stick, phone). Any file can be a keyfile; one made here is pure randomness.</p>
      <div class="btns">${seg('kb', f.kb, [[64, '512 bit'], [256, '2 KiB'], [1024, '8 KiB']])}<button class="btn primary" data-act="newKeyfile">${ic('key')}Save a new keyfile…</button></div>
      <h2>Passwords & passphrases</h2>
      <div class="btns">${seg('pk', f.pk, [['words', 'Passphrase'], ['chars', 'Characters']])}<input class="in sm" type="number" style="width:80px" data-m="pn" value="${f.pn}"><span class="small muted">${f.pk === 'words' ? 'words' : 'characters'}</span><button class="btn" data-act="makePass">${ic('dice')}Generate</button></div>
      ${f.pass ? `<div class="card mono" style="font-size:15px;word-break:break-all;display:flex;gap:10px;align-items:center"><span style="flex:1">${esc(f.pass.text)}</span><button class="btn sm" data-act="copy" data-copy="${esc(f.pass.text)}" data-what="Copied - paste it into your password manager">${ic('copy')}Copy</button></div><div class="small muted" style="margin-top:6px">${f.pass.bits} bits of randomness${f.pk === 'words' ? ' · EFF long word list' : ''}</div>` : ''}
    </div>`;
  },
  after() {
    const pad = $('#pad'), cv = $('#padc'); if (!pad) return;
    const ctx = cv.getContext('2d'); const dpr = devicePixelRatio || 1;
    const size = () => { cv.width = pad.clientWidth * dpr; cv.height = pad.clientHeight * dpr; };
    size();
    let buf = []; let pts = [];
    const accent = getComputedStyle(document.documentElement).getPropertyValue('--accent').trim() || '#8a5cf5';
    pad.addEventListener('mousemove', e => {
      const r = pad.getBoundingClientRect(); const x = e.clientX - r.left, y = e.clientY - r.top;
      buf.push(x, y, performance.now(), e.movementX, e.movementY);
      pts.push({ x, y, a: 1 }); if (pts.length > 80) pts.shift();
      if (buf.length >= 160) {
        const bytes = new Uint8Array(new Float64Array(buf).buffer); buf = [];
        let s = ''; for (const b of bytes) s += String.fromCharCode(b);
        call('entropyAdd', { data: btoa(s) }).then(n => { S.entropy = n; const l = $('#padl'); if (l) l.textContent = `${n} events in the pool`; renderStatus(); });
      }
    });
    const draw = () => {
      if (!document.body.contains(cv)) return;
      ctx.clearRect(0, 0, cv.width, cv.height);
      for (const p of pts) { p.a *= .965; ctx.fillStyle = accent; ctx.globalAlpha = p.a * .8; ctx.beginPath(); ctx.arc(p.x * dpr, p.y * dpr, 3 * dpr * p.a + dpr, 0, 7); ctx.fill(); }
      requestAnimationFrame(draw);
    };
    draw();
  },
  onInput(k) { if (k === 'pk') { F().pn = F().pk === 'words' ? 6 : 24; } },
};
Object.assign(ACT, {
  newKeyfile: async () => {
    const p = await call('pickSave', { name: 'bedrock.key', filter: 'Keyfile|*.key|All files|*.*', title: 'Save the keyfile (somewhere other than your clouds)' });
    if (!p) return;
    const r = await call('keyfileNew', { path: p, bytes: +F().kb });
    notice(r.synced ? 'Saved - but that folder syncs to a cloud. Keep keyfiles offline.' : 'Keyfile saved', r.synced ? 'bad' : 'good');
  },
  makePass: async () => { const f = F(); f.pass = await call('passGen', { kind: f.pk, n: +f.pn }); rerender(); },
});

// ============================================================ CLOUDS
VIEWS.clouds = {
  title: 'Clouds & drives',
  render(t) {
    const f = t.f; f.fields ??= {}; f.bk ??= { remotes: {} };
    if (!f.loaded) { f.loaded = true; loadAbout(t); }
    const kind = S.kinds.find(k => k.type === f.kind);
    return `<div class="page">
      <div class="crumbs">${ic('cloud')}Clouds & drives</div>
      <h1 class="title">Clouds & drives</h1>
      <p class="muted">One encryption pass can go to all of these at once. Each cloud only ever sees .rock files named by time + hash, inside a <span class="mono">Bedrock/</span> folder.</p>
      ${!S.tools.rclone ? callout('warn', 'cloud', 'rclone is needed for clouds', `<button class="btn sm" data-act="install" data-arg="rclone">Install rclone</button>`) : ''}
      <h2>Connected</h2>
      ${S.remotes.length ? `<div class="list">${S.remotes.map(r => { const a = f.about?.[r.name]; return `<div class="row static">${ic(r.type === 'alias' ? 'drive' : 'cloud')}<div class="grow"><div class="t">${esc(r.name)} <span class="faint small">${esc(r.label)}</span></div><div class="s">${a ? (a.error ? esc(a.error) : `${a.used != null ? fmt(a.used) + ' used' : ''}${a.free != null ? ' · ' + fmt(a.free) + ' free' : ''}${a.total != null ? ' of ' + fmt(a.total) : ''}`) : '…'}${r.path ? ' · ' + esc(r.path) : ''}</div></div>${r.type === 'alias' ? '' : levelChip(r.share === 'na' ? 'caution' : r.share)}${chk('defTarget', r.name, (S.settings.defaultTargets || []).includes(r.name), '<span class="small">default</span>')}${r.type === 'alias' ? '' : `<button class="btn sm ${f.keys?.some(k => k.remote === r.name) ? '' : 'ghost'}" data-act="cloudKey" data-arg="${esc(r.name)}" title="Recovery key">${ic('key')}${f.keys?.some(k => k.remote === r.name) ? 'Key saved' : 'Recovery key'}</button>`}<button class="ib sm" data-act="rmRemote" data-arg="${esc(r.name)}" title="Disconnect">${ic('x')}</button></div>`; }).join('')}</div>` : '<p class="muted">None yet.</p>'}
      <h2>Add one</h2>
      <div class="cards">${S.kinds.map(k => `<div class="act-card" data-act="kind" data-arg="${k.type}" style="${f.kind === k.type ? 'background:var(--accent-soft)' : ''}"><b>${esc(k.name)}</b><span>${esc(k.note)}</span></div>`).join('')}</div>
      ${kind ? `<div class="card">
        <div class="field"><label>Name in Bedrock</label><input class="in" data-m="rname" value="${esc(f.rname || '')}" placeholder="${esc(kind.type)}"></div>
        ${kind.fields.some(x => x.optional) ? `<details class="adv" ${kind.fields.some(x => x.optional && f.fields[x.key]) ? 'open' : ''}><summary class="small muted">Use your own Google app (only if sign-in says "rate limit")</summary>
          <p class="small muted">rclone's shared Google app sometimes hits Google's sign-up limit (Error 403: rate_limit_exceeded) - that's Google, not your VPN. Waiting usually fixes it. Or make your own free one: Google Cloud console → new project → enable the Google Drive API → OAuth consent screen (External, add yourself as a test user) → Credentials → OAuth client ID → Desktop app, and paste its ID and secret here.</p>
          ${kind.fields.filter(x => x.optional).map(x => `<div class="field"><label>${esc(x.label)}</label><input class="in" type="${x.secret ? 'password' : 'text'}" data-m="fields.${x.key}" value="${esc(f.fields[x.key] || '')}" autocomplete="off"></div>`).join('')}</details>` : ''}
        ${kind.fields.filter(x => !x.optional).map(x => `<div class="field"><label>${esc(x.label)}</label><div class="inrow"><input class="in" type="${x.secret ? 'password' : 'text'}" data-m="fields.${x.key}" value="${esc(f.fields[x.key] || '')}" autocomplete="off">${x.key === 'remote' ? `<button class="btn" data-act="pickAlias">${ic('folderopen')}Pick</button>` : ''}</div></div>`).join('')}
        ${kind.auth === 'oauth' ? callout('info', 'ext', 'Signs in through your browser', kind.type === 'drive' ? 'Google\'s own sign-in page opens. Bedrock asks only for access to files it creates (drive.file), not your whole Drive.' : 'The provider\'s own sign-in page opens; Bedrock never sees your password.') : ''}
        <div class="btns"><button class="btn primary" data-act="addRemote" ${f.adding ? 'disabled' : ''}>${ic('plus')}Connect</button></div>
        ${f.ajob ? `${jb(f.ajob)}` : ''}</div>` : ''}
      <h2 id="backup">Index backup</h2>
      <p class="muted">The index - names, hashes, games, descriptions and where every rock lives - is kept on this PC, encrypted to your Windows account. Back it up as a .rock into your clouds so another PC (or this one after a reinstall) can get it all back.</p>
      ${S.settings.lastIndexBackup ? `<p class="small">Last backup: ${esc(full(S.settings.lastIndexBackup))}</p>` : ''}
      <div class="grid2"><div class="field"><label>Chain</label><select class="in" data-m="bk.chainId">${S.chains.map(c => `<option value="${c.id}" ${c.id === (f.bk.chainId || S.chains[0]?.id) ? 'selected' : ''}>${esc(c.name)}</option>`).join('')}</select></div>
      <div class="field"><label>Password</label><input class="in" type="password" data-m="bk.password" value="${esc(f.bk.password || '')}" autocomplete="off"></div></div>
      <div class="list">${S.remotes.map(r => chk('bkRemote', r.name, f.bk.remotes[r.name], `<span class="grow">${esc(r.name)} <span class="faint small">${esc(r.label)}</span></span>`)).join('')}</div>
      <div class="btns"><button class="btn primary" data-act="backupNow">${ic('upload')}Back up now</button><button class="btn" data-act="listBackups">${ic('download')}Find backups to restore</button><button class="btn ghost" data-act="restoreFile">Restore from a file…</button></div>
      ${f.bjob ? `${jb(f.bjob)}` : ''}
      ${f.backups ? (f.backups.length ? `<div class="list">${f.backups.map((b, i) => `<div class="row" data-act="restore" data-arg="${i}">${ic('cloud')}<div class="grow"><div class="t mono small">${esc(b.path)}</div><div class="s">${esc(b.remote)} · ${when(b.time)}</div></div><span class="btn sm">Restore</span></div>`).join('')}</div>` : '<p class="muted">No index backups found in your clouds.</p>') : ''}
    </div>`;
  },
};
async function loadAbout(t) {
  const f = t.f; f.about = {};
  call('cloudKeys').then(k => { f.keys = k; if (tab() === t) rerender(); }).catch(() => { });
  for (const r of S.remotes) call('remoteAbout', { name: r.name }).then(a => { f.about[r.name] = a; if (tab() === t) rerender(); }).catch(e => { f.about[r.name] = { error: e.message }; });
}
Object.assign(ACT, {
  kind: k => { const f = F(); f.kind = k; f.fields = {}; f.rname = k === 'alias' ? 'usb' : k; rerender(); },
  pickAlias: async () => { const d = await call('pickFolder', { title: 'Folder on another drive (USB, second disk…)' }); if (d) { F().fields.remote = d; rerender(); } },
  addRemote: async () => {
    const t = tab(); const f = t.f; f.adding = true; rerender();
    const kindNow = f.kind, nameNow = (f.rname || f.kind).trim();
    try {
      S.remotes = await job('remoteAdd', { type: f.kind, name: nameNow, fields: f.fields }, m => { if (!f.ajob) { f.ajob = m.id; rerender(); } }); notice('Connected', 'good'); f.kind = null; f.loaded = false;
      if ((await call('cloudKeyFind', { type: kindNow })).length) setTimeout(() => ACT.cloudKey(nameNow), 300); // e.g. MEGA's recovery key sitting in Downloads
    }
    catch (e) { fail(e); } finally { f.adding = false; f.ajob = null; if (tab() === t) rerender(); renderStatus(); }
  },
  cloudKey: async name => {
    const r = S.remotes.find(x => x.name === name); const f = F();
    const has = (f.keys || await call('cloudKeys')).some(k => k.remote === name);
    const found = has ? [] : await call('cloudKeyFind', { type: r?.type });
    const megaLink = r?.type === 'mega' ? `<p class="small muted">Forgot the MEGA password? The recovery key is what <a class="link" data-act="openUrl" data-arg="https://mega.nz/recovery">MEGA's account recovery</a> asks for. It can't be used to sign in by itself.</p>` : '';
    modal(`<h2>${ic('key')} Recovery key for ${esc(name)}</h2>
      ${has ? `<p class="muted">Saved in Bedrock's vault, encrypted like everything else.</p>${megaLink}
        <div id="ck-show"></div>
        <div class="btns" style="justify-content:flex-end"><button class="btn ghost danger" id="ck-del">Remove</button><button class="btn" id="ck-copy">${ic('copy')}Copy</button><button class="btn primary" id="ck-reveal">Show for 30 s</button></div>`
      : `<p class="muted">Keep the account's recovery key in the vault, encrypted, instead of a plain text file. Bedrock can then wipe the original.</p>${megaLink}
        ${found.length ? `<div class="list">${found.map((x, i) => `<label class="row static"><input type="radio" name="ckf" value="${i}" ${i === 0 ? 'checked' : ''}>${ic('file')}<div class="grow"><div class="t">${esc(x.name)}</div><div class="s">Downloads · ${when(x.when)}</div></div></label>`).join('')}</div>` : ''}
        <div class="btns"><button class="btn sm" id="ck-pick">${ic('folderopen')}Pick a file…</button></div>
        <div class="field"><label>…or paste it</label><textarea class="in mono" id="ck-text" rows="2" spellcheck="false" autocomplete="off"></textarea></div>
        <label class="inrow small"><input type="checkbox" id="ck-wipe" checked> Wipe the original file once it's saved (overwritten, then deleted)</label>
        <div class="btns" style="justify-content:flex-end"><button class="btn primary" id="ck-save">${ic('lock')}Save in the vault</button></div>`}`, root => {
      let picked = found[0]?.path || null;
      const q = sel => root.querySelector(sel);
      root.querySelectorAll('input[name=ckf]').forEach(x => x.onchange = () => picked = found[+x.value].path);
      if (q('#ck-pick')) q('#ck-pick').onclick = async () => { const p = await call('pickFiles', { multi: false, filter: 'Text files|*.txt|All files|*.*', title: 'The recovery key file' }); if (p[0]) { picked = p[0]; q('#ck-pick').textContent = p[0].split(/[\\/]/).pop(); root.querySelectorAll('input[name=ckf]').forEach(x => x.checked = false); } };
      if (q('#ck-save')) q('#ck-save').onclick = async () => {
        const text = q('#ck-text').value.trim(), wipe = q('#ck-wipe').checked;
        if (!text && !picked) return fail(new Error('Pick the file or paste the key.'));
        try { f.keys = await call('cloudKeyAdd', { remote: name, path: text ? null : picked, text: text || null, wipe }); root.innerHTML = ''; notice(`Recovery key saved for ${name}${!text && wipe ? ' · original file wiped' : ''}`, 'good'); rerender(); }
        catch (e) { fail(e); }
      };
      if (q('#ck-reveal')) q('#ck-reveal').onclick = async () => { const k = await call('cloudKeyShow', { remote: name }); q('#ck-show').innerHTML = `<div class="mono" style="word-break:break-all;padding:10px;margin:8px 0;background:var(--page-2);border-radius:6px;user-select:all">${esc(k)}</div>`; setTimeout(() => { const e = q('#ck-show'); if (e) e.innerHTML = ''; }, 30000); };
      if (q('#ck-copy')) q('#ck-copy').onclick = async () => { const k = await call('cloudKeyShow', { remote: name }); await navigator.clipboard.writeText(k); notice('Copied · the clipboard is cleared in 30 s'); setTimeout(async () => { try { if (await navigator.clipboard.readText() === k) await navigator.clipboard.writeText(''); } catch { } }, 30000); };
      if (q('#ck-del')) q('#ck-del').onclick = async () => { root.innerHTML = ''; if (!await confirmBox('Remove the recovery key?', 'It is deleted from the vault. Make sure you have it somewhere else.', 'Remove', true)) return; f.keys = await call('cloudKeyRemove', { remote: name }); rerender(); };
    });
  },
  rmRemote: async name => { if (!await confirmBox('Disconnect ' + name + '?', 'Bedrock forgets the login. Files already in that cloud stay there.', 'Disconnect', true)) return; S.remotes = await call('remoteRemove', { name }); rerender(); renderStatus(); },
  defTarget: async name => { const d = new Set(S.settings.defaultTargets || []); d.has(name) ? d.delete(name) : d.add(name); S.settings.defaultTargets = [...d]; await call('settingsSave', { settings: { defaultTargets: [...d] } }); rerender(); },
  bkRemote: name => { const b = F().bk; b.remotes[name] = !b.remotes[name]; rerender(); },
  backupNow: async () => {
    const t = tab(); const f = t.f; const b = f.bk;
    const remotes = Object.keys(b.remotes).filter(k => b.remotes[k]);
    if (!b.password) throw new Error('Type a password for the backup.');
    let dir = null; if (!remotes.length) { dir = await call('pickFolder', { title: 'No cloud picked - save the backup in a folder?' }); if (!dir) return; }
    try { const r = await job('indexBackup', { chainId: b.chainId || S.chains[0].id, password: b.password, keyfiles: [], remotes, dir }, m => { if (!f.bjob) { f.bjob = m.id; rerender(); } }); S.settings.lastIndexBackup = new Date().toISOString(); notice(`Index backed up (${r.entries} rocks)`, 'good'); }
    catch (e) { fail(e); } finally { f.bjob = null; if (tab() === t) rerender(); }
  },
  listBackups: async () => { notice('Looking in your clouds…'); F().backups = (await call('indexCloud')).sort((a, b) => b.time.localeCompare(a.time)); rerender(); },
  restore: i => restoreIndex({ remote: F().backups[+i].remote, path: F().backups[+i].path }),
  restoreFile: async () => { const p = await call('pickFiles', { multi: false, filter: 'Bedrock files|*.rock' }); if (p[0]) restoreIndex({ path: p[0] }); },
});
async function restoreIndex(from) {
  const t = tab(); const f = t.f; const b = f.bk;
  if (!b.password) throw new Error('Type the backup\'s password above first.');
  try { const r = await job('indexRestore', { from, chainId: b.chainId || null, password: b.password, keyfiles: [] }, m => { if (!f.bjob) { f.bjob = m.id; rerender(); } }); await refreshIndex(); notice(`Restored: ${r.added} new rocks (${r.total} total)`, 'good'); }
  catch (e) { fail(e); } finally { f.bjob = null; if (tab() === t) rerender(); }
}

// ============================================================ PHONE
VIEWS.phone = {
  title: 'Phone',
  render(t) {
    const f = t.f;
    return `<div class="page">
      <div class="crumbs">${ic('phone')}Phone</div>
      <h1 class="title">Phone</h1>
      <p class="muted">Your phone gets a read-only page on your home Wi-Fi: search the index, copy Rock IDs and share links, and check a file's SHA-256 against the index. It never receives passwords, keyfiles or chains. The link has a random key and stops working after 20 minutes.</p>
      ${f.on ? `<div style="display:flex;gap:24px;align-items:center;flex-wrap:wrap"><div class="qr">${f.on.qr}</div><div style="flex:1;min-width:240px">
          <div class="lbl">Scan with the phone's camera</div><div class="mono small" style="word-break:break-all">${esc(f.on.url)}</div>
          <div class="small muted" style="margin:6px 0">Works until ${esc(f.on.until)} · phone and PC on the same network</div>
          <div class="btns"><button class="btn" data-act="copy" data-copy="${esc(f.on.url)}">${ic('copy')}Copy link</button><button class="btn danger" data-act="phoneStop">${ic('stop')}Stop</button></div></div></div>
        ${callout('info', 'info', 'Windows may ask about the firewall', 'Allow Bedrock on <b>private</b> networks only. The page is plain HTTP on your LAN; anyone on the same Wi-Fi with the link could read the index (names and hashes) until it expires.')}`
      : `<div class="btns"><button class="btn primary big" data-act="phoneStart">${ic('phone')}Start the phone link</button></div>`}
      <h2>Keeping copies on the phone</h2>
      <p class="muted">For a second place that isn't your PC: export your <b>.chain</b> files and an <b>index backup</b> (Clouds → Index backup → folder) and save them on the phone. Bedrock rocks can be confirmed from any device with a SHA-256 tool - the Rock ID is the plain SHA-256 of the .rock file.</p>
    </div>`;
  }
};
Object.assign(ACT, {
  phoneStart: async () => { F().on = await call('phoneStart'); rerender(); },
  phoneStop: async () => { await call('phoneStop'); F().on = null; rerender(); },
});

// ============================================================ SETTINGS
VIEWS.settings = {
  title: 'Settings',
  render(t) {
    const f = t.f; f.s ??= { ...S.settings }; const s = f.s; const b = S.bench;
    if (!f.temp) { f.temp = { items: [] }; call('tempList').then(r => { f.temp = r; if (tab() === t) rerender(); }); }
    return `<div class="page">
      <div class="crumbs">${ic('settings')}Settings</div>
      <h1 class="title">Settings</h1>
      <h2>Look</h2>
      <div class="seg">${[['dark', 'Dark'], ['light', 'Light'], ['mixed', 'Mixed']].map(([v, l]) => `<button class="${s.theme === v ? 'on' : ''}" data-act="theme" data-arg="${v}">${l}</button>`).join('')}</div>
      <h2>Disk</h2>
      <div class="field"><label>Temp folder</label><div class="inrow"><input class="in mono" value="${esc(s.tempDir)}" readonly><button class="btn" data-act="pickTemp">${ic('folderopen')}Change</button></div>
        <div class="hint">Where "Decrypt to temp" goes, and where providers that can't stream upload buffer. ${fmt(f.temp.free)} free there. Point it at a bigger drive if C: is tight.</div></div>
      ${f.temp.items.length ? `<div class="list">${f.temp.items.map(x => `<div class="row static">${ic('file')}<div class="grow"><div class="t">${esc(x.name)}</div><div class="s">${fmt(x.size)} · ${when(x.time)}</div></div><button class="btn sm ghost" data-act="openPath" data-arg="${esc(x.path)}">Open</button><button class="ib sm" data-act="tempDel" data-arg="${esc(x.path)}">${ic('trash')}</button></div>`).join('')}</div>
        <div class="btns"><button class="btn danger" data-act="tempClear">${ic('trash')}Clear temp (${fmt(f.temp.items.reduce((a, x) => a + x.size, 0))})</button></div>` : '<p class="small muted">Temp is empty.</p>'}
      <h2>Uploads</h2>
      ${sw('s.replaceOld', s.replaceOld, '"Update old files?" starts on', 'When you re-encrypt something you encrypted before, replace the old cloud copy by default.')}
      ${sw('s.notarize', s.notarize, 'Trusted timestamps for recordings start on')}
      <div class="field"><label>Timestamp server (RFC 3161)</label><input class="in mono" data-m="s.tsaUrl" value="${esc(s.tsaUrl)}"></div>
      <div class="btns"><button class="btn" data-act="saveSettings">${ic('check')}Save</button></div>
      <h2>Tools</h2>
      <div class="list">
        <div class="row static">${ic('cloud')}<span class="grow">rclone (clouds)</span>${S.tools.rclone ? '<span class="chip good">installed</span>' : `<button class="btn sm" data-act="install" data-arg="rclone">Install</button>`}</div>
        <div class="row static">${ic('film')}<span class="grow">ffprobe (recording checks)</span>${S.tools.ffprobe ? '<span class="chip good">installed</span>' : `<button class="btn sm" data-act="install" data-arg="ffmpeg">Install</button>`}</div>
      </div>
      <h2>Speed on this PC</h2>
      ${b ? `<div class="grid2 small">${Object.entries(b.cipher || {}).map(([k, v]) => `<div class="kv"><span>${esc(cipherName(k))}</span><b>${v} MB/s</b></div>`).join('')}${Object.entries(b.mac || {}).map(([k, v]) => `<div class="kv"><span>${esc(k)}</span><b>${v} MB/s</b></div>`).join('')}</div><p class="small muted">Per core; Bedrock uses up to ${Math.min(8, S.cores)} cores at once.</p>` : '<p class="muted small">Measuring…</p>'}
      <div class="btns"><button class="btn" data-act="rebench">${ic('refresh')}Measure again</button></div>
      <h2>About</h2>
      <p class="small muted">Bedrock 1.0 · .rock format v1 · data in <a class="link" data-act="reveal" data-arg="${esc(S.dataDir)}">${esc(S.dataDir)}</a>. The index is encrypted with Windows DPAPI (your account); chains are plain recipes unless they hold a secret.</p>
    </div>`;
  },
  onInput(k) { if (k.startsWith('s.')) S.settings[k.slice(2)] = getPath(F(), k); },
};
Object.assign(ACT, {
  theme: v => setTheme(v),
  pickTemp: async () => { const d = await call('pickFolder', { title: 'Temp folder' }); if (!d) return; S.settings = await call('settingsSave', { settings: { tempDir: d + '\\Bedrock' } }); F().temp = null; rerender(); },
  tempDel: async p => { await call('tempClear', { path: p }); F().temp = null; rerender(); },
  tempClear: async () => { if (!await confirmBox('Clear temp?', 'Deletes every decrypted file in the temp folder.', 'Clear', true)) return; await call('tempClear'); F().temp = null; rerender(); },
  saveSettings: async () => { const s = F().s; S.settings = await call('settingsSave', { settings: { replaceOld: !!s.replaceOld, notarize: !!s.notarize, tsaUrl: s.tsaUrl } }); notice('Saved', 'good'); },
  rebench: async () => { notice('Measuring…'); S.bench = await call('bench'); rerender(); },
});

