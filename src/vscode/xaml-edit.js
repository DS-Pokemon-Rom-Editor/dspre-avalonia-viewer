// Reads and changes one element's attributes in XAML text. Every other character stays as written.

/** Offset of a line and column, both counted from 1. */
function offsetOf(text, line, col) {
  // A byte order mark isn't a column.
  let at = text.charCodeAt(0) === 0xFEFF ? 1 : 0;
  for (let l = 1; l < line; l++) {
    at = text.indexOf('\n', at) + 1;
    if (at === 0) return -1;
  }
  return at + col - 1;
}

/** The start tag whose name begins at the offset (renderer positions point at the name). */
function tagAt(text, nameAt) {
  if (nameAt < 1 || text[nameAt - 1] !== '<') return null;
  const nameMatch = /^[\w.:-]+/.exec(text.slice(nameAt, nameAt + 200));
  if (!nameMatch) return null;
  const tag = { name: nameMatch[0], start: nameAt - 1, attrs: [] };
  let i = nameAt + tag.name.length;
  let lastEnd = i;
  const attr = /([\w.:-]+)\s*=\s*(["'])/y;
  for (;;) {
    while (i < text.length && /\s/.test(text[i])) i++;
    if (i >= text.length) return null;
    if (text.startsWith('/>', i) || text[i] === '>') {
      tag.selfClosing = text[i] === '/';
      tag.end = i;
      tag.close = i + (tag.selfClosing ? 2 : 1);
      tag.lastEnd = lastEnd;
      return tag;
    }
    attr.lastIndex = i;
    const m = attr.exec(text);
    if (!m) return null;
    const valueStart = attr.lastIndex;
    const valueEnd = text.indexOf(m[2], valueStart);
    if (valueEnd < 0) return null;
    tag.attrs.push({ name: m[1], start: i, before: lastEnd, valueStart, valueEnd, value: unescape(text.slice(valueStart, valueEnd)) });
    i = lastEnd = valueEnd + 1;
  }
}

const unescape = s => s.replace(/&quot;/g, '"').replace(/&apos;/g, "'").replace(/&lt;/g, '<').replace(/&gt;/g, '>').replace(/&amp;/g, '&');
const escape = s => String(s).replace(/&/g, '&amp;').replace(/</g, '&lt;').replace(/"/g, '&quot;');

function childrenOf(text, tag) {
  const found = [];
  if (tag.selfClosing) return found;
  let depth = 0;
  let i = tag.close;
  while (i < text.length) {
    const lt = text.indexOf('<', i);
    if (lt < 0) break;
    if (text.startsWith('<!--', lt)) { i = text.indexOf('-->', lt) + 3; if (i < 3) break; continue; }
    if (text.startsWith('<![CDATA[', lt)) { i = text.indexOf(']]>', lt) + 3; if (i < 3) break; continue; }
    if (text[lt + 1] === '/') {
      if (depth === 0) break;
      depth--;
      i = text.indexOf('>', lt) + 1;
      continue;
    }
    const child = tagAt(text, lt + 1);
    if (!child) { i = lt + 1; continue; }
    if (depth === 0) found.push(child);
    if (!child.selfClosing) depth++;
    i = child.close;
  }
  return found;
}

/** A grid's column or row sizes as written: in the attribute, or as definition elements. */
function definitionsOf(text, tag, kind) {
  const attr = tag.attrs.find(a => a.name === kind + 'Definitions');
  if (attr) return { attr, sizes: attr.value.split(',').map(s => s.trim()) };
  const holder = childrenOf(text, tag).find(c => c.name === tag.name + '.' + kind + 'Definitions');
  if (!holder) return null;
  const size = kind === 'Column' ? 'Width' : 'Height';
  const items = childrenOf(text, holder).filter(c => c.name === kind + 'Definition');
  return { items, size, sizes: items.map(c => (c.attrs.find(a => a.name === size) || { value: '*' }).value) };
}

/** What the size panel shows for one element: its attributes and grid sizes as written. */
function describe(text, line, col) {
  const tag = tagAt(text, offsetOf(text, line, col));
  if (!tag) return null;
  const attrs = {};
  for (const a of tag.attrs) attrs[a.name] = a.value;
  const cols = definitionsOf(text, tag, 'Column');
  const rows = definitionsOf(text, tag, 'Row');
  return { name: tag.name, attrs, cols: cols && cols.sizes, rows: rows && rows.sizes };
}

/** One attribute set to a value, or removed when the value is empty. */
function attributeEdit(text, tag, name, value) {
  const attr = tag.attrs.find(a => a.name === name);
  if (attr) {
    if (value === '' || value == null) return { start: attr.before, end: attr.valueEnd + 1, text: '' };
    return { start: attr.valueStart, end: attr.valueEnd, text: escape(value) };
  }
  if (value === '' || value == null) return null;
  const written = `${name}="${escape(value)}"`;
  const last = tag.attrs[tag.attrs.length - 1];
  // Attributes written one per line get the new one on its own line too.
  const lineStart = last ? text.lastIndexOf('\n', last.start) + 1 : 0;
  if (last && lineStart > tag.start && /^[ \t]*$/.test(text.slice(lineStart, last.start))) {
    const eol = text.includes('\r\n') ? '\r\n' : '\n';
    return { start: tag.lastEnd, end: tag.lastEnd, text: eol + text.slice(lineStart, last.start) + written };
  }
  return { start: tag.lastEnd, end: tag.lastEnd, text: ' ' + written };
}

function definitionEdits(text, tag, kind, sizes) {
  const defs = definitionsOf(text, tag, kind);
  if (!defs) return [];
  if (defs.attr) return [attributeEdit(text, tag, kind + 'Definitions', sizes.join(','))];
  return defs.items.map((item, i) => sizes[i] === defs.sizes[i] ? null : attributeEdit(text, item, defs.size, sizes[i]));
}

/**
 * The edits for changes to the element at a line and column: { attrs: { Width: '120' }, cols: [...], rows: [...] }.
 * Offsets are in the text as given. Null when the element can't be found.
 */
function editsFor(text, line, col, changes) {
  const tag = tagAt(text, offsetOf(text, line, col));
  if (!tag) return null;
  const edits = [];
  for (const [name, value] of Object.entries(changes.attrs || {})) edits.push(attributeEdit(text, tag, name, value));
  if (changes.cols) edits.push(...definitionEdits(text, tag, 'Column', changes.cols));
  if (changes.rows) edits.push(...definitionEdits(text, tag, 'Row', changes.rows));
  return edits.filter(Boolean);
}

function apply(text, edits) {
  for (const e of [...edits].sort((a, b) => b.start - a.start)) text = text.slice(0, e.start) + e.text + text.slice(e.end);
  return text;
}

/** Where an attribute starts, as a line and column counted from 1. */
function attributePosition(text, line, col, name) {
  const tag = tagAt(text, offsetOf(text, line, col));
  const attr = tag && tag.attrs.find(a => a.name === name);
  if (!attr) return null;
  const before = text.slice(0, attr.start);
  return { line: before.split('\n').length, col: attr.start - before.lastIndexOf('\n') };
}

module.exports = { describe, editsFor, apply, attributePosition, offsetOf, tagAt };
