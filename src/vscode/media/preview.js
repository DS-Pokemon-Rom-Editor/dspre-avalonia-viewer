(() => {
  const vscode = acquireVsCodeApi();
  const $ = id => document.getElementById(id);
  let settings = { version: 'HeartGold', language: 'US', revision: null, hgEngine: false, beta: false, dark: true, size: 'view', zoom: 'fit' };
  let known = [];
  let last = null;
  let selected = null;
  const tip = document.createElement('div');
  tip.className = 'tip';
  tip.hidden = true;
  document.body.appendChild(tip);

  const esc = s => String(s ?? '').replace(/[&<>"']/g, c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c]));
  const key = e => e.l + ':' + e.c;
  const versions = () => [...new Set(known.map(d => d.version))];
  const languagesOf = v => [...new Set(known.filter(d => d.version === v).map(d => d.language))];
  const revisionsOf = (v, l) => known.filter(d => d.version === v && d.language === l).map(d => d.revision);
  const latest = (v, l) => { const rs = revisionsOf(v, l); return rs.length ? rs[rs.length - 1] : null; };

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
    // hg-engine is built on HeartGold.
    const hg = settings.version === 'HeartGold';
    $('hgEngine').disabled = !hg;
    $('hgEngine').checked = hg && settings.hgEngine;
    $('hgEngine').parentElement.title = hg ? 'hg-engine folder project' : 'Only for HeartGold';
    $('beta').checked = settings.beta;
    $('theme').value = settings.dark ? 'dark' : 'light';
    $('size').value = settings.size;
    $('zoom').value = String(settings.zoom);
  }

  $('version').addEventListener('change', e => {
    const ls = languagesOf(e.target.value);
    const language = ls.includes(settings.language) ? settings.language : (ls.includes('US') ? 'US' : ls[0]);
    send({ version: e.target.value, language, revision: latest(e.target.value, language) });
  });
  $('language').addEventListener('change', e => send({ language: e.target.value, revision: latest(settings.version, e.target.value) }));
  $('revision').addEventListener('change', e => send({ revision: Number(e.target.value) }));
  $('hgEngine').addEventListener('change', e => send({ hgEngine: e.target.checked }));
  $('beta').addEventListener('change', e => send({ beta: e.target.checked }));
  $('theme').addEventListener('change', e => send({ dark: e.target.value === 'dark' }));
  $('size').addEventListener('change', e => send({ size: e.target.value }));
  $('zoom').addEventListener('change', e => { settings.zoom = e.target.value; vscode.postMessage({ type: 'settings', settings: { zoom: settings.zoom } }); drawShot(); });
  $('rebuild').addEventListener('click', () => vscode.postMessage({ type: 'rebuild' }));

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
  function hit(render, x, y) {
    let best = null;
    for (const e of render.elements) {
      if (!e.v || x < e.x || y < e.y || x > e.x + e.w || y > e.y + e.h) continue;
      if (!best || e.w * e.h <= best.w * best.h) best = e;
    }
    return best;
  }

  function scale(render) {
    if (settings.zoom !== 'fit') return Number(settings.zoom);
    const img = $('shot').querySelector('img');
    return img && img.clientWidth ? img.clientWidth / render.width : 1;
  }

  function drawShot() {
    const shot = $('shot');
    const r = last && last.renders[0];
    if (!r) { shot.innerHTML = ''; return; }
    if (r.error) { shot.innerHTML = `<div class="failed">${esc(r.error)}</div>`; return; }
    shot.innerHTML = `<div class="frame"><div class="stage"><img alt="Preview" src="data:image/png;base64,${r.png}"></div></div>`;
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
      drawBoxes();
    };
    if (img.complete) place(); else img.onload = place;
    const at = ev => {
      const s = scale(r);
      const rect = img.getBoundingClientRect();
      return hit(r, (ev.clientX - rect.left) / s, (ev.clientY - rect.top) / s);
    };
    frame.addEventListener('mousemove', ev => {
      const e = at(ev);
      drawBoxes(e);
      tip.hidden = !e;
      if (e) {
        tip.textContent = `${e.t}${e.n ? ' ' + e.n : ''}, line ${e.l}`;
        tip.style.left = ev.clientX + 12 + 'px';
        tip.style.top = ev.clientY + 12 + 'px';
      }
    });
    frame.addEventListener('mouseleave', () => { tip.hidden = true; drawBoxes(); });
    frame.addEventListener('click', ev => {
      const e = at(ev);
      if (!e) return;
      selected = key(e);
      drawBoxes();
      vscode.postMessage({ type: 'reveal', line: e.l, col: e.c });
    });
  }

  function drawBoxes(hover) {
    const r = last && last.renders[0];
    const stage = $('shot').querySelector('.stage');
    if (!r || !stage) return;
    const s = scale(r);
    stage.querySelectorAll('.box').forEach(b => b.remove());
    const add = (e, cls) => {
      const b = document.createElement('div');
      b.className = 'box ' + cls;
      Object.assign(b.style, { left: e.x * s + 'px', top: e.y * s + 'px', width: e.w * s + 'px', height: e.h * s + 'px' });
      stage.appendChild(b);
    };
    if (selected) for (const e of r.elements) if (e.v && key(e) === selected) add(e, 'sel');
    if (hover && key(hover) !== selected) add(hover, 'hover');
  }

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
      const r = last.renders[0];
      const d = r && known.find(k => k.key === r.dump);
      const data = !r || r.error ? '' : r.dummyData ? ', dummy data' : ', design data';
      $('shown').textContent = r ? `${d ? d.name : r.dump}${data}${r.ms != null ? ', ' + r.ms + ' ms' : ''}` : '';
      $('shown').title = r && r.dummyProblems && r.dummyProblems.length ? 'Dummy data that didn\'t apply: ' + r.dummyProblems.join('; ') : '';
      if (r && r.note) setStatus(r.note);
      drawShot();
    } else if (m.type === 'cursor' && last && last.renders[0]) {
      const at = last.renders[0].elements.filter(e => e.l === m.line && e.v).sort((a, b) => a.c - b.c)[0];
      selected = at ? key(at) : null;
      drawBoxes();
    }
  });

  drawBar();
  vscode.postMessage({ type: 'ready' });
})();
