using System.Collections.ObjectModel;
using Avalonia.Platform.Storage;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MagicCSV.App.Services;
using MagicCSV.Core;

namespace MagicCSV.App.ViewModels;

public partial class MainViewModel : ViewModelBase
{
    private readonly IFileDialogService? _files;
    private CsvDocument _document = CsvDocument.CreateEmpty();
    private IStorageFile? _currentFile;

    /// <summary>Every row in document (file) order. <see cref="Rows"/> is the filtered/sorted view of these.</summary>
    private readonly List<RowViewModel> _allRows = [];

    private readonly UndoStack _undo = new(limit: 200);

    /// <summary>Cell changes collected while a multi-cell operation (fill, paste) runs; null otherwise.</summary>
    private List<CellChange>? _batch;

    /// <summary>One cell's old and new value, addressed by file row so it survives filtering and sorting.</summary>
    private readonly record struct CellChange(int SourceRow, int Column, string OldValue, string NewValue);

    /// <summary>Design-time constructor.</summary>
    public MainViewModel() : this(null) { }

    public MainViewModel(IFileDialogService? files)
    {
        _files = files;
        _undo.Changed += (_, _) =>
        {
            IsDirty = !_undo.IsAtSavedState;
            UndoCommand.NotifyCanExecuteChanged();
            RedoCommand.NotifyCanExecuteChanged();
            OnPropertyChanged(nameof(UndoHeader));
            OnPropertyChanged(nameof(RedoHeader));
        };
        LoadDocument(_document, null);
    }

    /// <summary>Edit menu text, e.g. "Undo Fill".</summary>
    public string UndoHeader => _undo.UndoDescription is { } d ? $"_Undo {d}" : "_Undo";
    public string RedoHeader => _undo.RedoDescription is { } d ? $"_Redo {d}" : "_Redo";

    /// <summary>
    /// Rows shown in the grid, after filters and sorting. Filtering and sorting are view-only:
    /// saving always writes every row in file order unless the user runs "Apply Sort to File".
    /// </summary>
    [ObservableProperty]
    public partial ObservableCollection<RowViewModel> Rows { get; private set; } = [];

    /// <summary>Header text for each column, in order.</summary>
    public ObservableCollection<string> Columns { get; } = [];

    /// <summary>Current filters and sort.</summary>
    public GridViewState ViewState { get; } = new();

    /// <summary>Raised when columns are added, removed or replaced so the view can rebuild grid columns.</summary>
    public event EventHandler? ColumnsReset;

    /// <summary>Raised when filters or sorting change so the view can update header indicators.</summary>
    public event EventHandler? ViewChanged;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Title))]
    public partial string FileName { get; set; } = "Untitled.csv";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Title))]
    public partial bool IsDirty { get; set; }

    [ObservableProperty]
    public partial int SelectedRowIndex { get; set; } = -1;

    [ObservableProperty]
    public partial int CurrentColumnIndex { get; set; } = -1;

    [ObservableProperty]
    public partial string StatusText { get; set; } = "Ready";

    public string Title => $"{FileName}{(IsDirty ? " •" : string.Empty)} - MagicCSV";

    public string DelimiterName => _document.Options.Delimiter switch
    {
        ',' => "Comma",
        ';' => "Semicolon",
        '\t' => "Tab",
        '|' => "Pipe",
        var c => $"'{c}'",
    };

    public int RowCount => Rows.Count;
    public int TotalRowCount => _allRows.Count;
    public int ColumnCount => Columns.Count;

    /// <summary>"20 rows" or, when filtered, "5 of 20 rows".</summary>
    public string RowSummary => Rows.Count == _allRows.Count
        ? $"{_allRows.Count} rows"
        : $"{Rows.Count} of {_allRows.Count} rows";

    public bool HasFilters => ViewState.HasFilters;
    public bool HasSort => ViewState.Sort is not null;

    [RelayCommand]
    private void New() => LoadDocument(CsvDocument.CreateEmpty(), null);

    // ----- Undo / redo -----

    private bool CanUndo() => _undo.CanUndo;
    private bool CanRedo() => _undo.CanRedo;

    [RelayCommand(CanExecute = nameof(CanUndo))]
    private void Undo()
    {
        var description = _undo.UndoDescription;
        if (_undo.Undo()) StatusText = $"Undid {description}";
    }

    [RelayCommand(CanExecute = nameof(CanRedo))]
    private void Redo()
    {
        var description = _undo.RedoDescription;
        if (_undo.Redo()) StatusText = $"Redid {description}";
    }

    /// <summary>Called by every row when a cell value changes through its indexer.</summary>
    private void OnCellChanged(RowViewModel row, int column, string oldValue, string newValue)
    {
        Touch();
        var change = new CellChange(row.SourceIndex, column, oldValue, newValue);
        if (_batch is not null)
            _batch.Add(change);
        else
            PushCellChanges("Edit", [change]);
    }

    /// <summary>Runs a multi-cell change (fill, paste, …) so it undoes as one step.</summary>
    private void RecordCells(string description, Action change)
    {
        if (_batch is not null) { change(); return; } // already inside a batch
        _batch = [];
        try { change(); }
        finally
        {
            var changes = _batch;
            _batch = null;
            if (changes.Count > 0) PushCellChanges(description, changes);
        }
    }

    private void PushCellChanges(string description, IReadOnlyList<CellChange> changes)
    {
        _undo.Push(new DelegateUndoAction(description,
            undo: () => { for (int i = changes.Count - 1; i >= 0; i--) ApplyCell(changes[i].SourceRow, changes[i].Column, changes[i].OldValue); },
            redo: () => { foreach (var c in changes) ApplyCell(c.SourceRow, c.Column, c.NewValue); }));
    }

    private void ApplyCell(int sourceRow, int column, string value)
    {
        if (sourceRow >= 0 && sourceRow < _allRows.Count)
            _allRows[sourceRow].SetSilently(column, value);
        OnPropertyChanged(nameof(RowSummary));
    }

    /// <summary>
    /// Runs a change to the sheet's shape (rows, columns, order). Undo swaps in a full copy of
    /// the document and the filters/sort from before the change; redo swaps back.
    /// </summary>
    private void RecordStructural(string description, Action change)
    {
        var snapshot = DocumentSnapshot.Capture(_document);
        var view = ViewState.Clone();
        long before = _changeCount;
        change();
        if (_changeCount == before)
            return; // the operation did nothing (e.g. deleting the only column)

        void Swap()
        {
            var current = DocumentSnapshot.Capture(_document);
            var currentView = ViewState.Clone();
            snapshot.Restore(_document);
            ViewState.CopyFrom(view);
            snapshot = current;
            view = currentView;
            RebuildFromDocument();
        }
        _undo.Push(new DelegateUndoAction(description, Swap, Swap));
    }

    /// <summary>Recreates rows, columns and the view after the document was replaced by an undo/redo.</summary>
    private void RebuildFromDocument()
    {
        int selected = SelectedRowIndex;
        Columns.Clear();
        foreach (var h in _document.Headers) Columns.Add(h);

        _allRows.Clear();
        foreach (var cells in _document.Rows)
            _allRows.Add(new RowViewModel(cells, OnCellChanged) { SourceIndex = _allRows.Count });

        ColumnsReset?.Invoke(this, EventArgs.Empty);
        RefreshView();
        if (Rows.Count > 0) SelectedRowIndex = Math.Clamp(selected, 0, Rows.Count - 1);
        OnPropertyChanged(nameof(ColumnCount));
        Touch();
    }

    [RelayCommand]
    private async Task OpenAsync()
    {
        if (_files is null) return;
        var file = await _files.OpenCsvAsync();
        if (file is null) return;

        try
        {
            await using var stream = await file.OpenReadAsync();
            var doc = await CsvDocument.LoadAsync(stream);
            LoadDocument(doc, file);
            StatusText = $"Opened {file.Name}";
        }
        catch (Exception ex)
        {
            StatusText = $"Could not open {file.Name}: {ex.Message}";
        }
    }

    [RelayCommand]
    private async Task SaveAsync()
    {
        if (_currentFile is null)
        {
            await SaveAsAsync();
            return;
        }
        await WriteToAsync(_currentFile);
    }

    [RelayCommand]
    private async Task SaveAsAsync()
    {
        if (_files is null) return;
        var file = await _files.SaveCsvAsync(FileName);
        if (file is null) return;
        await WriteToAsync(file);
    }

    [RelayCommand]
    private void InsertRowAbove() => RecordStructural("Insert Row", () => InsertRow(Math.Max(SelectedRowIndex, 0)));

    [RelayCommand]
    private void InsertRowBelow() => RecordStructural("Insert Row", () => InsertRow(SelectedRowIndex < 0 ? Rows.Count : SelectedRowIndex + 1, below: true));

    [RelayCommand]
    private void DeleteRow() => RecordStructural("Delete Row", DeleteSelectedRow);

    private void DeleteSelectedRow()
    {
        int index = SelectedRowIndex;
        if (index < 0 || index >= Rows.Count) return;
        var row = Rows[index];
        int source = row.SourceIndex;
        _document.RemoveRow(source);
        _allRows.RemoveAt(source);
        Rows.RemoveAt(index);
        Renumber(source);
        SelectedRowIndex = Math.Min(index, Rows.Count - 1);
        Touch();
    }

    [RelayCommand]
    private void InsertColumnLeft() => RecordStructural("Insert Column", () => InsertColumn(Math.Max(CurrentColumnIndex, 0)));

    [RelayCommand]
    private void InsertColumnRight() => RecordStructural("Insert Column", () => InsertColumn(CurrentColumnIndex < 0 ? Columns.Count : CurrentColumnIndex + 1));

    [RelayCommand]
    private void DeleteColumn() => RecordStructural("Delete Column", DeleteCurrentColumn);

    private void DeleteCurrentColumn()
    {
        int index = CurrentColumnIndex;
        if (index < 0 || index >= Columns.Count || Columns.Count == 1) return;
        _document.RemoveColumn(index);
        Columns.RemoveAt(index);
        bool viewAffected = ViewState.IsFiltered(index) || ViewState.Sort?.Column == index;
        ViewState.ColumnRemoved(index);
        RefreshAfterColumnChange();
        if (viewAffected) RefreshView();
        else ViewChanged?.Invoke(this, EventArgs.Empty);
    }

    // ----- Sorting and filtering (view only) -----

    [RelayCommand]
    private void SortAscending() => SortBy(CurrentColumnIndex, SortDirection.Ascending);

    [RelayCommand]
    private void SortDescending() => SortBy(CurrentColumnIndex, SortDirection.Descending);

    [RelayCommand]
    private void ClearSort() => SortBy(-1, null);

    [RelayCommand]
    private void ClearAllFilters()
    {
        if (!ViewState.HasFilters) return;
        ViewState.ClearFilters();
        RefreshView();
        StatusText = "Filters cleared";
    }

    /// <summary>
    /// Makes the current sort permanent: reorders the document's rows (hidden rows included)
    /// so the next save writes them in this order.
    /// </summary>
    [RelayCommand]
    private void ApplySortToFile() => RecordStructural("Apply Sort to File", ApplySortToFileCore);

    private void ApplySortToFileCore()
    {
        if (ViewState.Sort is null)
        {
            StatusText = "Sort a column first, then apply the sort to the file.";
            return;
        }

        var order = ViewState.SortedOrder(_document.Rows);
        _document.ReorderRows(order);
        var reordered = order.Select(i => _allRows[i]).ToList();
        _allRows.Clear();
        _allRows.AddRange(reordered);
        Renumber(0);
        ViewState.Sort = null;
        RefreshView();
        Touch();
        StatusText = "Rows reordered. Save to keep the new order.";
    }

    /// <summary>Sorts the view by a column, or clears the sort when <paramref name="direction"/> is null.</summary>
    public void SortBy(int column, SortDirection? direction)
    {
        if (direction is not null && (column < 0 || column >= Columns.Count)) return;
        ViewState.Sort = direction is { } d ? new SortSpec(column, d) : null;
        RefreshView();
        StatusText = direction switch
        {
            SortDirection.Ascending => $"Sorted by {Columns[column]} (A → Z). The file keeps its original order.",
            SortDirection.Descending => $"Sorted by {Columns[column]} (Z → A). The file keeps its original order.",
            _ => "Sort cleared",
        };
    }

    /// <summary>Values to offer in a column's filter dropdown, plus which of them are currently shown.</summary>
    public (IReadOnlyList<string> Values, IReadOnlySet<string>? Allowed) GetFilterValues(int column)
    {
        var values = ViewState.DistinctValues(_document.Rows, column);
        IReadOnlySet<string>? allowed = ViewState.Filters.TryGetValue(column, out var set) ? set : null;
        return (values, allowed);
    }

    /// <summary>Filters a column to the given values, or clears its filter when null.</summary>
    public void SetFilter(int column, IEnumerable<string>? allowed)
    {
        if (column < 0 || column >= Columns.Count) return;
        ViewState.SetFilter(column, allowed);
        RefreshView();
        StatusText = ViewState.HasFilters ? $"Showing {RowSummary}" : "Filter cleared";
    }

    /// <summary>Rebuilds <see cref="Rows"/> from the document using the current filters and sort.</summary>
    public void RefreshView()
    {
        var order = ViewState.Apply(_document.Rows);
        Rows = new ObservableCollection<RowViewModel>(order.Select(i => _allRows[i]));
        SelectedRowIndex = Rows.Count > 0 ? 0 : -1;
        OnPropertyChanged(nameof(RowCount));
        OnPropertyChanged(nameof(RowSummary));
        OnPropertyChanged(nameof(HasFilters));
        OnPropertyChanged(nameof(HasSort));
        ViewChanged?.Invoke(this, EventArgs.Empty);
    }

    // ----- Fill handle -----

    /// <summary>
    /// Fills from the source cell to the target cell (same row or same column, in grid coordinates).
    /// Series mode steps numbers and trailing numbers; copy mode repeats the value.
    /// </summary>
    public int FillRange(int row, int column, int targetRow, int targetColumn, FillMode mode)
    {
        int filled = 0;
        RecordCells("Fill", () => filled = FillRangeCore(row, column, targetRow, targetColumn, mode));
        return filled;
    }

    private int FillRangeCore(int row, int column, int targetRow, int targetColumn, FillMode mode)
    {
        if (!IsCell(row, column) || !IsCell(targetRow, targetColumn)) return 0;

        var seed = Rows[row][column];
        int filled = 0;
        if (targetRow != row)
        {
            int dir = Math.Sign(targetRow - row);
            var values = FillSeries.Generate(seed, Math.Abs(targetRow - row), mode, dir);
            for (int i = 0; i < values.Count; i++)
                Rows[row + dir * (i + 1)][column] = values[i];
            filled = values.Count;
        }
        else if (targetColumn != column)
        {
            int dir = Math.Sign(targetColumn - column);
            var values = FillSeries.Generate(seed, Math.Abs(targetColumn - column), mode, dir);
            for (int i = 0; i < values.Count; i++)
                Rows[row][column + dir * (i + 1)] = values[i];
            filled = values.Count;
        }

        if (filled > 0)
            StatusText = $"Filled {filled} cell{(filled == 1 ? "" : "s")} {(mode == FillMode.Copy ? "with the same value" : "as a series")}";
        return filled;
    }

    /// <summary>
    /// Double-click on the fill handle: fills down as far as the data in the neighboring column goes.
    /// Returns the last row filled, or <paramref name="row"/> if nothing was filled.
    /// </summary>
    public int FillDown(int row, int column, FillMode mode)
    {
        if (!IsCell(row, column)) return row;
        int end = FillSeries.FindFillDownEnd(Rows.Select(r => (IReadOnlyList<string>)r.Cells).ToList(), row, column);
        if (end == row)
        {
            StatusText = "Nothing to fill: double-click fills down to match the data in the column next to it. Drag the handle instead.";
            return row;
        }
        FillRange(row, column, end, column, mode);
        return end;
    }

    // ----- Text to columns -----

    /// <summary>A sample of a column's values for the Text to Columns preview.</summary>
    public IReadOnlyList<string> SampleColumn(int column, int count) =>
        column < 0 || column >= Columns.Count
            ? []
            : _document.Rows.Take(count).Select(r => r[column]).ToList();

    public void ApplyTextToColumns(int column, TextToColumnsOptions options, bool splitHeader)
    {
        if (column < 0 || column >= Columns.Count) return;
        RecordStructural("Text to Columns", () => ApplyTextToColumnsCore(column, options, splitHeader));
    }

    private void ApplyTextToColumnsCore(int column, TextToColumnsOptions options, bool splitHeader)
    {
        int added = TextToColumns.Apply(_document, column, options, splitHeader);
        for (int i = 0; i < added; i++)
            ViewState.ColumnInserted(column + 1);

        Columns.Clear();
        foreach (var h in _document.Headers) Columns.Add(h);
        RefreshAfterColumnChange();
        ViewChanged?.Invoke(this, EventArgs.Empty);
        StatusText = added == 0
            ? "Text to Columns: nothing to split"
            : $"Split into {added + 1} columns";
    }

    // ----- Header context menu operations -----

    /// <summary>Deletes the given grid rows (in one undo step).</summary>
    public void DeleteRows(IEnumerable<int> viewRows)
    {
        var rows = viewRows.Where(i => i >= 0 && i < Rows.Count).Distinct().OrderDescending().ToList();
        if (rows.Count == 0) return;
        RecordStructural(rows.Count == 1 ? "Delete Row" : "Delete Rows", () =>
        {
            foreach (int index in rows)
            {
                var row = Rows[index];
                int source = row.SourceIndex;
                _document.RemoveRow(source);
                _allRows.RemoveAt(source);
                Rows.RemoveAt(index);
                Renumber(source);
            }
            SelectedRowIndex = Math.Min(rows[^1], Rows.Count - 1);
            Touch();
        });
        StatusText = rows.Count == 1 ? "Deleted 1 row" : $"Deleted {rows.Count} rows";
    }

    /// <summary>Inserts blank rows at a grid position (above it, or below the row before it).</summary>
    public void InsertRows(int viewIndex, int count, bool below)
    {
        if (count < 1) return;
        RecordStructural(count == 1 ? "Insert Row" : "Insert Rows", () =>
        {
            for (int i = 0; i < count; i++)
                InsertRow(below ? viewIndex + i : viewIndex, select: false, below: below);
            SelectedRowIndex = Math.Clamp(viewIndex, 0, Rows.Count - 1);
        });
    }

    /// <summary>Inserts a blank column at <paramref name="index"/>.</summary>
    public void InsertColumnAt(int index) => RecordStructural("Insert Column", () => InsertColumn(index));

    /// <summary>Deletes a column (in one undo step). The last remaining column can't be deleted.</summary>
    public void DeleteColumnAt(int index)
    {
        if (index < 0 || index >= Columns.Count || Columns.Count == 1) return;
        CurrentColumnIndex = index;
        RecordStructural("Delete Column", DeleteCurrentColumn);
    }

    /// <summary>Empties the given cells (grid rows × columns) as one undo step.</summary>
    public void ClearCells(IEnumerable<int> viewRows, IEnumerable<int> columns)
    {
        var cols = columns.Where(c => c >= 0 && c < Columns.Count).ToList();
        int cleared = 0;
        RecordCells("Clear Contents", () =>
        {
            foreach (int r in viewRows)
            {
                if (r < 0 || r >= Rows.Count) continue;
                foreach (int c in cols)
                {
                    if (Rows[r][c].Length == 0) continue;
                    Rows[r][c] = string.Empty;
                    cleared++;
                }
            }
        });
        StatusText = cleared == 0 ? "Nothing to clear" : $"Cleared {cleared} cell{(cleared == 1 ? "" : "s")}";
    }

    public IEnumerable<int> AllViewRows => Enumerable.Range(0, Rows.Count);
    public IEnumerable<int> AllColumns => Enumerable.Range(0, Columns.Count);

    /// <summary>Renames a column header (undoable).</summary>
    public void RenameColumn(int column, string name)
    {
        if (column < 0 || column >= Columns.Count || name == Columns[column]) return;
        RecordStructural("Rename Column", () =>
        {
            _document.Headers[column] = name;
            Columns[column] = name;
            ColumnsReset?.Invoke(this, EventArgs.Empty);
            Touch();
        });
    }

    /// <summary>Tab-separated text for the given grid rows and columns, the format spreadsheets paste.</summary>
    public string CopyText(IEnumerable<int> viewRows, IEnumerable<int> columns)
    {
        var cols = columns.Where(c => c >= 0 && c < Columns.Count).ToList();
        var options = new CsvOptions { Delimiter = '\t', NewLine = Environment.NewLine };
        var records = viewRows.Where(r => r >= 0 && r < Rows.Count)
            .Select(r => (IReadOnlyList<string>)cols.Select(c => Rows[r][c]).ToList());
        return CsvWriter.Write(records, options);
    }

    // ----- Clipboard -----

    /// <summary>
    /// Pastes a tab/newline separated block (the format Excel and most spreadsheets put
    /// on the clipboard) starting at the given cell, growing the sheet if needed.
    /// </summary>
    public void PasteBlock(int startRow, int startColumn, string text)
    {
        if (string.IsNullOrEmpty(text) || startRow < 0 || startColumn < 0) return;

        var block = CsvParser.Parse(text.TrimEnd('\r', '\n'), new CsvOptions { Delimiter = '\t', HasHeader = false });
        if (block.Count == 0) return;

        // Growing the sheet is a structural change; otherwise only cells change.
        bool grows = startColumn + block.Max(r => r.Length) > _document.ColumnCount || startRow + block.Count > Rows.Count;
        if (grows)
            RecordStructural("Paste", () => PasteBlockCore(startRow, startColumn, block));
        else
            RecordCells("Paste", () => PasteBlockCore(startRow, startColumn, block));
    }

    private void PasteBlockCore(int startRow, int startColumn, List<string[]> block)
    {
        int neededColumns = startColumn + block.Max(r => r.Length);
        bool columnsChanged = false;
        while (_document.ColumnCount < neededColumns)
        {
            _document.InsertColumn(_document.ColumnCount);
            columnsChanged = true;
        }
        while (Rows.Count < startRow + block.Count)
            InsertRow(Rows.Count, select: false);

        if (columnsChanged)
        {
            Columns.Clear();
            foreach (var h in _document.Headers) Columns.Add(h);
        }

        for (int r = 0; r < block.Count; r++)
        {
            var row = Rows[startRow + r];
            for (int c = 0; c < block[r].Length; c++)
                row[startColumn + c] = block[r][c];
        }

        if (columnsChanged)
            RefreshAfterColumnChange();
        else
            Touch();

        StatusText = $"Pasted {block.Count} × {block.Max(r => r.Length)} cells";
    }

    public string GetCell(int row, int column) =>
        row >= 0 && row < Rows.Count ? Rows[row][column] : string.Empty;

    public void SetCell(int row, int column, string value)
    {
        if (row >= 0 && row < Rows.Count) Rows[row][column] = value;
    }

    private bool IsCell(int row, int column) =>
        row >= 0 && row < Rows.Count && column >= 0 && column < Columns.Count;

    /// <summary>
    /// Inserts a blank row at a grid position. In the file it goes directly above the row it is
    /// inserted above, or directly below the row it is inserted below, so it lands in the expected
    /// place even when the view is filtered or sorted.
    /// </summary>
    private void InsertRow(int index, bool select = true, bool below = false)
    {
        index = Math.Clamp(index, 0, Rows.Count);
        int source = below && index > 0 ? Rows[index - 1].SourceIndex + 1
            : index < Rows.Count ? Rows[index].SourceIndex
            : _allRows.Count;

        _document.InsertRow(source);
        var row = new RowViewModel(_document.Rows[source], OnCellChanged);
        _allRows.Insert(source, row);
        Rows.Insert(index, row);
        Renumber(source);
        if (select) SelectedRowIndex = index;
        Touch();
    }

    private void InsertColumn(int index)
    {
        index = Math.Clamp(index, 0, Columns.Count);
        _document.InsertColumn(index, $"Column {_document.ColumnCount + 1}");
        Columns.Insert(index, _document.Headers[index]);
        ViewState.ColumnInserted(index);
        RefreshAfterColumnChange();
        ViewChanged?.Invoke(this, EventArgs.Empty);
    }

    private void Renumber(int from)
    {
        for (int i = from; i < _allRows.Count; i++)
            _allRows[i].SourceIndex = i;
    }

    private void RefreshAfterColumnChange()
    {
        foreach (var row in _allRows) row.Refresh();
        ColumnsReset?.Invoke(this, EventArgs.Empty);
        OnPropertyChanged(nameof(ColumnCount));
        Touch();
    }

    private void LoadDocument(CsvDocument doc, IStorageFile? file)
    {
        _document = doc;
        _currentFile = file;

        Columns.Clear();
        foreach (var h in doc.Headers) Columns.Add(h);

        _allRows.Clear();
        foreach (var cells in doc.Rows)
            _allRows.Add(new RowViewModel(cells, OnCellChanged) { SourceIndex = _allRows.Count });

        ViewState.Clear();
        FileName = file?.Name ?? "Untitled.csv";
        ColumnsReset?.Invoke(this, EventArgs.Empty);
        RefreshView();
        _undo.Clear();
        IsDirty = false;
        OnPropertyChanged(nameof(ColumnCount));
        OnPropertyChanged(nameof(TotalRowCount));
        OnPropertyChanged(nameof(DelimiterName));
    }

    private async Task WriteToAsync(IStorageFile file)
    {
        try
        {
            await using var stream = await file.OpenWriteAsync();
            stream.SetLength(0);
            await _document.SaveAsync(stream);
            _currentFile = file;
            FileName = file.Name;
            _undo.MarkSaved();
            StatusText = ViewState.IsActive
                ? $"Saved {file.Name} (all rows, original order; filters and sorting only affect the view)"
                : $"Saved {file.Name}";
        }
        catch (Exception ex)
        {
            StatusText = $"Could not save {file.Name}: {ex.Message}";
        }
    }

    /// <summary>Counts document changes so <see cref="RecordStructural"/> can skip no-ops.</summary>
    private long _changeCount;

    private void Touch()
    {
        _changeCount++;
        OnPropertyChanged(nameof(RowCount));
        OnPropertyChanged(nameof(TotalRowCount));
        OnPropertyChanged(nameof(RowSummary));
    }
}
