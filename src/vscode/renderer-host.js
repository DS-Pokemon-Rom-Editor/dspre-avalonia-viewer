// Builds the renderer against a DSPRE checkout and runs it, one JSON line per request and reply.
const cp = require('child_process');
const crypto = require('crypto');
const fs = require('fs');
const os = require('os');
const path = require('path');
const readline = require('readline');
const vscode = require('vscode');

const EXE = process.platform === 'win32' ? 'dspre-viewer-renderer.exe' : 'dspre-viewer-renderer';
const KEEP_BUILDS = 1;
// obj holds generated .cs that every build rewrites.
const SKIP_DIRS = new Set(['bin', 'obj']);

class RendererHost {
  /** @param {vscode.ExtensionContext} context @param {vscode.OutputChannel} log */
  constructor(context, log) {
    this.context = context;
    this.log = log;
    this.proc = null;
    this.root = null;
    this.dumps = [];
    this.pending = new Map();
    this.nextId = 1;
    this.starting = null;
    this.building = null;
    this.onExit = () => {};
  }

  project() {
    const candidates = [
      path.join(this.context.extensionPath, 'renderer', 'Dspre.Viewer.Renderer.csproj'),
      path.join(this.context.extensionPath, '..', 'Renderer', 'Dspre.Viewer.Renderer.csproj'),
    ];
    const found = candidates.find(p => fs.existsSync(p));
    if (!found) throw new Error('The preview\'s renderer is missing from the extension.');
    return found;
  }

  buildsDir(root) {
    const key = crypto.createHash('sha1').update(path.resolve(root).toLowerCase()).digest('hex').slice(0, 12);
    return path.join(this.context.globalStorageUri.fsPath, 'renderer', key);
  }

  /** Last build for this checkout, unless the renderer source is newer (an extension update). */
  lastGood(root) {
    const exe = this.context.globalState.get('lastGood:' + path.resolve(root).toLowerCase());
    if (!exe || !fs.existsSync(exe)) return null;
    const dir = path.dirname(this.project());
    const newest = fs.readdirSync(dir).filter(f => /\.(cs|csproj)$/.test(f))
      .reduce((t, f) => Math.max(t, fs.statSync(path.join(dir, f)).mtimeMs), 0);
    // The compiled dll keeps its compile time when copied into the build folder.
    const dll = path.join(path.dirname(exe), 'dspre-viewer-renderer.dll');
    return fs.existsSync(dll) && newest <= fs.statSync(dll).mtimeMs ? exe : null;
  }

  hasBuild(root) { return this.lastGood(root) !== null; }

  /** True when DSPRE source is newer than the running build. */
  sourceNewer(root) {
    const dll = this.exe && path.join(path.dirname(this.exe), 'DSPRE.Avalonia.dll');
    if (!dll || !fs.existsSync(dll)) return false;
    const built = fs.statSync(dll).mtimeMs;
    const newer = dir => {
      let entries = [];
      try { entries = fs.readdirSync(dir, { withFileTypes: true }); } catch { return false; }
      return entries.some(e => e.isDirectory()
        ? !SKIP_DIRS.has(e.name.toLowerCase()) && newer(path.join(dir, e.name))
        : /\.(cs|csproj)$/.test(e.name) && fs.statSync(path.join(dir, e.name)).mtimeMs > built);
    };
    return newer(path.join(root, 'DSPRE.Avalonia')) || newer(path.join(root, 'DSPRE.Core'));
  }

  /** Builds into a new folder, so a running renderer keeps its files. */
  build(root, onLine) {
    if (this.building) return this.building;
    this.building = new Promise((resolve, reject) => {
      const stamp = new Date().toISOString().replace(/\D/g, '').slice(0, 14);
      const out = path.join(this.buildsDir(root), stamp);
      const project = this.project();
      const dotnet = vscode.workspace.getConfiguration('dspreViewer').get('dotnetPath') || 'dotnet';
      const args = ['build', project, '-c', 'Release', '-nologo', '-v', 'q', '-p:DspreRoot=' + root, '-o', out];
      this.log.appendLine(`> ${dotnet} ${args.join(' ')}`);
      const child = cp.spawn(dotnet, args, { cwd: path.dirname(project), shell: false });
      const tail = [];
      const take = data => data.toString().split(/\r?\n/).filter(Boolean).forEach(l => {
        this.log.appendLine(l);
        tail.push(l);
        if (tail.length > 40) tail.shift();
        if (onLine) onLine(l);
      });
      child.stdout.on('data', take);
      child.stderr.on('data', take);
      child.on('error', e => reject(new Error(`Couldn't run ${dotnet}: ${e.message}`)));
      child.on('close', code => {
        const exe = path.join(out, EXE);
        if (code !== 0 || !fs.existsSync(exe)) {
          const errors = tail.filter(l => / error /.test(l)).slice(0, 5);
          reject(new Error('The build failed.' + (errors.length ? '\n' + errors.join('\n') : '')));
          return;
        }
        this.context.globalState.update('lastGood:' + path.resolve(root).toLowerCase(), exe);
        this.prune(root, out);
        resolve(exe);
      });
    }).finally(() => { this.building = null; });
    return this.building;
  }

  prune(root, keep) {
    const dir = this.buildsDir(root);
    let folders = [];
    try { folders = fs.readdirSync(dir).filter(f => /^\d{14}$/.test(f)).sort(); } catch { return; }
    const running = this.proc && this.exe ? path.dirname(this.exe) : null;
    for (const f of folders.slice(0, Math.max(0, folders.length - KEEP_BUILDS))) {
      const full = path.join(dir, f);
      if (full === keep || full === running) continue;
      try { fs.rmSync(full, { recursive: true, force: true }); } catch { /* still in use */ }
    }
  }

  /** Starts the renderer for this checkout, building it first if there is no build yet. */
  async ensure(root, onLine) {
    if (this.proc && this.root === root) return this.starting;
    this.stop();
    const exe = this.lastGood(root) || await this.build(root, onLine);
    return this.start(root, exe);
  }

  async restart(root, onLine) {
    const exe = await this.build(root, onLine);
    this.stop();
    return this.start(root, exe);
  }

  start(root, exe) {
    this.root = root;
    this.exe = exe;
    const data = path.join(os.tmpdir(), 'dspre-viewer', 'cwd');
    fs.mkdirSync(data, { recursive: true });
    const proc = cp.spawn(exe, ['--serve'], { cwd: data, shell: false });
    this.proc = proc;
    this.starting = new Promise((resolve, reject) => {
      const lines = readline.createInterface({ input: proc.stdout });
      let ready = false;
      lines.on('line', line => {
        let msg;
        try { msg = JSON.parse(line); } catch { this.log.appendLine('renderer: ' + line); return; }
        if (msg.type === 'ready') { ready = true; this.dumps = msg.dumps; resolve(msg); return; }
        // A renderer exits after a failed drawing, so the next render starts a new one.
        if (msg.restart && this.proc === proc) this.proc = null;
        const waiting = this.pending.get(msg.id);
        if (waiting) { this.pending.delete(msg.id); waiting.resolve(msg); }
        else if (msg.type === 'error') this.log.appendLine('renderer: ' + msg.message);
      });
      proc.stderr.on('data', d => this.log.append(d.toString()));
      proc.on('error', e => { if (!ready) reject(e); });
      proc.on('exit', code => {
        const unexpected = this.proc === proc;
        if (unexpected) this.proc = null;
        const failure = new Error(`The preview stopped (exit code ${code}). Details are in the DSPRE XAML Preview output.`);
        if (!ready) reject(failure);
        for (const w of this.pending.values()) w.reject(failure);
        this.pending.clear();
        if (unexpected) this.onExit(code);
      });
    });
    return this.starting;
  }

  render(request) {
    if (!this.proc) return Promise.reject(new Error('The preview isn\'t running.'));
    const id = this.nextId++;
    return new Promise((resolve, reject) => {
      this.pending.set(id, { resolve, reject });
      this.proc.stdin.write(JSON.stringify({ ...request, id }) + '\n');
    });
  }

  stop() {
    if (!this.proc) return;
    const proc = this.proc;
    this.proc = null;
    try { proc.stdin.end(); } catch { /* already gone */ }
    setTimeout(() => { if (proc.exitCode === null) proc.kill(); }, 3000);
  }
}

module.exports = { RendererHost };
