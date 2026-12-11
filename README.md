# dspre-avalonia-viewer

Previews DSPRE's Avalonia views in VS Code and Visual Studio, for any game and language, with or without hg-engine
and beta. Dummy data stands in for a ROM.

Install: see [INSTALL.md](INSTALL.md), or the notes on the latest release.

## Releases

Pushing to `main` with a new version in `src/vscode/package.json` publishes a release with both `.vsix` files, the
commits since the last release, and the install steps. The version in `src/visualstudio/source.extension.vsixmanifest`
must match, or the release stops.

Build locally:

- VS Code: `node src/vscode/pack.js`. It lands in `out/`.
- Visual Studio: build `src/visualstudio/Dspre.Viewer.VisualStudio.csproj` with Visual Studio's MSBuild. It lands in
  `src/visualstudio/bin/Release/net472/`.
