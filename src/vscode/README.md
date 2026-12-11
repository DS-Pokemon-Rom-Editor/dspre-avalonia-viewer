# DSPRE XAML Preview

Shows DSPRE's Avalonia views as DSPRE draws them, beside the XAML file, for any game and language,
with or without hg-engine and beta. Dummy data fills the views, so no ROM is needed.

![The Pokémon editor drawn by the preview](media/screenshot.png)

## What it does

- Draws the open `.axaml` file as it is typed.
- New editors work straight away. A view with no dummy-data entry gets generic rows, text and
  pictures. After C# changes, the preview offers a rebuild.
- Every dump DSPRE supports: game, language and revision. Dark or light theme, and four window sizes.
- hg-engine and beta switches. The parts of the view they show or hide are listed, and clicking one
  opens its line.
- When DSPRE doesn't open the editor for the chosen game or language, the preview shows DSPRE's
  reason.
- **Click picks a part**: its line in the file, its sizes and where each size comes from. Dragging an
  edge or a grid line resizes it, and the change goes into the file as a single undoable edit.
- **Click uses the view**: tabs, drop-downs, scrolling and typing work as in DSPRE. The chosen tab and
  the scroll position stay while the XAML changes.
- Files with nothing to draw, such as `App.axaml`, list their colours, brushes and control themes.

## Needs

- VS Code 1.95 or newer
- A DSPRE checkout, and the .NET SDK that builds DSPRE

The first preview builds a renderer against the checkout, which takes about a minute. Changes to C#
files need a rebuild, and the preview offers one.

## Commands

| Command | What it does |
|---|---|
| DSPRE: Open XAML preview | Opens the preview beside the file. The preview button on `.axaml` files does the same. |
| DSPRE: Rebuild XAML preview | Builds the renderer again, after C# changes. |

## Settings

| Setting | Default |
|---|---|
| `dspreViewer.dspreRoot` | The DSPRE checkout the open file is in |
| `dspreViewer.dotnetPath` | `dotnet` |
| `dspreViewer.dummyDataDir` | The dummy data shipped with the extension |
| `dspreViewer.checkForUpdates` | On (checks once a day) |

## About

By Shuckle Lord Mixone, for [DSPRE](https://github.com/DS-Pokemon-Rom-Editor/DSPRE).
Source and releases: [dspre-avalonia-viewer](https://github.com/DS-Pokemon-Rom-Editor/dspre-avalonia-viewer).
AGPL-3.0.
