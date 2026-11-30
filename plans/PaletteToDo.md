# Tool palette, with DXF import and export

A side panel of ready-made tools: saved markup styles, the review tools, and symbols (steel sections first) that land on
the drawing at the sheet's scale. Plus basic DXF import and export of the CAD layer.

**The whole area is work in progress.** It sits behind one switch, **File ▸ Settings… ▸ Show tool palette (WIP)**, off
by default. With it off, the app looks and works exactly as it does today: no panel, no new menu items, no new
right-click items. Nothing in the existing tools changes behaviour.

## Decision: DXF only, in a basic reduced form. No DWG.

- **DWG: not supported, now or later.** DWG is a closed, compressed binary format that changes with each CAD release.
  Reading it ourselves would take weeks, and every library route means a full CAD file model (the bloat we want to avoid),
  a commercial licence, or GPL code that can't go in this public repo.
- **DXF: our own small reader and writer, no new packages.** ASCII DXF is plain text in pairs: a group code line, then a
  value line. We handle only the reduced set of entities in the table below, nothing more: a few hundred lines in Core,
  testable without a window.
- **Workflow:** symbols are prepared in a CAD package and saved as ASCII DXF. A folder of DWGs can be
  batch-converted to DXF there, so the app never has to read DWG.

## How the palette looks

A panel docked on the right, between the page and the right-hand tool bar, that the user shows and hides
(View ▸ Tool palette, and a close button in its header). Top to bottom:

```
┌ Tool palette ───────── ✕ ┐
│ ▾ Review tools           │  the default templates (Delete, Edit, Add, Comment) for review markups a script or AI acts on
│   [■ Delete] [■ Edit] …  │
│ ▾ My tools               │  styles the user saved: right-click a markup ▸ Save to tool palette
│   [■ Red cloud] …        │
│ ▾ Steel (shared)         │  one section per subfolder of the shared symbol folder (read only)
│   [⌶ UB 305x165x40] …    │  each symbol a small drawn thumbnail and its name
│ ▾ Steel (local)          │  one section per subfolder of the local symbol folder
│   …                      │
└──────────────────────────┘
```

- Sections are expanders, so each can be folded away. Items are a thumbnail and a name in a wrapping list.
- A **style** item (review tools, my tools) picks that tool in that style, like the template buttons do today.
- A **symbol** item: click it to carry the symbol under the cursor (R or Space turns it 90°, a click places it, Esc
  cancels), or drag it onto the page to drop it there. Symbols need a sheet scale, like the CAD tools.
- Right-click an item in **My tools** to rename or remove it. Review tools and shared items can't be removed.

### Where things live

| What | Where | Writes? |
| --- | --- | --- |
| Review tools (defaults) and My tools | `settings.json` (`AppSettings.Templates`), as now | Yes |
| Shared symbols | A folder on a shared drive, set in Settings | **Never**: load only |
| Local symbols | `%AppData%\PurpleStreamPDF\Symbols` by default, changeable in Settings | Yes (DXF files only) |
| Starter symbols (UB, UC, SHS, CHS) | `Symbols\Steel\` next to the program, shipped with the app | No |

Symbol files: one `.dxf` per symbol, **drawn 1:1 in millimetres with the insertion point at 0,0**, in subfolders by
kind (`Steel\UB 305x165x40.dxf`). The subfolder name is the section name in the palette.

### What the DXF reader handles

| Piece | Notes |
| --- | --- |
| LINE, LWPOLYLINE, POLYLINE/VERTEX, CIRCLE | Map onto the existing `CadLineMarkup` (polyline, `Closed`) and `CadCircleMarkup` |
| ARC, polyline bulges | There is no arc markup: arcs become short polylines, a segment every ~5° (enough for root radii) |
| Units | `$INSUNITS` from the HEADER, converted to mm (inches, cm, m); missing means mm |
| BLOCK / INSERT | Exploded on import: insert point, x/y scale, rotation, nested blocks |
| Anything else | Skipped and counted, so the import can say "3 hatches skipped". Text, hatches, layers and colours come later |

Export writes an **R12 ASCII DXF** (no handles or object tables): lines, polylines and circles of the current page's
CAD layer in real mm, from the sheet scale.

## Steps

Six prompts, run one at a time in order. Each leaves the app building, all tests passing and the switch off by default.
Step 3 doesn't depend on steps 1–2, so it can run in a parallel session if wanted.

| # | Step | Size | Depends on |
|---|---|---|---|
| 1 | Settings switch and the empty palette, with the review tools in it **(done)** | ½ day | – |
| 2 | Right-click a markup ▸ Save to tool palette (My tools) **(done)** | ½ day | 1 |
| 3 | DXF reader and writer in Core, with tests **(done)** | 1 day | – |
| 4 | File ▸ Import DXF… and Export DXF… | ½ day | 1, 3 |
| 5 | Symbol folders (shared and local) in the palette, with thumbnails, click and drag to place | 1 day | 1, 3, 4 |
| 6 | Starter steel symbols: UB, UC, SHS, CHS **(done)** | ½ day | 3, 5 |

Rules for every step (repeated in each prompt): Core logic in `src/PurpleStreamPDF.Core` with no WPF types, the UI in
`src/PurpleStreamPDF`. No new NuGet packages. Never name other CAD or PDF products in docs (CLAUDE.md). Everything new
is behind the WIP switch; with it off, nothing visible changes. Run `dotnet build` and `dotnet test` before finishing.

### Step 1 – Settings switch and the palette panel

```
Add a work-in-progress tool palette to PurpleStreamPDF (WPF, .NET 10). Read plans/PaletteToDo.md (the whole file,
especially "How the palette looks"), README.md and CLAUDE.md first. This is step 1 of 6: the switch and the panel only.

1. AppSettings: add `bool ShowToolPalette` (default false) and `bool ToolPaletteOpen` (default true).
2. SettingsWindow: a "Work in progress" heading at the bottom with a checkbox "Show tool palette (WIP)" and a short
   note that it is unfinished. It applies when Settings closes with OK, without a restart.
3. MainWindow.xaml: a panel docked right, between the page and the right-hand ToolBarTray, about 220 px wide. A header
   row "Tool palette" with a close button, then a ScrollViewer with a StackPanel of Expander sections. Shown only when
   ShowToolPalette and ToolPaletteOpen are both true.
4. View menu: a checkable "Tool _palette" item that shows and hides the panel (saved in ToolPaletteOpen). The item
   itself is collapsed while ShowToolPalette is off. The header's close button does the same as unticking it.
5. First section, "Review tools": a button per entry in `_settings.Templates`, built like ShowTemplateButtons in
   MainWindow.Templates.cs (colour swatch and name, tooltip, enabled with its tool) and running the same OnTemplate.
   Reuse that code rather than copying it: pull the button-making part into one method both places call. The hidden
   TemplateBar and the hidden "Save tool as template…" menu item stay exactly as they are.
6. Help ▸ Show me the tricks: add a step for the palette only while it is shown.

With the switch off the app must look and behave exactly as before. Update README.md (a short "Tool palette (WIP)"
note). No new NuGet packages; never name other CAD or PDF products in docs. Run dotnet build and dotnet test.
```

**Done when:** with the switch off, nothing has changed. Ticking it shows the panel with Delete, Edit and Add, and each
picks the callout tool in its colour, marking its markups with its name as today. View ▸ Tool palette and the ✕ hide
it, and it stays hidden after a restart.

### Step 2 – Save to tool palette

```
Step 2 of 6 of the tool palette in PurpleStreamPDF (WPF, .NET 10). Read plans/PaletteToDo.md, README.md and CLAUDE.md
first. Step 1 (the WIP switch and the palette panel with "Review tools") is done.

1. ToolTemplate (AppSettings.cs): add `string? Section` (null for the review tools, "My tools" for ones the user saves).
   Existing settings files must still load; the three defaults keep Section null.
2. Right-click a selected markup (MarkupCanvas.OnMouseRightButtonUp, the Select-tool branch): add "Save to tool
   palette…" under Properties, only while ShowToolPalette is on. It asks for a name (reuse the name prompt
   OnSaveTemplate uses) and saves a ToolTemplate with Section "My tools": the tool that draws this kind of markup, and
   the style pickers' values read from the markup itself (colour, line end, line width, font size, shape, line style,
   fill, hatch: whichever the kind has). Find where selecting a markup already sets the pickers from it and reuse that
   mapping instead of writing a second one. Kinds with no drawing tool (placed sheets, QA boxes) don't offer it.
3. The palette: a "My tools" section under "Review tools", same buttons. Right-click one: Rename…, Remove.
   The review tools get no Remove in the palette.

Behind the WIP switch: with it off, the right-click menu is as before. Add tests in tests/PurpleStreamPDF.Core.Tests
for any mapping logic that lands in Core. No new NuGet packages; never name other CAD or PDF products in docs. Update
README.md. Run dotnet build and dotnet test.
```

**Done when:** a red, thick, dashed CAD line and a blue cloud with fill, each right-clicked and saved, appear under
My tools. Picking one draws a new markup that looks the same. They survive a restart, and rename and remove work.

### Step 3 – DXF reader and writer (Core only)

```
Step 3 of 6 of the tool palette in PurpleStreamPDF (WPF, .NET 10): DXF reading and writing in Core, no UI yet. Read
plans/PaletteToDo.md (the "Decision" and "What the DXF reader handles" sections), README.md and CLAUDE.md first.
DXF only, never DWG. No new NuGet packages: write the reader and writer ourselves.

1. `DxfReader.Read(string path)` (and a Read(TextReader) for tests) returns a DxfDrawing: polylines as point lists in mm
   with a Closed flag, circles as centre and radius in mm, y up as in DXF, plus a count of skipped entities by type.
   ASCII DXF only: a binary DXF gives a clear error. Group codes come in pairs of lines: read them as (int code,
   string value) and parse numbers with CultureInfo.InvariantCulture. Handle HEADER $INSUNITS (inches, cm and m to mm;
   missing = mm), LINE, LWPOLYLINE (bulges → arc points), POLYLINE/VERTEX/SEQEND, CIRCLE, ARC (a segment every ~5°),
   and INSERT of BLOCKS, exploded with insert point, block base point, x/y scale, rotation, nested.
2. `DxfPlacement.ToMarkups(DxfDrawing, PdfPoint at, double mmPerPoint, int quarterTurns, ...)` turns it into
   CadLineMarkup / CadCircleMarkup with 0,0 at the given page point, at the sheet scale (MmPerPoint, as the CAD tools and
   dimensions use), turned by a multiple of 90°, in the given colour and line width. Check how PdfPoint and PageGeometry
   handle y and page rotation before mapping.
3. `DxfWriter.Write(TextWriter or path, markups, mmPerPoint)`: an R12 ASCII DXF, HEADER with $INSUNITS = 4, ENTITIES
   with LINE (two-point open lines), POLYLINE/VERTEX/SEQEND and CIRCLE, in real mm. Other markups are skipped and counted.
4. Tests in tests/PurpleStreamPDF.Core.Tests: a small DXF written in the test (a LINE, a closed LWPOLYLINE with a bulge,
   a CIRCLE, an ARC, a BLOCK inserted twice with rotation and scale, $INSUNITS in m), checking sizes in mm; placement
   at 1:50 checking a 100 mm line is the right number of points long and turns correctly; a write → read round trip.

No UI in this step. Never name other CAD or PDF products in docs. Run dotnet build and dotnet test.
```

**Done when:** the tests pass, with sizes in mm right to 0.01 mm and the round trip giving the same geometry.

### Step 4 – Import and export DXF in the app

```
Step 4 of 6 of the tool palette in PurpleStreamPDF (WPF, .NET 10). Read plans/PaletteToDo.md, README.md, CLAUDE.md and
the menu-placement notes in memory first. Steps 1–3 are done: the WIP switch and palette, and DxfReader / DxfWriter /
DxfPlacement in Core.

1. File menu, after the save and print items: "_Import DXF…" and "_Export DXF…", both collapsed while ShowToolPalette
   is off. File commands go in the top menu only, not on a tool bar.
2. Import DXF…: pick a .dxf, read it, and carry it under the cursor as a preview at the sheet scale (R or Space turns
   it 90°, a click places it, Esc cancels). Snap works on the insertion point, like the CAD tools. It lands as ordinary
   CAD-layer markups in the current line colour and width, selected, and in one undo step. Say in the status bar what
   was skipped ("3 hatches skipped"). Build this placing mode so step 5 can reuse it for palette symbols.
3. Export DXF…: write the current page's CAD markups (or only the selected ones, if any are selected) with DxfWriter.
   Say how many were written and skipped.
4. Both need a sheet scale: if none is set, say so and point to Tools ▸ Calibrate or the scale in the status bar.
   A file that isn't ASCII DXF gives a clear message, never a crash.

Update README.md (menus). No new NuGet packages; never name other CAD or PDF products in docs. Run dotnet build and
dotnet test, then check it in the app.
```

**Done when:** a DXF of a 1000 × 500 mm rectangle and a 200 mm circle places on a 1:50 sheet and measures right with
the Measure tool. Exporting it and importing the export gives the same sizes. With the switch off, File has no DXF items.

### Step 5 – Symbol folders in the palette

```
Step 5 of 6 of the tool palette in PurpleStreamPDF (WPF, .NET 10). Read plans/PaletteToDo.md ("Where things live"),
README.md and CLAUDE.md first. Steps 1–4 are done, including the DXF placing mode from Import DXF….

1. AppSettings: `string? SharedSymbolFolder` (default none) and `string? LocalSymbolFolder` (default
   %AppData%\PurpleStreamPDF\Symbols). SettingsWindow, under the WIP heading: a folder picker for each (with Clear).
   The app never writes to, creates or deletes anything in the shared folder.
2. The palette lists the .dxf files of three places: the program's own `Symbols` folder (next to the exe), the shared
   folder and the local folder. One expander per subfolder, named "<subfolder> (shared)" / "(local)" / no suffix for
   the program's own; files directly in a root go in a section named after the place. A missing or offline folder
   (a shared drive that isn't there) shows nothing and no error. A Refresh button in the palette header re-reads them.
3. Each symbol item: a small thumbnail drawn from the DXF geometry (a WPF Path fitted to ~48 px, no PDF needed) and
   the file name without .dxf. Read files lazily or in the background so a big shared folder doesn't stall start-up;
   a file that fails to read shows a warning icon and the error in its tooltip.
4. Click a symbol: the same placing mode as Import DXF…. Drag a symbol onto the page: placed at the drop point,
   unturned, in one undo step. Both need a sheet scale; say so if none is set.

Keep the steel-section files themselves for step 6. Update README.md. No new NuGet packages; never name other CAD or
PDF products in docs. Run dotnet build and dotnet test, then check it in the app.
```

**Done when:** a folder of DXFs set as the shared folder shows in sections by subfolder with thumbnails, symbols place
by click and by drag at the right size, an unplugged shared drive just shows nothing, and nothing is ever written there.

### Step 6 – Starter steel symbols

```
Step 6 of 6 of the tool palette in PurpleStreamPDF (WPF, .NET 10). Read plans/PaletteToDo.md, README.md and CLAUDE.md
first. Steps 1–5 are done: the palette lists DXF symbols from the program's Symbols folder.

1. Core: `SteelSections` with one function per kind returning the section outline as a DxfDrawing in mm, centred on
   0,0: I sections (UB, UC) from depth h, width b, web tw, flange tf, root radius r, with the root radii as arcs;
   SHS from size, thickness t, outer radius 1.5t and inner radius 1.0t (hot-finished); CHS as two circles.
2. Write these files once with DxfWriter (a throwaway run, not committed), into `src/PurpleStreamPDF/Symbols/Steel/`,
   and set them to copy to the output folder in the .csproj:
   UB 305x165x40 (h 303.4, b 165.0, tw 6.0, tf 10.2, r 8.9), UB 406x178x60 (h 406.4, b 177.9, tw 7.9, tf 12.8, r 10.2),
   UC 203x203x46 (h 203.2, b 203.6, tw 7.2, tf 11.0, r 10.2), UC 254x254x73 (h 254.1, b 254.6, tw 8.6, tf 14.2, r 12.7),
   SHS 100x100x5, SHS 150x150x8, CHS 114.3x5, CHS 168.3x8.
   Check every number against the published UK section tables before writing the files; fix any that differ and say so.
3. Tests: each committed file reads back with the right overall depth and width (to 0.1 mm), and an I section's
   outline is closed.

Leave the full size table (all sizes from a CSV) for later. No new NuGet packages; never name other CAD or PDF products
in docs. Update README.md. Run dotnet build and dotnet test.
```

**Done when:** the palette shows a Steel section with the eight sections. A UB 305x165x40 placed on a 1:50 sheet
measures 303.4 deep and 165 wide with the Measure tool.

## Later

- The full section table (CSV of all UK sizes, one function per kind) instead of drawn files.
- Save a selection of CAD markups as a new local symbol (DXF) from the right-click menu.
- Shared tools and styles (a `tools.json` in the shared folder, read only).
- Text in symbols (TEXT, MTEXT stripped of its formatting), layers and colours, hatches.
- A search box at the top of the palette.
