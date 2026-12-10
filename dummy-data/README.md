# Dummy data

`dummy-data.json` is what the preview shows in place of ROM data. It holds 10 Pokémon, 10 items and 10 moves, a few
trainers, trainer classes, abilities, types, locations and maps, and an entry per view under `views`.

A view's entry lists its view model's properties and what each gets:

| Value | Gives |
|---|---|
| `5`, `"Joey"`, `true` | that number, text or flag |
| `[1, 2, 3]` | a list |
| `"#58a858"` | that colour, for a colour or a brush |
| `"@pokemon"`, `"@items"`, `"@trainerClasses"` | the names in that list in the file |
| `"@pokemon-icon:4"`, `"@item-icon:2"` | the icon of that entry, counted from 1 |
| `{ "new": "TypeName", "args": [...], "set": { ... } }` | an object made with that constructor. `"new": ""` makes the type the property expects |
| `{ "func": 4 }` | a function that returns 4 |
| `{ "ref": "Shops.0" }` | an object already set on the view model |
| `{ "new": "TypeName", "blank": true, "set": { ... } }` | an object made without its constructor, then given those values |
| `{ "call": "Type.Method", "args": [...] }` | the object that static method returns |
| `{ "file": [1, 2, 3] }` | the path of a temporary file holding those bytes, for a read that returns a path |

`reads` answers DSPRE methods that read the ROM while a view draws. Each entry names the method and the value it
returns, in the same forms. `null` skips a method that returns nothing, such as unpacking an archive.

```json
"reads": {
  "DSPRE.RomInfo.GetPokemonNames": "@pokemon",
  "DSPRE.ROMFiles.TradeData.GetTradeCount": 3
}
```

A read with out parameters, such as `TryLoad(out data, out error)`, gives its answer as
`{"returns": true, "out": {"data": {...}, "error": null}}`.

`files` holds archive members by folder, for DSPRE code that reads them from disk, as in
`"files": {"PersonalPokeData": {"1": [45, 49, ...]}}`. The folder names are DSPRE's `DirNames`.

`texts` holds text archives, each a list of its messages, as in `"texts": {"1": ["Sparky", "Wilton"]}`. A key can name
the RomInfo member that holds the archive's number instead, as in `"TrainerClassMessageNumber"`, since the number
differs between games.

`"live": true` runs the view as in DSPRE: its view model is made and its tabs set themselves up on first show, reading
through `reads`, `files` and `texts`. Without it the view is drawn as in the designer, from the values in its entry.

`"use": "GrassVM"` draws the view with that nested view model, for a view that shows only part of a bigger one.

`"calls": [["LoadMon", 4]]` runs methods of the view model, or of an object made with `new`, after its values are set.
Each call is the method name followed by its arguments.

`"view": {"set": {...}, "calls": [["BuildGrid"]]}` does the same for the view itself, for a view that builds part of
the screen in code.

Pokémon, items and moves start with DSPRE's "none" entry, so entry 1 is the first of the 10. A name with no property
sets the field of that name. A path can go through objects, as in `TrainerList.Filter`.

```json
"DSPRE.Avalonia.Views.Trainers.TrainerEditorView": {
  "TrainerNames": "@trainerList",
  "TrainerName": "Bailey",
  "Party": [
    { "new": "TrainerPartyMonViewModel", "args": [0, "@pokemon", "@moves", "@items", ["-"], [], false, true, true, true],
      "set": { "SpeciesIndex": 4, "Level": 5, "PokemonIcon": "@pokemon-icon:4" } }
  ]
}
```
