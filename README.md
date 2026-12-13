# MagicCSV

A cross-platform CSV editor with an Excel-like editing experience, built with .NET 10 and Avalonia 12.

## Layout

| Project | Purpose |
| --- | --- |
| `src/MagicCSV.App` | Avalonia desktop app (MVVM with CommunityToolkit.Mvvm, custom virtualized sheet control showing A–XFD × 1,048,576 rows) |
| `src/MagicCSV.Core` | UI-free CSV model: RFC 4180 parser, writer, delimiter detection, editable `CsvDocument`, fill series, text to columns, filter/sort state, undo stack, settings, and the formula engine (`Formulas/`) |
| `tests/MagicCSV.Core.Tests` | xUnit v3 tests for the core library |

## Getting started

Requires the .NET 10 SDK.

```bash
dotnet build
dotnet test
dotnet run --project src/MagicCSV.App
```

`global.json` opts `dotnet test` into Microsoft.Testing.Platform, which xUnit v3 uses on the .NET 10 SDK.

## Publishing

MagicCSV publishes as a self-contained app that includes the .NET runtime and Avalonia's native libraries, so nothing has to be installed on the machine that runs it. Publish for Windows or Linux as a single executable, or package the Apple Silicon macOS build as a native `.app`, `.zip`, and `.dmg`:

```bash
dotnet publish src/MagicCSV.App -p:PublishProfile=win-x64     # artifacts/publish/win-x64/MagicCSV.exe
dotnet publish src/MagicCSV.App -p:PublishProfile=linux-x64   # artifacts/publish/linux-x64/MagicCSV
dotnet publish src/MagicCSV.App -p:PublishProfile=osx-arm64   # artifacts/publish/osx-arm64/MagicCSV
bash tools/package-macos-app.sh artifacts/publish/osx-arm64 dist 1.0.0
```

The `win-x64`, `linux-x64`, and `osx-arm64` profiles are in `src/MagicCSV.App/Properties/PublishProfiles`. In Visual Studio, right-click `MagicCSV.App` and choose **Publish**. Each profile contains its own settings without imports so it can also be evaluated independently by the Publish page. `PublishDir` (CLI) and `PublishUrl` (Visual Studio) point to the same output folder. After changing profiles outside Visual Studio, close the Publish tab and reload the project before reopening it. Native debug symbols are excluded by a target in `MagicCSV.App.csproj`.

On first launch the native Skia and HarfBuzz libraries are unpacked to a per-user cache, so the first start is slightly slower than later ones. The `.app` bundle and disk image are created on macOS; the packaging script uses the macOS `sips`, `iconutil`, and `hdiutil` tools.

**macOS.** The packaged app registers for `.csv`, `.tsv`/`.tab` and plain-text files, so it appears under Finder's **Open With** and opens files you double-click or drop on its Dock icon. After installing a new build, copy it to Applications (replacing the old one) so Launch Services picks up the file types. Control+click works as a right-click in the grid, menus and shortcuts use Cmd, the application menu has **About MagicCSV**, and quitting with Cmd+Q asks before discarding unsaved tabs. On Windows and Linux, files passed on the command line (for example by "Open with") open in their own tabs.

**Automatic Mac updates.** The **Mac latest build** workflow builds the macOS app on every push to `main` (every merged pull request) and publishes it to the rolling `mac-latest` pre-release. Run `bash tools/install-macos-auto-update.sh` once on a Mac to install a LaunchAgent that checks every 10 minutes and at login, and installs a new build into `/Applications` when one is available. It waits while MagicCSV is open so unsaved edits are never lost, and shows a notification after updating. The log is `~/Library/Logs/MagicCSV-updater.log`; `--uninstall` turns it off.

The **Release** GitHub Actions workflow builds all three platforms. Run it from the Actions tab to download the builds as artifacts, or push a tag such as `v1.0.0` to attach them to a GitHub release. On Linux, run `chmod +x` on the downloaded executable. The macOS `.dmg` contains `MagicCSV.app`; drag the app to Applications to install it. The macOS app targets Apple Silicon and is not signed or notarized, so on first launch use right-click > Open to approve it in Gatekeeper.

## Editing

- Arrow keys, Tab / Shift+Tab, Enter to move between cells
- Start typing to replace a cell, F2 to edit in place, Esc to cancel
- Use **Edit multiline…** beside the formula bar (or View > Edit Cell in Side Panel) to inspect and edit embedded line breaks. Enter inserts a line break; Ctrl/Cmd+Enter applies, and Esc cancels.
- Ctrl/Cmd+Arrow jumps to the edge of a data block; Ctrl/Cmd+Home and Ctrl/Cmd+End jump to the first and last data cells. Shift+Arrow extends a selection, Shift+Space selects a row, and Ctrl+Space selects a column. Enter / Shift+Enter moves down / up.
- Ctrl/Cmd+Shift+P opens the fuzzy command palette; Ctrl/Cmd+H opens Find and Replace. Ctrl/Cmd+PageUp / PageDown switches tabs, and Ctrl/Cmd+W closes the active tab.
- Ctrl/Cmd+Shift+L (or Data > Filter Active Column…) opens the sort and filter list for the active column.
- Delete / Backspace clears the current cell
- Ctrl/Cmd+C, X, V copy, cut and paste; pasting a tab-separated block (e.g. from Excel) fills a range and grows the sheet
- Ctrl/Cmd+N creates a new tab; Ctrl/Cmd+O opens a CSV in its own tab. Each tab keeps its own edits, filters, and undo history. Save a tab before closing it. Ctrl/Cmd+S and Shift+S save and Save As for the active tab.
- Ctrl/Cmd+Z undoes, Ctrl/Cmd+Y or Ctrl/Cmd+Shift+Z redoes (also in the Edit menu). Undo covers cell edits, paste, cut, delete, fills, Text to Columns, table transformations, row and column inserts/deletes, and Apply Sort to File (up to 200 steps). While a cell is being edited, Ctrl+Z undoes typing in that cell.
- Edit menu: insert or delete rows and columns; Find and Replace supports regular-expression search, capture-group replacements (`$1`, `$2`, …), and case sensitivity options.

## Spreadsheet features

- **Fill handle**: the small square at the bottom-right of the current cell.
  - Drag it down, up, left or right to copy the exact value by default. Hold Ctrl/Cmd while dragging to explicitly extend a series: numbers and text ending in a number (`Item 9`, `A007`) count by one per cell.
  - Double-click it to copy down as far as the data in the neighboring column goes. Ctrl/Cmd+double-click explicitly fills a series.
- **Select all**: click the top-left corner (or press Ctrl/Cmd+A) to select every cell. Copy, cut and Delete then act on all of them.
- **Auto-fit columns**: double-click a column header divider to fit the column to its contents. With all cells selected, the same double-click fits every column (also View > AutoFit All Columns).
- **Context menus**: right-click a cell for Cut, Copy, Paste, Paste Special (Values or Formulas), and Clear Contents; right-click a column header for Cut, Copy, Paste, Insert Column Left/Right, Delete Column, Clear Contents, Sort, Filter, Rename Header, Column Width, AutoFit, Hide and Unhide; right-click a row header for Cut, Copy, Paste, Insert Rows Above/Below, Delete Rows and Clear Contents. Cell actions apply to the current selection, and data changes can be undone.
- **Sort and filter**: every column header has a dropdown with Sort A to Z / Z to A and a searchable checklist of the column's values. The dropdown also has Excel's **Text Filters** (Equals, Does Not Equal, Begins With, Ends With, Contains, Does Not Contain) or, for numeric columns, **Number Filters** (Equals, Does Not Equal, Greater/Less Than (Or Equal To), Between, Top 10, Above/Below Average), plus a **Custom Filter** dialog with two conditions joined by And/Or. Text matching ignores case and supports `*` and `?` wildcards. Sorting and filtering only change the view: saving always writes every row in the original order. Use Data > Apply Sort to File to reorder the rows permanently.
- **Advanced sort and regex**: Data > Sort adds priority-ordered multi-column sorting. Custom text filters support regular-expression match and non-match. Edit > Find and Replace replaces matches across cells, supports capture groups such as `$1`, and offers case-sensitive or case-insensitive matching. Regex evaluation has a short timeout to keep pathological patterns from blocking the app.
- **Text to Columns** (Data menu): split a column by delimiters (tab, semicolon, comma, space, other; optional text qualifier and "treat consecutive delimiters as one") or at fixed character positions, with a live preview. New columns are inserted to the right, so nothing is overwritten.
- **Clean and reshape data** (Data menu): merge any chosen columns with a separator, trim whitespace or change case in the active column, transpose the whole table, and remove duplicate rows. Merge and transpose are undoable; formulas affected by those operations are converted to their displayed values. Duplicate detection lets you choose which columns must match, keeps the first matching row, and checks filtered-out rows too.
- **Split, merge, and export** (File menu): split a CSV into streamed chunks (100,000 data rows per chunk by default, with headers repeated in each chunk by default); merge selected CSVs only when their headers match exactly; or export the active filtered/sorted view in its displayed order. Existing chunk filenames are preserved by adding a suffix. Export uses the Save Formulas preference; large read-only files export as-is because filtering and sorting are unavailable in that mode.
- **CSV diff viewer** (File > Compare Open Tabs or command palette): choose two open tabs to compare side by side by row and column position. Changed cells and headers, plus added or removed rows, are highlighted. Unsaved edits are included; filters and sorting are ignored. The panes scroll together and render visible cells on demand, including for large read-only files.
- **SQL Query Console** (File menu or command palette): query tables from all open CSV tabs and add more files to the session. Tables use the file name (normalized as a SQL identifier); duplicate names get a numeric suffix. SQLite accepts read-only `SELECT` and `WITH` queries, including joins, aggregates and `GROUP BY`. Each successful query opens its streamed CSV result in a new tab; use **Save Results As…** in the console to export it.
- **Freeze panes** (View menu): column headers stay visible while scrolling. Freeze Panes locks columns to the left of the active cell; Freeze First Column keeps column A visible while scrolling horizontally. Unfreeze Panes restores normal scrolling. The setting is kept per tab and works with large read-only files.
- **Display font** (View > Font…): choose the grid font family and size. Defaults to a compact 12px Inter, and the choice is saved to `settings.json` in the user's app-data folder (`%APPDATA%\MagicCSV` on Windows).

## Formulas

Type `=` in a cell to write an Excel-style formula. The cell shows the result; F2, double-click or the **formula bar** (above the grid, with the current cell's address such as `B3`) shows and edits the formula itself.

- **Inline help** (like Excel): while you type a function name, a list of matching functions appears; Up/Down choose, Tab or double-click inserts `NAME(`, Esc closes the help. Inside a function's parentheses a tip shows its arguments with the current one in bold, plus a one-line description. Works in the cell editor and the formula bar.
- **References**: `A1`, `$A$1`, ranges `A1:C10` and whole columns `B:B`. Columns are lettered A, B, C… from the left whatever their header text, and row 1 is the first data row (the row numbers on the left), so the header row is never part of a formula.
- **Operators**: `&` (join text), `+ - * / ^ %`, and comparisons `= <> < > <= >=`.
- **Text functions**: `LEFT`, `RIGHT`, `MID`, `LEN`, `FIND`, `SEARCH` (with `?` `*` `~` wildcards), `SUBSTITUTE`, `REPLACE`, `TRIM`, `CLEAN`, `UPPER`, `LOWER`, `PROPER`, `CONCAT`, `CONCATENATE`, `TEXTJOIN`, `TEXTBEFORE`, `TEXTAFTER`, `REPT`, `EXACT`, `TEXT`, `FIXED`, `VALUE`, `NUMBERVALUE`, `CHAR`, `CODE`, `UNICHAR`, `UNICODE`, `T`, `REGEXTEST`, `REGEXEXTRACT`, `REGEXREPLACE`.
- **Helpers for text logic**: `IF`, `IFS`, `SWITCH`, `IFERROR`, `IFNA`, `AND`, `OR`, `NOT`, `ISBLANK`, `ISNUMBER`, `ISTEXT`, `ISERROR`, `ISNA`, `ROW`, `COLUMN`, plus `SUM`, `COUNT`, `COUNTA`, `MIN`, `MAX`, `AVERAGE`, `ROUND`, `INT`, `MOD`, `ABS`.
- Examples: `=PROPER(TRIM(A1))`, `=TEXTBEFORE(B1,"@")`, `=LEFT(B1,FIND("@",B1)-1)`, `=SUBSTITUTE(C1,"-","")`, `=TEXTJOIN(", ",TRUE,A1:D1)`, `=IF(ISNUMBER(SEARCH("test",B1)),"yes","no")`.
- Errors look like Excel's (`#VALUE!`, `#NAME?`, `#REF!`, `#N/A`, `#DIV/0!`); formulas that refer to each other in a loop show `#CIRCULAR!`. Text that starts with `=` but isn't a valid formula (e.g. `=== Notes ===`) is kept as plain text, and the status bar says why.
- The fill handle and copy/paste move relative references like Excel (`=LEFT(A1,3)` filled down becomes `=LEFT(A2,3)`, …; `$` parts stay put). Inserting or deleting rows and columns updates references, and a reference to a deleted cell becomes `#REF!`.
- Sorting, filtering, auto-fit and copying use the displayed results. Copying puts results on the clipboard for other apps; pasting them back into MagicCSV restores the formulas.
- Numbers in formulas and cells use `.` as the decimal point.

**Saving.** A CSV file can't tell a formula from text, and other programs reading it expect values, so by default each formula cell is **saved as its result** (like Excel's "Save as CSV"); the formulas stay in the open document until you close it. Turn on **File > Save Formulas in File** to write the formulas themselves (`=LEFT(A1,3)`) instead, so they come back when you reopen the file in MagicCSV. **Data > Convert Formulas to Values** replaces every formula with its result in the sheet (undoable).

CSV fields are stored as text without number or date inference, preserving ZIP codes, phone numbers, long identifiers and timestamps exactly as written. Opening a file auto-detects comma, semicolon, tab or pipe delimiters, standard or single-quote qualifiers, LF/CRLF line endings, and UTF-8/UTF-16 encodings; saves preserve the detected format. Rows with inconsistent field counts are padded to the widest row. Unmatched opening quotes are kept as text and subsequent physical lines are recovered as records; quotes embedded in quoted values are treated as text when they cannot be valid closers.

Files 32 MiB or larger use a streaming index and load cell values on demand into a bounded cache; the grid still renders only visible cells. This low-memory mode is read-only, so editing, sorting and filtering are disabled for those files until you choose **File > Load Entire File for Editing** (also in the Edit and Data menus and the command palette), which loads the whole file into memory. Expect roughly 14× the file size in memory.
