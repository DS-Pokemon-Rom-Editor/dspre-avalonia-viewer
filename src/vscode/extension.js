const crypto = require('crypto');
const fs = require('fs');
const path = require('path');
const vscode = require('vscode');
const { RendererHost } = require('./renderer-host');
const { startUpdateChecks } = require('./update');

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
    this.dragSeq = 0;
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
      this.drag(m.line, m.col, m.changes);
    } else if (m.type === 'change' && this.doc) {
      this.dragged = null;
      this.dragSeq++;
      this.write(m.line, m.col, m.changes);
    } else if (m.type === 'goto' && this.doc) {
      this.goto(m.line, m.col, m.name);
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

  /** In the renderer so VS Code and Visual Studio share one copy. */
  askXaml(type, text, fields) {
    return this.host.render({ type, xaml: text, ...fields });
  }

  /** Sends the selected element's attributes and grid sizes as written. */
  async sendAttributes() {
    if (!this.doc || !this.selected) return;
    const { line, col } = this.selected;
    try {
      const reply = await this.askXaml('describe', this.doc.getText(), { line, col });
      this.post({ type: 'attributes', line, col, found: reply.found ?? null });
    } catch { /* the renderer restarts, and the next drawing sends them again */ }
  }

  /** Draws a dragged size before it is written. Replies after the drop are ignored. */
  async drag(line, col, changes) {
    const seq = ++this.dragSeq;
    try {
      const reply = await this.askXaml('edits', this.doc.getText(), { line, col, changes });
      if (seq !== this.dragSeq || reply.text == null) return;
      this.dragged = reply.text;
      this.schedule(0);
    } catch { /* the drop writes the file anyway */ }
  }

  async goto(line, col, name) {
    let at = null;
    if (name) {
      try { at = (await this.askXaml('position', this.doc.getText(), { line, col, name })).at; } catch { /* go to the element */ }
    }
    this.reveal(at ? at.line : line, at ? at.col : col);
  }

  /** One undoable edit of the file, touching only the changed attributes. */
  async write(line, col, changes) {
    const doc = this.doc;
    // Typing during the round trip moves the offsets, so ask again.
    for (let attempt = 0; attempt < 3; attempt++) {
      const version = doc.version;
      let reply;
      try { reply = await this.askXaml('edits', doc.getText(), { line, col, changes }); } catch (e) {
        this.post({ type: 'status', text: e.message, error: true });
        return;
      }
      if (doc.version !== version) continue;
      if (!reply.edits) {
        this.post({ type: 'status', text: 'That element moved in the file. Click it again.', error: true });
        return;
      }
      if (!reply.edits.length) { this.schedule(0); return; }
      const edit = new vscode.WorkspaceEdit();
      for (const e of reply.edits) edit.replace(doc.uri, new vscode.Range(doc.positionAt(e.start), doc.positionAt(e.end)), e.text);
      if (!await vscode.workspace.applyEdit(edit)) this.post({ type: 'status', text: 'The file could not be changed.', error: true });
      return;
    }
    this.post({ type: 'status', text: 'The file kept changing. Drag again.', error: true });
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

  /** The panel page, from the template Visual Studio also fills. */
  html(webview) {
    const nonce = crypto.randomBytes(16).toString('base64');
    const media = webview.asWebviewUri(vscode.Uri.joinPath(this.context.extensionUri, 'media')) + '/';
    const fill = {
      csp: `default-src 'none'; img-src data:; style-src ${webview.cspSource}; script-src 'nonce-${nonce}';`,
      media, head: '', nonce,
    };
    const page = fs.readFileSync(path.join(this.context.extensionPath, 'media', 'panel.html'), 'utf8');
    return page.replace(/\{\{(\w+)\}\}/g, (_, name) => fill[name]);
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
  context.subscriptions.push(startUpdateChecks(context, log));
  // Lets scripted checks change settings.
  return { setSettings: settings => preview.receive({ type: 'settings', settings }) };
}

function deactivate() {}

module.exports = { activate, deactivate };
