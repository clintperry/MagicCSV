# MagicCSV

A cross-platform CSV editor with an Excel-like editing experience, built with .NET 10 and Avalonia 12.

## Layout

| Project | Purpose |
| --- | --- |
| `src/MagicCSV.App` | Avalonia desktop app (MVVM with CommunityToolkit.Mvvm, Avalonia DataGrid) |
| `src/MagicCSV.Core` | UI-free CSV model: RFC 4180 parser, writer, delimiter detection, editable `CsvDocument`, fill series, text to columns, filter/sort state, undo stack, settings |
| `tests/MagicCSV.Core.Tests` | xUnit v3 tests for the core library |

## Getting started

Requires the .NET 10 SDK.

```bash
dotnet build
dotnet test
dotnet run --project src/MagicCSV.App
```

`global.json` opts `dotnet test` into Microsoft.Testing.Platform, which xUnit v3 uses on the .NET 10 SDK.

## Editing

- Arrow keys, Tab / Shift+Tab, Enter to move between cells
- Start typing to replace a cell, F2 to edit in place, Esc to cancel
- Delete / Backspace clears the current cell
- Ctrl/Cmd+C, X, V copy, cut and paste; pasting a tab-separated block (e.g. from Excel) fills a range and grows the sheet
- Ctrl/Cmd+N, O, S, Shift+S for New, Open, Save, Save As
- Ctrl/Cmd+Z undoes, Ctrl/Cmd+Y or Ctrl/Cmd+Shift+Z redoes (also in the Edit menu). Undo covers cell edits, paste, cut, delete, fills, Text to Columns, row and column inserts/deletes, and Apply Sort to File (up to 200 steps). While a cell is being edited, Ctrl+Z undoes typing in that cell.
- Edit menu: insert or delete rows and columns

## Spreadsheet features

- **Fill handle**: the small square at the bottom-right of the current cell.
  - Drag it down, up, left or right to fill. Numbers, and text ending in a number (`Item 9`, `A007`), count up by one per cell (down when filling up/left). Hold Ctrl/Cmd while releasing to copy the same value instead.
  - Double-click it to fill down as far as the data in the neighboring column goes (adds one per row). Ctrl/Cmd+double-click fills the same value.
- **Select all**: click the top-left corner (or press Ctrl/Cmd+A) to select every cell. Copy, cut and Delete then act on all of them.
- **Auto-fit columns**: double-click a column header divider to fit the column to its contents. With all cells selected, the same double-click fits every column (also View > AutoFit All Columns).
- **Header menus**: right-click a column header for Cut, Copy, Paste, Insert Column Left/Right, Delete Column, Clear Contents, Sort, Filter, Rename Header, Column Width, AutoFit, Hide and Unhide. Right-click a row header for Cut, Copy, Paste, Insert Rows Above/Below, Delete Rows and Clear Contents (acting on all selected rows). Data changes from these menus can be undone.
- **Sort and filter**: every column header has a dropdown with Sort A to Z / Z to A and a searchable checklist of the column's values. Sorting and filtering only change the view: saving always writes every row in the original order. Use Data > Apply Sort to File to reorder the rows permanently.
- **Text to Columns** (Data menu): split a column by delimiters (tab, semicolon, comma, space, other; optional text qualifier and "treat consecutive delimiters as one") or at fixed character positions, with a live preview. New columns are inserted to the right, so nothing is overwritten.
- **Display font** (View > Font…): choose the grid font family and size. Defaults to a compact 12px Inter, and the choice is saved to `settings.json` in the user's app-data folder (`%APPDATA%\MagicCSV` on Windows).

Opening a file auto-detects comma, semicolon, tab or pipe delimiters, and saving keeps the detected delimiter.
