// VS Code only auto-updates gallery extensions, so this checks GitHub releases
const fs = require('fs');
const path = require('path');
const vscode = require('vscode');

const LATEST = 'https://api.github.com/repos/DS-Pokemon-Rom-Editor/dspre-avalonia-viewer/releases/latest';
const DAY_MS = 24 * 60 * 60 * 1000;
// Keeps even an overdue check out of window startup
const START_DELAY_MS = 10 * 1000;
const ASK_TIMEOUT_MS = 30 * 1000;
const DOWNLOAD_TIMEOUT_MS = 2 * 60 * 1000;
const HEADERS = { 'User-Agent': 'dspre-xaml-preview' };

const parts = v => String(v).replace(/^v/, '').split('.').map(n => parseInt(n, 10) || 0);
function newer(a, b) {
  const x = parts(a), y = parts(b);
  for (let i = 0; i < Math.max(x.length, y.length); i++) if ((x[i] || 0) !== (y[i] || 0)) return (x[i] || 0) > (y[i] || 0);
  return false;
}

const enabled = () => vscode.workspace.getConfiguration('dspreViewer').get('checkForUpdates') !== false;

// All windows share the last check time, so only one checks a day
function startUpdateChecks(context, log) {
  const folder = path.join(context.globalStorageUri.fsPath, 'updates');
  removeOldDownloads(folder);
  let timer = null;
  let asking = false;
  let stopped = false;
  // A last check in the future means the clock was set back
  const dueIn = () => {
    const last = context.globalState.get('updateCheckedAt', 0);
    return last > Date.now() ? 0 : last + DAY_MS - Date.now();
  };
  const arm = () => {
    clearTimeout(timer);
    timer = null;
    if (stopped || !enabled()) return;
    timer = setTimeout(run, Math.max(START_DELAY_MS, dueIn()));
  };
  const run = async () => {
    timer = null;
    // Another window may have checked since this timer was set.
    if (!enabled() || asking || dueIn() > 0) { arm(); return; }
    asking = true;
    try {
      await context.globalState.update('updateCheckedAt', Date.now());
      await check(context, log, folder);
    } catch (e) {
      log.appendLine('Update check failed: ' + e.message);
    } finally { asking = false; arm(); }
  };
  arm();
  return vscode.Disposable.from(
    { dispose: () => { stopped = true; clearTimeout(timer); } },
    vscode.workspace.onDidChangeConfiguration(e => { if (e.affectsConfiguration('dspreViewer.checkForUpdates')) arm(); }),
  );
}

// Skip recent files in case another window is installing one
function removeOldDownloads(folder) {
  try {
    for (const name of fs.readdirSync(folder)) {
      const file = path.join(folder, name);
      if (Date.now() - fs.statSync(file).mtimeMs > DAY_MS) fs.rmSync(file, { force: true });
    }
  } catch { /* no folder yet */ }
}

async function check(context, log, folder) {
  let release;
  try {
    const reply = await fetch(LATEST, { headers: { ...HEADERS, Accept: 'application/vnd.github+json' }, signal: AbortSignal.timeout(ASK_TIMEOUT_MS) });
    if (!reply.ok) { log.appendLine(`Update check: GitHub replied ${reply.status}.`); return; }
    release = await reply.json();
  } catch (e) {
    log.appendLine('Update check failed: ' + e.message);
    return;
  }
  const current = context.extension.packageJSON.version;
  const asset = (release.assets || []).find(a => /^dspre-xaml-preview-\d+\.\d+\.\d+\.vsix$/.test(a.name));
  if (!asset || !newer(release.tag_name, current)) return;
  const version = String(release.tag_name).replace(/^v/, '');
  const choice = await vscode.window.showInformationMessage(`DSPRE XAML Preview ${version} is out. ${current} is installed.`, 'Update', 'Release notes');
  if (choice === 'Release notes') { vscode.env.openExternal(vscode.Uri.parse(release.html_url)); return; }
  if (choice !== 'Update') return;
  const file = path.join(folder, asset.name);
  try {
    await vscode.window.withProgress({ location: vscode.ProgressLocation.Notification, title: `Installing DSPRE XAML Preview ${version}` }, async () => {
      const reply = await fetch(asset.browser_download_url, { headers: HEADERS, signal: AbortSignal.timeout(DOWNLOAD_TIMEOUT_MS) });
      if (!reply.ok) throw new Error(`the download failed (HTTP ${reply.status})`);
      const bytes = Buffer.from(await reply.arrayBuffer());
      if (asset.size && bytes.length !== asset.size) throw new Error(`the download stopped at ${bytes.length} of ${asset.size} bytes`);
      fs.mkdirSync(folder, { recursive: true });
      fs.writeFileSync(file, bytes);
      await vscode.commands.executeCommand('workbench.extensions.installExtension', vscode.Uri.file(file));
    });
  } catch (e) {
    const why = e.name === 'TimeoutError' ? 'the download timed out' : e.message.charAt(0).toLowerCase() + e.message.slice(1);
    vscode.window.showErrorMessage(`The update couldn't be installed: ${why}`);
    return;
  } finally {
    fs.rmSync(file, { force: true });
  }
  const reload = await vscode.window.showInformationMessage(`DSPRE XAML Preview ${version} is installed. Reload the window to use it.`, 'Reload');
  if (reload) vscode.commands.executeCommand('workbench.action.reloadWindow');
}

module.exports = { startUpdateChecks, newer };
