// Builds the extension file in out/, with the renderer's source and the dummy data inside.
const cp = require('child_process');
const fs = require('fs');
const path = require('path');

const VSCE = '@vscode/vsce@4.1.1';
const repo = path.resolve(__dirname, '..', '..');
const out = path.join(repo, 'out');
const stage = path.join(out, 'vscode');
const skip = ['pack.js', 'node_modules', 'bin', 'obj'];
const keep = f => !skip.includes(path.basename(f));

fs.rmSync(out, { recursive: true, force: true });
fs.cpSync(__dirname, stage, { recursive: true, filter: keep });
fs.cpSync(path.join(repo, 'src', 'Renderer'), path.join(stage, 'renderer'), { recursive: true, filter: keep });
fs.cpSync(path.join(repo, 'dummy-data'), path.join(stage, 'dummy-data'), { recursive: true });
fs.copyFileSync(path.join(repo, 'LICENSE'), path.join(stage, 'LICENSE'));

// VS Code's extension page loads README images only over https.
const IMAGES = 'https://github.com/DS-Pokemon-Rom-Editor/dspre-avalonia-viewer/raw/main/src/vscode';

// npx is a .cmd file on Windows, which only runs through a shell.
cp.execFileSync('npx', ['--yes', VSCE, 'package', '--no-dependencies', '--baseImagesUrl', IMAGES, '--out', out],
  { cwd: stage, stdio: 'inherit', shell: process.platform === 'win32' });
