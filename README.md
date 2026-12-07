# MagicCSV

A cross-platform CSV editor with an Excel-like editing experience, built with .NET 10 and Avalonia 12.

## Layout

| Project | Purpose |
| --- | --- |
| `src/MagicCSV.App` | Avalonia desktop app (MVVM with CommunityToolkit.Mvvm, Avalonia DataGrid) |
| `src/MagicCSV.Core` | UI-free CSV model: RFC 4180 parser, writer, delimiter detection, editable `CsvDocument` |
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
- Edit menu: insert or delete rows and columns

Opening a file auto-detects comma, semicolon, tab or pipe delimiters, and saving keeps the detected delimiter.
