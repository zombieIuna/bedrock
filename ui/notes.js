'use strict';
// Notes, lock screen, phone pairing, settings - loaded after app.js (shares its globals).

// ============================================================ notes data
S.notes = [];
const NS = () => Object.assign({ fontSize: 16, lineHeight: 1.65, font: 'sans', width: 'readable', mode: 'edit', spellcheck: true, autoPair: true, sort: 'updated', confirmDelete: true, wordCount: true, newFolder: '', openLast: true, tabSize: 2, folders: [] }, S.settings.notes || {});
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
  const row = n => `<div class="t-item ${n.id === cur ? 'on' : ''}" draggable="true" data-act="note" data-arg="${n.id}" title="${esc(noteTitle(n))}">${ic(n.pinned ? 'tag' : 'text')}<span class="nm">${esc(noteTitle(n))}</span></div>`;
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
  for (const nt of S.notes) { let n = root; for (const p of (nt.folder || '').split('/').filter(Boolean)) n = n.kids[p] ||= { kids: {}, items: [] }; n.items.push(nt); }
  const node = (n, path) => Object.keys(n.kids).sort((a, b) => a.localeCompare(b)).map(k => {
    const p = path ? path + '/' + k : k; const c = n.kids[k]; const closed = S.tree.closed['n:' + p];
    return `<div class="t-folder ${closed ? 'closed' : ''}" data-act="fold" data-arg="n:${esc(p)}" data-folder="${esc(p)}">${ic('chev', 'chev')}<span class="nm">${esc(k)}</span><span class="meta">${countItems(c) || ''}</span></div>
      <div class="t-kids ${closed ? 'closed' : ''}">${node(c, p)}${sortNotes(c.items).map(row).join('')}</div>`;
  }).join('');
  const tags = {}; for (const n of S.notes) for (const t of tagsOf(n)) tags[t] = (tags[t] || 0) + 1;
  const tagKeys = Object.keys(tags).sort((a, b) => tags[b] - tags[a] || a.localeCompare(b)).slice(0, 60);
  el.innerHTML = node(root, '') + sortNotes(root.items).map(row).join('')
    + (tagKeys.length ? `<div class="t-sec">Tags</div><div class="t-tags">${tagKeys.map(t => `<span class="t-tag" data-act="tagFilter" data-arg="${esc(t)}">#${esc(t)} <i>${tags[t]}</i></span>`).join('')}</div>` : '');
}
// drag notes onto folders
document.addEventListener('dragstart', e => { const it = e.target.closest?.('.t-item[data-act="note"]'); if (it) { e.dataTransfer.setData('text/x-bedrock-note', it.dataset.arg); e.dataTransfer.effectAllowed = 'move'; } });
document.addEventListener('dragover', e => { if (e.dataTransfer.types.includes('text/x-bedrock-note') && e.target.closest('.t-folder,[data-folder-root]')) e.preventDefault(); }, true);
document.addEventListener('drop', async e => {
  const id = e.dataTransfer.getData('text/x-bedrock-note'); if (!id) return;
  const f = e.target.closest('.t-folder'); e.preventDefault(); e.stopImmediatePropagation();
  const n = noteById(id); if (!n) return;
  n.folder = f ? f.dataset.folder : ''; await persist(n); renderSide();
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
ACT.newNoteTitled = async title => { const n = { id: newId(), title, body: '', tags: [], folder: noteById(tab().arg)?.folder || '' }; S.notes.unshift(n); await persist(n); openNote(n.id); };

// ============================================================ note view
VIEWS.note = {
  title: t => noteById(t.arg) ? noteTitle(noteById(t.arg)) : 'Note',
  render(t) {
    const n = noteById(t.arg);
    if (!n) return `<div class="page"><h1 class="title">Note not found</h1><p class="muted">It may have been deleted.</p></div>`;
    const o = NS(); t.f.mode ??= o.mode;
    const mode = t.f.mode;
    const back = S.notes.filter(x => x.id !== n.id && (x.body || '').toLowerCase().includes('[[' + noteTitle(n).toLowerCase()));
    const folders = [...new Set([...o.folders, ...S.notes.map(x => x.folder).filter(Boolean)])].sort();
    const font = o.font === 'serif' ? '"Iowan Old Style", Georgia, serif' : o.font === 'mono' ? '"JetBrains Mono", "Cascadia Mono", Consolas, monospace' : 'inherit';
    return `<div class="page note-page ${o.width === 'full' ? 'full' : ''}" style="--nfs:${o.fontSize}px;--nlh:${o.lineHeight};--nff:${font}">
      <div class="note-bar"><div class="crumbs">${ic('text')}${esc(n.folder ? n.folder.split('/').join(' / ') : 'Notes')}</div><div class="grow"></div>
        <span class="faint small" id="note-saved">${n.updated ? 'Saved ' + when(new Date(n.updated).toISOString()) : ''}</span>
        <div class="seg">${[['edit', 'Edit'], ['split', 'Split'], ['read', 'Read']].map(([v, l]) => `<button class="${mode === v ? 'on' : ''}" data-act="noteMode" data-arg="${v}">${l}</button>`).join('')}</div>
        <button class="ib" data-act="noteMenu" title="More">${ic('settings')}</button></div>
      <input id="note-title" class="note-title" value="${esc(n.title || '')}" placeholder="Untitled" spellcheck="${o.spellcheck}">
      <div class="note-props">
        <span class="np">${ic('tag')}${(n.tags || []).map(x => `<span class="chip">#${esc(x)}<span class="cx" data-act="rmTag" data-arg="${esc(x)}">×</span></span>`).join('')}<input id="tag-in" class="tag-in" placeholder="add tag" spellcheck="false"></span>
        <span class="np">${ic('files')}<input id="folder-in" class="tag-in" list="folder-list" value="${esc(n.folder || '')}" placeholder="no folder" spellcheck="false" style="width:150px"><datalist id="folder-list">${folders.map(f => `<option value="${esc(f)}">`).join('')}</datalist></span>
        <span class="np faint">${ic('clock')}${n.created ? esc(full(new Date(n.created).toISOString())) : ''}</span>
        <span class="np link" data-act="pinNote">${n.pinned ? 'Unpin' : 'Pin'}</span>
      </div>
      <div class="note-body mode-${mode}">
        ${mode !== 'read' ? `<textarea id="note-ed" class="note-ed" spellcheck="${o.spellcheck}" placeholder="Start writing… Markdown works: # heading, **bold**, - [ ] task, [[another note]], #tag">${esc(n.body || '')}</textarea>` : ''}
        ${mode !== 'edit' ? `<div class="md" id="note-md">${mdHtml(n.body) || '<p class="faint">Empty note.</p>'}</div>` : ''}
      </div>
      ${back.length ? `<div class="backlinks"><div class="lbl">Linked from</div>${back.map(b => `<div class="row" data-act="note" data-arg="${b.id}">${ic('link')}<span class="grow t">${esc(noteTitle(b))}</span></div>`).join('')}</div>` : ''}
    </div>`;
  },
  after(t) {
    const n = noteById(t.arg); if (!n) return;
    const ti = $('#note-title'), ed = $('#note-ed'), md = $('#note-md');
    const grow = () => { if (ed && t.f.mode === 'edit') { ed.style.height = 'auto'; ed.style.height = ed.scrollHeight + 'px'; } };
    grow();
    ti.addEventListener('input', () => { n.title = ti.value; queueSave(n); renderTabs(); renderSide(); });
    ti.addEventListener('keydown', e => { if (e.key === 'Enter' || e.key === 'ArrowDown') { e.preventDefault(); ed?.focus(); } });
    const renderMd = debounce(() => { if (md) md.innerHTML = mdHtml(n.body) || '<p class="faint">Empty note.</p>'; }, 120);
    ed?.addEventListener('input', () => { n.body = ed.value; grow(); queueSave(n); renderMd(); wordCount(n); });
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
  noteMode: m => { tab().f.mode = m; rerender(); if (m !== 'read') setTimeout(() => $('#note-ed')?.focus()); },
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
  } else if (ev.type === 'notes') {
    call('notes').then(n => { const cur = tab().view === 'note' && document.activeElement?.id === 'note-ed'; S.notes = n; renderSide(); if (!cur && tab().view === 'note') rerender(); });
  } else if (ev.type === 'seen' && tab().view === 'phone') {
    const el = $('#link-anim'); el?.classList.add('ping'); setTimeout(() => el?.classList.remove('ping'), 900);
  }
}
VIEWS.phone = {
  title: 'Phone',
  render(t) {
    const st = S.sync || {}; const set = st.settings || {}; const f = t.f;
    f.host ??= set.host || ''; f.port ??= set.port || 47615; f.extPort ??= set.extPort || '';
    const devs = st.devices || [];
    const state = pairing?.paired ? 'done' : pairing ? 'wait' : devs.length ? 'linked' : 'idle';
    return `<div class="page">
      <div class="crumbs">${ic('phone')}Phone</div>
      <h1 class="title">Phone</h1>
      <p class="muted">The Bedrock iPhone app keeps your notes in sync, shows every rock, its hashes and share links, and checks files against the index. The link is end-to-end encrypted and pinned to this PC: the QR code carries this PC's certificate fingerprint, so nothing else can pose as it, not even on public Wi-Fi.</p>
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
            <p class="small muted">The phone tries ${pairing.hosts.map(h => `<span class="mono">${esc(h.a)}:${h.p}</span>`).join(', ')} in that order.</p>
            <div class="btns"><button class="btn sm" data-act="copy" data-copy="${esc(pairing.link)}" data-what="Pairing link copied - paste it in the app if the camera can't scan">${ic('copy')}Copy pairing link</button><button class="btn sm ghost" data-act="pairNew">${ic('refresh')}New code</button><button class="btn sm ghost" data-act="pairCancel">Cancel</button></div>
          </div></div>` : `<div class="btns"><button class="btn primary big" data-act="pairNew">${ic('phone')}${devs.length ? 'Pair another phone' : 'Pair your iPhone'}</button>${st.running ? '' : `<button class="btn" data-act="syncOn">Turn the link on</button>`}</div>`}
      <h2>Paired phones</h2>
      ${devs.length ? `<div class="list">${devs.map(d => `<div class="row static">${ic('phone')}<div class="grow"><div class="t">${esc(d.name)}</div><div class="s">paired ${when(d.paired)} · last seen ${when(d.lastSeen)}</div></div><button class="btn sm danger" data-act="devForget" data-arg="${esc(d.id)}">Remove</button></div>`).join('')}</div>` : '<p class="muted small">None yet.</p>'}
      <h2>How the phone reaches this PC</h2>
      ${sw('linkOn', st.running, 'Phone link on', 'Listens for paired phones while Bedrock is open and unlocked. A locked Bedrock answers nothing but "locked".')}
      <div class="grid2">
        <div class="field"><label>Port on this PC</label><input class="in mono" data-m="port" value="${esc(f.port)}"><div class="hint">Home Wi-Fi: ${(st.lan || []).map(x => `<span class="mono">${esc(x)}</span>`).join(', ') || 'no network found'}</div></div>
        <div class="field"><label>Your own domain or IP (optional)</label><input class="in mono" data-m="host" value="${esc(f.host)}" placeholder="yourname.duckdns.org"><div class="hint">For when you're away from home.</div></div>
        <div class="field"><label>Port the internet uses (optional)</label><input class="in mono" data-m="extPort" value="${esc(f.extPort)}" placeholder="same as above"><div class="hint">A router or VPN forwarded port that reaches this PC's port.</div></div>
      </div>
      ${callout('info', 'shield', 'Using your own domain and ports is safe here', 'The connection is TLS with the certificate pinned from the QR code, and every request needs that phone\'s own token. Anyone else who reaches the port gets nothing but "pair first". Windows may ask about the firewall the first time: allow it for the networks you use.')}
      <div class="btns"><button class="btn" data-act="syncSave">${ic('check')}Save</button>${st.fingerprint ? `<span class="faint small mono" title="certificate fingerprint">${esc(st.fingerprint.slice(0, 16))}…</span>` : ''}</div>
      <h2>Get the iPhone app</h2>
      <p class="small muted">Install it with SideStore. In SideStore, open Sources → + and add the Bedrock source link, or download the .ipa from the GitHub release and open it in SideStore. Details are in the README.</p>
    </div>`;
  },
};
Object.assign(ACT, {
  pairNew: async () => { pairing = await call('pairStart'); S.sync = pairing.state; rerender(); },
  pairCancel: () => { pairing = null; rerender(); },
  syncOn: async () => { S.sync = await call('syncSettings', { enabled: true }); rerender(); },
  linkOn: async () => { S.sync = await call('syncSettings', { enabled: !S.sync?.running }); rerender(); },
  syncSave: async () => { const f = F(); S.sync = await call('syncSettings', { port: +f.port || 47615, host: (f.host || '').trim(), extPort: +f.extPort || 0 }); notice('Saved', 'good'); rerender(); },
  devForget: async id => { if (!await confirmBox('Remove this phone?', 'It can\'t connect any more until you pair it again. Notes already on it stay there.', 'Remove', true)) return; S.sync = await call('deviceForget', { id }); rerender(); },
});

// keys page: chains live here now
const _keysRender = VIEWS.keys.render;
VIEWS.keys.title = 'Keys & chains';
VIEWS.keys.render = t => _keysRender(t).replace('<h2>Move your mouse here</h2>', `<div class="cards"><div class="act-card" data-act="go" data-arg="chains"><div class="ic">${ic('link')}</div><b>Chains</b><span>Design, rate and export your encryption recipes.</span></div><div class="act-card" data-act="newChain"><div class="ic">${ic('plus')}</div><b>New chain</b><span>Start from the Russian default.</span></div></div><h2>Move your mouse here</h2>`);

// ============================================================ settings
VIEWS.settings = {
  title: 'Settings',
  render(t) {
    const f = t.f; f.s ??= { ...S.settings }; const s = f.s; const b = S.bench; const sec = S.security || {}; const o = NS();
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
      ${sw('captureOn', S.settings.captureShield, 'Hide Bedrock from screenshots and screen recording', 'Other apps (including OBS and the Snipping Tool) capture a blank window instead.')}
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
        <span>Open notes in</span>${sel('n.mode', o.mode, [['edit', 'Edit'], ['split', 'Split (edit + preview)'], ['read', 'Reading view']])}
        <span>Font</span>${sel('n.font', o.font, [['sans', 'Sans (Inter)'], ['serif', 'Serif'], ['mono', 'Monospace']])}
        <span>Font size</span>${sel('n.fontSize', o.fontSize, [14, 15, 16, 17, 18, 20].map(x => [x, x + ' px']))}
        <span>Line spacing</span>${sel('n.lineHeight', o.lineHeight, [[1.45, 'Tight'], [1.65, 'Normal'], [1.85, 'Relaxed']])}
        <span>Line width</span>${sel('n.width', o.width, [['readable', 'Readable'], ['full', 'Full width']])}
        <span>Sort notes by</span>${sel('n.sort', o.sort, [['updated', 'Last edited'], ['created', 'Created'], ['title', 'Title']])}
        <span>Tab size</span>${sel('n.tabSize', o.tabSize, [[2, '2 spaces'], [4, '4 spaces']])}
        <span>New notes go in</span><input class="in sm" data-m="n.newFolder" value="${esc(o.newFolder || '')}" placeholder="the open note's folder">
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
COMMANDS.push(['New note', () => ACT.newNote(), 'text'], ['Import notes (Notesnook, Notion, Obsidian…)', () => ACT.importNotes(), 'download'], ['Export all notes as Markdown', () => ACT.exportAllNotes(), 'upload'], ['Lock Bedrock', () => ACT.lockNow(), 'lock'], ['Pair a phone', () => { go('phone'); ACT.pairNew(); }, 'phone']);
boot().catch(e => { document.body.innerHTML = `<pre style="padding:30px;color:#f66">${esc(e.stack || e)}</pre>`; });
