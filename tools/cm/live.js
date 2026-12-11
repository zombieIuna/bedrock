// Bedrock's note editor: CodeMirror 6 + the Lezer Markdown parser, with Typora/Obsidian-style live preview.
// Markdown marks (#, **, `, >, -, [ ], [text](url), [[ ]]) are hidden once the format is complete and only
// show while the cursor is inside that piece. Built with esbuild into ui/vendor/editor.bundle.js.
import { EditorState, EditorSelection, Prec } from '@codemirror/state';
import { EditorView, Decoration, ViewPlugin, WidgetType, keymap, drawSelection, placeholder, highlightSpecialChars, highlightActiveLine } from '@codemirror/view';
import { syntaxTree, syntaxHighlighting, HighlightStyle, indentOnInput } from '@codemirror/language';
import { markdown, markdownLanguage, markdownKeymap } from '@codemirror/lang-markdown';
import { history, historyKeymap, defaultKeymap, indentWithTab, undo, redo } from '@codemirror/commands';
import { autocompletion, completionKeymap, closeBrackets, closeBracketsKeymap, startCompletion } from '@codemirror/autocomplete';
import { searchKeymap, highlightSelectionMatches } from '@codemirror/search';
import { tags as t } from '@lezer/highlight';

const hl = HighlightStyle.define([
  { tag: t.strong, fontWeight: '700' },
  { tag: t.emphasis, fontStyle: 'italic' },
  { tag: t.strikethrough, textDecoration: 'line-through', color: 'var(--text-page-2)' },
  { tag: t.link, color: 'var(--accent-2)' },
  { tag: t.url, color: 'var(--text-3)' },
  { tag: t.monospace, fontFamily: '"JetBrains Mono","Cascadia Mono",Consolas,monospace' },
  { tag: t.processingInstruction, color: 'var(--text-3)' }, // marks when visible
  { tag: t.quote, color: 'var(--text-page-2)' },
  { tag: t.contentSeparator, color: 'var(--text-3)' },
]);

class Bullet extends WidgetType { eq() { return true; } toDOM() { const s = document.createElement('span'); s.className = 'cm-bullet'; s.textContent = '•'; return s; } }
class Check extends WidgetType {
  constructor(done, at) { super(); this.done = done; this.at = at; }
  eq(o) { return o.done === this.done && o.at === this.at; }
  toDOM(view) {
    const s = document.createElement('span'); s.className = 'cm-check' + (this.done ? ' done' : ''); s.setAttribute('aria-hidden', 'true');
    s.addEventListener('mousedown', e => { e.preventDefault(); view.dispatch({ changes: { from: this.at + 1, to: this.at + 2, insert: this.done ? ' ' : 'x' } }); });
    return s;
  }
  ignoreEvent() { return false; }
}
class Rule extends WidgetType { eq() { return true; } toDOM() { const s = document.createElement('span'); s.className = 'cm-hr'; return s; } }
class Label extends WidgetType { constructor(text, kind) { super(); this.text = text; this.kind = kind; } eq(o) { return o.text === this.text; } toDOM() { const s = document.createElement('span'); s.className = 'cm-callout-label c-' + this.kind; s.textContent = this.text; return s; } }

const hide = Decoration.replace({});
const lineCls = c => Decoration.line({ class: c });
const TAG = /(^|[\s(])#([\p{L}\p{N}_\-/]+)/gu;
const WIKI = /\[\[([^\]\n]+)\]\]/g;

function cursorInSel(state, from, to, inclusiveEnd = false) {
  for (const r of state.selection.ranges) {
    if (r.from <= to && r.to >= from && (r.empty ? (r.head > from && (inclusiveEnd ? r.head <= to : r.head < to)) || r.head === from && r.head === to : true)) return true;
  }
  return false;
}
const onLineSel = (state, pos) => state.selection.ranges.some(r => state.doc.lineAt(r.head).number === state.doc.lineAt(pos).number);

function build(view, opts) {
  const { state } = view; const deco = [];
  // marks only ever show where you are typing - not while the editor isn't focused
  const focused = view.hasFocus;
  const cursorIn = (st, from, to, incl) => focused && cursorInSel(st, from, to, incl);
  const onLine = (st, pos) => focused && onLineSel(st, pos);
  const add = (from, to, d) => { if (from < to || d.spec.block === undefined && from === to && d.spec.widget) deco.push(d.range(from, to)); };
  const codeRanges = [];
  for (const { from, to } of view.visibleRanges) {
    syntaxTree(state).iterate({
      from, to,
      enter: n => {
        const name = n.name;
        if (/^ATXHeading[1-6]$/.test(name)) {
          const lvl = +name.slice(-1); const line = state.doc.lineAt(n.from);
          deco.push(lineCls('cm-h' + lvl).range(line.from));
          const mark = n.node.getChild('HeaderMark');
          if (mark) { const end = Math.min(mark.to + 1, n.to); if (!cursorIn(state, mark.from - 1, mark.to, true) || !onLine(state, n.from)) add(mark.from, end, hide); }
          return;
        }
        if (name === 'FencedCode' || name === 'CodeBlock') {
          codeRanges.push([n.from, n.to]);
          const active = cursorIn(state, n.from - 1, n.to + 1, true);
          for (let p = n.from; p <= n.to;) { const l = state.doc.lineAt(p); deco.push(lineCls('cm-codeblock' + (l.from === n.from ? ' first' : '') + (l.to >= n.to ? ' last' : '')).range(l.from)); p = l.to + 1; }
          if (!active) n.node.getChildren('CodeMark').forEach(m => { const l = state.doc.lineAt(m.from); deco.push(lineCls('cm-fence').range(l.from)); });
          if (!active) { const info = n.node.getChild('CodeInfo'); n.node.getChildren('CodeMark').forEach(m => add(m.from, m.to, hide)); if (info) add(info.from, info.to, Decoration.mark({ class: 'cm-codeinfo' })); }
          return false;
        }
        if (name === 'Blockquote') {
          // a line "> [!type] title" starts a callout (also mid-quote); following lines of the quote belong to it
          let kind = null;
          for (let p = n.from; p <= n.to;) {
            const l = state.doc.lineAt(p); const m = opts.plugins.callouts && l.text.match(/^\s*>\s?\[!(\w+)\][+-]?\s*/);
            if (m) {
              kind = m[1].toLowerCase();
              if (!onLine(state, l.from)) { const s0 = l.from + l.text.indexOf('[!'); add(s0, l.from + m[0].length, Decoration.replace({ widget: new Label(l.text.slice(m[0].length).trim() ? '' : m[1], kind) })); }
            }
            deco.push(lineCls(kind ? 'cm-callout c-' + kind + (m ? ' cm-callout-head' : '') : 'cm-quote').range(l.from));
            p = l.to + 1;
          }
          return;
        }
        if (name === 'QuoteMark') { const l = state.doc.lineAt(n.from); if (!cursorIn(state, n.from, n.to + 1, true) || !onLine(state, n.from)) add(n.from, Math.min(n.to + (state.doc.sliceString(n.to, n.to + 1) === ' ' ? 1 : 0), l.to), hide); return; }
        if (name === 'ListMark') {
          const item = n.node.parent; const txt = state.doc.sliceString(n.from, n.to);
          const task = item?.getChild('Task'); const marker = task?.getChild('TaskMarker');
          if (marker) { // "- [ ] " -> checkbox
            const showRaw = cursorIn(state, n.from, marker.to, false) && onLine(state, n.from);
            if (!showRaw) { add(n.from, marker.to + (state.doc.sliceString(marker.to, marker.to + 1) === ' ' ? 1 : 0), Decoration.replace({ widget: new Check(/x/i.test(state.doc.sliceString(marker.from, marker.to)), marker.from) })); }
            if (/x/i.test(state.doc.sliceString(marker.from, marker.to))) add(marker.to, task.to, Decoration.mark({ class: 'cm-done' }));
            return;
          }
          if (/^[-*+]$/.test(txt) && !(cursorIn(state, n.from, n.to, true) && onLine(state, n.from))) add(n.from, n.to, Decoration.replace({ widget: new Bullet() }));
          else if (!/^[-*+]$/.test(txt)) add(n.from, n.to, Decoration.mark({ class: 'cm-olnum' }));
          return;
        }
        if (name === 'HorizontalRule') { if (!onLine(state, n.from)) add(n.from, n.to, Decoration.replace({ widget: new Rule() })); return; }
        if (name === 'Emphasis' || name === 'StrongEmphasis' || name === 'Strikethrough' || name === 'InlineCode') {
          if (!cursorIn(state, n.from, n.to)) {
            const markName = name === 'InlineCode' ? 'CodeMark' : name === 'Strikethrough' ? 'StrikethroughMark' : 'EmphasisMark';
            n.node.getChildren(markName).forEach(m => add(m.from, m.to, hide));
            if (name === 'InlineCode') add(n.from, n.to, Decoration.mark({ class: 'cm-inline-code' }));
          } else if (name === 'InlineCode') add(n.from, n.to, Decoration.mark({ class: 'cm-inline-code' }));
          return;
        }
        if (name === 'Link') {
          const marks = n.node.getChildren('LinkMark'); const url = n.node.getChild('URL');
          if (!cursorIn(state, n.from, n.to) && marks.length >= 2) {
            add(marks[0].from, marks[0].to, hide);
            add(marks[1].from, n.to, hide);
            add(marks[0].to, marks[1].from, Decoration.mark({ class: 'cm-ext', attributes: { 'data-url': url ? state.doc.sliceString(url.from, url.to) : '' } }));
          }
          return false;
        }
      },
    });
    // [[wikilinks]] and #tags (not inside code)
    const text = state.doc.sliceString(from, to);
    const inCode = p => codeRanges.some(([a, b]) => p >= a && p <= b) || syntaxTree(state).resolveInner(p, 1).name.includes('Code');
    for (const m of text.matchAll(WIKI)) {
      const s = from + m.index, e = s + m[0].length; if (inCode(s)) continue;
      const [target] = m[1].split('|');
      if (!cursorIn(state, s, e)) { add(s, s + 2, hide); add(e - 2, e, hide); if (m[1].includes('|')) add(s + 2, s + 2 + target.length + 1, hide); }
      add(s + 2, e - 2, Decoration.mark({ class: 'cm-wl', attributes: { 'data-wl': target.trim() } }));
    }
    for (const m of text.matchAll(TAG)) {
      const s = from + m.index + m[1].length, e = s + 1 + m[2].length; if (inCode(s)) continue;
      const line = state.doc.lineAt(s); if (s === line.from && /^#{1,6}\s/.test(line.text)) continue;
      add(s, e, Decoration.mark({ class: 'cm-tag', attributes: { 'data-tag': m[2] } }));
    }
  }
  return Decoration.set(deco, true);
}

function livePreview(opts) {
  return ViewPlugin.fromClass(class {
    constructor(view) { this.decorations = build(view, opts); }
    update(u) { if (u.docChanged || u.selectionSet || u.viewportChanged || syntaxTree(u.startState) !== syntaxTree(u.state) || u.focusChanged) this.decorations = build(u.view, opts); }
  }, {
    decorations: v => v.decorations,
    eventHandlers: {
      mousedown(e, view) {
        const a = e.target.closest('.cm-wl, .cm-tag, .cm-ext');
        if (!a || e.button !== 0) return false;
        // a click on a rendered link opens it; Ctrl/Alt-click edits it
        if (e.ctrlKey || e.altKey) return false;
        e.preventDefault();
        if (a.dataset.wl) opts.onLink(a.dataset.wl); else if (a.dataset.tag) opts.onTag(a.dataset.tag); else if (a.dataset.url) opts.onUrl(a.dataset.url);
        return true;
      },
    },
  });
}

// ---------- completions: / commands, #tags, [[notes ----------
function completions(opts) {
  return ctx => {
    const p = opts.plugins;
    if (p.suggest) {
      const wl = ctx.matchBefore(/\[\[[^\]\n]*/);
      if (wl) { const q = wl.text.slice(2); const items = opts.noteItems(q); return items.length ? { from: wl.from, filter: false, options: items.map(it => ({ label: it.label, detail: it.hint, type: 'text', apply: (view, c, from, to) => { const after = view.state.doc.sliceString(to, to + 2) === ']]' ? 2 : 0; view.dispatch({ changes: { from, to: to + after, insert: it.insert }, selection: { anchor: from + it.insert.length } }); } })) } : null; }
      const tg = ctx.matchBefore(/(?:^|[\s(])#[\p{L}\p{N}_\-/]*/u);
      if (tg) {
        const hashAt = tg.from + tg.text.indexOf('#'); const line = ctx.state.doc.lineAt(hashAt);
        if (!(hashAt === line.from && /^#{1,6}(\s|$)/.test(line.text))) {
          const q = ctx.state.doc.sliceString(hashAt + 1, ctx.pos); const items = opts.tagItems(q);
          if (items.length) return { from: hashAt, filter: false, options: items.map(it => ({ label: it.label, detail: it.hint, type: 'keyword', apply: it.insert })) };
        }
      }
    }
    if (p.slash) {
      const sl = ctx.matchBefore(/(?:^|\s)\/[\w-]*/);
      if (sl) {
        const at = sl.from + sl.text.indexOf('/'); const q = ctx.state.doc.sliceString(at + 1, ctx.pos);
        const items = opts.slashItems(q);
        if (items.length) return { from: at, filter: false, options: items.map(it => ({ label: it.label, detail: it.hint, type: 'function', apply: (view, c, from, to) => {
          if (it.run) { view.dispatch({ changes: { from, to, insert: '' } }); return it.run(api(view)); }
          view.dispatch({ changes: { from, to, insert: it.insert }, selection: { anchor: from + (it.caret ?? it.insert.length) } });
        } })) };
      }
    }
    return null;
  };
}

// ---------- editing helpers used by menus and shortcuts ----------
function wrapSel(view, a, b) {
  view.dispatch(view.state.changeByRange(r => {
    const mid = view.state.sliceDoc(r.from, r.to);
    // already wrapped -> unwrap
    if (view.state.sliceDoc(r.from - a.length, r.from) === a && view.state.sliceDoc(r.to, r.to + b.length) === b)
      return { changes: [{ from: r.from - a.length, to: r.from }, { from: r.to, to: r.to + b.length }], range: EditorSelection.range(r.from - a.length, r.to - a.length) };
    return { changes: { from: r.from, to: r.to, insert: a + mid + b }, range: mid ? EditorSelection.range(r.from + a.length, r.to + a.length) : EditorSelection.cursor(r.from + a.length) };
  }));
  return true;
}
function toggleTaskAt(view, lineNo) {
  const line = view.state.doc.line(lineNo); const tx = line.text; let nt;
  if (/^\s*[-*+] \[ \]/.test(tx)) nt = tx.replace('[ ]', '[x]');
  else if (/^\s*[-*+] \[[xX]\]/.test(tx)) nt = tx.replace(/\[[xX]\]/, '[ ]');
  else nt = tx.replace(/^(\s*)([-*+] )?/, (m0, ind, b) => ind + (b || '- ') + '[ ] ');
  view.dispatch({ changes: { from: line.from, to: line.to, insert: nt } });
  return true;
}
function linePrefix(view, p) {
  const line = view.state.doc.lineAt(view.state.selection.main.head);
  const stripped = line.text.replace(/^(#{1,6}\s+|>\s?|[-*+] \[[ xX]\] |[-*+] |\d+[.)] )/, '');
  const nl = line.text.startsWith(p) ? stripped : p + stripped;
  view.dispatch({ changes: { from: line.from, to: line.to, insert: nl }, selection: { anchor: line.from + nl.length } });
}

// Enter on an empty list item / task / quote line ends it (like Obsidian), instead of nesting
function exitEmpty(view) {
  const { state } = view; const r = state.selection.main; if (!r.empty) return false;
  const line = state.doc.lineAt(r.head); if (r.head !== line.to) return false;
  const m = line.text.match(/^(\s*)([-*+](?: \[[ xX]\])?|\d+[.)]|>)\s*$/);
  if (!m) return false;
  if (m[1].length >= 2) { // nested: step out one level, keep the item
    const cut = Math.min(m[1].length, m[1].length >= 4 && m[1].length % 4 === 0 ? 4 : 2);
    view.dispatch({ changes: { from: line.from, to: line.from + cut, insert: '' } });
    return true;
  }
  return leave(view, line);
}
// leaving a list/quote: the empty marker line becomes a blank line and you continue on a fresh line below it,
// so what you type next isn't swallowed into the list item or quote (Markdown "lazy continuation")
function leave(view, line) {
  const prevBlank = line.number > 1 && view.state.doc.line(line.number - 1).text.trim() === '';
  view.dispatch({ changes: { from: line.from, to: line.to, insert: prevBlank ? '' : '\n' }, selection: { anchor: line.from + (prevBlank ? 0 : 1) } });
  return true;
}
// Backspace right after an empty "- " / "> " / "1. " removes the whole marker (no leftover indent)
function backEmpty(view) {
  const { state } = view; const r = state.selection.main; if (!r.empty) return false;
  const line = state.doc.lineAt(r.head); if (r.head !== line.to || r.head === line.from) return false;
  const m = line.text.match(/^(\s*)([-*+](?: \[[ xX]\])?|\d+[.)]|>)\s+$/);
  if (!m) return false;
  if (m[1].length >= 2) { view.dispatch({ changes: { from: line.from, to: line.to, insert: '' } }); return true; }
  return leave(view, line);
}

// the object notes.js talks to
function api(view, root) {
  const doc = () => view.state.doc;
  return {
    view, root,
    get text() { return doc().toString(); },
    get lines() { return doc().toString().split('\n'); },
    glob: (line, col) => doc().line(Math.min(line + 1, doc().lines)).from + col,
    pos: g => { const l = doc().lineAt(g); return { line: l.number - 1, col: g - l.from }; },
    sel: () => ({ s: view.state.selection.main.from, e: view.state.selection.main.to }),
    place(g) { view.focus(); view.dispatch({ selection: { anchor: Math.min(g, doc().length) }, effects: EditorView.scrollIntoView(Math.min(g, doc().length), { y: 'center' }) }); },
    lineEl: () => null,
    insert(t) { view.focus(); view.dispatch(view.state.replaceSelection(t)); },
    wrap(a, b) { view.focus(); wrapSel(view, a, b); },
    linePrefix(p) { view.focus(); linePrefix(view, p); },
    toggleTask(line) { toggleTaskAt(view, line + 1); },
    setText(t) { view.dispatch({ changes: { from: 0, to: doc().length, insert: t } }); },
    destroy() { view.destroy(); },
  };
}

class LiveEditor {
  constructor(root, text, opts) {
    root.innerHTML = '';
    const keys = [
      { key: 'Mod-b', run: v => wrapSel(v, '**', '**') }, { key: 'Mod-i', run: v => wrapSel(v, '*', '*') },
      { key: 'Mod-k', run: v => wrapSel(v, '[', '](url)') }, { key: 'Mod-Shift-x', run: v => wrapSel(v, '~~', '~~') },
      { key: 'Mod-Shift-h', run: v => wrapSel(v, '==', '==') },
      { key: 'Mod-Enter', run: v => toggleTaskAt(v, v.state.doc.lineAt(v.state.selection.main.head).number) },
      { key: 'Enter', run: exitEmpty },
      { key: 'Backspace', run: backEmpty },
    ];
    const extensions = [
      history(), drawSelection(), highlightSpecialChars(), indentOnInput(),
      EditorState.allowMultipleSelections.of(true), EditorView.lineWrapping,
      markdown({ base: markdownLanguage, addKeymap: false }),
      syntaxHighlighting(hl),
      Prec.high(keymap.of([...keys, ...markdownKeymap])),
      keymap.of([...completionKeymap, ...closeBracketsKeymap, ...searchKeymap, ...historyKeymap, ...defaultKeymap, indentWithTab]),
      autocompletion({ override: [completions(opts)], icons: false, activateOnTyping: true, closeOnBlur: true, maxRenderedOptions: 30 }),
      highlightSelectionMatches(),
      placeholder(opts.placeholder || 'Start writing…'),
      EditorView.contentAttributes.of({ spellcheck: opts.spellcheck ? 'true' : 'false', autocorrect: 'off' }),
      EditorView.updateListener.of(u => { if (u.docChanged) opts.onChange(u.state.doc.toString()); }),
    ];
    if (opts.autoPair) extensions.push(closeBrackets());
    if (opts.live !== false) extensions.push(livePreview(opts));
    if (opts.plugins?.focus) extensions.push(highlightActiveLine(), EditorView.editorAttributes.of({ class: 'cm-focus-mode' }));
    const view = new EditorView({ state: EditorState.create({ doc: text, extensions }), parent: root });
    Object.assign(this, api(view, root));
    Object.defineProperty(this, 'text', { get: () => view.state.doc.toString() });
    Object.defineProperty(this, 'lines', { get: () => view.state.doc.toString().split('\n') });
  }
}

window.LiveEditor = LiveEditor;
window.BedrockCM = { undo, redo, startCompletion };
