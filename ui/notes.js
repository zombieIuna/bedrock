'use strict';
// Notes, lock screen, phone pairing, settings - loaded after app.js (shares its globals).

// ============================================================ notes data
S.notes = [];
const NS = () => Object.assign({ fontSize: 16, lineHeight: 1.65, font: 'sans', width: 'readable', mode: 'live', spellcheck: true, templateFolder: 'Templates', dailyFolder: 'Daily', autoPair: true, sort: 'updated', confirmDelete: true, wordCount: true, newFolder: '', openLast: true, tabSize: 2, folders: [] }, S.settings.notes || {});
const noteById = id => S.notes.find(n => n.id === id);
const newId = () => Date.now().toString(36) + '-' + crypto.getRandomValues(new Uint32Array(2)).reduce((a, x) => a + x.toString(36), '');
const tagsOf = n => [...new Set([...(n.tags || []), ...[...(n.body || '').matchAll(/(?:^|\s)#([\p{L}\p{N}_\-/]+)/gu)].map(m => m[1])])];
const noteTitle = n => n.title || 'Untitled';
function sortNotes(list) {
  const s = NS().sort;
  return list.sort((a, b) => (b.pinned ? 1 : 0) - (a.pinned ? 1 : 0) || (s === 'title' ? noteTitle(a).localeCompare(noteTitle(b)) : s === 'created' ? (b.created || 0) - (a.created || 0) : (b.updated || 0) - (a.updated || 0)));
}
async function saveNotesSettings(patch) { S.settings.notes = { ...NS(), ...patch }; await call('settingsSave', { settings: { notes: S.settings.notes } }); }

// ============================================================ notes sidebar
function renderNotesSide(el) {
  const q = S.filter.trim();
  const cur = tab()?.view === 'note' ? tab().arg : null;
  // notes inside notes: a note dropped onto another sits under it, behind a > arrow, like a folder
  const kidsOf = new Map(); for (const n of S.notes) if (n.parent && noteById(n.parent)) (kidsOf.get(n.parent) || kidsOf.set(n.parent, []).get(n.parent)).push(n);
  const row = n => {
    const kids = kidsOf.get(n.id); const closed = S.tree.closed['p:' + n.id];
    const self = `<div class="t-item ${n.id === cur ? 'on' : ''} ${kids ? 'has-kids' : ''} ${closed ? 'closed' : ''}" draggable="true" data-act="note" data-arg="${n.id}" title="${esc(noteTitle(n))}">${kids ? `<span class="kid-tog" data-act="fold" data-arg="p:${n.id}">${ic('chev', 'chev')}</span>` : ''}${ic(n.pinned ? 'tag' : 'text')}<span class="nm">${esc(noteTitle(n))}</span>${kids ? `<span class="meta">${kids.length}</span>` : ''}</div>`;
    return kids ? self + `<div class="t-kids ${closed ? 'closed' : ''}">${sortNotes(kids).map(row).join('')}</div>` : self;
  };
  const top = n => !(n.parent && noteById(n.parent));
  if (q) {
    const tagQ = q.startsWith('#') ? q.slice(1) : null;
    const hits = sortNotes(S.notes.filter(n => tagQ ? tagsOf(n).some(t => t.toLowerCase().startsWith(tagQ)) : (noteTitle(n) + '\n' + (n.body || '')).toLowerCase().includes(q)));
    el.innerHTML = hits.length ? `<div class="t-empty" style="padding:4px 8px">${hits.length} result${hits.length === 1 ? '' : 's'}</div>` + hits.slice(0, 300).map(n => {
      const b = n.body || ''; const i = tagQ ? -1 : b.toLowerCase().indexOf(q);
      const snip = i >= 0 ? esc(b.slice(Math.max(0, i - 30), i)) + '<mark>' + esc(b.slice(i, i + q.length)) + '</mark>' + esc(b.slice(i + q.length, i + q.length + 50)) : esc(b.slice(0, 80));
      return `<div class="t-hit ${n.id === cur ? 'on' : ''}" data-act="note" data-arg="${n.id}"><div class="nm">${esc(noteTitle(n))}</div><div class="sn">${snip}</div></div>`;
    }).join('') : `<div class="t-empty">No notes match.</div>`;
    return;
  }
  if (!S.notes.length && !NS().folders.length) { el.innerHTML = `<div class="t-empty">No notes yet.<br><a class="link" data-act="newNote">New note</a> (Ctrl+N) or <a class="link" data-act="importNotes">import</a> from Notesnook, Notion, Obsidian or text files. Everything is encrypted on disk.</div>`; return; }
  const root = { kids: {}, items: [] };
  for (const f of NS().folders) { let n = root; for (const p of f.split('/').filter(Boolean)) n = n.kids[p] ||= { kids: {}, items: [] }; }
  for (const nt of S.notes.filter(top)) { let n = root; for (const p of (nt.folder || '').split('/').filter(Boolean)) n = n.kids[p] ||= { kids: {}, items: [] }; n.items.push(nt); }
  const node = (n, path) => Object.keys(n.kids).sort((a, b) => a.localeCompare(b)).map(k => {
    const p = path ? path + '/' + k : k; const c = n.kids[k]; const closed = S.tree.closed['n:' + p];
    return `<div class="t-folder ${closed ? 'closed' : ''}" draggable="true" data-act="fold" data-arg="n:${esc(p)}" data-folder="${esc(p)}">${ic('chev', 'chev')}<span class="nm">${esc(k)}</span><span class="meta">${countItems(c) || ''}</span></div>
      <div class="t-kids ${closed ? 'closed' : ''}">${node(c, p)}${sortNotes(c.items).map(row).join('')}</div>`;
  }).join('');
  const tags = {}; for (const n of S.notes) for (const t of tagsOf(n)) tags[t] = (tags[t] || 0) + 1;
  const tagKeys = Object.keys(tags).sort((a, b) => tags[b] - tags[a] || a.localeCompare(b)).slice(0, 60);
  el.innerHTML = node(root, '') + sortNotes(root.items).map(row).join('')
    + (tagKeys.length ? `<div class="t-sec">Tags</div><div class="t-tags">${tagKeys.map(t => `<span class="t-tag" data-act="tagFilter" data-arg="${esc(t)}">#${esc(t)} <i>${tags[t]}</i></span>`).join('')}</div>` : '');
}
// drag & drop in the notes list: notes and whole folders. Onto a folder = inside it; onto the middle of a note =
// inside that note (it gets a > arrow); onto a note's top/bottom edge = next to it; onto empty space = top level.
// Hovering a closed folder or note opens it.
let dragNow = null, dragOpenT = null, dragOver = null;
document.addEventListener('dragstart', e => {
  if (S.sideMode !== 'notes' || !e.target.closest?.('#tree')) return;
  const it = e.target.closest('.t-item[data-act="note"]'), fo = e.target.closest('.t-folder[data-folder]');
  if (it) dragNow = { kind: 'note', id: it.dataset.arg }; else if (fo) dragNow = { kind: 'folder', id: fo.dataset.folder }; else return;
  e.dataTransfer.setData('text/x-bedrock-' + dragNow.kind, dragNow.id); e.dataTransfer.effectAllowed = 'move';
  setTimeout(() => dragNow && (it || fo).classList.add('dragging'));
});
const isUnder = (id, anc) => { for (let n = noteById(id), i = 0; n?.parent && i < 50; n = noteById(n.parent), i++) if (n.parent === anc) return true; return false; };
function dropAt(e) { // -> { into: folder path, parent: note id or null, el: what to highlight, line } or null
  if (!dragNow) return null;
  const fo = e.target.closest('.t-folder[data-folder]'), it = e.target.closest('.t-item[data-act="note"]');
  let into, parent = null, el, line = false;
  if (fo) { into = fo.dataset.folder; el = fo; }
  else if (it) {
    const tn = noteById(it.dataset.arg); if (!tn) return null;
    const r = it.getBoundingClientRect(), y = (e.clientY - r.top) / r.height;
    if (dragNow.kind === 'note' && y > 0.25 && y < 0.75) { into = tn.folder || ''; parent = tn.id; el = it; } // inside the note
    else { into = tn.folder || ''; parent = tn.parent && noteById(tn.parent) ? tn.parent : null; el = it; line = y < 0.5 ? 'above' : 'below'; } // next to it
  }
  else if (e.target.closest('#tree')) into = '';
  else return null;
  if (dragNow.kind === 'folder' && (into === dragNow.id || into.startsWith(dragNow.id + '/'))) return null; // not into itself
  if (dragNow.kind === 'note' && parent && (parent === dragNow.id || isUnder(parent, dragNow.id))) return null; // not into itself or its own sub-notes
  return { into, parent, el, line };
}
const DROP_CLS = ['drop-in', 'drop-above', 'drop-below'];
function dragClear() { $$('.drop-in,.dragging,.drop-above,.drop-below').forEach(x => x.classList.remove(...DROP_CLS, 'dragging')); $('#tree')?.classList.remove('drop-root'); clearTimeout(dragOpenT); dragOver = null; }
document.addEventListener('dragover', e => {
  const t = dropAt(e);
  $$('.drop-in,.drop-above,.drop-below').forEach(x => x.classList.remove(...DROP_CLS));
  $('#tree')?.classList.toggle('drop-root', !!t && !t.el);
  if (!t) return;
  e.preventDefault(); e.dataTransfer.dropEffect = 'move';
  t.el?.classList.add(t.line ? 'drop-' + t.line : 'drop-in');
  const key = t.el && (t.el.dataset.folder != null ? 'n:' + t.into : t.parent && !t.line ? 'p:' + t.parent : null);
  if (t.el && t.el !== dragOver) { // open a closed folder / note after a moment
    dragOver = t.el; clearTimeout(dragOpenT);
    if (key && t.el.classList.contains('closed')) dragOpenT = setTimeout(() => { S.tree.closed[key] = false; t.el.classList.remove('closed'); t.el.nextElementSibling?.classList.remove('closed'); }, 650);
  }
}, true);
document.addEventListener('dragend', () => { dragNow = null; dragClear(); }, true);
document.addEventListener('drop', async e => {
  if (!dragNow) return;
  const t = dropAt(e), d = dragNow; dragNow = null; dragClear();
  e.preventDefault(); e.stopImmediatePropagation();
  if (!t) return;
  if (d.kind === 'note') {
    const n = noteById(d.id); if (!n) return;
    const parent = t.parent || null;
    if ((n.folder || '') === t.into && (n.parent && noteById(n.parent) ? n.parent : null) === parent) return;
    // its own sub-notes come along into the new folder
    const subs = S.notes.filter(x => isUnder(x.id, n.id) && (x.folder || '') !== t.into);
    n.folder = t.into; if (parent) n.parent = parent; else delete n.parent;
    if (t.into) S.tree.closed['n:' + t.into] = false;
    if (parent) S.tree.closed['p:' + parent] = false;
    subs.forEach(x => x.folder = t.into);
    if (subs.length) await editAll([n, ...subs]); else { await persist(n); renderSide(); }
    if (tab().arg === n.id) rerender();
    if (parent) notice(`"${noteTitle(n)}" is now inside "${noteTitle(noteById(parent))}"`, 'good');
    return;
  }
  const old = d.id, np = (t.into ? t.into + '/' : '') + old.split('/').pop();
  if (np === old) return;
  const inside = S.notes.filter(n => (n.folder || '') === old || (n.folder || '').startsWith(old + '/'));
  inside.forEach(n => n.folder = np + (n.folder || '').slice(old.length));
  const moved = f => f === old || f.startsWith(old + '/') ? np + f.slice(old.length) : f;
  await saveNotesSettings({ folders: [...new Set([...NS().folders.map(moved), np])] });
  if (t.into) S.tree.closed['n:' + t.into] = false;
  if (inside.length) await editAll(inside); else renderSide();
  notice(`Moved "${old.split('/').pop()}" ${t.into ? 'into ' + t.into : 'to the top level'}`, 'good');
}, true);

Object.assign(ACT, {
  note: id => openNote(id),
  tagFilter: t => { $('#tree-filter').value = '#' + t; S.filter = '#' + t.toLowerCase(); renderSide(); },
  newNote: async () => {
    if (S.sideMode !== 'notes') { S.sideMode = 'notes'; if ($('#app').classList.contains('no-side')) ACT.toggleSide(); }
    const cur = tab()?.view === 'note' ? noteById(tab().arg) : null;
    const n = { id: newId(), title: '', body: '', tags: [], folder: cur?.folder ?? NS().newFolder ?? '', pinned: false };
    S.notes.unshift(n); await persist(n);
    openNote(n.id, { focusTitle: true });
  },
  newFolder: async () => {
    modal(`<h2>New folder</h2><input class="in" id="nf" placeholder="Folder (use / for subfolders)" autofocus><div class="btns" style="justify-content:flex-end"><button class="btn primary" id="nfok">Create</button></div>`, r => {
      const go2 = async () => { const v = r.querySelector('#nf').value.trim().replace(/^\/+|\/+$/g, ''); if (!v) return; r.innerHTML = ''; await saveNotesSettings({ folders: [...new Set([...NS().folders, v])] }); renderSide(); };
      r.querySelector('#nfok').onclick = go2; r.querySelector('#nf').onkeydown = e => { if (e.key === 'Enter') go2(); }; r.querySelector('#nf').focus();
    });
  },
});

const noteChain = n => { const out = []; for (let p = n.parent && noteById(n.parent), i = 0; p && i < 50; p = p.parent && noteById(p.parent), i++) out.unshift(p); return out; };
let lastNote = null;
function openNote(id, opts = {}) {
  lastNote = id;
  if (S.sideMode !== 'notes') { S.sideMode = 'notes'; }
  go('note', id);
  if (opts.focusTitle) setTimeout(() => $('#note-title')?.focus(), 30);
}
function openLastNote() {
  const n = (lastNote && noteById(lastNote)) || sortNotes([...S.notes])[0];
  if (n) openNote(n.id);
}

// ============================================================ saving (debounced, encrypted by the PC side)
const saveTimers = new Map();
async function persist(n) {
  const r = await call('noteSave', { note: n });
  n.updated = r.updated; n.created = r.created;
  setSaved('Saved');
}
function queueSave(n) {
  setSaved('Editing…');
  clearTimeout(saveTimers.get(n.id));
  saveTimers.set(n.id, setTimeout(() => { saveTimers.delete(n.id); persist(n).catch(fail); }, 350));
}
function setSaved(t) { const el = $('#note-saved'); if (el) el.textContent = t; }
window.addEventListener('beforeunload', () => { for (const [id, t] of saveTimers) { clearTimeout(t); const n = noteById(id); if (n) call('noteSave', { note: n }); } });

// ============================================================ markdown
marked.setOptions({ gfm: true, breaks: false });
function mdHtml(src) {
  // [[wikilinks]] and #tags outside code
  const parts = (src || '').split(/(```[\s\S]*?```|`[^`\n]*`)/g);
  const pre = parts.map((p, i) => i % 2 ? p : p
    .replace(/\[\[([^\]|#\n]+)(?:\|([^\]\n]+))?\]\]/g, (m, t, label) => `<a data-wl="${esc(t.trim())}">${esc((label || t).trim())}</a>`)
    .replace(/(^|\s)#([\p{L}\p{N}_\-/]+)/gu, (m, sp, t) => `${sp}<a data-tag="${esc(t)}" class="tag">#${esc(t)}</a>`)).join('');
  return DOMPurify.sanitize(marked.parse(pre), { ADD_ATTR: ['data-wl', 'data-tag'], FORBID_TAGS: ['style', 'form'], FORBID_ATTR: ['style'] });
}
document.addEventListener('click', e => {
  const md = e.target.closest('.md'); if (!md) return;
  const a = e.target.closest('a');
  if (a?.dataset.wl) { e.preventDefault(); const t = a.dataset.wl.toLowerCase(); const n = S.notes.find(x => noteTitle(x).toLowerCase() === t); if (n) openNote(n.id); else ACT.newNoteTitled(a.dataset.wl); return; }
  if (a?.dataset.tag) { e.preventDefault(); ACT.side('notes'); ACT.tagFilter(a.dataset.tag); return; }
  if (a?.href && /^https?:/.test(a.getAttribute('href') || '')) { e.preventDefault(); call('openUrl', { url: a.getAttribute('href') }); return; }
  if (e.target.matches('input[type=checkbox]') && tab().view === 'note') {
    const idx = $$('.md input[type=checkbox]').indexOf(e.target);
    const n = noteById(tab().arg); let k = -1;
    n.body = n.body.replace(/^(\s*[-*+] \[)( |x|X)(\])/gm, (m, a1, x, b) => (++k === idx ? a1 + (x === ' ' ? 'x' : ' ') + b : m));
    queueSave(n);
  }
}, true);
ACT.dailyNote = async () => {
  if (!PL().daily) return notice('Turn on the Daily notes plugin in Settings → Notes.');
  const folder = NS().dailyFolder || 'Daily', t = today();
  let n = S.notes.find(x => noteTitle(x) === t && (x.folder || '') === folder);
  if (!n) { const tpl = templates().find(x => /daily/i.test(noteTitle(x))); n = { id: newId(), title: t, body: tpl ? fillTemplate(tpl.body, t) : '', tags: [], folder }; S.notes.unshift(n); await persist(n); }
  openNote(n.id);
};
ACT.newNoteTitled = async title => { const n = { id: newId(), title, body: '', tags: [], folder: noteById(tab().arg)?.folder || '' }; S.notes.unshift(n); await persist(n); openNote(n.id); };

// ============================================================ note view
const PLUGINS = [
  ['live', 'Live preview', 'Markdown renders while you type; marks show only on the line you are on.'],
  ['slash', 'Slash commands', 'Type / for headings, tasks, tables, callouts, dates and templates.'],
  ['suggest', 'Suggestions', 'Type # for your tags or [[ for your notes.'],
  ['callouts', 'Callouts', '> [!note], > [!tip], > [!warning] become coloured boxes.'],
  ['outline', 'Outline', 'A list of the note\'s headings beside it - click to jump.'],
  ['backlinks', 'Backlinks', 'Shows which notes link to this one.'],
  ['daily', 'Daily notes', 'One note per day in your Daily folder (palette: "Open today\'s note").'],
  ['templates', 'Templates', 'Notes in your Templates folder can be inserted anywhere ({{date}}, {{time}}, {{title}}).'],
  ['focus', 'Focus mode', 'Dims every line except the one you are writing.'],
];
const PLUGIN_DEFAULTS = { live: true, slash: true, suggest: true, callouts: true, outline: true, backlinks: true, daily: true, templates: true, focus: false };
const PL = () => ({ ...PLUGIN_DEFAULTS, ...(NS().plugins || {}) });
let liveEd = null;
const today = () => { const d = new Date(); return `${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, '0')}-${String(d.getDate()).padStart(2, '0')}`; };
const nowTime = () => new Date().toTimeString().slice(0, 5);
function fillTemplate(body, title) { return (body || '').replace(/\{\{date\}\}/g, today()).replace(/\{\{time\}\}/g, nowTime()).replace(/\{\{title\}\}/g, title || ''); }
const templates = () => S.notes.filter(n => (n.folder || '').split('/')[0] === (NS().templateFolder || 'Templates'));

function slashItems(q) {
  q = q.toLowerCase();
  const it = [
    { label: 'Heading 1', icon: 'text', hint: '#', insert: '# ' }, { label: 'Heading 2', icon: 'text', hint: '##', insert: '## ' }, { label: 'Heading 3', icon: 'text', hint: '###', insert: '### ' },
    { label: 'Task', icon: 'check', hint: '- [ ]', insert: '- [ ] ' }, { label: 'Bulleted list', icon: 'layers', hint: '-', insert: '- ' }, { label: 'Numbered list', icon: 'layers', hint: '1.', insert: '1. ' },
    { label: 'Quote', icon: 'text', hint: '>', insert: '> ' },
    { label: 'Callout: note', icon: 'info', insert: '> [!note] ' }, { label: 'Callout: tip', icon: 'info', insert: '> [!tip] ' }, { label: 'Callout: warning', icon: 'alert', insert: '> [!warning] ' },
    { label: 'Code block', icon: 'hash', hint: '```', insert: '```\n\n```', caret: 4 },
    { label: 'Table', icon: 'layers', insert: '| Column | Column |\n| --- | --- |\n|  |  |', caret: 2 },
    { label: 'Divider', icon: 'min', hint: '---', insert: '---\n' },
    { label: 'Link to a note', icon: 'link', hint: '[[ ]]', insert: '[[]]', caret: 2 },
    { label: "Today's date", icon: 'clock', hint: today(), insert: today() }, { label: 'Time', icon: 'clock', hint: nowTime(), insert: nowTime() },
  ];
  if (PL().templates) it.push({ label: 'Template…', icon: 'copy', run: ed => pickTemplate(ed) });
  return it.filter(x => !q || x.label.toLowerCase().includes(q));
}
function noteItems(q) {
  q = q.toLowerCase();
  const r = S.notes.filter(n => !q || noteTitle(n).toLowerCase().includes(q)).sort((a, b) => b.updated - a.updated).slice(0, 10)
    .map(n => ({ label: noteTitle(n), icon: 'text', hint: n.folder || '', insert: `[[${noteTitle(n)}]]` }));
  if (q && !S.notes.some(n => noteTitle(n).toLowerCase() === q)) r.push({ label: `New note "${q}"`, icon: 'plus', insert: `[[${q}]]` });
  return r;
}
function tagItems(q) {
  q = q.toLowerCase(); const c = {};
  for (const n of S.notes) for (const t of tagsOf(n)) c[t] = (c[t] || 0) + 1;
  return Object.keys(c).filter(t => t.toLowerCase().startsWith(q) && t.toLowerCase() !== q).sort((a, b) => c[b] - c[a]).slice(0, 10).map(t => ({ label: '#' + t, icon: 'tag', hint: String(c[t]), insert: '#' + t + ' ' }));
}
function pickTemplate(ed) {
  const ts = templates();
  if (!ts.length) return notice(`No templates yet - put notes in a "${NS().templateFolder || 'Templates'}" folder.`);
  const n = noteById(tab().arg);
  modal(`<h2>Insert template</h2><div class="list">${ts.map(x => `<div class="row" data-tpl="${x.id}">${ic('copy')}<span class="grow t">${esc(noteTitle(x))}</span></div>`).join('')}</div>`, root => {
    root.querySelector('.list').addEventListener('click', e => { const r = e.target.closest('[data-tpl]'); if (!r) return; root.innerHTML = ''; const tpl = noteById(r.dataset.tpl); const txt = fillTemplate(tpl.body, noteTitle(n)); ed?.insert?.(txt); });
  });
}
function openNoteByTitle(title) { const n = S.notes.find(x => noteTitle(x).toLowerCase() === title.toLowerCase()); if (n) openNote(n.id); else ACT.newNoteTitled(title); }
function decorateCallouts(root) {
  if (!PL().callouts) return;
  root.querySelectorAll('blockquote').forEach(b => {
    const p = b.querySelector('p'); const m = p?.innerHTML.match(/^\[!(\w+)\][+-]?\s*(.*?)(<br>|\n|$)/);
    if (!m) return;
    b.classList.add('callout', 'c-' + m[1].toLowerCase());
    p.innerHTML = `<b class="ctl">${m[2] || m[1]}</b>` + (m[3] ? '<br>' : '') + p.innerHTML.slice(m[0].length);
  });
}
function outlineHtml(n) {
  const hs = []; let inCode = false;
  (n.body || '').split('\n').forEach((l, i) => { if (/^\s*```/.test(l)) inCode = !inCode; const m = !inCode && l.match(/^(#{1,6})\s+(.+)$/); if (m) hs.push({ lv: m[1].length, t: m[2], line: i }); });
  if (!hs.length) return '';
  return `<aside class="note-outline"><div class="lbl">Outline</div>${hs.map(h => `<a class="ol-i" style="padding-left:${(h.lv - 1) * 12}px" data-act="jumpLine" data-arg="${h.line}">${esc(h.t.replace(/[*_`=~]/g, ''))}</a>`).join('')}</aside>`;
}

VIEWS.note = {
  title: t => noteById(t.arg) ? noteTitle(noteById(t.arg)) : 'Note',
  render(t) {
    liveEd?.destroy(); liveEd = null;
    const n = noteById(t.arg);
    if (!n) return `<div class="page"><h1 class="title">Note not found</h1><p class="muted">It may have been deleted.</p></div>`;
    const o = NS(), pl = PL();
    let mode = t.f.mode ?? (o.mode === 'edit' || o.mode === 'split' ? 'live' : o.mode);
    if (mode === 'live' && !pl.live) mode = 'source';
    t.f.mode = mode;
    const back = pl.backlinks ? S.notes.filter(x => x.id !== n.id && (x.body || '').toLowerCase().includes('[[' + noteTitle(n).toLowerCase())) : [];
    const folders = [...new Set([...o.folders, ...S.notes.map(x => x.folder).filter(Boolean)])].sort();
    const font = o.font === 'serif' ? '"Iowan Old Style", Georgia, serif' : o.font === 'mono' ? '"JetBrains Mono", "Cascadia Mono", Consolas, monospace' : 'inherit';
    const modes = [...(pl.live ? [['live', 'Live']] : []), ['source', 'Source'], ['read', 'Read']];
    return `<div class="note-wrap">${pl.outline ? outlineHtml(n) : ''}<div class="page note-page ${o.width === 'full' ? 'full' : ''}" style="--nfs:${o.fontSize}px;--nlh:${o.lineHeight};--nff:${font}">
      <div class="note-bar"><div class="crumbs">${ic('text')}${esc(n.folder ? n.folder.split('/').join(' / ') : 'Notes')}${noteChain(n).map(p => ` / <a class="link" data-act="note" data-arg="${p.id}">${esc(noteTitle(p))}</a>`).join('')}</div><div class="grow"></div>
        <span class="faint small" id="note-saved">${n.updated ? 'Saved ' + when(new Date(n.updated).toISOString()) : ''}</span>
        <div class="seg">${modes.map(([v, l]) => `<button class="${mode === v ? 'on' : ''}" data-act="noteMode" data-arg="${v}">${l}</button>`).join('')}</div>
        <button class="ib" data-act="noteMenu" title="More">${ic('settings')}</button></div>
      <input id="note-title" class="note-title" value="${esc(n.title || '')}" placeholder="Untitled" spellcheck="${o.spellcheck}">
      <div class="note-props">
        <span class="np">${ic('tag')}${(n.tags || []).map(x => `<span class="chip">#${esc(x)}<span class="cx" data-act="rmTag" data-arg="${esc(x)}">×</span></span>`).join('')}<input id="tag-in" class="tag-in" placeholder="add tag" spellcheck="false"></span>
        <span class="np">${ic('files')}<input id="folder-in" class="tag-in" list="folder-list" value="${esc(n.folder || '')}" placeholder="no folder" spellcheck="false" style="width:150px"><datalist id="folder-list">${folders.map(f => `<option value="${esc(f)}">`).join('')}</datalist></span>
        <span class="np faint">${ic('clock')}${n.created ? esc(full(new Date(n.created).toISOString())) : ''}</span>
        <span class="np link" data-act="pinNote">${n.pinned ? 'Unpin' : 'Pin'}</span>
      </div>
      <div class="note-body mode-${mode}">
        ${mode === 'live' ? `<div id="note-live" class="cm-host"></div>` : ''}
        ${mode === 'source' ? `<textarea id="note-ed" class="note-ed" spellcheck="${o.spellcheck}" placeholder="Start writing…">${esc(n.body || '')}</textarea>` : ''}
        ${mode === 'read' ? `<div class="md" id="note-md">${mdHtml(n.body) || '<p class="faint">Empty note.</p>'}</div>` : ''}
      </div>
      ${back.length ? `<div class="backlinks"><div class="lbl">Linked from</div>${back.map(b => `<div class="row" data-act="note" data-arg="${b.id}">${ic('link')}<span class="grow t">${esc(noteTitle(b))}</span></div>`).join('')}</div>` : ''}
    </div></div>`;
  },
  after(t) {
    const n = noteById(t.arg); if (!n) return;
    const o = NS(), pl = PL();
    const ti = $('#note-title'), ed = $('#note-ed'), md = $('#note-md'), live = $('#note-live');
    const refreshOutline = debounce(() => { const old = $('.note-outline'); const h = pl.outline ? outlineHtml(n) : ''; if (old) old.outerHTML = h || '<aside class="note-outline" style="display:none"></aside>'; else if (h) $('.note-wrap')?.insertAdjacentHTML('afterbegin', h); }, 400);
    if (live) {
      liveEd = new LiveEditor(live, n.body || '', {
        plugins: pl, autoPair: o.autoPair, tabSize: o.tabSize, spellcheck: o.spellcheck, placeholder: 'Start writing… # heading, - [ ] task, / for commands',
        onChange: txt => { n.body = txt; queueSave(n); wordCount(n); refreshOutline(); },
        onLink: openNoteByTitle, onTag: tg => { ACT.side('notes'); ACT.tagFilter(tg); }, onUrl: u => /^https?:/.test(u) && call('openUrl', { url: u }),
        slashItems, noteItems, tagItems,
      });
      live.addEventListener('keydown', e => {
        if (e.ctrlKey && e.key.toLowerCase() === 'e') { e.preventDefault(); ACT.noteMode('read'); }
        else if (e.ctrlKey && e.key.toLowerCase() === 's') { e.preventDefault(); persist(n).catch(fail); }
      });
    }
    if (md) decorateCallouts(md);
    const grow = () => { if (ed) { ed.style.height = 'auto'; ed.style.height = ed.scrollHeight + 'px'; } };
    grow();
    ti.addEventListener('input', () => { n.title = ti.value; queueSave(n); renderTabs(); renderSide(); });
    ti.addEventListener('keydown', e => { if (e.key === 'Enter' || e.key === 'ArrowDown') { e.preventDefault(); if (liveEd) liveEd.place(0); else ed?.focus(); } });
    ed?.addEventListener('input', () => { n.body = ed.value; grow(); queueSave(n); wordCount(n); refreshOutline(); });
    ed?.addEventListener('keydown', e => editorKey(e, ed, n));
    ed?.addEventListener('paste', e => {
      const txt = e.clipboardData.getData('text/plain');
      if (/^https?:\/\/\S+$/.test(txt) && ed.selectionStart !== ed.selectionEnd) { e.preventDefault(); wrap(ed, '[', `](${txt})`); n.body = ed.value; queueSave(n); }
    });
    const tin = $('#tag-in');
    tin.addEventListener('keydown', e => {
      if ((e.key === 'Enter' || e.key === ',') && tin.value.trim()) { e.preventDefault(); const v = tin.value.trim().replace(/^#/, ''); n.tags = [...new Set([...(n.tags || []), v])]; tin.value = ''; queueSave(n); rerender(); setTimeout(() => $('#tag-in')?.focus()); }
      else if (e.key === 'Backspace' && !tin.value && n.tags?.length) { n.tags.pop(); queueSave(n); rerender(); setTimeout(() => $('#tag-in')?.focus()); }
    });
    $('#folder-in').addEventListener('change', e => { n.folder = e.target.value.trim().replace(/^\/+|\/+$/g, ''); queueSave(n); renderSide(); });
    if (!n.title && !n.body) ti.focus();
    wordCount(n);
  },
};
ACT.jumpLine = l => {
  l = +l;
  if (liveEd) liveEd.place(liveEd.glob(Math.min(l, liveEd.lines.length - 1), 0));
  else { const ed = $('#note-ed'); if (ed) { const pos = (ed.value.split('\n').slice(0, l).join('\n').length) + (l ? 1 : 0); ed.focus(); ed.setSelectionRange(pos, pos); } }
};
function wordCount(n) {
  if (!NS().wordCount) return;
  const w = (n.body || '').trim().split(/\s+/).filter(Boolean).length;
  const st = $('#status'); let el = $('#wc');
  if (!el && st) { st.insertAdjacentHTML('afterbegin', '<span class="si" id="wc"></span>'); el = $('#wc'); }
  if (el) el.textContent = `${w.toLocaleString()} word${w === 1 ? '' : 's'} · ${(n.body || '').length.toLocaleString()} chars`;
}
function wrap(ed, a, b) {
  const s = ed.selectionStart, e = ed.selectionEnd, v = ed.value;
  ed.setRangeText(a + v.slice(s, e) + b, s, e, 'end');
  if (s === e) ed.selectionStart = ed.selectionEnd = s + a.length;
}
const PAIRS = { '(': ')', '[': ']', '{': '}', '"': '"', '`': '`' };
function editorKey(e, ed, n) {
  const o = NS();
  const changed = () => { n.body = ed.value; ed.dispatchEvent(new Event('input')); };
  if (e.ctrlKey && !e.shiftKey && (e.key === 'b' || e.key === 'i' || e.key === 'k')) {
    e.preventDefault();
    if (e.key === 'b') wrap(ed, '**', '**'); else if (e.key === 'i') wrap(ed, '*', '*'); else wrap(ed, '[', '](url)');
    return changed();
  }
  if (e.ctrlKey && e.key === 'e') { e.preventDefault(); return ACT.noteMode(tab().f.mode === 'edit' ? 'read' : 'edit'); }
  if (e.ctrlKey && e.key === 's') { e.preventDefault(); return persist(n).catch(fail); }
  if (e.ctrlKey && e.key === 'Enter') { // toggle task on this line
    e.preventDefault(); const v = ed.value, ls = v.lastIndexOf('\n', ed.selectionStart - 1) + 1, le = (v.indexOf('\n', ed.selectionStart) + 1 || v.length + 1) - 1;
    const line = v.slice(ls, le); const m = line.match(/^(\s*)([-*+] )?(\[( |x)\] )?(.*)$/);
    const nl = m[3] ? m[1] + (m[2] || '- ') + (m[4] === ' ' ? '[x] ' : '[ ] ') + m[5] : m[1] + (m[2] || '- ') + '[ ] ' + m[5];
    ed.setRangeText(nl, ls, le, 'end'); return changed();
  }
  if (e.key === 'Tab') {
    e.preventDefault();
    const v = ed.value, ls = v.lastIndexOf('\n', ed.selectionStart - 1) + 1, pad = ' '.repeat(o.tabSize);
    if (e.shiftKey) { if (v.slice(ls, ls + o.tabSize) === pad) { const p = ed.selectionStart; ed.setRangeText('', ls, ls + o.tabSize, 'preserve'); ed.selectionStart = ed.selectionEnd = Math.max(ls, p - o.tabSize); } }
    else if (/^\s*([-*+]|\d+\.) /.test(v.slice(ls))) { const p = ed.selectionStart; ed.setRangeText(pad, ls, ls, 'preserve'); ed.selectionStart = ed.selectionEnd = p + o.tabSize; }
    else ed.setRangeText(pad, ed.selectionStart, ed.selectionEnd, 'end');
    return changed();
  }
  if (e.key === 'Enter' && !e.shiftKey) {
    const v = ed.value, ls = v.lastIndexOf('\n', ed.selectionStart - 1) + 1; const line = v.slice(ls, ed.selectionStart);
    const m = line.match(/^(\s*)([-*+] \[[ xX]\] |[-*+] |(\d+)\. |> )/);
    if (m) {
      e.preventDefault();
      if (line.trim() === m[2].trim()) { ed.setRangeText('', ls, ed.selectionStart, 'end'); return changed(); } // empty item ends the list
      let next = m[2].replace(/\[[xX]\]/, '[ ]'); if (m[3]) next = (+m[3] + 1) + '. ';
      ed.setRangeText('\n' + m[1] + next, ed.selectionStart, ed.selectionEnd, 'end'); return changed();
    }
  }
  if (o.autoPair && PAIRS[e.key] && !e.ctrlKey) {
    const s = ed.selectionStart, en = ed.selectionEnd;
    if (s !== en || /[\s)\]}]|^$/.test(ed.value[en] || '')) { e.preventDefault(); wrap(ed, e.key, PAIRS[e.key]); return changed(); }
  }
  if (o.autoPair && Object.values(PAIRS).includes(e.key) && ed.value[ed.selectionStart] === e.key && ed.selectionStart === ed.selectionEnd) { e.preventDefault(); ed.selectionStart = ed.selectionEnd = ed.selectionStart + 1; }
}
Object.assign(ACT, {
  noteMode: m => { tab().f.mode = m; rerender(); if (m === 'source') setTimeout(() => $('#note-ed')?.focus()); if (m === 'live') setTimeout(() => liveEd?.place(liveEd.text.length)); },
  rmTag: t => { const n = noteById(tab().arg); n.tags = (n.tags || []).filter(x => x !== t); queueSave(n); rerender(); },
  pinNote: () => { const n = noteById(tab().arg); n.pinned = !n.pinned; queueSave(n); rerender(); renderSide(); },
  noteMenu: () => {
    const n = noteById(tab().arg);
    modal(`<h2>${esc(noteTitle(n))}</h2><div class="list">
      <div class="row" data-act="noteExport">${ic('upload')}<span class="grow">Export as Markdown (.md)<div class="s">Saved unencrypted where you choose</div></span></div>
      <div class="row" data-act="copyWikilink">${ic('link')}<span class="grow">Copy [[link]] to this note</span></div>
      <div class="row" data-act="noteDup">${ic('copy')}<span class="grow">Duplicate</span></div>
      <div class="row" data-act="noteDelete" style="color:var(--bad)">${ic('trash')}<span class="grow">Delete note</span></div></div>`);
  },
  copyWikilink: () => { $('#modal-root').innerHTML = ''; copy('[[' + noteTitle(noteById(tab().arg)) + ']]', 'Link copied'); },
  noteDup: async () => { $('#modal-root').innerHTML = ''; const o = noteById(tab().arg); const n = { ...o, id: newId(), title: noteTitle(o) + ' copy', created: undefined, updated: undefined, pinned: false }; S.notes.unshift(n); await persist(n); openNote(n.id); },
  noteExport: async () => {
    $('#modal-root').innerHTML = '';
    const d = await call('pickFolder', { title: 'Export the note as Markdown into…' }); if (!d) return;
    const c = await call('noteExport', { ids: [tab().arg], dir: d }); notice(`Exported ${c} note - that copy is not encrypted`, 'good');
  },
  exportAllNotes: async () => {
    if (!await confirmBox('Export all notes?', `Writes ${S.notes.length} notes as plain Markdown files (with folders) - <b>not encrypted</b>. Use it to move to another app or for a backup you keep somewhere safe.`, 'Pick folder')) return;
    const d = await call('pickFolder', { title: 'Export all notes into…' }); if (!d) return;
    const c = await call('noteExport', { ids: S.notes.map(n => n.id), dir: d }); notice(`Exported ${c} notes`, 'good');
  },
  noteDelete: async () => {
    $('#modal-root').innerHTML = '';
    const id = tab().arg;
    if (NS().confirmDelete && !await confirmBox('Delete this note?', 'It is removed from this PC and from paired phones on their next sync.', 'Delete', true)) return;
    await call('noteDelete', { id }); S.notes = S.notes.filter(n => n.id !== id); closeTab(S.active); renderSide();
  },
});

// ============================================================ import
ACT.importNotes = () => modal(`<h2>Import notes</h2>
  <p class="muted small">Everything imported goes straight into the encrypted vault. Pick files, a folder or a .zip:</p>
  <div class="list">
    <div class="row" data-act="importPick" data-arg="files">${ic('download')}<span class="grow"><b>Notesnook</b><div class="s">In Notesnook: Settings → Backup & export → Export all notes → Markdown. Pick the .zip.</div></span></div>
    <div class="row" data-act="importPick" data-arg="files">${ic('download')}<span class="grow"><b>Notion</b><div class="s">Settings → Export all workspace content → Markdown & CSV. Pick the .zip (zips inside zips are fine).</div></span></div>
    <div class="row" data-act="importPick" data-arg="folder">${ic('files')}<span class="grow"><b>Obsidian vault or any folder</b><div class="s">.md / .txt / .html files, folders kept. .obsidian and hidden folders are skipped.</div></span></div>
    <div class="row" data-act="importPick" data-arg="files">${ic('text')}<span class="grow"><b>Text, Markdown or HTML files</b><div class="s">Notepad .txt, .md, .html…</div></span></div>
  </div>`);
ACT.importPick = async kind => {
  $('#modal-root').innerHTML = '';
  const paths = kind === 'folder' ? [await call('pickFolder', { title: 'Folder of notes' })].filter(Boolean) : await call('pickFiles', { multi: true, title: 'Notes to import', filter: 'Notes and exports|*.zip;*.md;*.markdown;*.txt;*.html;*.htm|All files|*.*' });
  if (!paths.length) return;
  notice('Reading…');
  const r = await call('importScan', { paths });
  const td = new TurndownService({ headingStyle: 'atx', codeBlockStyle: 'fenced', bulletListMarker: '-' });
  const stamp = new Date().toISOString().slice(0, 10);
  const notes = r.files.map(f => convertImport(f, td, `Imported ${stamp}`)).filter(n => n.title || n.body);
  modal(`<h2>Import ${notes.length} note${notes.length === 1 ? '' : 's'}?</h2>
    <p class="muted small">Into the folder <b>Imported ${stamp}</b> (keeping their folders). ${r.skipped ? `${r.skipped} other files (images, attachments, CSV) were skipped.` : ''}</p>
    ${(r.notes || []).map(x => callout('warn', 'alert', '', esc(x))).join('')}
    <div class="list" style="max-height:240px;overflow:auto">${notes.slice(0, 60).map(n => `<div class="row static">${ic('text')}<span class="grow t">${esc(n.title)}</span><span class="faint small">${esc(n.folder.split('/').slice(1).join('/'))}</span></div>`).join('')}${notes.length > 60 ? `<div class="faint small" style="padding:6px 10px">…and ${notes.length - 60} more</div>` : ''}</div>
    <div class="btns" style="justify-content:flex-end"><button class="btn ghost" id="im-no">Cancel</button><button class="btn primary" id="im-ok" ${notes.length ? '' : 'disabled'}>Import</button></div>`, root => {
    root.querySelector('#im-no').onclick = () => root.innerHTML = '';
    root.querySelector('#im-ok').onclick = async () => {
      root.innerHTML = '';
      for (let i = 0; i < notes.length; i += 200) await call('notesSaveMany', { notes: notes.slice(i, i + 200) });
      S.notes = await call('notes');
      ACT.side('notes'); renderSide(); notice(`Imported ${notes.length} notes`, 'good');
    };
  });
};
function convertImport(f, td, base) {
  let text = f.text.replace(/^﻿/, '');
  let parts = f.path.split('/');
  let file = parts.pop();
  const clean = s => s.replace(/\s+[0-9a-f]{32}$/i, '').replace(/\s+[0-9a-f]{32}(?=\.\w+$)/i, '').trim(); // Notion ids
  parts = parts.map(clean).filter(Boolean);
  let title = clean(file.replace(/\.[^.]+$/, ''));
  let created = f.mtime, updated = f.mtime, tags = [];
  if (f.ext === '.html' || f.ext === '.htm') {
    const t = text.match(/<title[^>]*>([\s\S]*?)<\/title>/i); if (t) title = t[1].replace(/<[^>]+>/g, '').trim() || title;
    const body = text.match(/<body[^>]*>([\s\S]*)<\/body>/i)?.[1] ?? text;
    text = td.turndown(DOMPurify.sanitize(body, { FORBID_TAGS: ['style', 'script'] }));
  }
  const fm = text.match(/^---\r?\n([\s\S]*?)\r?\n---\r?\n?/);
  if (fm) {
    text = text.slice(fm[0].length);
    for (const line of fm[1].split(/\r?\n/)) {
      const m = line.match(/^(\w[\w-]*):\s*(.*)$/); if (!m) continue;
      const k = m[1].toLowerCase(), v = m[2].trim().replace(/^["']|["']$/g, '');
      if (k === 'title' && v) title = v;
      else if (k === 'tags' || k === 'tag') tags = v.replace(/^\[|\]$/g, '').split(/,\s*|\s+/).map(x => x.replace(/^#|["']/g, '').trim()).filter(Boolean);
      else if (/^(created|created_at|date|createdat)$/.test(k) && !isNaN(Date.parse(v))) created = Date.parse(v);
      else if (/^(updated|updated_at|modified|edited|updatedat)$/.test(k) && !isNaN(Date.parse(v))) updated = Date.parse(v);
    }
  }
  const h1 = text.match(/^\s*# (.+)\r?\n/);
  if (h1 && h1[1].trim().toLowerCase() === title.toLowerCase()) text = text.slice(h1[0].length);
  return { id: newId(), title, body: text.trim() + '\n', tags, folder: [base, ...parts].join('/'), created: created || Date.now(), updated: updated || Date.now() };
}

// ============================================================ lock screen + auto-lock
function renderLock(info) {
  document.documentElement.dataset.theme = info.boot?.theme || 'dark';
  $('#app').className = '';
  $('#app').innerHTML = `<div class="lockscreen drag">
    <div class="winbtns lock-win"><button data-act="win" data-arg="min">${ic('min')}</button><button data-act="win" data-arg="max">${ic('max')}</button><button class="close" data-act="win" data-arg="close">${ic('x')}</button></div>
    <div class="lock-card">
      <img src="pickaxe.svg" class="lock-logo" alt="">
      <h1>Bedrock is locked</h1>
      <p class="muted small">Your vault is encrypted on this PC. ${info.hasPassword ? 'Enter your Bedrock password.' : 'Windows can unlock it for your account.'}</p>
      ${info.hasPassword ? `<div class="pw" style="width:100%"><input class="in" id="lock-pw" type="password" placeholder="Password" autocomplete="off" style="height:42px;font-size:15px"></div>
        <button class="btn primary big" id="lock-go" style="width:100%;justify-content:center;margin-top:10px">${ic('unlock')}Unlock</button>` : ''}
      ${info.hasWindows ? `<button class="btn ${info.hasPassword ? 'ghost' : 'primary big'}" id="lock-win" style="width:100%;justify-content:center;margin-top:8px">${ic('shield')}Unlock with Windows</button>` : ''}
      <div id="lock-err" class="small" style="color:var(--bad);min-height:20px;margin-top:8px"></div>
    </div></div>`;
  const pw = $('#lock-pw'), err = $('#lock-err');
  const go2 = async (cmd, args) => {
    err.textContent = ''; $$('.lock-card .btn').forEach(b => b.disabled = true);
    try { await call(cmd, args); await boot(); }
    catch (e) { err.textContent = e.message.replace(/^LOCKED:/, ''); $$('.lock-card .btn').forEach(b => b.disabled = false); pw?.select(); }
  };
  if (pw) { pw.focus(); pw.onkeydown = e => { if (e.key === 'Enter') go2('unlock', { password: pw.value }); }; $('#lock-go').onclick = () => go2('unlock', { password: pw.value }); }
  $('#lock-win')?.addEventListener('click', () => go2('unlockWindows'));
}
ACT.lockNow = async () => { for (const [id, t] of saveTimers) { clearTimeout(t); const n = noteById(id); if (n) await call('noteSave', { note: n }); } saveTimers.clear(); await call('lock'); };
let lastActive = Date.now();
['mousemove', 'keydown', 'mousedown', 'wheel'].forEach(ev => document.addEventListener(ev, () => lastActive = Date.now(), { passive: true }));
setInterval(() => { const m = +S.settings?.autoLockMin || 0; if (S.unlocked && m > 0 && Date.now() - lastActive > m * 60000) { S.unlocked = false; ACT.lockNow(); } }, 15000);
wv?.addEventListener('message', async e => {
  const m = e.data;
  if (m.type === 'locked') { S.unlocked = false; $('#modal-root').innerHTML = ''; const d = await call('init'); renderLock(d); }
  else if (m.type === 'sync') syncEvent(m.event);
});

// ============================================================ phone (pairing with an animated link)
let pairing = null;
function syncEvent(ev) {
  if (ev.type === 'paired') {
    notice(`Paired with ${ev.device}`, 'good');
    if (pairing) pairing.paired = ev.device;
    call('syncState').then(s => { S.sync = s; if (tab().view === 'phone') rerender(); });
  } else if (ev.type === 'unpaired') {
    notice(`${ev.device} unpaired itself`);
    call('syncState').then(s => { S.sync = s; if (tab().view === 'phone') rerender(); });
  } else if (ev.type === 'peers') {
    call('peers').then(p => { S.peers = p; if (tab()?.view === 'phone') rerender(); });
  } else if (ev.type === 'notes') {
    if (ev.from) notice(`Notes updated from ${ev.from}`);
    call('notes').then(n => { const cur = tab()?.view === 'note' && document.activeElement?.closest?.('.cm-host'); S.notes = n; renderSide(); if (!cur && tab().view === 'note') rerender(); });
  } else if (ev.type === 'seen' && tab().view === 'phone') {
    const el = $('#link-anim'); el?.classList.add('ping'); setTimeout(() => el?.classList.remove('ping'), 900);
  }
}
// one quiet line about VPNs, only when something actually changes what works
function vpnNotice(net, set) {
  if (!net) return '';
  const v = net.vpns || [];
  if (net.pia && net.pia.state === 'Connected' && net.pia.allowLan === false)
    return callout('warn', 'alert', 'PIA is blocking your home network', `In PIA: Settings → Network → turn on <b>Allow LAN Traffic</b>, or set up the internet route below. Until then the phone can only reach this PC ${set.host ? 'through the internet route' : 'nowhere'}.`);
  if (v.length && !set.host)
    return callout('info', 'shield', `${esc(v[0].name)} is on`, 'Your home Wi-Fi still works. If your iPhone is on a VPN too (or away from home), it needs the internet route below. Both sides can stay on their VPNs.');
  return '';
}
VIEWS.phone = {
  title: 'Devices',
  render(t) {
    const st = S.sync || {}; const set = st.settings || {}; const f = t.f;
    if (!S.peers) { S.peers = []; call('peers').then(p => { S.peers = p; if (tab() === t) rerender(); }); }
    f.host ??= set.host || ''; f.port ??= set.port || 47615; f.extPort ??= set.extPort || ''; f.localPort ??= set.localPort || '';
    const all = st.devices || []; const devs = all.filter(d => d.kind !== 'pc'); const pcs = all.filter(d => d.kind === 'pc');
    const state = pairing?.paired ? 'done' : pairing ? 'wait' : devs.length ? 'linked' : 'idle';
    return `<div class="page">
      <div class="crumbs">${ic('phone')}Devices</div>
      <h1 class="title">Devices</h1>
      <p class="muted">Link as many phones and computers as you like - notes stay in step on all of them and every device sees every recording's info and hashes. The Bedrock iPhone app keeps your notes in sync, shows every rock, its hashes and share links, and checks files against the index. The link is end-to-end encrypted and pinned to this PC: the QR code carries this PC's certificate fingerprint, so nothing else can pose as it, not even on public Wi-Fi.</p>
      <div class="link-stage ${state}" id="link-anim">
        <div class="dev pc">${ic('drive')}<span>This PC</span></div>
        <div class="wire"><i></i><i></i><i></i><i></i><i></i><b class="lockbadge">${ic('lock')}</b></div>
        <div class="dev ph">${ic('phone')}<span>${esc(pairing?.paired || devs[0]?.name || 'iPhone')}</span></div>
        <div class="link-msg">${state === 'done' ? `${ic('check')} Connected to ${esc(pairing.paired)}` : state === 'wait' ? 'Waiting for your iPhone… open Bedrock on it and tap <b>Scan</b>' : state === 'linked' ? `${devs.length} phone${devs.length > 1 ? 's' : ''} paired · link ${st.running ? 'on' : 'off'}` : 'Not paired yet'}</div>
      </div>
      ${pairing && !pairing.paired ? `<div class="pair-box">
          <div class="qr qr-logo">${pairing.qr}<img src="pickaxe.svg" alt=""></div>
          <div style="flex:1;min-width:240px">
            <div class="lbl">1. Open Bedrock on the iPhone → Scan</div>
            <p class="small muted">The iPhone Camera works too: it offers to open the code in Bedrock. Code works once, until ${esc(pairing.until)}.</p>
            <div class="lbl">2. That's it</div>
            <p class="small muted"><b>Another computer?</b> Copy the pairing link below and paste it on that PC under Devices → Link a computer.</p>
            <p class="small muted">The device tries ${pairing.hosts.map(h => `<span class="mono">${esc(h.a)}:${h.p}</span>`).join(', ')} in that order.</p>
            <div class="btns"><button class="btn sm" data-act="copy" data-copy="${esc(pairing.link)}" data-what="Pairing link copied - paste it in the app if the camera can't scan">${ic('copy')}Copy pairing link</button><button class="btn sm ghost" data-act="pairNew">${ic('refresh')}New code</button><button class="btn sm ghost" data-act="pairCancel">Cancel</button></div>
          </div></div>` : `<div class="btns"><button class="btn primary big" data-act="pairNew">${ic('phone')}${devs.length ? 'Pair another phone' : 'Pair your iPhone'}</button>${st.running ? '' : `<button class="btn" data-act="syncOn">Turn the link on</button>`}</div>`}
      <h2>Phones</h2>
      ${devs.length ? `<div class="list">${devs.map(d => `<div class="row static">${ic('phone')}<div class="grow"><div class="t">${esc(d.name)}</div><div class="s">paired ${when(d.paired)} · last seen ${when(d.lastSeen)}</div></div><button class="btn sm danger" data-act="devForget" data-arg="${esc(d.id)}">Remove</button></div>`).join('')}</div>` : '<p class="muted small">None yet.</p>'}
      <h2>Computers</h2>
      <div class="list">
        ${S.peers.map(p => `<div class="row static">${ic('drive')}<div class="grow"><div class="t">${esc(p.name)} <span class="faint small">this PC links to it</span></div><div class="s">${p.error ? `<span style="color:var(--warn)">${esc(p.error)}</span>` : p.lastSync ? 'in sync · ' + when(p.lastSync) : 'not synced yet'}</div></div><button class="btn sm" data-act="peerSync">${ic('refresh')}Sync</button><button class="btn sm danger" data-act="peerRemove" data-arg="${esc(p.id)}">Remove</button></div>`).join('')}
        ${pcs.map(d => `<div class="row static">${ic('drive')}<div class="grow"><div class="t">${esc(d.name)} <span class="faint small">links to this PC</span></div><div class="s">paired ${when(d.paired)} · last seen ${when(d.lastSeen)}</div></div><button class="btn sm danger" data-act="devForget" data-arg="${esc(d.id)}">Remove</button></div>`).join('')}
        ${S.peers.length || pcs.length ? '' : '<p class="muted small">None yet.</p>'}
      </div>
      <div class="inrow" style="margin-top:10px"><input class="in mono" data-m="peerLink" value="${esc(f.peerLink || '')}" placeholder="Paste a pairing link from another PC (bedrock://pair?…)"><button class="btn" data-act="peerAdd">${ic('link')}Link a computer</button></div>
      <p class="small faint">On the other PC: Devices → ${esc('Pair your iPhone')} → Copy pairing link. Same encryption and pinning as phones. Videos stay where they were recorded; their info and hashes show up here.</p>
      <h2>How it connects</h2>
      <div class="flow-steps">
        <div><b>1</b><span>Pair once by scanning the QR. The code works once and expires in 10 minutes.</span></div>
        <div><b>2</b><span>Each time, the phone tries every path below at the same time and keeps the first one that answers.</span></div>
        <div><b>3</b><span>Every path is end-to-end encrypted and pinned to this PC's certificate. A VPN, Wi-Fi or tunnel in between can't read or fake anything.</span></div>
      </div>
      ${vpnNotice(st.net, set)}
      <div class="list">
        ${(st.net?.lan || []).map(ip => `<div class="row static">${ic('drive')}<div class="grow"><div class="t">Home Wi-Fi</div><div class="s mono">${esc(ip)}:${esc(set.port || 47615)}</div></div><span class="chip ${st.running ? 'good' : ''}">${st.running ? 'listening' : 'off'}</span></div>`).join('') || `<div class="row static">${ic('drive')}<div class="grow"><div class="t">Home Wi-Fi</div><div class="s">No home network found on this PC.</div></div></div>`}
        ${(st.net?.mesh || []).map(m => `<div class="row static">${ic('link')}<div class="grow"><div class="t">Mesh VPN <span class="faint small">${esc(m.name)}</span></div><div class="s mono">${esc(m.ip)}:${esc(set.port || 47615)}</div></div><span class="chip good">auto</span></div>`).join('')}
        <div class="row static">${ic('cloud')}<div class="grow"><div class="t">Internet route <span class="faint small">works from anywhere, with or without VPNs</span></div><div class="s mono">${set.host ? esc(set.host) + ':' + esc(set.extPort || set.port) + ' → this PC :' + esc(set.localPort || set.port) : 'not set'}</div></div>
          ${set.host ? `<button class="btn sm" data-act="routeTest">${ic('shield')}Test</button>` : ''}</div>
      </div>
      ${f.test ? callout(f.test.ok ? 'good' : 'warn', f.test.ok ? 'check' : 'alert', '', esc(f.test.why)) : ''}
      ${sw('linkOn', st.running, 'Phone link on', 'Listens for paired phones while Bedrock is open and unlocked. Anyone else gets no answer at all.')}
      <details class="adv" ${f.openAdv || !set.host ? '' : ''}><summary>Set up the internet route</summary>
        <p class="small muted">Point a tunnel or port forward at this PC, then enter where it's reachable. ${st.net?.playit ? `You already have <b>playit.gg</b>: add a <b>TCP</b> tunnel to <span class="mono">127.0.0.1:${esc(set.localPort || set.port || 47615)}</span> and paste its address below. It hides your home IP and works with PIA on.` : 'Options: playit.gg (hides your home IP, works through VPNs), a router port forward, or a VPN with port forwarding.'}</p>
        <div class="grid3">
          <div class="field"><label>Address</label><input class="in mono" data-m="host" value="${esc(f.host)}" placeholder="name.tun.ply.gg"></div>
          <div class="field"><label>Its port</label><input class="in mono" data-m="extPort" value="${esc(f.extPort)}" placeholder="43796"></div>
          <div class="field"><label>Arrives on this PC at port</label><input class="in mono" data-m="localPort" value="${esc(f.localPort)}" placeholder="${esc(f.port)}"></div>
        </div>
        <div class="field" style="max-width:220px"><label>Home Wi-Fi port</label><input class="in mono" data-m="port" value="${esc(f.port)}"></div>
        <div class="btns"><button class="btn" data-act="syncSave">${ic('check')}Save</button>${st.fingerprint ? `<span class="faint small mono" title="this PC's certificate fingerprint">${esc(st.fingerprint.slice(0, 16))}…</span>` : ''}</div>
      </details>
      <h2>Get the iPhone app</h2>
      <p class="small muted">Install it with SideStore. In SideStore, open Sources → + and add the Bedrock source link, or download the .ipa from the GitHub release and open it in SideStore. Details are in the README.</p>
    </div>`;
  },
};
Object.assign(ACT, {
  pairNew: async () => { pairing = await call('pairStart'); S.sync = pairing.state; rerender(); },
  pairCancel: () => { pairing = null; call('pairCancel'); rerender(); },
  syncOn: async () => { S.sync = await call('syncSettings', { enabled: true }); rerender(); },
  linkOn: async () => { S.sync = await call('syncSettings', { enabled: !S.sync?.running }); rerender(); },
  syncSave: async () => { const f = F(); S.sync = await call('syncSettings', { port: +f.port || 47615, host: (f.host || '').trim().replace(/^https?:\/\//, '').replace(/:\d+$/, ''), extPort: +f.extPort || 0, localPort: +f.localPort || 0 }); f.test = null; notice('Saved', 'good'); rerender(); },
  routeTest: async () => { const f = F(); f.test = { ok: false, why: 'Testing…' }; rerender(); f.test = await call('routeTest'); rerender(); },
  devForget: async id => { if (!await confirmBox('Remove this device?', 'It can\'t connect any more until you pair it again. Notes already on it stay there.', 'Remove', true)) return; S.sync = await call('deviceForget', { id }); rerender(); },
  peerAdd: async () => { const f = F(); const l = (f.peerLink || '').trim(); if (!l.startsWith('bedrock://pair')) throw new Error('Paste the pairing link from the other PC (it starts with bedrock://pair).'); notice('Linking…'); S.peers = await call('peerAdd', { link: l }); f.peerLink = ''; notice('Computer linked - syncing notes', 'good'); rerender(); },
  peerRemove: async id => { if (!await confirmBox('Unlink this computer?', 'Both PCs forget each other. Notes already synced stay on both.', 'Unlink', true)) return; S.peers = await call('peerRemove', { id }); rerender(); },
  peerSync: async () => { notice('Syncing…'); S.peers = await call('peerSync'); rerender(); },
});

// keys page: chains live here now
const _keysRender = VIEWS.keys.render;
VIEWS.keys.title = 'Keys & chains';
VIEWS.keys.render = t => _keysRender(t).replace('<h2>Move your mouse here</h2>', `<div class="cards"><div class="act-card" data-act="go" data-arg="chains"><div class="ic">${ic('link')}</div><b>Chains</b><span>Design, rate and export your encryption recipes.</span></div><div class="act-card" data-act="newChain"><div class="ic">${ic('plus')}</div><b>New chain</b><span>Start from the Russian default.</span></div></div><h2>Move your mouse here</h2>`);

// ============================================================ settings
VIEWS.settings = {
  title: 'Settings',
  render(t) {
    const f = t.f; f.s ??= { ...S.settings }; f.p ??= { ...PL() }; const s = f.s; const b = S.bench; const sec = S.security || {}; const o = NS();
    if (!f.temp) { f.temp = { items: [] }; call('tempList').then(r => { f.temp = r; if (tab() === t) rerender(); }); }
    const ok = (v, t2) => `<div class="kv"><span>${t2}</span><b style="color:${v ? 'var(--good)' : 'var(--text-3)'}">${v ? 'on' : 'off'}</b></div>`;
    const sel = (key, val, opts) => `<select class="in sm" data-m="${key}" style="width:auto;min-width:140px">${opts.map(([v, l]) => `<option value="${v}" ${String(val) === String(v) ? 'selected' : ''}>${l}</option>`).join('')}</select>`;
    return `<div class="page">
      <div class="crumbs">${ic('settings')}Settings</div>
      <h1 class="title">Settings</h1>
      <div class="set-nav">${['Look', 'Security', 'Notes', 'Disk', 'Uploads', 'Tools', 'About'].map(x => `<a class="link" data-act="jump" data-arg="${x}">${x}</a>`).join('')}</div>

      <h2 id="s-Look">Look</h2>
      <div class="seg">${[['dark', 'Dark'], ['light', 'Light'], ['mixed', 'Mixed']].map(([v, l]) => `<button class="${S.settings.theme === v ? 'on' : ''}" data-act="theme" data-arg="${v}">${l}</button>`).join('')}</div>

      <h2 id="s-Security">Security</h2>
      ${callout('good', 'lock', 'Everything Bedrock keeps on this PC is encrypted', 'Notes, the index, chains, settings, paired phones and cloud logins are sealed with your vault key (AES-256-GCM). They are only decrypted in Bedrock\'s memory while it is unlocked.')}
      <div class="card" style="margin:10px 0">
        <div class="lbl">App password</div>
        ${sec.vaultPassword ? `<p class="small muted">Bedrock asks for its password when it starts and after locking.${sec.vaultWindows ? ' Windows can also unlock it.' : ' Windows alone can\'t open it, so other programs running as you can\'t either.'}</p>
          <div class="btns"><button class="btn sm" data-act="pwSet">${ic('key')}Change password</button><button class="btn sm ghost" data-act="pwRemove">Remove password</button></div>`
        : `<p class="small muted">Right now Windows unlocks the vault for your account (no prompt). A password is stronger: then nothing else running as you can open the vault.</p><div class="btns"><button class="btn sm primary" data-act="pwSet">${ic('key')}Set a password</button></div>`}
      </div>
      <div class="inrow"><span style="flex:1">Lock when idle for</span>${sel('s.autoLockMin', s.autoLockMin, [[0, 'Never'], [5, '5 minutes'], [15, '15 minutes'], [30, '30 minutes'], [60, '1 hour']])}</div>
      ${sw('s.lockWithWindows', s.lockWithWindows, 'Lock when Windows locks', 'Win+L locks Bedrock too (needs an app password).')}
      ${sw('captureOn', S.settings.captureShield, 'Hide Bedrock from screenshots and screen recording', 'Screenshots and recordings (OBS, Discord, the Snipping Tool, Bedrock\'s own recorder) show a black box where Bedrock is.')}
      ${sw('s.clearTempOnExit', s.clearTempOnExit, 'Delete decrypted temp files when Bedrock closes')}
      <div class="card" style="margin:10px 0">
        <div class="lbl">Protection on Windows</div>
        ${ok(sec.selfDacl, 'Other programs can\'t read or write Bedrock\'s memory')}
        ${ok(sec.webviewProtected > 0, `Same for its ${sec.webviewProtected || 0} helper processes (where typing happens)`)}
        ${ok(sec.dllSearch && sec.imageLoad, 'Only system and Bedrock libraries can load')}
        ${ok(sec.extensionPoints, 'Injection points off (AppInit DLLs, global hooks)')}
        ${ok(sec.folderLocked, 'Data folder readable by you only')}
        ${ok(sec.rcloneEncrypted, 'Cloud logins encrypted')}
        ${sec.debugger ? `<div class="kv"><span style="color:var(--bad)">A debugger is attached to Bedrock right now</span></div>` : ''}
        <p class="small muted" style="margin-bottom:0">Honest limit: without a kernel driver, an administrator or kernel-level malware can still get in. This stops normal programs running as you, which is what most malware is.</p>
      </div>

      <h2 id="s-Notes">Notes</h2>
      <div class="set-grid">
        <span>Open notes in</span>${sel('n.mode', o.mode === 'edit' || o.mode === 'split' ? 'live' : o.mode, [['live', 'Live preview'], ['source', 'Source (plain Markdown)'], ['read', 'Reading view']])}
        <span>Font</span>${sel('n.font', o.font, [['sans', 'Sans (Inter)'], ['serif', 'Serif'], ['mono', 'Monospace']])}
        <span>Font size</span>${sel('n.fontSize', o.fontSize, [14, 15, 16, 17, 18, 20].map(x => [x, x + ' px']))}
        <span>Line spacing</span>${sel('n.lineHeight', o.lineHeight, [[1.45, 'Tight'], [1.65, 'Normal'], [1.85, 'Relaxed']])}
        <span>Line width</span>${sel('n.width', o.width, [['readable', 'Readable'], ['full', 'Full width']])}
        <span>Sort notes by</span>${sel('n.sort', o.sort, [['updated', 'Last edited'], ['created', 'Created'], ['title', 'Title']])}
        <span>Tab size</span>${sel('n.tabSize', o.tabSize, [[2, '2 spaces'], [4, '4 spaces']])}
        <span>New notes go in</span><input class="in sm" data-m="n.newFolder" value="${esc(o.newFolder || '')}" placeholder="the open note's folder">
      </div>
      <div class="card" style="margin:12px 0"><div class="lbl">Plugins</div>
        <p class="small muted" style="margin-top:0">Built into Bedrock and switched on or off here. Bedrock never runs downloaded plugin code, so nothing can reach into your encrypted vault.</p>
        ${PLUGINS.map(([k, l, d]) => sw('p.' + k, PL()[k], l, d)).join('')}
        <div class="grid2"><div class="field"><label>Templates folder</label><input class="in sm" data-m="n.templateFolder" value="${esc(o.templateFolder || 'Templates')}"></div><div class="field"><label>Daily notes folder</label><input class="in sm" data-m="n.dailyFolder" value="${esc(o.dailyFolder || 'Daily')}"></div></div>
      </div>
      ${sw('n.spellcheck', o.spellcheck, 'Spell check')}${sw('n.autoPair', o.autoPair, 'Auto-close brackets and quotes')}${sw('n.wordCount', o.wordCount, 'Word count in the status bar')}${sw('n.confirmDelete', o.confirmDelete, 'Ask before deleting a note')}
      <div class="btns"><button class="btn" data-act="saveNoteSettings">${ic('check')}Save note settings</button><button class="btn ghost" data-act="importNotes">${ic('download')}Import notes</button><button class="btn ghost" data-act="exportAllNotes">${ic('upload')}Export all as Markdown</button></div>
      <p class="small muted">Shortcuts: Ctrl+N new note · Ctrl+E edit/read · Ctrl+B bold · Ctrl+I italic · Ctrl+K link · Ctrl+Enter toggle task · Tab indent · Ctrl+Shift+F search · [[note]] links · #tags</p>

      <h2 id="s-Disk">Disk</h2>
      <div class="field"><label>Temp folder</label><div class="inrow"><input class="in mono" value="${esc(S.settings.tempDir)}" readonly><button class="btn" data-act="pickTemp">${ic('folderopen')}Change</button></div>
        <div class="hint">Where "Decrypt to temp" goes and where some uploads buffer. ${fmt(f.temp.free)} free there.</div></div>
      ${f.temp.items.length ? `<div class="list">${f.temp.items.map(x => `<div class="row static">${ic('file')}<div class="grow"><div class="t">${esc(x.name)}</div><div class="s">${fmt(x.size)} · ${when(x.time)}</div></div><button class="btn sm ghost" data-act="openPath" data-arg="${esc(x.path)}">Open</button><button class="ib sm" data-act="tempDel" data-arg="${esc(x.path)}">${ic('trash')}</button></div>`).join('')}</div>
        <div class="btns"><button class="btn danger" data-act="tempClear">${ic('trash')}Clear temp (${fmt(f.temp.items.reduce((a, x) => a + x.size, 0))})</button></div>` : '<p class="small muted">Temp is empty.</p>'}

      <h2 id="s-Uploads">Uploads</h2>
      ${sw('s.replaceOld', s.replaceOld, '"Update old files?" starts on', 'When you re-encrypt something, replace its old cloud copy by default.')}
      ${sw('s.notarize', s.notarize, 'Trusted timestamps for recordings start on')}
      <div class="field"><label>Timestamp server (RFC 3161)</label><input class="in mono" data-m="s.tsaUrl" value="${esc(s.tsaUrl)}"></div>
      <div class="btns"><button class="btn" data-act="saveSettings">${ic('check')}Save</button></div>

      <h2 id="s-Tools">Tools</h2>
      <div class="list">
        <div class="row static">${ic('cloud')}<span class="grow">rclone (clouds)</span>${S.tools.rclone ? '<span class="chip good">installed</span>' : `<button class="btn sm" data-act="install" data-arg="rclone">Install</button>`}</div>
        <div class="row static">${ic('film')}<span class="grow">ffprobe (recording checks)</span>${S.tools.ffprobe ? '<span class="chip good">installed</span>' : `<button class="btn sm" data-act="install" data-arg="ffmpeg">Install</button>`}</div>
      </div>
      ${b ? `<div class="grid2 small">${Object.entries(b.cipher || {}).map(([k, v]) => `<div class="kv"><span>${esc(cipherName(k))}</span><b>${v} MB/s</b></div>`).join('')}${Object.entries(b.mac || {}).map(([k, v]) => `<div class="kv"><span>${esc(k)}</span><b>${v} MB/s</b></div>`).join('')}</div><p class="small muted">Per core on this PC.</p>` : ''}
      <div class="btns"><button class="btn" data-act="rebench">${ic('refresh')}Measure speed again</button></div>

      <h2 id="s-About">About</h2>
      <p class="small muted">Bedrock 1.1 · .rock format v1 · data in <a class="link" data-act="reveal" data-arg="${esc(S.dataDir)}">${esc(S.dataDir)}</a>.</p>
    </div>`;
  },
  onInput(k) {
    const f = F();
    if (k.startsWith('p.')) { const pk = k.slice(2); const cur = PL(); cur[pk] = !!getPath(f, k); saveNotesSettings({ plugins: cur }).then(() => rerender()); return; }
    if (k.startsWith('s.')) S.settings[k.slice(2)] = getPath(f, k);
    if (k === 's.autoLockMin') call('settingsSave', { settings: { autoLockMin: +f.s.autoLockMin } });
    if (k === 's.lockWithWindows' || k === 's.clearTempOnExit') call('settingsSave', { settings: { [k.slice(2)]: !!getPath(f, k) } });
  },
};
Object.assign(ACT, {
  jump: x => $('#s-' + x)?.scrollIntoView({ behavior: 'smooth', block: 'start' }),
  captureOn: async () => { S.security = await call('captureShield', { on: !S.settings.captureShield }); S.settings.captureShield = !S.settings.captureShield; rerender(); },
  saveNoteSettings: async () => { const n = F().n || {}; const num = ['fontSize', 'lineHeight', 'tabSize']; const patch = {}; for (const [k, v] of Object.entries(n)) patch[k] = num.includes(k) ? +v : v; await saveNotesSettings(patch); F().n = {}; notice('Note settings saved', 'good'); rerender(); },
  pwSet: () => modal(`<h2>${S.security.vaultPassword ? 'Change' : 'Set'} the app password</h2>
    <p class="muted small">Asked when Bedrock starts and after it locks. At least 8 characters; a passphrase is best. <b>If you forget it and turn Windows unlock off, the vault can't be opened.</b></p>
    <div class="field"><label>New password</label><input class="in" type="password" id="np1" autocomplete="off"></div>
    <div class="field"><label>Again</label><input class="in" type="password" id="np2" autocomplete="off"></div>
    <div class="check" id="npw"><span class="bx"><svg viewBox="0 0 24 24">${I.check}</svg></span><span class="grow">Also let Windows unlock it (convenient, weaker)</span></div>
    <div id="np-err" class="small" style="color:var(--bad);min-height:18px"></div>
    <div class="btns" style="justify-content:flex-end"><button class="btn ghost" id="np-no">Cancel</button><button class="btn primary" id="np-ok">Save password</button></div>`, r => {
    let win = false; r.querySelector('#npw').onclick = () => { win = !win; r.querySelector('#npw').classList.toggle('on', win); };
    r.querySelector('#np-no').onclick = () => r.innerHTML = '';
    r.querySelector('#np1').focus();
    r.querySelector('#np-ok').onclick = async () => {
      const a = r.querySelector('#np1').value, b2 = r.querySelector('#np2').value;
      if (a !== b2) return r.querySelector('#np-err').textContent = "They don't match.";
      r.querySelector('#np-ok').disabled = true; r.querySelector('#np-err').textContent = '';
      try { S.security = await call('setPassword', { password: a, keepWindows: win }); r.innerHTML = ''; notice('App password set', 'good'); rerender(); }
      catch (e) { r.querySelector('#np-err').textContent = e.message; r.querySelector('#np-ok').disabled = false; }
    };
  }),
  pwRemove: async () => { if (!await confirmBox('Remove the app password?', 'Windows will unlock the vault for your account without asking.', 'Remove')) return; S.security = await call('removePassword'); rerender(); },
});

// ============================================================ boot
async function boot() {
  const d = await call('init');
  if (d.locked) { S.unlocked = false; return renderLock(d); }
  Object.assign(S, d); S.bench = d.settings.bench; S.unlocked = true;
  S.sideMode = S.settings.sideMode || 'notes';
  S.remotes = S.remotes || [];
  shell();
  S.tabs = [{ id: ++tabSeq, view: 'home', arg: null, f: {} }]; S.active = 0;
  renderTabs(); renderView(); renderSide(); renderStatus();
  if (S.sideMode === 'notes' && NS().openLast && S.notes.length) openLastNote();
  send('ready');
  call('remotes').then(r => { S.remotes = r; renderStatus(); if (['home', 'clouds', 'new', 'game'].includes(tab().view)) rerender(); }).catch(() => { });
}
COMMANDS.push(["Open today's note", () => ACT.dailyNote(), 'clock'], ['Insert template', () => pickTemplate(liveEd), 'copy'], ['Toggle focus mode', () => { const p = PL(); p.focus = !p.focus; saveNotesSettings({ plugins: p }).then(() => rerender()); }, 'eye']);
COMMANDS.push(['New note', () => ACT.newNote(), 'text'], ['Import notes (Notesnook, Notion, Obsidian…)', () => ACT.importNotes(), 'download'], ['Export all notes as Markdown', () => ACT.exportAllNotes(), 'upload'], ['Lock Bedrock', () => ACT.lockNow(), 'lock'], ['Pair a phone', () => { go('phone'); ACT.pairNew(); }, 'phone']);
boot().catch(e => { document.body.innerHTML = `<pre style="padding:30px;color:#f66">${esc(e.stack || e)}</pre>`; });

// ============================================================ right-click menus
function showMenu(x, y, items) {
  hideMenu();
  const m = document.createElement('div'); m.className = 'ctx-menu'; m.id = 'ctx-menu';
  m.innerHTML = items.map((it, i) => it === '-' ? '<div class="sep"></div>' : `<div class="mi ${it.danger ? 'danger' : ''} ${it.disabled ? 'off' : ''}" data-mi="${i}">${it.icon ? ic(it.icon) : '<span class="ic-sp"></span>'}<span class="grow">${esc(it.label)}</span>${it.hint ? `<span class="hint">${esc(it.hint)}</span>` : ''}</div>`).join('');
  document.body.appendChild(m);
  const r = m.getBoundingClientRect();
  m.style.left = Math.min(x, innerWidth - r.width - 8) + 'px'; m.style.top = Math.min(y, innerHeight - r.height - 8) + 'px';
  m.addEventListener('mousedown', e => e.preventDefault());
  m.addEventListener('click', e => { const el = e.target.closest('[data-mi]'); if (!el || el.classList.contains('off')) return; hideMenu(); Promise.resolve(items[+el.dataset.mi].run()).catch(fail); });
  setTimeout(() => { document.addEventListener('mousedown', hideMenuOutside, true); });
}
function hideMenuOutside(e) { if (!e.target.closest('#ctx-menu')) hideMenu(); }
function hideMenu() { document.getElementById('ctx-menu')?.remove(); document.removeEventListener('mousedown', hideMenuOutside, true); }
document.addEventListener('keydown', e => { if (e.key === 'Escape') hideMenu(); });
window.addEventListener('blur', hideMenu);

const editAll = async (list) => { for (let i = 0; i < list.length; i += 200) await call('notesSaveMany', { notes: list.slice(i, i + 200) }); S.notes = await call('notes'); renderSide(); if (tab().view === 'note') rerender(); };
function askText(title, label, value, list) {
  return new Promise(res => modal(`<h2>${esc(title)}</h2><div class="field"><label>${esc(label)}</label><input class="in" id="ask-in" value="${esc(value || '')}" ${list ? 'list="ask-list"' : ''}>${list ? `<datalist id="ask-list">${list.map(f => `<option value="${esc(f)}">`).join('')}</datalist>` : ''}</div><div class="btns" style="justify-content:flex-end"><button class="btn ghost" id="ask-no">Cancel</button><button class="btn primary" id="ask-ok">OK</button></div>`, r => {
    const inp = r.querySelector('#ask-in'); inp.focus(); inp.select();
    const ok = () => { const v = inp.value.trim(); r.innerHTML = ''; res(v); };
    r.querySelector('#ask-ok').onclick = ok; inp.onkeydown = e => { if (e.key === 'Enter') ok(); };
    r.querySelector('#ask-no').onclick = () => { r.innerHTML = ''; res(null); };
  }));
}
const allFolders = () => [...new Set([...NS().folders, ...S.notes.map(x => x.folder).filter(Boolean)])].sort();

function noteMenu(n) {
  return [
    { label: 'Open in new tab', icon: 'plus', run: () => { lastNote = n.id; go('note', n.id, { newTab: true }); } },
    { label: 'Rename', icon: 'text', run: () => { openNote(n.id); setTimeout(() => { const t = $('#note-title'); t?.focus(); t?.select(); }, 60); } },
    { label: 'Move to folder…', icon: 'files', run: async () => { const v = await askText('Move note', 'Folder (empty = top level)', n.folder, allFolders()); if (v === null) return; n.folder = v.replace(/^\/+|\/+$/g, ''); await persist(n); renderSide(); if (tab().arg === n.id) rerender(); } },
    { label: n.pinned ? 'Unpin' : 'Pin to top', icon: 'tag', run: async () => { n.pinned = !n.pinned; await persist(n); renderSide(); } },
    { label: 'Duplicate', icon: 'copy', run: async () => { const d = { ...n, id: newId(), title: noteTitle(n) + ' copy', created: undefined, updated: undefined, pinned: false }; S.notes.unshift(d); await persist(d); openNote(d.id); } },
    { label: 'Copy link', icon: 'link', hint: '[[ ]]', run: () => copy('[[' + noteTitle(n) + ']]', 'Link copied') },
    { label: 'Export as Markdown…', icon: 'upload', run: async () => { const d = await call('pickFolder', { title: 'Export the note into…' }); if (d) { await call('noteExport', { ids: [n.id], dir: d }); notice('Exported (that copy is not encrypted)', 'good'); } } },
    '-',
    { label: 'Delete', icon: 'trash', danger: true, run: async () => { if (NS().confirmDelete && !await confirmBox('Delete this note?', `"${esc(noteTitle(n))}" is removed here and from paired phones on their next sync.`, 'Delete', true)) return; await call('noteDelete', { id: n.id }); S.notes = S.notes.filter(x => x.id !== n.id); const ti = S.tabs.findIndex(t => t.view === 'note' && t.arg === n.id); if (ti >= 0) closeTab(ti); renderSide(); } },
  ];
}
function folderMenu(path) {
  const inside = S.notes.filter(n => (n.folder || '') === path || (n.folder || '').startsWith(path + '/'));
  return [
    { label: 'New note here', icon: 'plus', run: async () => { const n = { id: newId(), title: '', body: '', tags: [], folder: path }; S.notes.unshift(n); await persist(n); openNote(n.id, { focusTitle: true }); } },
    { label: 'New subfolder', icon: 'files', run: async () => { const v = await askText('New subfolder', 'Name', ''); if (!v) return; await saveNotesSettings({ folders: [...new Set([...NS().folders, path + '/' + v.replace(/\//g, '-')])] }); S.tree.closed['n:' + path] = false; renderSide(); } },
    { label: 'Rename folder…', icon: 'text', run: async () => {
      const v = await askText('Rename folder', 'New path', path); if (!v || v === path) return;
      const np = v.replace(/^\/+|\/+$/g, '');
      inside.forEach(n => n.folder = np + (n.folder || '').slice(path.length));
      await saveNotesSettings({ folders: NS().folders.map(f => f === path || f.startsWith(path + '/') ? np + f.slice(path.length) : f) });
      await editAll(inside);
    } },
    '-',
    { label: inside.length ? `Delete folder (move ${inside.length} notes up)` : 'Delete folder', icon: 'trash', danger: true, run: async () => {
      const parent = path.includes('/') ? path.slice(0, path.lastIndexOf('/')) : '';
      if (inside.length && !await confirmBox('Delete this folder?', `Its ${inside.length} note(s) move to ${parent ? '"' + esc(parent) + '"' : 'the top level'} - no note is deleted.`, 'Delete folder', true)) return;
      inside.forEach(n => n.folder = parent + (parent && (n.folder || '').length > path.length ? '/' : '') + (n.folder || '').slice(path.length + 1));
      await saveNotesSettings({ folders: NS().folders.filter(f => f !== path && !f.startsWith(path + '/')) });
      await editAll(inside);
    } },
  ];
}
function tagMenu(tag) {
  return [
    { label: `Show notes with #${tag}`, icon: 'search', run: () => ACT.tagFilter(tag) },
    { label: 'Rename tag…', icon: 'tag', run: async () => {
      const v = (await askText('Rename tag', `#${tag} becomes`, tag))?.replace(/^#/, ''); if (!v || v === tag) return;
      const re = new RegExp(`(^|\\s)#${tag.replace(/[.*+?^${}()|[\]\\/-]/g, '\\$&')}(?![\\p{L}\\p{N}_\\-/])`, 'gu');
      const hit = S.notes.filter(n => (n.tags || []).includes(tag) || re.test(n.body || ''));
      hit.forEach(n => { n.tags = (n.tags || []).map(x => x === tag ? v : x); n.body = (n.body || '').replace(re, `$1#${v}`); });
      await editAll(hit); notice(`Renamed in ${hit.length} note(s)`, 'good');
    } },
  ];
}
function editorMenu(isLive) {
  const ed = isLive ? liveEd : null, ta = $('#note-ed');
  const w = (a, b) => isLive ? ed.wrap(a, b) : (wrap(ta, a, b), ta.dispatchEvent(new Event('input')));
  const ins = t => isLive ? ed.insert(t) : (ta.setRangeText(t, ta.selectionStart, ta.selectionEnd, 'end'), ta.dispatchEvent(new Event('input')));
  const selText = () => isLive ? (s => s ? ed.text.slice(s.s, s.e) : '')(ed.sel()) : ta.value.slice(ta.selectionStart, ta.selectionEnd);
  return [
    { label: 'Cut', icon: 'copy', hint: 'Ctrl+X', disabled: !selText(), run: () => { call('copy', { text: selText() }); ins(''); } },
    { label: 'Copy', icon: 'copy', hint: 'Ctrl+C', disabled: !selText(), run: () => call('copy', { text: selText() }) },
    { label: 'Paste', icon: 'download', hint: 'Ctrl+V', run: async () => { const t = await call('clipGet'); if (t) ins(t.replace(/\r\n?/g, '\n')); } },
    '-',
    { label: 'Bold', icon: 'text', hint: 'Ctrl+B', run: () => w('**', '**') },
    { label: 'Italic', icon: 'text', hint: 'Ctrl+I', run: () => w('*', '*') },
    { label: 'Strikethrough', icon: 'text', hint: 'Ctrl+Shift+X', run: () => w('~~', '~~') },
    { label: 'Highlight', icon: 'text', run: () => w('==', '==') },
    { label: 'Code', icon: 'hash', run: () => w('`', '`') },
    { label: 'Link', icon: 'link', hint: 'Ctrl+K', run: () => w('[', '](url)') },
    '-',
    ...(isLive ? [
      { label: 'Toggle task', icon: 'check', hint: 'Ctrl+Enter', run: () => { const s = ed.sel(); if (s) ed.toggleTask(ed.pos(s.s).line); } },
      { label: 'Heading', icon: 'text', run: () => ed.linePrefix('## ') },
      { label: 'Quote', icon: 'text', run: () => ed.linePrefix('> ') },
      { label: 'Callout', icon: 'info', run: () => ed.linePrefix('> [!note] ') },
    ] : []),
    { label: 'Insert table', icon: 'layers', run: () => ins('\n| Column | Column |\n| --- | --- |\n|  |  |\n') },
    { label: "Insert today's date", icon: 'clock', run: () => ins(today()) },
    ...(PL().templates ? [{ label: 'Insert template…', icon: 'copy', run: () => pickTemplate(isLive ? ed : { insert: ins, root: ta }) }] : []),
  ];
}
function rockMenu(id) {
  const e = S.index.find(x => x.id === id); if (!e) return [];
  return [
    { label: 'Open', icon: 'file', run: () => go('entry', id) },
    { label: 'Open in new tab', icon: 'plus', run: () => go('entry', id, { newTab: true }) },
    { label: 'Copy Rock ID', icon: 'hash', run: () => copy(id, 'Rock ID copied') },
    ...(e.meta?.plainSha256 ? [{ label: 'Copy original SHA-256', icon: 'hash', run: () => copy(e.meta.plainSha256, 'Hash copied') }] : []),
    '-',
    { label: 'Forget (keep files)', icon: 'x', run: async () => { await call('entryForget', { id }); await refreshIndex(); } },
  ];
}
document.addEventListener('contextmenu', e => {
  e.preventDefault();
  const t = e.target;
  let items = null;
  const note = t.closest('.t-item[data-act="note"], .t-hit[data-act="note"], .row[data-act="note"]');
  const folder = t.closest('.t-folder[data-folder]');
  const tag = t.closest('.t-tag');
  const rock = t.closest('[data-act="entry"]');
  if (note) items = noteMenu(noteById(note.dataset.arg));
  else if (folder && S.sideMode === 'notes') items = folderMenu(folder.dataset.folder);
  else if (tag) items = tagMenu(tag.dataset.arg);
  else if (rock) items = rockMenu(rock.dataset.arg);
  else if (t.closest('#note-live') && liveEd) items = editorMenu(true);
  else if (t.closest('#note-ed')) items = editorMenu(false);
  else if (t.closest('#tree') && S.sideMode === 'notes') items = [{ label: 'New note', icon: 'plus', run: () => ACT.newNote() }, { label: 'New folder', icon: 'files', run: () => ACT.newFolder() }, { label: 'Import notes…', icon: 'download', run: () => ACT.importNotes() }];
  if (items?.length) showMenu(e.clientX, e.clientY, items);
});
