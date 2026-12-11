'use strict';
// Live-preview Markdown editor (Obsidian-style): one <div class="ln"> per line. Every line is rendered with its
// Markdown marks wrapped in <span class="mk">, and those marks are only visible on the line you're on, so the
// text stays exactly what you typed (textContent == the raw line) while the rest of the note looks formatted.
// Typing inside a line is native (fast); anything that changes the line structure goes through the model.

const LV_TAG = /(^|\s)#([\p{L}\p{N}_\-/]+)/gu;

function lvInline(t) {
  // tokens: `code`, **bold**, ~~strike~~, ==mark==, *em*/_em_, [[link|label]], [text](url), #tag
  let o = '', i = 0;
  const re = /(`[^`\n]+`)|(\*\*[^*\n]+\*\*)|(~~[^~\n]+~~)|(==[^=\n]+==)|(\*[^*\s][^*\n]*\*|_[^_\s][^_\n]*_)|(\[\[[^\]\n]+\]\])|(\[[^\]\n]+\]\([^)\s]+\))|((?:^|\s)#[\p{L}\p{N}_\-/]+)/gu;
  let m;
  while ((m = re.exec(t))) {
    o += esc(t.slice(i, m.index)); const x = m[0];
    if (m[1]) o += `<span class="mk">\`</span><code>${esc(x.slice(1, -1))}</code><span class="mk">\`</span>`;
    else if (m[2]) o += `<span class="mk">**</span><b>${esc(x.slice(2, -2))}</b><span class="mk">**</span>`;
    else if (m[3]) o += `<span class="mk">~~</span><s>${esc(x.slice(2, -2))}</s><span class="mk">~~</span>`;
    else if (m[4]) o += `<span class="mk">==</span><mark>${esc(x.slice(2, -2))}</mark><span class="mk">==</span>`;
    else if (m[5]) o += `<span class="mk">${x[0]}</span><i>${esc(x.slice(1, -1))}</i><span class="mk">${x[0]}</span>`;
    else if (m[6]) { const inner = x.slice(2, -2); const [tgt, lab] = inner.split('|'); o += lab ? `<span class="mk">[[${esc(tgt)}|</span><a class="wl" data-wl="${esc(tgt.trim())}">${esc(lab)}</a><span class="mk">]]</span>` : `<span class="mk">[[</span><a class="wl" data-wl="${esc(tgt.trim())}">${esc(tgt)}</a><span class="mk">]]</span>`; }
    else if (m[7]) { const k = x.indexOf(']('); o += `<span class="mk">[</span><a class="ext" data-url="${esc(x.slice(k + 2, -1))}">${esc(x.slice(1, k))}</a><span class="mk">](${esc(x.slice(k + 2, -1))})</span>`; }
    else if (m[8]) { const sp = x.startsWith('#') ? '' : x[0]; o += esc(sp) + `<a class="tag" data-tag="${esc(x.slice(sp.length + 1))}">${esc(x.slice(sp.length))}</a>`; }
    i = m.index + x.length;
  }
  return o + esc(t.slice(i));
}

function lvLine(raw, inCode, plugins) {
  if (/^\s*```/.test(raw)) return { cls: 'ln fence', html: `<span class="mk">${esc(raw)}</span>` || '<br>' };
  if (inCode) return { cls: 'ln code', html: esc(raw) || '<br>' };
  if (!raw) return { cls: 'ln', html: '<br>' };
  let m;
  if ((m = raw.match(/^(#{1,6})(\s+)(.*)$/))) return { cls: 'ln h' + m[1].length, html: `<span class="mk">${m[1]}${m[2]}</span>${lvInline(m[3])}` };
  if (/^\s*(---|\*\*\*|___)\s*$/.test(raw)) return { cls: 'ln hr', html: `<span class="mk">${esc(raw)}</span>` };
  if ((m = raw.match(/^(\s*)([-*+] )\[( |x|X)\](\s?)(.*)$/))) {
    const done = m[3] !== ' ';
    return { cls: 'ln li task' + (done ? ' done' : ''), html: `${esc(m[1])}<span class="mk">${m[2]}</span><span class="cb" contenteditable="false" data-cb="1"></span><span class="mk">[${m[3]}]</span>${esc(m[4])}<span class="tx">${lvInline(m[5])}</span>`, indent: m[1].length };
  }
  if ((m = raw.match(/^(\s*)([-*+] )(.*)$/))) return { cls: 'ln li', html: `${esc(m[1])}<span class="mk bul">${m[2]}</span>${lvInline(m[3])}`, indent: m[1].length };
  if ((m = raw.match(/^(\s*)(\d+[.)] )(.*)$/))) return { cls: 'ln ol', html: `${esc(m[1])}<span class="num">${esc(m[2])}</span>${lvInline(m[3])}` };
  if ((m = raw.match(/^(>\s?)(\[!(\w+)\][+-]?\s*)?(.*)$/))) {
    if (m[2] && plugins.callouts) return { cls: 'ln quote callout c-' + m[3].toLowerCase(), html: `<span class="mk">${esc(m[1])}${esc(m[2])}</span><b class="ctl">${esc(m[4] || m[3])}</b>` };
    return { cls: 'ln quote', html: `<span class="mk">${esc(m[1] + (m[2] || ''))}</span>${lvInline(m[4])}` };
  }
  return { cls: 'ln', html: lvInline(raw) };
}

class LiveEditor {
  constructor(root, text, opts) {
    this.root = root; this.opts = opts; this.lines = (text || '').split('\n');
    this.active = -1; this.undo = []; this.redo = []; this.lastPush = 0; this.sug = null;
    root.contentEditable = 'true';
    this.renderAll();
    root.addEventListener('beforeinput', e => this.beforeInput(e));
    root.addEventListener('input', () => this.afterInput());
    root.addEventListener('keydown', e => this.key(e));
    root.addEventListener('mousedown', e => this.mouse(e));
    root.addEventListener('click', e => this.click(e));
    root.addEventListener('paste', e => { e.preventDefault(); const t = e.clipboardData.getData('text/plain'); this.insert(t.replace(/\r\n?/g, '\n')); });
    root.addEventListener('copy', e => this.copy(e, false));
    root.addEventListener('cut', e => this.copy(e, true));
    root.addEventListener('blur', () => { this.hideSug(); this.setActive(-1); });
    this.onSel = () => { if (document.activeElement === root) this.syncActive(); };
    document.addEventListener('selectionchange', this.onSel);
  }
  destroy() { document.removeEventListener('selectionchange', this.onSel); this.hideSug(); }
  get text() { return this.lines.join('\n'); }

  // ---------- rendering ----------
  ctx() { const c = []; let inCode = false; for (const l of this.lines) { c.push(inCode && !/^\s*```/.test(l)); if (/^\s*```/.test(l)) inCode = !inCode; } return c; }
  lineEl(i) { return this.root.children[i]; }
  renderAll() {
    const c = this.ctx();
    this.root.innerHTML = this.lines.map((l, i) => { const r = lvLine(l, c[i], this.opts.plugins); return `<div class="${r.cls}${i === this.active ? ' act' : ''}"${r.indent ? ` style="--ind:${r.indent}"` : ''}>${r.html}</div>`; }).join('');
  }
  renderLine(i, c) {
    const el = this.lineEl(i); if (!el) return;
    const r = lvLine(this.lines[i], c[i], this.opts.plugins);
    el.className = r.cls + (i === this.active ? ' act' : '');
    el.style.cssText = r.indent ? `--ind:${r.indent}` : '';
    el.innerHTML = r.html;
  }
  restyle(i, c) { // class only - keeps the caret where it is
    const el = this.lineEl(i); if (!el) return;
    const r = lvLine(this.lines[i], c[i], this.opts.plugins);
    el.className = r.cls + (i === this.active ? ' act' : '');
  }
  setActive(i) {
    if (i === this.active) return;
    const prev = this.active; this.active = i;
    const c = this.ctx();
    if (prev >= 0 && prev < this.lines.length) this.renderLine(prev, c); // re-render the line you left: formatted
    if (i >= 0) this.lineEl(i)?.classList.add('act');
    if (this.opts.plugins.focus) this.root.classList.toggle('focusing', i >= 0);
  }
  syncActive() { const s = this.sel(); if (s) this.setActive(this.pos(s.e).line); }

  // ---------- positions: global offset <-> (line, column) ----------
  pos(g) { let l = 0; while (l < this.lines.length - 1 && g > this.lines[l].length) { g -= this.lines[l].length + 1; l++; } return { line: l, col: Math.min(g, this.lines[l].length) }; }
  glob(line, col) { let g = 0; for (let i = 0; i < line; i++) g += this.lines[i].length + 1; return g + col; }
  colOf(node, off) {
    let el = node.nodeType === 1 ? node : node.parentNode;
    while (el && el.parentNode !== this.root) el = el.parentNode;
    if (!el) return null;
    const line = [...this.root.children].indexOf(el);
    const r = document.createRange(); r.setStart(el, 0);
    try { r.setEnd(node, off); } catch { return { line, col: 0 }; }
    return { line, col: Math.min(r.toString().length, this.lines[line]?.length ?? 0) };
  }
  sel() {
    const s = getSelection(); if (!s.rangeCount || !this.root.contains(s.anchorNode)) return null;
    const a = this.colOf(s.anchorNode, s.anchorOffset), f = this.colOf(s.focusNode, s.focusOffset);
    if (!a || !f || a.line < 0 || f.line < 0) return null;
    const ga = this.glob(a.line, a.col), gf = this.glob(f.line, f.col);
    return { s: Math.min(ga, gf), e: Math.max(ga, gf) };
  }
  place(g) {
    const { line, col } = this.pos(g); const el = this.lineEl(line); if (!el) return;
    const w = document.createTreeWalker(el, NodeFilter.SHOW_TEXT); let n, left = col, done = false;
    const r = document.createRange();
    while ((n = w.nextNode())) { if (n.parentNode.closest?.('[data-cb]')) continue; if (left <= n.length) { r.setStart(n, left); done = true; break; } left -= n.length; }
    if (!done) { r.selectNodeContents(el); r.collapse(false); }
    r.collapse(true);
    const s = getSelection(); s.removeAllRanges(); s.addRange(r);
    this.setActive(line);
  }

  // ---------- model edits ----------
  snapshot() { const s = this.sel() || { s: 0, e: 0 }; return { t: this.text, s: s.s }; }
  push(force) { const now = Date.now(); if (force || now - this.lastPush > 700) { this.undo.push(this.snapshot()); if (this.undo.length > 300) this.undo.shift(); this.redo = []; } this.lastPush = now; }
  replace(s, e, ins, caret) {
    this.push(true);
    const t = this.text; const nt = t.slice(0, s) + ins + t.slice(e);
    this.lines = nt.split('\n'); this.active = -1;
    this.renderAll(); this.place(caret ?? s + ins.length);
    this.changed();
  }
  setText(t, caret) { this.lines = t.split('\n'); this.active = -1; this.renderAll(); if (caret != null) this.place(caret); }
  insert(ins) { const s = this.sel() || { s: this.text.length, e: this.text.length }; this.replace(s.s, s.e, ins); }
  changed() { this.opts.onChange(this.text); this.suggest(); }

  beforeInput(e) {
    const t = e.inputType; const s = this.sel(); if (!s) return;
    const a = this.pos(s.s), b = this.pos(s.e);
    const multi = a.line !== b.line;
    if (t === 'historyUndo' || t === 'historyRedo') { e.preventDefault(); return t === 'historyUndo' ? this.doUndo() : this.doRedo(); }
    if (t === 'insertParagraph' || t === 'insertLineBreak') { e.preventDefault(); return this.enter(s); }
    if (t === 'insertFromPaste' || t === 'insertFromDrop' || t === 'insertReplacementText') { e.preventDefault(); return this.replace(s.s, s.e, (e.dataTransfer?.getData('text/plain') || e.data || '').replace(/\r\n?/g, '\n')); }
    if (t.startsWith('delete')) {
      if (multi || s.s !== s.e) { if (multi) { e.preventDefault(); return this.replace(s.s, s.e, ''); } return; }
      if (t.includes('Backward') && a.col === 0) { e.preventDefault(); if (s.s > 0) this.replace(s.s - 1, s.s, ''); return; }
      if (t.includes('Forward') && a.col === this.lines[a.line].length) { e.preventDefault(); if (s.e < this.text.length) this.replace(s.e, s.e + 1, '', s.e); return; }
      this.push(false); return;
    }
    if (t === 'insertText') {
      if (multi) { e.preventDefault(); return this.replace(s.s, s.e, e.data || ''); }
      // auto-close pairs
      const pairs = { '(': ')', '[': ']', '{': '}', '`': '`', '"': '"' };
      if (this.opts.autoPair && pairs[e.data]) { const nx = this.lines[a.line][a.col] || ''; if (s.s !== s.e || /[\s)\]}]|^$/.test(nx)) { e.preventDefault(); const mid = this.text.slice(s.s, s.e); return this.replace(s.s, s.e, e.data + mid + pairs[e.data], s.s + 1 + mid.length); } }
      if (this.opts.autoPair && Object.values(pairs).includes(e.data) && s.s === s.e && this.lines[a.line][a.col] === e.data) { e.preventDefault(); return this.place(s.s + 1); }
      this.push(false);
    }
  }
  afterInput() {
    // a native edit inside one line: read that line back, restyle without touching the caret
    const kids = this.root.children;
    if (kids.length !== this.lines.length || [...this.root.childNodes].some(n => n.nodeType !== 1 || n.tagName !== 'DIV')) {
      const t = [...this.root.childNodes].map(n => n.textContent).join('\n');
      const caret = this.sel()?.s ?? t.length;
      this.setText(t, caret); return this.changed();
    }
    const s = this.sel(); const line = s ? this.pos(s.s).line : this.active;
    const before = this.ctx().join();
    if (line >= 0) this.lines[line] = kids[line].textContent.replace(/​/g, '');
    const c = this.ctx();
    if (c.join() !== before) c.forEach((_, i) => i === line ? this.restyle(i, c) : this.renderLine(i, c));
    else if (line >= 0) this.restyle(line, c);
    this.changed();
  }
  enter(s) {
    const { line, col } = this.pos(s.s); const raw = this.lines[line]; const head = raw.slice(0, col);
    const m = head.match(/^(\s*)([-*+] \[[ xX]\] |[-*+] |(\d+)([.)]) |> )/);
    if (m && s.s === s.e) {
      if (raw.trim() === m[2].trim()) return this.replace(this.glob(line, 0), this.glob(line, raw.length), ''); // empty item ends the list
      let next = m[2].replace(/\[[xX]\]/, '[ ]'); if (m[3]) next = (+m[3] + 1) + m[4] + ' ';
      return this.replace(s.s, s.e, '\n' + m[1] + next);
    }
    if (/^\s*```\w*$/.test(raw) && col === raw.length && !this.ctx()[line]) { const ind = raw.match(/^\s*/)[0]; return this.replace(s.s, s.e, '\n' + ind + '\n' + ind + '```', s.s + 1 + ind.length); }
    this.replace(s.s, s.e, '\n');
  }
  copy(e, cut) { const s = this.sel(); if (!s || s.s === s.e) return; e.preventDefault(); e.clipboardData.setData('text/plain', this.text.slice(s.s, s.e)); if (cut) this.replace(s.s, s.e, ''); }
  doUndo() { if (!this.undo.length) return; this.redo.push(this.snapshot()); const u = this.undo.pop(); this.setText(u.t, u.s); this.opts.onChange(this.text); }
  doRedo() { if (!this.redo.length) return; this.undo.push(this.snapshot()); const u = this.redo.pop(); this.setText(u.t, u.s); this.opts.onChange(this.text); }

  wrap(a, b) { const s = this.sel(); if (!s) return; const mid = this.text.slice(s.s, s.e); this.replace(s.s, s.e, a + mid + b, mid ? s.s + a.length + mid.length + b.length : s.s + a.length); }
  linePrefix(p) { // toggle a prefix (heading, quote, task...) on the current line
    const s = this.sel(); if (!s) return; const { line } = this.pos(s.s); const raw = this.lines[line];
    const stripped = raw.replace(/^(#{1,6}\s+|>\s?|[-*+] \[[ xX]\] |[-*+] |\d+[.)] )/, '');
    const nl = raw.startsWith(p) ? stripped : p + stripped;
    this.replace(this.glob(line, 0), this.glob(line, raw.length), nl, this.glob(line, 0) + nl.length);
  }
  toggleTask(line) {
    const raw = this.lines[line]; let nl;
    if (/^\s*[-*+] \[ \]/.test(raw)) nl = raw.replace('[ ]', '[x]');
    else if (/^\s*[-*+] \[[xX]\]/.test(raw)) nl = raw.replace(/\[[xX]\]/, '[ ]');
    else nl = raw.replace(/^(\s*)([-*+] )?/, (m0, ind, b) => ind + (b || '- ') + '[ ] ');
    const keep = this.sel();
    this.replace(this.glob(line, 0), this.glob(line, raw.length), nl, keep ? keep.s + (nl.length - raw.length) : undefined);
  }

  key(e) {
    if (this.sug && this.sugKey(e)) return;
    const k = e.key.toLowerCase();
    if (e.ctrlKey && !e.shiftKey && k === 'z') { e.preventDefault(); return this.doUndo(); }
    if (e.ctrlKey && (k === 'y' || (e.shiftKey && k === 'z'))) { e.preventDefault(); return this.doRedo(); }
    if (e.ctrlKey && k === 'b') { e.preventDefault(); return this.wrap('**', '**'); }
    if (e.ctrlKey && k === 'i') { e.preventDefault(); return this.wrap('*', '*'); }
    if (e.ctrlKey && k === 'k') { e.preventDefault(); return this.wrap('[', '](url)'); }
    if (e.ctrlKey && e.shiftKey && k === 'x') { e.preventDefault(); return this.wrap('~~', '~~'); }
    if (e.ctrlKey && k === 'enter') { e.preventDefault(); const s = this.sel(); if (s) this.toggleTask(this.pos(s.s).line); return; }
    if (e.key === 'Tab') {
      e.preventDefault(); const s = this.sel(); if (!s) return;
      const pad = ' '.repeat(this.opts.tabSize || 2); const a = this.pos(s.s), b = this.pos(s.e);
      const t = this.lines.slice(); let shift = 0, first = 0;
      for (let l = a.line; l <= b.line; l++) {
        if (e.shiftKey) { const cut = t[l].match(/^ {1,4}/)?.[0].length || 0; const n = Math.min(cut, pad.length); t[l] = t[l].slice(n); shift -= n; if (l === a.line) first = -n; }
        else if (a.line !== b.line || /^\s*([-*+]|\d+[.)]) /.test(t[l]) || a.col === 0) { t[l] = pad + t[l]; shift += pad.length; if (l === a.line) first = pad.length; }
        else { return this.replace(s.s, s.e, pad); }
      }
      this.push(true); this.setText(t.join('\n')); this.place(Math.max(this.glob(a.line, 0), s.s + first)); this.changed(); return;
    }
  }
  mouse(e) {
    const cb = e.target.closest('[data-cb]');
    if (cb) { e.preventDefault(); const line = [...this.root.children].indexOf(cb.closest('.ln')); this.toggleTask(line); }
  }
  click(e) {
    const a = e.target.closest('a'); if (!a || a.closest('.ln.act')) return;
    e.preventDefault();
    if (a.dataset.wl) this.opts.onLink(a.dataset.wl);
    else if (a.dataset.tag) this.opts.onTag(a.dataset.tag);
    else if (a.dataset.url) this.opts.onUrl(a.dataset.url);
  }

  // ---------- suggestions: / commands, #tags, [[notes ----------
  suggest() {
    const p = this.opts.plugins; const s = this.sel(); if (!s || s.s !== s.e) return this.hideSug();
    const { line, col } = this.pos(s.s); const before = this.lines[line].slice(0, col);
    let m, items = [], start;
    if (p.slash && (m = before.match(/(^|\s)\/([\w-]*)$/))) { start = s.s - m[2].length - 1; items = this.opts.slashItems(m[2]); }
    else if (p.suggest && (m = before.match(/\[\[([^\]\n]*)$/))) { start = s.s - m[1].length - 2; items = this.opts.noteItems(m[1]); }
    else if (p.suggest && (m = before.match(/(^|\s)#([\p{L}\p{N}_\-/]*)$/u)) && !/^#{1,6}$/.test(before.trim())) { start = s.s - m[2].length - 1; items = this.opts.tagItems(m[2]); }
    if (!items.length) return this.hideSug();
    this.showSug(items, start, s.s);
  }
  showSug(items, start, end) {
    this.sug = { items, start, end, i: 0 };
    let box = document.getElementById('lv-sug');
    if (!box) { box = document.createElement('div'); box.id = 'lv-sug'; box.className = 'ctx-menu sug'; document.body.appendChild(box); box.addEventListener('mousedown', e => { e.preventDefault(); const it = e.target.closest('[data-si]'); if (it) this.pick(+it.dataset.si); }); }
    box.innerHTML = items.slice(0, 12).map((it, i) => `<div class="mi ${i === 0 ? 'on' : ''}" data-si="${i}">${it.icon ? ic(it.icon) : '<span class="ic-sp"></span>'}<span class="grow">${esc(it.label)}</span>${it.hint ? `<span class="hint">${esc(it.hint)}</span>` : ''}</div>`).join('');
    const r = getSelection().getRangeAt(0).getBoundingClientRect();
    const bw = 280, bh = Math.min(12, items.length) * 32 + 10;
    box.style.left = Math.min(r.left, innerWidth - bw - 10) + 'px';
    box.style.top = (r.bottom + bh + 10 > innerHeight ? r.top - bh - 6 : r.bottom + 6) + 'px';
    box.style.display = 'block';
  }
  hideSug() { this.sug = null; const b = document.getElementById('lv-sug'); if (b) b.style.display = 'none'; }
  sugKey(e) {
    const n = Math.min(12, this.sug.items.length);
    if (e.key === 'ArrowDown' || e.key === 'ArrowUp') { e.preventDefault(); this.sug.i = (this.sug.i + (e.key === 'ArrowDown' ? 1 : n - 1)) % n; $$('#lv-sug .mi').forEach((x, i) => x.classList.toggle('on', i === this.sug.i)); $('#lv-sug .mi.on')?.scrollIntoView({ block: 'nearest' }); return true; }
    if (e.key === 'Enter' || e.key === 'Tab') { e.preventDefault(); this.pick(this.sug.i); return true; }
    if (e.key === 'Escape') { e.preventDefault(); this.hideSug(); return true; }
    return false;
  }
  pick(i) {
    const it = this.sug?.items[i]; const { start, end } = this.sug || {}; this.hideSug(); if (!it) return;
    if (it.run) { this.replace(start, end, ''); return it.run(this); }
    this.replace(start, end, it.insert, it.caret != null ? start + it.caret : undefined);
  }
}
