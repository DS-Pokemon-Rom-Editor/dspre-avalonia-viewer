## Install

The VS Code and Visual Studio extensions both need a DSPRE checkout and the .NET SDK that builds DSPRE. The first
preview builds the renderer against the open checkout, which takes a minute.

### VS Code

Needs VS Code 1.95 or newer.

1. Download `dspre-xaml-preview-<version>.vsix` from the release.
2. In VS Code, open Extensions, then the `...` menu, then **Install from VSIX...**, and pick the file.
   From a terminal: `code --install-extension dspre-xaml-preview-<version>.vsix`.
3. Open the DSPRE folder and any `.axaml` file under `DSPRE.Avalonia`.
4. Click the preview button at the top right of the file, or run **DSPRE: Open XAML preview**.

The extension checks GitHub for a newer release once a day, unless `dspreViewer.checkForUpdates` is off.

### Visual Studio

Needs Visual Studio 2022 or 2026.

1. Download `dspre-xaml-preview-visualstudio-<version>.vsix` from the release, close Visual Studio, and open the file.
2. Open `DSPRE.sln` and any `.axaml` file under `DSPRE.Avalonia`. The preview opens beside it.
3. Reopen it from **View > Other Windows > DSPRE XAML Preview**.
