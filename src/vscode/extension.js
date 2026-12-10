const crypto = require('crypto');
const fs = require('fs');
const path = require('path');
const vscode = require('vscode');
const { RendererHost } = require('./renderer-host');
const xaml = require('./xaml-edit');

const DEFAULT_SETTINGS = { version: 'HeartGold', language: 'US', revision: null, hgEngine: false, beta: false, dark: true, size: 'view', zoom: 'fit', mouse: 'pick' };
const SIZES = { view: [0, 0], small: [1100, 760], laptop: [1366, 768], full: [1920, 1080] };
const TYPING_DELAY_MS = 250;

function dspreRootFor(file) {
  const configured = vscode.workspace.getConfiguration('dspreViewer').get('dspreRoot');
  if (configured) return configured;
  let dir = path.dirname(file);
  for (;;) {
    if (fs.existsSync(path.join(dir, 'DSPRE.Avalonia', 'DSPRE.Avalonia.csproj'))) return dir;
    const up = path.dirname(dir);
    if (up === dir) return null;
    dir = up;
  }
}

function dummyDataDir(context) {
  const configured = vscode.workspace.getConfiguration('dspreViewer').get('dummyDataDir');
  if (configured) return configured;
  return [path.join(context.extensionPath, 'dummy-data'), path.join(context.extensionPath, '..', '..', 'dummy-data')].find(p => fs.existsSync(p)) || null;
}

const isXaml = doc => doc && doc.uri.scheme === 'file' && doc.fileName.toLowerCase().endsWith('.axaml');

class Preview {
  /** @param {vscode.ExtensionContext} context @param {RendererHost} host @param {vscode.OutputChannel} log */
  constructor(context, host, log) {
    this.context = context;
    this.host = host;
    this.log = log;
    this.panel = null;
    this.doc = null;
    this.settings = { ...DEFAULT_SETTINGS, ...context.workspaceState.get('settings', {}) };
    this.timer = null;
    this.busy = false;
    this.again = false;
    this.builtAt = 0;
    // The text drawn while a size is dragged, before it is written to the file.
    this.dragged = null;
    this.selected = null;
    // Clicks, wheel turns and keys for the picture shown, sent with the next drawing.
    this.inputs = [];
    this.gateNotes = vscode.window.createTextEditorDecorationType({
      after: { color: new vscode.ThemeColor('editorCodeLens.foreground'), fontStyle: 'italic', margin: '0 0 0 2em' },
    });
    this.notes = [];
    context.subscriptions.push(this.gateNotes);
    host.onExit = code => this.post({ type: 'status', text: `The preview stopped (exit code ${code}). Rebuild starts it again.`, error: true });
  }

  open(doc) {
    if (!this.panel) {
      this.panel = vscode.window.createWebviewPanel('dspreViewer', 'XAML preview', { viewColumn: vscode.ViewColumn.Beside, preserveFocus: true }, {
        enableScripts: true,
        retainContextWhenHidden: true,
        localResourceRoots: [vscode.Uri.joinPath(this.context.extensionUri, 'media')],
      });
      this.panel.iconPath = new vscode.ThemeIcon('open-preview');
      this.panel.webview.html = this.html(this.panel.webview);
      this.panel.webview.onDidReceiveMessage(m => this.receive(m));
      this.panel.onDidDispose(() => { this.panel = null; this.host.stop(); this.showNotes([]); });
    } else {
      this.panel.reveal(undefined, true);
    }
    this.show(doc);
  }

  /** Follows the XAML file in front, like VS Code's Markdown preview. */
  show(doc) {
    if (!isXaml(doc)) return;
    if (doc !== this.doc) { this.selected = null; this.dragged = null; this.inputs = []; this.showNotes([]); }
    this.doc = doc;
    this.panel.title = path.basename(doc.fileName) + ' preview';
    this.schedule(0);
  }

  schedule(delay = TYPING_DELAY_MS) {
    if (!this.panel || !this.doc) return;
    clearTimeout(this.timer);
    this.timer = setTimeout(() => this.render(), delay);
  }

  async render() {
    if (this.busy) { this.again = true; return; }
    const doc = this.doc;
    const root = dspreRootFor(doc.fileName);
    if (!root) {
      this.post({ type: 'status', text: 'This file isn\'t in a DSPRE checkout. Set Dspre Root in the settings.', error: true });
      return;
    }
    this.busy = true;
    try {
      if (!this.host.proc || this.host.root !== root) {
        this.post({ type: 'status', text: this.host.hasBuild(root) ? 'Starting the preview' : 'Building the preview for this DSPRE checkout. The first build takes about a minute.', busy: true });
        const ready = await this.host.ensure(root, line => this.post({ type: 'status', text: line, busy: true }));
        this.builtAt = Date.now();
        this.post({ type: 'dumps', dumps: ready.dumps });
        // Catch changes made while VS Code was closed.
        if (this.host.sourceNewer(root)) this.post({ type: 'stale', stale: true });
      }
      this.watch(root);
      const [width, height] = SIZES[this.settings.size] || SIZES.view;
      const input = this.inputs.splice(0);
      const reply = await this.host.render({
        path: doc.fileName,
        projectDir: path.join(root, 'DSPRE.Avalonia'),
        xaml: this.dragged ?? doc.getText(),
        dumps: [this.dumpId()],
        width, height,
        dark: this.settings.dark,
        beta: this.settings.beta,
        hgEngine: this.settings.hgEngine && this.settings.version === 'HeartGold',
        dummyData: dummyDataDir(this.context),
        input: input.length ? input : undefined,
      });
      if (reply.notBuilt) this.post({ type: 'stale', stale: true });
      if (doc === this.doc) {
        this.post({ type: 'result', reply, file: path.basename(doc.fileName) });
        if (reply.renders.length) this.showNotes(this.notesFor(doc, reply.renders[0].gates || []));
        this.sendAttributes();
      }
      this.post({ type: 'status', text: '' });
    } catch (e) {
      this.post({ type: 'status', text: e.message, error: true });
    } finally {
      this.busy = false;
      if (this.again) { this.again = false; this.schedule(0); }
    }
  }

  /** Offers a rebuild when DSPRE's C# changes, from any editor, git or tool. */
  watch(root) {
    if (this.watched === root) return;
    if (this.watcher) this.watcher.dispose();
    this.watched = root;
    this.watcher = vscode.workspace.createFileSystemWatcher(
      new vscode.RelativePattern(vscode.Uri.file(root), '{DSPRE.Avalonia,DSPRE.Core}/**/*.{cs,csproj}'));
    const changed = uri => {
      if (!/[\\/](bin|obj)[\\/]/i.test(path.relative(root, uri.fsPath))) this.post({ type: 'stale', stale: true });
    };
    this.watcher.onDidChange(changed);
    this.watcher.onDidCreate(changed);
    this.watcher.onDidDelete(changed);
    this.context.subscriptions.push(this.watcher);
  }

  /** Key of the dump matching the chosen game, language and revision, like "IPKE:0". */
  dumpId() {
    const { version, language, revision } = this.settings;
    const same = this.host.dumps.filter(d => d.version === version && d.language === language);
    const match = same.find(d => d.revision === revision) || same[same.length - 1]
      || this.host.dumps.find(d => d.version === version && d.language === 'US')
      || this.host.dumps.find(d => d.version === version);
    return match ? match.key : 'IPKE:0';
  }

  async rebuild() {
    const doc = this.doc || vscode.window.activeTextEditor?.document;
    const root = doc && dspreRootFor(doc.fileName);
    if (!root) { vscode.window.showWarningMessage('Open a DSPRE .axaml file first.'); return; }
    this.post({ type: 'status', text: 'Building the preview', busy: true });
    try {
      const ready = await this.host.restart(root, line => this.post({ type: 'status', text: line, busy: true }));
      this.builtAt = Date.now();
      this.post({ type: 'dumps', dumps: ready.dumps });
      this.post({ type: 'stale', stale: false });
      this.schedule(0);
    } catch (e) {
      this.post({ type: 'status', text: e.message, error: true });
    }
  }

  receive(m) {
    if (m.type === 'ready') {
      this.post({ type: 'settings', settings: this.settings });
      if (this.host.dumps.length) this.post({ type: 'dumps', dumps: this.host.dumps });
      this.schedule(0);
    } else if (m.type === 'settings') {
      this.settings = { ...this.settings, ...m.settings };
      this.context.workspaceState.update('settings', this.settings);
      this.post({ type: 'settings', settings: this.settings });
      // Zoom and click mode don't change the drawing.
      if (Object.keys(m.settings).some(k => k !== 'zoom' && k !== 'mouse')) this.schedule(0);
    } else if (m.type === 'reveal' && this.doc) {
      this.reveal(m.line, m.col);
    } else if (m.type === 'rebuild') {
      this.rebuild();
    } else if (m.type === 'select') {
      this.selected = m.line ? { line: m.line, col: m.col } : null;
      this.sendAttributes();
    } else if (m.type === 'drag' && this.doc) {
      const text = this.doc.getText();
      const edits = xaml.editsFor(text, m.line, m.col, m.changes);
      if (edits) { this.dragged = xaml.apply(text, edits); this.schedule(0); }
    } else if (m.type === 'change' && this.doc) {
      this.dragged = null;
      this.write(m.line, m.col, m.changes);
    } else if (m.type === 'goto' && this.doc) {
      const at = m.name && xaml.attributePosition(this.doc.getText(), m.line, m.col, m.name);
      this.reveal(at ? at.line : m.line, at ? at.col : m.col);
    } else if (m.type === 'input' && this.doc) {
      this.inputs.push(...m.events);
      this.schedule(0);
    } else if (m.type === 'resource') {
      this.revealResource(m.key);
    }
  }

  /** One note per line with a gated part: shown or hidden here, when DSPRE shows it, and how to show it. */
  notesFor(doc, gates) {
    const byLine = new Map();
    for (const g of gates) if (g.l > 0 && g.l <= doc.lineCount && !byLine.has(g.l)) byLine.set(g.l, g);
    return [...byLine.values()].map(g => ({
      range: doc.lineAt(g.l - 1).range.with({ start: doc.lineAt(g.l - 1).range.end }),
      hoverMessage: g.why ? 'DSPRE: ' + g.why : undefined,
      renderOptions: { after: { contentText: g.shown ? `${g.name}: shown ${g.when}.` : `${g.name}: hidden here, shown ${g.when}. ${g.show || ''}`.trim() } },
    }));
  }

  showNotes(notes) {
    this.notes = notes;
    for (const editor of vscode.window.visibleTextEditors) {
      if (editor.document === this.doc) editor.setDecorations(this.gateNotes, notes);
    }
  }

  /** Sends the selected element's attributes and grid sizes as written. */
  sendAttributes() {
    if (!this.doc || !this.selected) return;
    const found = xaml.describe(this.doc.getText(), this.selected.line, this.selected.col);
    this.post({ type: 'attributes', line: this.selected.line, col: this.selected.col, found });
  }

  /** One undoable edit of the file, touching only the changed attributes. */
  async write(line, col, changes) {
    const doc = this.doc;
    const edits = xaml.editsFor(doc.getText(), line, col, changes);
    if (!edits) {
      this.post({ type: 'status', text: 'That element moved in the file. Click it again.', error: true });
      return;
    }
    if (!edits.length) { this.schedule(0); return; }
    const edit = new vscode.WorkspaceEdit();
    for (const e of edits) edit.replace(doc.uri, new vscode.Range(doc.positionAt(e.start), doc.positionAt(e.end)), e.text);
    if (!await vscode.workspace.applyEdit(edit)) this.post({ type: 'status', text: 'The file could not be changed.', error: true });
  }

  /** Opens where a resource key is defined, in any XAML file of the checkout. */
  async revealResource(key) {
    const root = this.doc && dspreRootFor(this.doc.fileName);
    if (!root || !key) return;
    const files = await vscode.workspace.findFiles(new vscode.RelativePattern(path.join(root, 'DSPRE.Avalonia'), '**/*.axaml'), '**/{bin,obj}/**');
    const pattern = new RegExp(`x:Key="${key.replace(/[.*+?^${}()|[\]\\]/g, '\\$&')}"`);
    for (const uri of files) {
      const text = fs.readFileSync(uri.fsPath, 'utf8');
      const m = pattern.exec(text);
      if (!m) continue;
      const doc = await vscode.workspace.openTextDocument(uri);
      const editor = await vscode.window.showTextDocument(doc, { viewColumn: vscode.ViewColumn.One });
      const pos = doc.positionAt(m.index);
      editor.selection = new vscode.Selection(pos, pos);
      editor.revealRange(new vscode.Range(pos, pos), vscode.TextEditorRevealType.InCenterIfOutsideViewport);
      return;
    }
    this.post({ type: 'status', text: `No XAML file defines ${key}.`, error: true });
  }

  async reveal(line, col) {
    const editor = await vscode.window.showTextDocument(this.doc, { viewColumn: vscode.ViewColumn.One, preserveFocus: false });
    const pos = new vscode.Position(Math.max(0, line - 1), Math.max(0, col - 1));
    editor.selection = new vscode.Selection(pos, pos);
    editor.revealRange(new vscode.Range(pos, pos), vscode.TextEditorRevealType.InCenterIfOutsideViewport);
  }

  post(message) { if (this.panel) this.panel.webview.postMessage(message); }

  html(webview) {
    const nonce = crypto.randomBytes(16).toString('base64');
    const media = f => webview.asWebviewUri(vscode.Uri.joinPath(this.context.extensionUri, 'media', f));
    return `<!DOCTYPE html>
<html lang="en"><head><meta charset="utf-8">
<meta http-equiv="Content-Security-Policy" content="default-src 'none'; img-src data:; style-src ${webview.cspSource}; script-src 'nonce-${nonce}';">
<meta name="viewport" content="width=device-width,initial-scale=1">
<link rel="stylesheet" href="${media('preview.css')}">
<title>XAML preview</title></head>
<body>
<header class="bar">
  <select id="version" title="Game"></select>
  <select id="language" title="Language"></select>
  <select id="revision" title="Revision" hidden></select>
  <label class="check" title="hg-engine folder project"><input type="checkbox" id="hgEngine"> hg-engine</label>
  <label class="check"><input type="checkbox" id="beta"> Beta</label>
  <select id="theme" title="Theme"><option value="dark">Dark</option><option value="light">Light</option></select>
  <select id="size" title="Window size"><option value="view">Normal size</option><option value="small">1100 x 760</option><option value="laptop">1366 x 768</option><option value="full">1920 x 1080</option></select>
  <select id="mouse" title="What a click in the picture does"><option value="pick">Click picks a part</option><option value="use">Click uses the view</option></select>
  <select id="zoom" title="Zoom"><option value="fit">Fit to panel</option><option value="0.5">50%</option><option value="0.75">75%</option><option value="1">100%</option><option value="1.5">150%</option></select>
</header>
<div id="stale" class="notice" hidden>C# files changed since the preview was built. <button id="rebuild">Rebuild</button></div>
<div id="closed" class="notice" hidden></div>
<div class="line"><span id="status" class="status"></span><span id="shown" class="shown"></span></div>
<div id="gated" class="gated" hidden></div>
<section id="errors" class="list errors" hidden></section>
<div class="work"><main id="shot" class="shot"></main><aside id="sizes" class="sizes" hidden></aside></div>
<script nonce="${nonce}" src="${media('preview.js')}"></script>
</body></html>`;
  }
}

/** @param {vscode.ExtensionContext} context */
function activate(context) {
  const log = vscode.window.createOutputChannel('DSPRE XAML Preview');
  const host = new RendererHost(context, log);
  const preview = new Preview(context, host, log);

  context.subscriptions.push(
    log,
    { dispose: () => host.stop() },
    vscode.commands.registerCommand('dspreViewer.open', uri => {
      const doc = uri ? vscode.workspace.textDocuments.find(d => d.uri.toString() === uri.toString()) : vscode.window.activeTextEditor?.document;
      if (doc && isXaml(doc)) { preview.open(doc); return; }
      if (uri) vscode.workspace.openTextDocument(uri).then(d => preview.open(d));
      else vscode.window.showWarningMessage('Open a DSPRE .axaml file first.');
    }),
    vscode.commands.registerCommand('dspreViewer.rebuild', () => preview.rebuild()),
    vscode.workspace.onDidChangeTextDocument(e => { if (preview.doc && e.document === preview.doc) preview.schedule(); }),
    vscode.window.onDidChangeActiveTextEditor(e => { if (preview.panel && e && isXaml(e.document) && e.document !== preview.doc) preview.show(e.document); }),
    // An editor opened again on the same file gets the notes back.
    vscode.window.onDidChangeVisibleTextEditors(() => { if (preview.panel) preview.showNotes(preview.notes); }),
    vscode.window.onDidChangeTextEditorSelection(e => {
      if (preview.panel && e.textEditor.document === preview.doc) preview.post({ type: 'cursor', line: e.selections[0].active.line + 1, col: e.selections[0].active.character + 1 });
    }),
  );
  // Lets scripted checks change settings.
  return { setSettings: settings => preview.receive({ type: 'settings', settings }) };
}

function deactivate() {}

module.exports = { activate, deactivate };
