(() => {
  const vscode = acquireVsCodeApi();
  const $ = id => document.getElementById(id);
  let settings = { version: 'HeartGold', language: 'US', revision: null, hgEngine: false, beta: false, dark: true, size: 'view', zoom: 'fit', mouse: 'pick' };
  let known = [];
  let last = null;
  let selected = null;
  let written = null;
  let drag = null;
  let skipClick = false;
  const tip = document.createElement('div');
  tip.className = 'tip';
  tip.hidden = true;
  document.body.appendChild(tip);

  const FIELDS = ['Width', 'Height', 'MinWidth', 'MinHeight', 'MaxWidth', 'MaxHeight', 'Margin', 'Padding', 'Spacing',
    'RowSpacing', 'ColumnSpacing', 'FontSize', 'HorizontalAlignment', 'VerticalAlignment', 'HorizontalContentAlignment',
    'VerticalContentAlignment', 'Grid.Row', 'Grid.Column', 'Grid.RowSpan', 'Grid.ColumnSpan', 'DockPanel.Dock'];
  const ACROSS = ['Left', 'Center', 'Right', 'Stretch'];
  const DOWN = ['Top', 'Center', 'Bottom', 'Stretch'];
  const CHOICES = { HorizontalAlignment: ACROSS, VerticalAlignment: DOWN, HorizontalContentAlignment: ACROSS,
    VerticalContentAlignment: DOWN, 'DockPanel.Dock': ['Left', 'Top', 'Right', 'Bottom'] };
  const SOURCES = { style: 'from a style', template: 'from its template', inherited: 'inherited', animation: 'animated',
    unset: 'default', local: 'set in code' };
  const NUMBER = /^-?\d+(\.\d+)?$/;
  const THICKNESS = /^-?\d+(\.\d+)?(,\s*-?\d+(\.\d+)?)?(,\s*-?\d+(\.\d+)?,\s*-?\d+(\.\d+)?)?$/;
  const GRID_SIZE = /^(auto|\*|\d+(\.\d+)?\*?)$/i;

  const esc = s => String(s ?? '').replace(/[&<>"']/g, c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c]));
  const key = e => e.l + ':' + e.c;
  const versions = () => [...new Set(known.map(d => d.version))];
  const languagesOf = v => [...new Set(known.filter(d => d.version === v).map(d => d.language))];
  const revisionsOf = (v, l) => known.filter(d => d.version === v && d.language === l).map(d => d.revision);
  const latest = (v, l) => { const rs = revisionsOf(v, l); return rs.length ? rs[rs.length - 1] : null; };
  const render = () => last && last.renders[0];
  // A row template repeats its line, so the first one drawn stands for it.
  const find = k => { const r = render(); return r && (r.elements.find(e => key(e) === k && e.v) || r.elements.find(e => key(e) === k)); };
  const gateOf = e => { const r = render(); return r && r.gates && r.gates.find(g => g.l === e.l && g.c === e.c); };
  const using = () => settings.mouse === 'use';

  function send(changes) {
    settings = { ...settings, ...changes };
    vscode.postMessage({ type: 'settings', settings: changes });
    drawBar();
  }

  function drawBar() {
    const vs = versions();
    $('version').innerHTML = vs.map(v => `<option>${esc(v)}</option>`).join('') || `<option>${esc(settings.version)}</option>`;
    const ls = languagesOf(settings.version);
    $('language').innerHTML = ls.map(l => `<option>${esc(l)}</option>`).join('') || `<option>${esc(settings.language)}</option>`;
    $('version').value = settings.version;
    $('language').value = settings.language;
    const rs = revisionsOf(settings.version, settings.language);
    $('revision').hidden = rs.length < 2;
    $('revision').innerHTML = rs.map(r => `<option value="${r}">Revision ${r}</option>`).join('');
    if (rs.length) $('revision').value = String(rs.includes(settings.revision) ? settings.revision : rs[rs.length - 1]);
    $('hgEngine').checked = settings.version === 'HeartGold' && settings.hgEngine;
    $('beta').checked = settings.beta;
    drawToggles();
    $('theme').value = settings.dark ? 'dark' : 'light';
    $('size').value = settings.size;
    $('zoom').value = String(settings.zoom);
    $('mouse').value = settings.mouse;
  }

  /** Marks the switches that change this view. */
  function drawToggles() {
    const r = render();
    const hints = { hgEngine: 'hg-engine folder project, HeartGold only', beta: 'DSPRE started with --beta' };
    for (const name of ['hgEngine', 'beta']) {
      const label = $(name).parentElement;
      if (!r || r.error) { label.classList.remove('quiet'); label.title = hints[name]; continue; }
      const n = (r.gates || []).filter(g => g.toggle === name).length;
      const opens = (r.depends || []).includes(name);
      label.classList.toggle('quiet', !n && !opens);
      const what = [opens && 'whether DSPRE opens this editor', n && `${n} part${n === 1 ? '' : 's'} of this view`].filter(Boolean);
      label.title = hints[name] + (what.length ? `. Changes ${what.join(' and ')}.` : '');
    }
  }

  function drawGates() {
    const r = render();
    const closed = r && !r.error && r.closed;
    $('closed').hidden = !closed;
    $('closed').textContent = closed ? 'In DSPRE: ' + closed : '';
    // One row per part, with every line it is on.
    const hidden = [];
    for (const g of r && !r.error ? r.gates || [] : []) {
      if (g.shown || !g.l) continue;
      const same = hidden.find(h => h.name === g.name);
      if (same) same.at.push(g); else hidden.push({ name: g.name, when: g.when, show: g.show, why: g.why, at: [g] });
    }
    $('gated').hidden = !hidden.length;
    $('gated').innerHTML = hidden.length ? '<b>Hidden here</b><ul>' + hidden.map(h => `<li title="${esc(h.why || '')}">${esc(h.name)}, `
      + `${h.at.length > 1 ? 'lines' : 'line'} ${h.at.map(g => `<button class="link" data-l="${g.l}" data-c="${g.c}">${g.l}</button>`).join(', ')}: `
      + `shown ${esc(h.when)}.${h.show ? ' ' + esc(h.show) : ''}</li>`).join('') + '</ul>' : '';
  }

  $('version').addEventListener('change', e => {
    const ls = languagesOf(e.target.value);
    const language = ls.includes(settings.language) ? settings.language : (ls.includes('US') ? 'US' : ls[0]);
    send({ version: e.target.value, language, revision: latest(e.target.value, language) });
  });
  $('language').addEventListener('change', e => send({ language: e.target.value, revision: latest(settings.version, e.target.value) }));
  $('revision').addEventListener('change', e => send({ revision: Number(e.target.value) }));
  // hg-engine is built on HeartGold.
  $('hgEngine').addEventListener('change', e => {
    if (!e.target.checked || settings.version === 'HeartGold') { send({ hgEngine: e.target.checked }); return; }
    const ls = languagesOf('HeartGold');
    const language = ls.includes('US') ? 'US' : ls[0];
    send({ hgEngine: true, version: 'HeartGold', language, revision: latest('HeartGold', language) });
  });
  $('beta').addEventListener('change', e => send({ beta: e.target.checked }));
  $('theme').addEventListener('change', e => send({ dark: e.target.value === 'dark' }));
  $('size').addEventListener('change', e => send({ size: e.target.value }));
  $('zoom').addEventListener('change', e => { settings.zoom = e.target.value; vscode.postMessage({ type: 'settings', settings: { zoom: settings.zoom } }); drawShot(); });
  $('mouse').addEventListener('change', e => {
    settings.mouse = e.target.value;
    vscode.postMessage({ type: 'settings', settings: { mouse: settings.mouse } });
    tip.hidden = true;
    drawShot();
  });
  $('rebuild').addEventListener('click', () => vscode.postMessage({ type: 'rebuild' }));
  $('gated').addEventListener('click', ev => {
    const b = ev.target.closest('button');
    if (b) vscode.postMessage({ type: 'reveal', line: Number(b.dataset.l), col: Number(b.dataset.c) });
  });

  function setStatus(text, busy, error) {
    const s = $('status');
    s.textContent = text || '';
    s.className = 'status' + (busy ? ' busy' : '') + (error ? ' error' : '');
  }

  function drawErrors(errors) {
    const box = $('errors');
    box.hidden = !errors.length;
    box.innerHTML = '<h2>XAML errors</h2><ul>' + errors.map(e =>
      `<li data-l="${e.line}" data-c="${e.col}">${e.line ? `<b>Line ${e.line}</b> ` : ''}${esc(e.message)}</li>`).join('') + '</ul>';
  }

  /** Smallest shown element at a picture pixel. Template parts have no line, so their owner counts. */
  function hit(r, x, y) {
    let best = null;
    for (const e of r.elements) {
      if (!e.v || x < e.x || y < e.y || x > e.x + e.w || y > e.y + e.h) continue;
      if (!best || e.w * e.h <= best.w * best.h) best = e;
    }
    return best;
  }

  function scale(r) {
    if (settings.zoom !== 'fit') return Number(settings.zoom);
    const img = $('shot').querySelector('img');
    return img && img.clientWidth ? img.clientWidth / r.width : 1;
  }

  function select(e, reveal) {
    selected = e ? key(e) : null;
    written = null;
    vscode.postMessage({ type: 'select', line: e ? e.l : 0, col: e ? e.c : 0 });
    if (e && reveal) vscode.postMessage({ type: 'reveal', line: e.l, col: e.c });
    drawBoxes();
    drawSizes();
  }

  function drawShot() {
    const shot = $('shot');
    const r = render();
    if (!r) { shot.innerHTML = ''; return; }
    if (r.error) { shot.innerHTML = `<div class="failed">${esc(r.error)}</div>`; return; }
    const old = shot.querySelector('.frame');
    const keep = old && old === document.activeElement;
    const scrolled = old ? [old.scrollLeft, old.scrollTop] : [0, 0];
    shot.innerHTML = `<div class="frame${using() ? ' use' : ''}" tabindex="0"><div class="stage"><img alt="Preview" src="data:image/png;base64,${r.png}"></div></div>`;
    const frame = shot.querySelector('.frame');
    const stage = frame.querySelector('.stage');
    const img = frame.querySelector('img');
    const place = () => {
      if (settings.zoom === 'fit') {
        stage.style.width = '100%';
        stage.style.maxWidth = r.width + 'px';
        img.style.width = '100%';
      } else {
        stage.style.width = stage.style.maxWidth = img.style.width = r.width * Number(settings.zoom) + 'px';
      }
      [frame.scrollLeft, frame.scrollTop] = scrolled;
      drawBoxes();
    };
    if (img.complete) place(); else img.onload = place;
    if (keep) frame.focus({ preventScroll: true });
    const pixel = ev => {
      const s = scale(r);
      const rect = img.getBoundingClientRect();
      return { x: (ev.clientX - rect.left) / s, y: (ev.clientY - rect.top) / s };
    };
    const at = ev => { const p = pixel(ev); return hit(r, p.x, p.y); };
    const use = events => vscode.postMessage({ type: 'input', events });
    let wheel = null;
    frame.addEventListener('wheel', ev => {
      if (!using()) return;
      ev.preventDefault();
      // A wheel notch is about 100 browser pixels, or 3 lines.
      const unit = ev.deltaMode === 1 ? 3 : ev.deltaMode === 2 ? 1 : 100;
      if (!wheel) {
        wheel = { kind: 'wheel', ...pixel(ev), dx: 0, dy: 0 };
        setTimeout(() => { use([wheel]); wheel = null; }, 60);
      }
      wheel.dx -= ev.deltaX / unit;
      wheel.dy -= ev.deltaY / unit;
    }, { passive: false });
    frame.addEventListener('keydown', ev => {
      if (!using() || ev.metaKey || ['Shift', 'Control', 'Alt'].includes(ev.key)) return;
      ev.preventDefault();
      use([{ kind: 'key', key: ev.key, ctrl: ev.ctrlKey, shift: ev.shiftKey, alt: ev.altKey }]);
    });
    frame.addEventListener('mousemove', ev => {
      if (drag || using()) return;
      const e = at(ev);
      drawBoxes(e);
      tip.hidden = !e;
      if (e) {
        const gate = gateOf(e);
        tip.textContent = `${e.t}${e.n ? ' ' + e.n : ''}, line ${e.l}` + (gate && gate.toggle ? `, depends on ${gate.toggle === 'beta' ? 'beta' : 'hg-engine'}` : '');
        tip.style.left = ev.clientX + 12 + 'px';
        tip.style.top = ev.clientY + 12 + 'px';
      }
    });
    frame.addEventListener('mouseleave', () => { tip.hidden = true; drawBoxes(); });
    frame.addEventListener('click', ev => {
      if (skipClick) { skipClick = false; return; }
      if (using()) { use([{ kind: 'click', ...pixel(ev), ctrl: ev.ctrlKey, shift: ev.shiftKey, alt: ev.altKey }]); return; }
      const e = at(ev);
      if (e) select(e, true);
    });
  }

  function drawBoxes(hover) {
    const r = render();
    const stage = $('shot').querySelector('.stage');
    if (!r || !stage) return;
    const s = scale(r);
    stage.querySelectorAll('.box, .handle, .gline').forEach(b => b.remove());
    if (using()) return;
    const place = (el, x, y, w, h) => Object.assign(el.style, { left: x * s + 'px', top: y * s + 'px', width: w * s + 'px', height: h * s + 'px' });
    const add = (e, cls) => {
      const b = document.createElement('div');
      b.className = 'box ' + cls;
      place(b, e.x, e.y, e.w, e.h);
      stage.appendChild(b);
    };
    if (selected) for (const e of r.elements) if (e.v && key(e) === selected) add(e, 'sel');
    if (hover && key(hover) !== selected) add(hover, 'hover');
    if (drag && drag.ghost) add(drag.ghost, 'ghost');
    const e = selected && find(selected);
    if (!e || !e.v || drag) return;
    for (const side of ['e', 's', 'se']) {
      const h = document.createElement('div');
      h.className = 'handle ' + side;
      h.title = side === 'e' ? 'Drag to set Width' : side === 's' ? 'Drag to set Height' : 'Drag to set Width and Height';
      place(h, e.x + (side === 's' ? e.w / 2 : e.w), e.y + (side === 'e' ? e.h / 2 : e.h), 0, 0);
      h.addEventListener('mousedown', ev => startDrag(ev, e, { side }));
      stage.appendChild(h);
    }
    if (e.g) {
      gridLines(e, 'col').forEach(line => {
        const g = document.createElement('div');
        g.className = 'gline v';
        g.title = 'Drag to resize the columns';
        place(g, line.at, e.y, 0, e.h);
        g.addEventListener('mousedown', ev => startDrag(ev, e, { col: line.index }));
        stage.appendChild(g);
      });
      gridLines(e, 'row').forEach(line => {
        const g = document.createElement('div');
        g.className = 'gline h';
        g.title = 'Drag to resize the rows';
        place(g, e.x, line.at, e.w, 0);
        g.addEventListener('mousedown', ev => startDrag(ev, e, { row: line.index }));
        stage.appendChild(g);
      });
    }
  }

  /** Where the lines between a grid's columns or rows are drawn, in picture pixels. */
  function gridLines(e, kind) {
    const sizes = kind === 'col' ? e.g.colSizes : e.g.rowSizes;
    const spacing = Number((e.s[kind === 'col' ? 'ColumnSpacing' : 'RowSpacing'] || ['0'])[0]) || 0;
    const lines = [];
    let at = kind === 'col' ? e.x : e.y;
    for (let i = 0; i < sizes.length - 1; i++) {
      at += sizes[i] + spacing;
      lines.push({ index: i, at: at - spacing / 2 });
    }
    return lines;
  }

  /** Sizes as written, with the line after column or row i moved by delta pixels. */
  function resized(defs, sizes, i, delta) {
    const out = [...defs];
    const star = d => /\*$/.test(d);
    const weight = d => d === '*' ? 1 : parseFloat(d);
    const stars = v => { const n = Math.round(v * 100) / 100; return n === 1 ? '*' : n + '*'; };
    const a = sizes[i], b = sizes[i + 1];
    if (!star(defs[i])) out[i] = String(Math.max(0, Math.round(a + delta)));
    else if (star(defs[i + 1])) {
      const total = weight(defs[i]) + weight(defs[i + 1]);
      const share = Math.min(Math.max(a + delta, 0), a + b) / (a + b || 1);
      out[i] = stars(total * share);
      out[i + 1] = stars(total - total * share);
    } else out[i + 1] = String(Math.max(0, Math.round(b - delta)));
    return out;
  }

  function startDrag(ev, e, how) {
    ev.preventDefault();
    ev.stopPropagation();
    const r = render();
    const s = scale(r);
    const x0 = ev.clientX, y0 = ev.clientY;
    let sent = 0;
    drag = { changes: null, ghost: null };
    const changesFor = (dx, dy) => {
      if (how.side) {
        const attrs = {};
        if (how.side !== 's') attrs.Width = String(Math.max(0, Math.round(e.w + dx)));
        if (how.side !== 'e') attrs.Height = String(Math.max(0, Math.round(e.h + dy)));
        drag.ghost = { x: e.x, y: e.y, w: Number(attrs.Width ?? e.w), h: Number(attrs.Height ?? e.h) };
        return { attrs };
      }
      const col = how.col != null;
      const asWritten = written && (col ? written.cols : written.rows);
      const drawn = col ? e.g.cols : e.g.rows;
      const defs = asWritten && asWritten.length === drawn.length ? asWritten : drawn;
      const i = col ? how.col : how.row;
      const sizes = resized(defs, col ? e.g.colSizes : e.g.rowSizes, i, col ? dx : dy);
      return col ? { cols: sizes } : { rows: sizes };
    };
    const move = mv => {
      // A button let go outside the panel sends no mouseup.
      if (!mv.buttons) { up(); return; }
      drag.changes = changesFor((mv.clientX - x0) / s, (mv.clientY - y0) / s);
      drawBoxes();
      const now = Date.now();
      if (now - sent > 80) { sent = now; vscode.postMessage({ type: 'drag', line: e.l, col: e.c, changes: drag.changes }); }
    };
    const up = () => {
      if (!drag) return;
      window.removeEventListener('mousemove', move);
      window.removeEventListener('mouseup', up);
      window.removeEventListener('blur', up);
      const changes = drag.changes;
      drag = null;
      skipClick = true;
      setTimeout(() => { skipClick = false; }, 0);
      if (changes) vscode.postMessage({ type: 'change', line: e.l, col: e.c, changes });
      drawBoxes();
    };
    window.addEventListener('mousemove', move);
    window.addEventListener('mouseup', up);
    window.addEventListener('blur', up);
  }

  function valid(name, value) {
    if (value === '') return true;
    if (CHOICES[name]) return CHOICES[name].includes(value);
    if (name === 'Margin' || name === 'Padding') return THICKNESS.test(value);
    if (name === 'Width' || name === 'Height') return NUMBER.test(value) || /^auto$/i.test(value);
    return NUMBER.test(value);
  }

  function drawSizes() {
    const box = $('sizes');
    const e = selected && find(selected);
    if (!e) { box.hidden = true; return; }
    // A rebuild would drop what is being typed.
    if (box.contains(document.activeElement) && document.activeElement.tagName !== 'BUTTON') { box.dataset.stale = '1'; return; }
    delete box.dataset.stale;
    box.hidden = false;
    const chain = [];
    for (let p = e.p && find(e.p); p && chain.length < 6; p = p.p && find(p.p)) chain.unshift(p);
    const attrs = (written && written.attrs) || {};
    const rows = FIELDS.filter(name => e.s && e.s[name]).map(name => {
      const [value, source] = e.s[name];
      const text = attrs[name];
      if (text != null && text.trim().startsWith('{')) {
        const resource = /\{(?:StaticResource|DynamicResource)\s+([^}\s]+)\s*\}/.exec(text);
        return `<tr><th>${esc(name)}</th><td><span class="from" title="${esc(value)}">${esc(text)}</span>
          <button class="link" data-goto="${esc(name)}">Go to</button>${resource ? ` <button class="link" data-resource="${esc(resource[1])}">Find resource</button>` : ''}</td></tr>`;
      }
      const hint = text != null ? '' : `${value} (${SOURCES[source] || source})`;
      if (CHOICES[name]) {
        const options = [`<option value="">${esc(text == null ? hint : 'Not set')}</option>`]
          .concat(CHOICES[name].map(c => `<option${c === text ? ' selected' : ''}>${c}</option>`));
        return `<tr><th>${esc(name)}</th><td><select data-name="${esc(name)}">${options.join('')}</select></td></tr>`;
      }
      return `<tr><th>${esc(name)}</th><td><input data-name="${esc(name)}" value="${esc(text ?? '')}" placeholder="${esc(hint)}" spellcheck="false"></td></tr>`;
    });
    const defs = (label, kind, list) => list ? `<tr><th>${label}</th><td><input data-defs="${kind}" value="${esc(list.join(', '))}" spellcheck="false"></td></tr>` : '';
    box.innerHTML = `<nav class="crumbs">${chain.map(p => `<button class="link" data-key="${key(p)}">${esc(p.t)}</button>`).join(' › ')}${chain.length ? ' › ' : ''}<b>${esc(e.t)}</b></nav>
      <p class="where">${e.n ? esc(e.n) + ', ' : ''}line ${e.l} <button class="link" data-goto="">Go to</button></p>
      ${gateOf(e) ? `<p class="gate" title="${esc(gateOf(e).why || '')}">${esc(gateOf(e).name)}: shown ${esc(gateOf(e).when)}.</p>` : ''}
      <table class="fields">${rows.join('')}${written ? defs('Columns', 'cols', written.cols) + defs('Rows', 'rows', written.rows) : ''}</table>
      <p class="hint">Drag an edge or a grid line in the picture to resize. An empty field removes the value.</p>`;
  }

  $('sizes').addEventListener('click', ev => {
    const b = ev.target.closest('button');
    const e = selected && find(selected);
    if (!b || !e) return;
    if (b.dataset.key) select(find(b.dataset.key), true);
    else if (b.dataset.resource) vscode.postMessage({ type: 'resource', key: b.dataset.resource });
    else if (b.dataset.goto != null) vscode.postMessage({ type: 'goto', line: e.l, col: e.c, name: b.dataset.goto });
  });

  $('sizes').addEventListener('change', ev => {
    const t = ev.target;
    const e = selected && find(selected);
    if (!e) return;
    const value = t.value.trim();
    if (t.dataset.defs) {
      const list = value.split(',').map(v => v.trim()).filter(Boolean);
      const count = ((written && written[t.dataset.defs]) || []).length;
      const ok = list.length === count && list.every(v => GRID_SIZE.test(v));
      t.classList.toggle('bad', !ok);
      t.title = ok ? '' : `${count} sizes, one per ${t.dataset.defs === 'cols' ? 'column' : 'row'}: a number, Auto, * or 2*`;
      if (ok) vscode.postMessage({ type: 'change', line: e.l, col: e.c, changes: { [t.dataset.defs]: list } });
      return;
    }
    const name = t.dataset.name;
    if (!name) return;
    const ok = valid(name, value);
    t.classList.toggle('bad', !ok);
    if (ok) vscode.postMessage({ type: 'change', line: e.l, col: e.c, changes: { attrs: { [name]: value } } });
  });

  $('sizes').addEventListener('keydown', ev => {
    if (ev.target.tagName !== 'INPUT') return;
    if (ev.key === 'Enter') ev.target.blur();
    else if (ev.key === 'Escape') { ev.target.value = ev.target.defaultValue; ev.target.classList.remove('bad'); ev.target.blur(); }
  });

  $('sizes').addEventListener('focusout', () => setTimeout(() => {
    if ($('sizes').dataset.stale && !$('sizes').contains(document.activeElement)) drawSizes();
  }, 0));

  $('errors').addEventListener('click', e => {
    const li = e.target.closest('li');
    if (!li) return;
    const l = Number(li.dataset.l), c = Number(li.dataset.c);
    if (l) vscode.postMessage({ type: 'reveal', line: l, col: c });
  });

  window.addEventListener('resize', () => drawBoxes());

  window.addEventListener('message', ({ data: m }) => {
    if (m.type === 'settings') { settings = { ...settings, ...m.settings }; drawBar(); }
    else if (m.type === 'dumps') { known = m.dumps; drawBar(); }
    else if (m.type === 'status') setStatus(m.text, m.busy, m.error);
    else if (m.type === 'stale') $('stale').hidden = !m.stale;
    else if (m.type === 'result') {
      const errors = m.reply.errors || [];
      drawErrors(errors);
      if (!m.reply.renders.length && errors.length) return; // keep the last good picture while the text is broken
      last = m.reply;
      const r = render();
      const d = r && known.find(k => k.key === r.dump);
      const data = !r || r.error ? '' : r.dummyData ? ', dummy data' : r.generic ? ', generic data' : ', design data';
      $('shown').textContent = r ? `${d ? d.name : r.dump}${data}${r.ms != null ? ', ' + r.ms + ' ms' : ''}` : '';
      $('shown').title = r && r.dummyProblems && r.dummyProblems.length ? 'Problems while drawing:\n' + r.dummyProblems.join('\n') : '';
      if (r && r.note) setStatus(r.note);
      drawGates();
      drawToggles();
      drawShot();
      drawSizes();
    } else if (m.type === 'attributes') {
      if (selected === m.line + ':' + m.col) { written = m.found; drawSizes(); }
    } else if (m.type === 'cursor' && render()) {
      // The last element starting at or before the cursor on its line.
      const onLine = render().elements.filter(e => e.l === m.line && e.v).sort((a, b) => a.c - b.c);
      const at = onLine.filter(e => e.c <= m.col).pop() || onLine[0];
      if ((at ? key(at) : null) !== selected) select(at || null, false);
    }
  });

  drawBar();
  vscode.postMessage({ type: 'ready' });
})();
