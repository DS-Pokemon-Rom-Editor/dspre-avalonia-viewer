# dspre-avalonia-viewer

Previews DSPRE's Avalonia views for any game, language, hg-engine and beta, with dummy data and no ROM.

Install: see [INSTALL.md](INSTALL.md), or the notes on the latest release.

## Releases

Pushing to `main` with a new version in `src/vscode/package.json` publishes a release with the
`.vsix` file, the commits since the last release, and the install steps.

Build the `.vsix` locally with `node src/vscode/pack.js`. It lands in `out/`.
