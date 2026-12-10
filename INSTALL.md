## Install

Needs VS Code 1.95 or newer, a DSPRE checkout, and the .NET SDK that builds DSPRE.

1. Download the `.vsix` file from the release.
2. In VS Code, open Extensions, then the `...` menu, then **Install from VSIX...**, and pick the file.
   From a terminal: `code --install-extension dspre-xaml-preview-<version>.vsix`.
3. Open the DSPRE folder and any `.axaml` file under `DSPRE.Avalonia`.
4. Click the preview button at the top right of the file, or run **DSPRE: Open XAML preview**.

The first preview builds the renderer against the open checkout, which takes a minute.
