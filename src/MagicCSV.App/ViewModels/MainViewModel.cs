using System.Collections.ObjectModel;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MagicCSV.App.Services;
using MagicCSV.Core;
using MagicCSV.Core.Formulas;
using System.Globalization;
using System.Text.RegularExpressions;

namespace MagicCSV.App.ViewModels;

public partial class MainViewModel : ViewModelBase, IDisposable
{
    /// <summary>
    /// Files at least this big open in the low-memory, read-only streaming mode. Smaller files load
    /// fully and are editable. Large files can still be loaded for editing with File > Load Entire File for Editing.
    /// </summary>
    private const long LargeFileThreshold = 32L * 1024 * 1024;

    private readonly IFileDialogService? _files;
    private CsvDocument _document = CsvDocument.CreateEmpty(columns: 1, rows: 0);
    private CsvFileIndex? _largeFile;
    private IStorageFile? _currentFile;
    private readonly HashSet<int> _largeRowsLoading = [];
    private readonly HashSet<int> _largeRowsFailed = [];

    /// <summary>Every row in document (file) order. <see cref="Rows"/> is the filtered/sorted view of these.</summary>
    private readonly List<RowViewModel> _allRows = [];

    private readonly UndoStack _undo = new(limit: 200);

    /// <summary>Evaluates formula cells (text starting with '=') for display. Rebuilt with each new document.</summary>
    private FormulaEngine _formulas = null!;

    /// <summary>True once the document has (or may have) a formula; until then edits only refresh their own row.</summary>
    private bool _hasFormulas;
    private bool _displayRefreshPosted;

    /// <summary>What MagicCSV last put on the clipboard, so pasting it back can restore formulas instead of their results.</summary>
    private CopiedBlock? _copied;

    private sealed record CopiedBlock(string Text, string[][] Raw, int SourceRow, int Column);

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

    /// <summary>Raised after any cell or the sheet's shape changes, so the sheet can redraw.</summary>
    public event EventHandler? SheetChanged;

    /// <summary>Raised when a file is opened or a new sheet started, so the view can reset column widths.</summary>
    public event EventHandler? DocumentLoaded;

    /// <summary>Raised by the workspace when a new document tab should be created.</summary>
    public Action? NewDocumentRequested { get; set; }

    /// <summary>Raised by the workspace when a file should be opened in a new tab.</summary>
    public Func<IStorageFile, Task>? OpenDocumentRequested;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Title))]
    public partial string FileName { get; set; } = "Untitled.csv";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Title))]
    public partial bool IsDirty { get; set; }

    [ObservableProperty]
    public partial bool IsLargeFile { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasFrozenColumns))]
    public partial int FrozenColumnCount { get; set; }

    [ObservableProperty]
    public partial bool IsBusy { get; set; }

    public bool IsEditable => !IsLargeFile && !IsBusy;

    /// <summary>An empty Untitled sheet that was never saved or edited, safe to replace with an opened file.</summary>
    public bool IsBlank => _currentFile is null && !IsDirty && !IsLargeFile && !IsBusy;

    /// <summary>True when this tab shows <paramref name="file"/>.</summary>
    public bool IsShowingFile(IStorageFile file) => _currentFile is not null && SameFile(_currentFile, file);
    public bool IsFormulaBarReadOnly => !IsEditable;
    public bool CanRunFileOperation => !IsBusy;

    partial void OnIsLargeFileChanged(bool value) => NotifyEditabilityChanged();
    partial void OnIsBusyChanged(bool value) => NotifyEditabilityChanged();

    private void NotifyEditabilityChanged()
    {
        OnPropertyChanged(nameof(IsEditable));
        OnPropertyChanged(nameof(IsFormulaBarReadOnly));
        OnPropertyChanged(nameof(CanRunFileOperation));
        UndoCommand.NotifyCanExecuteChanged();
        RedoCommand.NotifyCanExecuteChanged();
    }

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
    public int TotalRowCount => _largeFile?.RowCount ?? _allRows.Count;
    public int ColumnCount => Columns.Count;
    public int DataRowCount => TotalRowCount;
    public int DataColumnCount => Columns.Count;

    /// <summary>"20 rows" or, when filtered, "5 of 20 rows".</summary>
    public string RowSummary => IsLargeFile
        ? $"{TotalRowCount:N0} rows (read-only)"
        : Rows.Count == _allRows.Count ? $"{_allRows.Count} rows" : $"{Rows.Count} of {_allRows.Count} rows";

    public bool HasFilters => ViewState.HasFilters;
    public bool HasSort => ViewState.HasSort;
    public bool HasFrozenColumns => FrozenColumnCount > 0;

    [RelayCommand]
    private void New()
    {
        if (NewDocumentRequested is { } requested)
            requested();
        else
            LoadDocument(CsvDocument.CreateEmpty(columns: 1, rows: 0), null);
    }

    // ----- Undo / redo -----

    private bool CanUndo() => IsEditable && _undo.CanUndo;
    private bool CanRedo() => IsEditable && _undo.CanRedo;

    [RelayCommand(CanExecute = nameof(CanUndo))]
    private void Undo()
    {
        if (!IsEditable) return;
        EndCellEdit();
        var description = _undo.UndoDescription;
        if (_undo.Undo()) StatusText = $"Undid {description}";
    }

    [RelayCommand(CanExecute = nameof(CanRedo))]
    private void Redo()
    {
        if (!IsEditable) return;
        EndCellEdit();
        var description = _undo.RedoDescription;
        if (_undo.Redo()) StatusText = $"Redid {description}";
    }

    /// <summary>Called by every row when a cell value changes through its indexer.</summary>
    private void OnCellChanged(RowViewModel row, int column, string oldValue, string newValue)
    {
        if (FormulaEngine.LooksLikeFormula(newValue)) _hasFormulas = true;
        Touch();
        if (_batch is null && FormulaEngine.LooksLikeFormula(newValue) && !_formulas.TryParse(newValue, out _, out var error))
            StatusText = $"Not a valid formula ({error}), so it is kept as text.";
        var change = new CellChange(row.SourceIndex, column, oldValue, newValue);
        if (_batch is not null)
            _batch.Add(change);
        else
            PushCellChanges("Edit", [change]);
    }

    /// <summary>True between <see cref="BeginCellEdit"/> and <see cref="EndCellEdit"/>.</summary>
    private bool _inCellEdit;

    /// <summary>
    /// Called when in-cell editing starts. The grid writes the cell on every keystroke; those writes are
    /// collected and turned into one undo step when editing ends (none at all if Esc put the text back).
    /// </summary>
    public void BeginCellEdit()
    {
        if (_batch is not null) return;
        _batch = [];
        _inCellEdit = true;
    }

    public void EndCellEdit()
    {
        if (!_inCellEdit) return;
        var changes = _batch ?? [];
        _batch = null;
        _inCellEdit = false;

        var merged = changes
            .GroupBy(c => (c.SourceRow, c.Column))
            .Select(g => g.First() with { NewValue = g.Last().NewValue })
            .Where(c => c.OldValue != c.NewValue)
            .ToList();
        if (merged.Count == 0) return;
        PushCellChanges("Edit", merged);

        var value = merged[^1].NewValue;
        if (FormulaEngine.LooksLikeFormula(value) && !_formulas.TryParse(value, out _, out var error))
            StatusText = $"Not a valid formula ({error}), so it is kept as text.";
    }

    /// <summary>Runs a multi-cell change (fill, paste, …) so it undoes as one step.</summary>
    private void RecordCells(string description, Action change)
    {
        EndCellEdit(); // a grid edit that never reported its end must not swallow this change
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
        if (FormulaEngine.LooksLikeFormula(value)) _hasFormulas = true;
        _columnHasData = null;
        FormulasChanged();
        OnPropertyChanged(nameof(RowSummary));
        SheetChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Runs a change to the sheet's shape (rows, columns, order). Undo swaps in a full copy of
    /// the document and the filters/sort from before the change; redo swaps back.
    /// </summary>
    private void RecordStructural(string description, Action change)
    {
        EndCellEdit();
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
            _allRows.Add(new RowViewModel(cells, OnCellChanged, DisplayText) { SourceIndex = _allRows.Count });
        _hasFormulas = ScanForFormulas();
        _formulas.Invalidate();

        ColumnsReset?.Invoke(this, EventArgs.Empty);
        RefreshView();
        SelectedRowIndex = ViewRowCount == 0 ? -1 : Math.Clamp(selected, 0, ViewRowCount - 1);
        OnPropertyChanged(nameof(ColumnCount));
        Touch();
    }

    [RelayCommand]
    private async Task OpenAsync()
    {
        if (_files is null) return;
        var file = await _files.OpenCsvAsync();
        if (file is null) return;

        if (OpenDocumentRequested is { } requested)
        {
            await requested(file);
            return;
        }

        await OpenFileAsync(file);
    }

    /// <summary>Loads a selected file into this document; workspaces call this on a fresh tab.</summary>
    public async Task<bool> OpenFileAsync(IStorageFile file)
    {
        Stream? stream = null;
        try
        {
            stream = await file.OpenReadAsync();
            if (stream.CanSeek && stream.Length >= LargeFileThreshold)
            {
                StatusText = $"Indexing {file.Name} for low-memory viewing...";
                CsvFileIndex? index = null;
                try
                {
                    index = await CsvFileIndex.CreateAsync(stream);
                }
                catch (NotSupportedException)
                {
                    stream.Position = 0;
                }

                if (index is not null)
                {
                    long megabytes = stream.Length / (1024 * 1024);
                    LoadLargeFile(index, file);
                    stream = null;
                    StatusText = $"Opened {file.Name} read-only because it is {megabytes:N0} MB. Choose File > Load Entire File for Editing to edit, sort or filter it.";
                    return true;
                }
            }

            var doc = await CsvDocument.LoadAsync(stream);
            LoadDocument(doc, file);
            StatusText = $"Opened {file.Name}";
            return true;
        }
        catch (Exception ex)
        {
            StatusText = $"Could not open {file.Name}: {ex.Message}";
            return false;
        }
        finally
        {
            if (stream is not null)
                await stream.DisposeAsync();
        }
    }

    /// <summary>
    /// Loads a file that opened in low-memory read-only mode fully into memory so it can be edited,
    /// sorted and filtered like a smaller file.
    /// </summary>
    [RelayCommand]
    private async Task LoadForEditingAsync()
    {
        if (!IsLargeFile || IsBusy || _currentFile is not { } file) return;

        IsBusy = true;
        StatusText = $"Loading all of {file.Name} for editing. This can take a while for very large files...";
        try
        {
            CsvDocument doc;
            await using (var stream = await file.OpenReadAsync())
                doc = await Task.Run(() => CsvDocument.LoadAsync(stream));
            IsBusy = false;
            LoadDocument(doc, file);
            StatusText = $"Loaded {file.Name} for editing";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OutOfMemoryException or InvalidDataException)
        {
            StatusText = $"Could not load {file.Name} for editing: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task SaveAsync()
    {
        if (!IsEditable)
        {
            StatusText = IsLargeFile ? "Large files open read-only. Choose File > Load Entire File for Editing to edit them." : "Wait for the current operation to finish.";
            return;
        }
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
        if (!IsEditable)
        {
            StatusText = IsLargeFile ? "Large files open read-only. Choose File > Load Entire File for Editing to edit them." : "Wait for the current operation to finish.";
            return;
        }
        if (_files is null) return;
        var file = await _files.SaveCsvAsync(FileName);
        if (file is null) return;
        await WriteToAsync(file);
    }

    public async Task SplitCurrentFileAsync(int rowsPerChunk, bool repeatHeader)
    {
        if (_files is null || IsBusy) return;
        if (rowsPerChunk <= 0)
        {
            StatusText = "Rows per chunk must be greater than zero.";
            return;
        }

        var folder = await _files.PickOutputFolderAsync();
        if (folder is null) return;

        string sourceName = Path.GetFileNameWithoutExtension(FileName);
        if (string.IsNullOrWhiteSpace(sourceName)) sourceName = "CSV";
        var reservedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string CreatePartName(int part)
        {
            string stem = $"{sourceName}_part{part:000}";
            string candidate = $"{stem}.csv";
            int suffix = 2;
            while (!reservedNames.Add(candidate))
                candidate = $"{stem}_{suffix++}.csv";
            return candidate;
        }

        IsBusy = true;
        try
        {
            await foreach (var item in folder.GetItemsAsync())
            {
                using (item)
                    reservedNames.Add(item.Name);
            }

            CsvSplitResult result;
            if (_largeFile is not null && _currentFile is not null)
            {
                await using var input = await _currentFile.OpenReadAsync();
                result = await Task.Run(() => CsvFileOperations.Split(input,
                    part => CreateOutputStream(folder, CreatePartName(part)),
                    rowsPerChunk, repeatHeader));
            }
            else
            {
                bool asValues = !SaveFormulas && _hasFormulas && ScanForFormulas(parsedOnly: true);
                IReadOnlyList<IReadOnlyList<string>> rows = (asValues ? DisplayRows() : _document.Rows)
                    .Select(row => (IReadOnlyList<string>)row.ToArray())
                    .ToArray();
                var headers = _document.Headers.ToArray();
                var options = _document.Options;
                result = await Task.Run(() => CsvFileOperations.SplitRows(headers, rows, options,
                    part => CreateOutputStream(folder, CreatePartName(part)),
                    rowsPerChunk, repeatHeader));
            }

            StatusText = result.FileCount == 0
                ? "No CSV records to split."
                : $"Split {result.DataRows:N0} data rows into {result.FileCount:N0} files.";
        }
        catch (Exception ex)
        {
            StatusText = $"Could not split {FileName}: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    public Task<IReadOnlyList<IStorageFile>> PickCsvFilesForSqlAsync() =>
        _files?.OpenCsvFilesAsync("Select CSV files to add to SQL")
        ?? Task.FromResult<IReadOnlyList<IStorageFile>>([]);

    public async Task<CsvSqlTableInfo> AddToSqlSessionAsync(CsvSqlQuerySession session, CancellationToken cancellationToken)
    {
        if (IsBusy)
            throw new InvalidOperationException($"Wait for the current operation on {FileName} to finish before querying it.");

        if (_largeFile is not null && _currentFile is not null)
        {
            await using var input = await _currentFile.OpenReadAsync();
            return await Task.Run(() => session.AddCsv(FileName, input, cancellationToken), cancellationToken);
        }

        var headers = _document.Headers.ToArray();
        IReadOnlyList<IReadOnlyList<string>> rows = _document.Rows
            .Select(row => (IReadOnlyList<string>)row)
            .ToArray();
        return await Task.Run(() => session.AddRows(FileName, headers, rows, cancellationToken), cancellationToken);
    }

    public async Task<string?> SaveSqlResultAsAsync(string sourcePath)
    {
        if (_files is null) return "File access is unavailable.";
        var destination = await _files.SaveCsvAsync(Path.GetFileName(sourcePath));
        if (destination is null) return null;

        Stream? input = null;
        Stream? output = null;
        try
        {
            string? destinationPath = destination.Path?.LocalPath;
            if (destinationPath is not null &&
                string.Equals(Path.GetFullPath(sourcePath), Path.GetFullPath(destinationPath), StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Choose a different destination for the SQL results.");

            input = File.OpenRead(sourcePath);
            output = await destination.OpenWriteAsync();
            output.SetLength(0);
            await input.CopyToAsync(output);
            StatusText = $"Saved SQL results to {destination.Name}.";
            return StatusText;
        }
        catch (Exception ex)
        {
            StatusText = $"Could not save SQL results: {ex.Message}";
            return StatusText;
        }
        finally
        {
            if (input is not null)
                await input.DisposeAsync();
            if (output is not null)
                await output.DisposeAsync();
        }
    }

    public async Task MergeCsvFilesAsync()
    {
        if (_files is null || IsBusy) return;
        var files = await _files.OpenCsvFilesAsync("Select CSV files to merge");
        if (files.Count < 2)
        {
            if (files.Count == 1) StatusText = "Select at least two CSV files to merge.";
            return;
        }

        try
        {
            var schemas = new List<CsvFileSchema>(files.Count);
            foreach (var file in files)
            {
                await using var input = await file.OpenReadAsync();
                schemas.Add(await Task.Run(() => CsvRecordReader.ReadSchema(input)));
            }
            CsvFileOperations.ValidateMergeSchemas(schemas);
        }
        catch (Exception ex)
        {
            StatusText = $"Could not merge CSV files: {ex.Message}";
            return;
        }

        var destination = await _files.SaveCsvAsync("Merged.csv");
        if (destination is null) return;
        if (files.Any(file => SameFile(file, destination)))
        {
            StatusText = "Choose a new output file; merged output cannot replace one of its input files.";
            return;
        }

        IsBusy = true;
        var inputs = new List<Stream>(files.Count);
        Stream? output = null;
        try
        {
            foreach (var file in files)
                inputs.Add(await file.OpenReadAsync());
            output = await destination.OpenWriteAsync();
            output.SetLength(0);
            var result = await Task.Run(() => CsvFileOperations.Merge(inputs, output));
            StatusText = $"Merged {result.FileCount:N0} files ({result.DataRows:N0} data rows) into {destination.Name}.";
        }
        catch (Exception ex)
        {
            StatusText = $"Could not merge CSV files: {ex.Message}";
        }
        finally
        {
            foreach (var input in inputs)
                await input.DisposeAsync();
            if (output is not null)
                await output.DisposeAsync();
            IsBusy = false;
        }
    }

    public async Task ExportFilteredViewAsync()
    {
        if (_files is null || IsBusy) return;
        string suggestedName = $"{Path.GetFileNameWithoutExtension(FileName)}_view.csv";
        var destination = await _files.SaveCsvAsync(suggestedName);
        if (destination is null) return;
        if (_currentFile is not null && SameFile(_currentFile, destination))
        {
            StatusText = "Choose a new output file; exporting a view cannot replace the open CSV.";
            return;
        }

        IsBusy = true;
        Stream? input = null;
        Stream? output = null;
        try
        {
            output = await destination.OpenWriteAsync();
            output.SetLength(0);
            long rowCount;
            if (_largeFile is not null && _currentFile is not null)
            {
                input = await _currentFile.OpenReadAsync();
                rowCount = await Task.Run(() => CsvFileOperations.ExportAll(input, output));
            }
            else
            {
                bool asValues = !SaveFormulas && _hasFormulas && ScanForFormulas(parsedOnly: true);
                var rows = Rows.Select(row => (IReadOnlyList<string>)(asValues
                    ? Enumerable.Range(0, row.Cells.Count).Select(column => row.Display[column]).ToArray()
                    : row.Cells.ToArray())).ToArray();
                var headers = Columns.ToArray();
                var options = _document.Options;
                rowCount = await Task.Run(() => CsvFileOperations.ExportView(output, headers, rows, options));
            }

            StatusText = $"Exported {rowCount:N0} displayed rows to {destination.Name}.";
        }
        catch (Exception ex)
        {
            StatusText = $"Could not export the displayed view: {ex.Message}";
        }
        finally
        {
            if (input is not null)
                await input.DisposeAsync();
            if (output is not null)
                await output.DisposeAsync();
            IsBusy = false;
        }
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
        bool viewAffected = ViewState.IsFiltered(index) || ViewState.Sorts.Any(sort => sort.Column == index);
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

        var order = ViewState.SortedOrder(DisplayRows());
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
        if (!IsEditable) return;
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

    public void SortBy(IReadOnlyList<SortSpec> sorts)
    {
        if (!IsEditable) return;
        if (sorts.Any(sort => sort.Column < 0 || sort.Column >= Columns.Count) ||
            sorts.Select(sort => sort.Column).Distinct().Count() != sorts.Count)
        {
            StatusText = "Choose one valid, unique column for each sort level.";
            return;
        }

        ViewState.SetSorts(sorts);
        RefreshView();
        StatusText = sorts.Count == 0
            ? "Sort cleared"
            : $"Sorted by {string.Join(", then ", sorts.Select(sort => $"{Columns[sort.Column]} {(sort.Direction == SortDirection.Ascending ? "A to Z" : "Z to A")}"))}. The file keeps its original order.";
    }

    public async Task<int> ReplaceRegexAsync(string pattern, string replacement, bool ignoreCase)
    {
        if (!IsEditable)
        {
            StatusText = IsLargeFile ? "Large files open read-only. Choose File > Load Entire File for Editing to edit them." : "Wait for the current operation to finish.";
            return 0;
        }

        RegexTextReplacer replacer;
        try
        {
            replacer = new RegexTextReplacer(pattern, replacement, ignoreCase);
        }
        catch (ArgumentException ex)
        {
            StatusText = $"Invalid regular expression: {ex.Message}";
            return 0;
        }

        IsBusy = true;
        StatusText = "Finding and replacing across the document...";
        try
        {
            var changes = await Task.Run(() =>
            {
                var result = new List<CellChange>();
                foreach (var row in _allRows)
                {
                    for (int column = 0; column < row.Cells.Count; column++)
                    {
                        string oldValue = row.Cells[column];
                        string newValue = replacer.Replace(oldValue);
                        if (oldValue != newValue)
                            result.Add(new CellChange(row.SourceIndex, column, oldValue, newValue));
                    }
                }
                return result;
            });

            if (changes.Count == 0)
            {
                StatusText = "No cells matched the regular expression.";
                return 0;
            }

            RecordCells("Find and Replace", () =>
            {
                foreach (var change in changes)
                    _allRows[change.SourceRow][change.Column] = change.NewValue;
            });
            StatusText = $"Replaced text in {changes.Count:N0} cells. Undo is available.";
            return changes.Count;
        }
        catch (RegexMatchTimeoutException)
        {
            StatusText = "Regular expression timed out; no cells were changed.";
            return 0;
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>Everything a column's filter dropdown needs.</summary>
    /// <param name="Values">Distinct values for the checklist (from rows passing the other columns' filters).</param>
    /// <param name="Allowed">Values currently shown, or null when the column isn't filtered.</param>
    /// <param name="Filter">The column's current filter, or null.</param>
    /// <param name="IsNumeric">True when most values are numbers, so the dropdown offers Number Filters instead of Text Filters.</param>
    public sealed record ColumnFilterInfo(IReadOnlyList<string> Values, IReadOnlySet<string>? Allowed, ColumnFilter? Filter, bool IsNumeric);

    /// <summary>Values to offer in a column's filter dropdown, which of them are shown, and the current filter.</summary>
    public ColumnFilterInfo GetFilterValues(int column)
    {
        var rows = DisplayRows();
        var values = ViewState.DistinctValues(rows, column);
        ViewState.Filters.TryGetValue(column, out var filter);

        IReadOnlySet<string>? allowed = filter switch
        {
            null => null,
            ValueListFilter list => list.Allowed,
            _ => PassingValues(rows, column, filter, values),
        };

        var nonBlank = values.Where(v => !string.IsNullOrWhiteSpace(v)).ToList();
        bool numeric = nonBlank.Count > 0 && nonBlank.Count(v => CellValueComparer.IsNumber(v)) * 2 > nonBlank.Count;
        return new ColumnFilterInfo(values, allowed, filter, numeric);
    }

    private static HashSet<string> PassingValues(IReadOnlyList<IReadOnlyList<string>> rows, int column, ColumnFilter filter, IEnumerable<string> values)
    {
        var test = filter.Prepare(rows.Select(r => column < r.Count ? r[column] : string.Empty).ToList());
        return values.Where(test).ToHashSet(StringComparer.Ordinal);
    }

    /// <summary>Filters a column to the given values, or clears its filter when null.</summary>
    public void SetFilter(int column, IEnumerable<string>? allowed) =>
        SetFilter(column, allowed is null ? null : new ValueListFilter(allowed));

    /// <summary>Applies any column filter (checklist, condition, top 10, average), or clears it when null.</summary>
    public void SetFilter(int column, ColumnFilter? filter)
    {
        if (!IsEditable) return;
        if (column < 0 || column >= Columns.Count) return;
        ViewState.Filters.TryGetValue(column, out var previous);
        ViewState.SetFilter(column, filter);
        try
        {
            RefreshView();
        }
        catch (RegexMatchTimeoutException)
        {
            ViewState.SetFilter(column, previous);
            OnPropertyChanged(nameof(HasFilters));
            ViewChanged?.Invoke(this, EventArgs.Empty);
            StatusText = "Regular-expression filter timed out; the previous filter remains.";
            return;
        }
        catch (ArgumentException ex)
        {
            ViewState.SetFilter(column, previous);
            OnPropertyChanged(nameof(HasFilters));
            ViewChanged?.Invoke(this, EventArgs.Empty);
            StatusText = $"Invalid filter: {ex.Message}";
            return;
        }
        StatusText = filter switch
        {
            null => ViewState.HasFilters ? $"Filter cleared. Showing {RowSummary}" : "Filter cleared",
            ValueListFilter => $"Showing {RowSummary}",
            _ => $"{Columns[column]} {filter.Describe()}: showing {RowSummary}",
        };
    }

    /// <summary>Rebuilds <see cref="Rows"/> from the document using the current filters and sort.</summary>
    public void RefreshView()
    {
        var order = ViewState.Apply(DisplayRows());
        Rows = new ObservableCollection<RowViewModel>(order.Select(i => _allRows[i]));
        SelectedRowIndex = 0;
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
    public int FillRange(int row, int column, int targetRow, int targetColumn, FillMode mode) =>
        FillBlock(row, column, row, column, targetRow, targetColumn, mode);

    /// <summary>
    /// Fills from a block of cells (top..bottom, left..right) out to the target cell, the way Excel's fill
    /// handle does: down or up fills each column, right or left fills each row. A source of several cells
    /// repeats; in series mode each repeat steps by the source's length (1, 2 → 3, 4, 5, 6).
    /// </summary>
    public int FillBlock(int top, int left, int bottom, int right, int targetRow, int targetColumn, FillMode mode)
    {
        if (!IsEditable || !IsCell(top, left) || !IsCell(bottom, right) || top > bottom || left > right ||
            targetRow < 0 || targetColumn < 0 || targetRow >= ViewRowCount || targetColumn >= ViewColumnCount) return 0;
        bool vertical = targetRow > bottom || targetRow < top;
        bool horizontal = targetColumn > right || targetColumn < left;
        if (!vertical && !horizontal) return 0;
        int filled = 0;
        ChangeCells("Fill", Math.Max(bottom, targetRow), Math.Max(right, targetColumn),
            () => filled = FillBlockCore(top, left, bottom, right, vertical ? targetRow : top, vertical ? left : targetColumn, mode));
        return filled;
    }

    private int FillBlockCore(int top, int left, int bottom, int right, int targetRow, int targetColumn, FillMode mode)
    {
        int filled = 0;
        bool formulas = false;

        void FillCell(int sourceRow, int sourceColumn, int row, int column, long steps)
        {
            if (!IsCell(row, column) || !IsCell(sourceRow, sourceColumn)) return;
            var seed = Rows[sourceRow][sourceColumn];
            if (_formulas.IsFormula(seed))
            {
                // Formulas fill like Excel: relative references move with each cell, whatever the mode.
                Rows[row][column] = FormulaReferences.Offset(seed, Rows[row].SourceIndex - Rows[sourceRow].SourceIndex, column - sourceColumn);
                formulas = true;
            }
            else
            {
                Rows[row][column] = mode == FillMode.Copy ? seed : FillSeries.Offset(seed, steps);
            }
            filled++;
        }

        if (targetRow > bottom || targetRow < top)
        {
            int dir = targetRow > bottom ? 1 : -1, height = bottom - top + 1;
            int count = dir > 0 ? targetRow - bottom : top - targetRow;
            for (int c = left; c <= right; c++)
                for (int i = 0; i < count; i++)
                {
                    int source = dir > 0 ? top + i % height : bottom - i % height;
                    FillCell(source, c, (dir > 0 ? bottom : top) + dir * (i + 1), c, (long)dir * height * (i / height + 1));
                }
        }
        else if (targetColumn > right || targetColumn < left)
        {
            int dir = targetColumn > right ? 1 : -1, width = right - left + 1;
            int count = dir > 0 ? targetColumn - right : left - targetColumn;
            for (int r = top; r <= bottom; r++)
                for (int i = 0; i < count; i++)
                {
                    int source = dir > 0 ? left + i % width : right - i % width;
                    FillCell(r, source, r, (dir > 0 ? right : left) + dir * (i + 1), (long)dir * width * (i / width + 1));
                }
        }

        if (filled > 0)
            StatusText = formulas
                ? $"Filled {filled:N0} cell{(filled == 1 ? "" : "s")}; formulas adjust their references"
                : $"Filled {filled:N0} cell{(filled == 1 ? "" : "s")} {(mode == FillMode.Copy ? "with the same values" : "as a series")}";
        return filled;
    }

    /// <summary>
    /// Double-click on the fill handle: fills down as far as the data in the neighboring column goes.
    /// Returns the last row filled, or <paramref name="row"/> if nothing was filled.
    /// </summary>
    public int FillDown(int row, int column, FillMode mode) => FillDownBlock(row, column, row, column, mode);

    /// <summary>
    /// Double-click on the fill handle of a selection (for example one row of cells): fills every selected
    /// column down as far as the data next to the selection goes. Returns the last row filled.
    /// </summary>
    public int FillDownBlock(int top, int left, int bottom, int right, FillMode mode)
    {
        if (!IsEditable || !IsCell(top, left)) return bottom;
        right = Math.Min(right, Columns.Count - 1);
        bottom = Math.Min(bottom, Rows.Count - 1);
        if (right < left || bottom < top) return bottom;
        int end = FillSeries.FindFillDownEnd(Rows.Select(r => (IReadOnlyList<string>)r.Cells).ToList(), bottom, left, right);
        if (end == bottom)
        {
            StatusText = "Nothing to fill: double-click fills down to match the data in the column next to the selection. Drag the handle instead.";
            return bottom;
        }
        FillBlock(top, left, bottom, right, end, left, mode);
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

    public void TrimActiveColumn(int column) =>
        TransformActiveColumn(column, "Trim Whitespace", value => value.Trim(), "trimmed");

    public void ChangeActiveColumnCase(int column, CsvTextCase textCase)
    {
        var textInfo = CultureInfo.CurrentCulture.TextInfo;
        TransformActiveColumn(column, $"Change Case to {textCase}", value => textCase switch
        {
            CsvTextCase.Upper => textInfo.ToUpper(value),
            CsvTextCase.Lower => textInfo.ToLower(value),
            CsvTextCase.Title => textInfo.ToTitleCase(textInfo.ToLower(value)),
            _ => throw new ArgumentOutOfRangeException(nameof(textCase)),
        }, "changed");
    }

    private void TransformActiveColumn(int column, string description, Func<string, string> transform, string resultVerb)
    {
        if (!IsEditable || column < 0 || column >= Columns.Count) return;

        var changes = new List<(RowViewModel Row, string Value)>();
        foreach (var row in _allRows)
        {
            string value = row[column];
            if (FormulaEngine.LooksLikeFormula(value)) continue;
            string converted = transform(value);
            if (converted != value) changes.Add((row, converted));
        }

        if (changes.Count == 0)
        {
            StatusText = $"{description}: no text changed in {Columns[column]}";
            return;
        }

        RecordCells(description, () =>
        {
            foreach (var (row, value) in changes)
                row[column] = value;
        });
        RefreshView();
        StatusText = $"{description}: {resultVerb} {changes.Count:N0} cell(s) in {Columns[column]}";
    }

    public int MergeColumns(IReadOnlyCollection<int> columns, string separator)
    {
        if (!IsEditable) return 0;
        int[] selected = columns.Distinct().Order().ToArray();
        if (selected.Length < 2 || selected.Any(column => column < 0 || column >= Columns.Count))
        {
            StatusText = "Select at least two valid columns to merge.";
            return 0;
        }

        int removed = 0;
        RecordStructural("Merge Columns", () =>
        {
            var displayRows = _hasFormulas ? DisplayRows() : null;
            for (int row = 0; row < _document.RowCount; row++)
                foreach (int column in selected)
                    if (FormulaEngine.LooksLikeFormula(_document.Rows[row][column]))
                        _document.Rows[row][column] = displayRows![row][column];

            removed = CsvTableOperations.MergeColumns(_document, selected, separator);
            ViewState.Clear();
            FrozenColumnCount = 0;
            _hasFormulas = ScanForFormulas();
            Columns.Clear();
            foreach (string header in _document.Headers) Columns.Add(header);
            CurrentColumnIndex = Math.Min(selected[0], Columns.Count - 1);
            RefreshAfterColumnChange();
            RefreshView();
        });

        StatusText = removed == 0
            ? "Select at least two columns to merge."
            : $"Merged {selected.Length} columns into {Columns[Math.Min(selected[0], Columns.Count - 1)]}; sort and filters were cleared.";
        return removed;
    }

    public int RemoveDuplicateRows(IReadOnlyCollection<int> columns)
    {
        if (!IsEditable) return 0;
        int[] selected = columns.Distinct().ToArray();
        if (selected.Length == 0 || selected.Any(column => column < 0 || column >= Columns.Count))
        {
            StatusText = "Select at least one valid column for duplicate detection.";
            return 0;
        }

        int removed = 0;
        RecordStructural("Remove Duplicate Rows", () =>
        {
            removed = CsvTableOperations.RemoveDuplicateRows(_document, selected);
            if (removed > 0)
                RebuildFromDocument();
        });
        StatusText = removed == 0
            ? "No duplicate rows found."
            : $"Removed {removed:N0} duplicate row(s); kept the first occurrence.";
        return removed;
    }

    public bool TransposeTable()
    {
        if (!IsEditable) return false;
        int outputColumns = _document.Options.HasHeader ? _document.RowCount + 1 : _document.RowCount;
        int outputRows = _document.Options.HasHeader ? _document.ColumnCount - 1 : _document.ColumnCount;
        if (_document.ColumnCount == 0 || (!_document.Options.HasHeader && _document.RowCount == 0))
        {
            StatusText = "There is no table data to transpose.";
            return false;
        }
        if (outputColumns > CsvDocument.MaxColumns || outputRows > CsvDocument.MaxRows)
        {
            StatusText = "The transposed table would exceed the supported row or column limit.";
            return false;
        }

        bool transposed = false;
        bool convertedFormulas = _hasFormulas;
        RecordStructural("Transpose Table", () =>
        {
            var displayRows = _hasFormulas ? DisplayRows() : null;
            for (int row = 0; row < _document.RowCount; row++)
                for (int column = 0; column < _document.ColumnCount; column++)
                    if (FormulaEngine.LooksLikeFormula(_document.Rows[row][column]))
                        _document.Rows[row][column] = displayRows![row][column];

            transposed = CsvTableOperations.Transpose(_document);
            if (!transposed) return;
            ViewState.Clear();
            FrozenColumnCount = 0;
            _hasFormulas = false;
            CurrentColumnIndex = Math.Clamp(CurrentColumnIndex, 0, _document.ColumnCount - 1);
            RebuildFromDocument();
        });

        if (transposed)
            StatusText = convertedFormulas
                ? "Table transposed; formulas were converted to their displayed values and sort and filters were cleared."
                : "Table transposed; sort and filters were cleared.";
        return transposed;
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
            SelectedRowIndex = Math.Max(rows[^1], 0);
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
            SelectedRowIndex = Math.Max(viewIndex, 0);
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
        if (column < 0 || column >= ViewColumnCount || name == HeaderAt(column)) return;
        if (!CanGrowTo(-1, column)) return;
        RecordStructural("Rename Column", () =>
        {
            EnsureCell(-1, column);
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
        var rows = viewRows.Where(r => r >= 0 && r < Rows.Count).ToList();
        var records = rows.Select(r => (IReadOnlyList<string>)cols.Select(c => Rows[r].Display[c]).ToList()).ToList();
        var text = CsvWriter.Write(records, options);
        RememberCopy(text, rows, cols);
        return text;
    }

    // ----- Clipboard -----

    /// <summary>
    /// Pastes a tab/newline separated block (the format Excel and most spreadsheets put
    /// on the clipboard) starting at the given cell, growing the sheet if needed.
    /// </summary>
    public void PasteBlock(int startRow, int startColumn, string text, bool restoreCopiedFormulas = true)
    {
        if (string.IsNullOrEmpty(text) || startRow < 0 || startColumn < 0) return;

        var block = CsvParser.Parse(text.TrimEnd('\r', '\n'), new CsvOptions { Delimiter = '\t', HasHeader = false });
        if (block.Count == 0) return;

        // Pasting what we copied: paste the cells as typed (formulas, with references moved
        // to the new position) rather than the results that went on the clipboard.
        if (restoreCopiedFormulas && _copied is { } copied && copied.Text.TrimEnd('\r', '\n') == text.TrimEnd('\r', '\n'))
        {
            int targetSource = startRow < Rows.Count ? Rows[startRow].SourceIndex : _allRows.Count + (startRow - Rows.Count);
            int dRow = targetSource - copied.SourceRow, dCol = startColumn - copied.Column;
            block = copied.Raw.Select(r => r.Select(v => _formulas.IsFormula(v) ? FormulaReferences.Offset(v, dRow, dCol) : v).ToArray()).ToList();
        }

        // Keep within the sheet: whatever would land past the last row or column is dropped.
        int width = Math.Min(block.Max(r => r.Length), ViewColumnCount - startColumn);
        int height = Math.Min(block.Count, ViewRowCount - startRow);
        if (width <= 0 || height <= 0) return;

        ChangeCells("Paste", startRow + height - 1, startColumn + width - 1, () =>
        {
            for (int r = 0; r < height; r++)
            {
                var row = Rows[startRow + r];
                for (int c = 0; c < block[r].Length && c < width; c++)
                    row[startColumn + c] = block[r][c];
            }
            Touch();
        });
        StatusText = $"Pasted {height} × {width} cells";
    }

    // ----- The full sheet -----
    // The grid shows every row and column a spreadsheet has (A to XFD, 1,048,576 rows). Only the
    // rows and columns holding data exist in the document; the rest are drawn empty, and editing
    // one grows the document to reach it. Grid rows past the data map to the file rows after it.

    /// <summary>Rows the grid shows: the (filtered) data rows, then empty rows up to the sheet's last row.</summary>
    public int ViewRowCount => _largeFile is { } large
        ? Math.Max(1, large.RowCount)
        : Math.Max(1, Rows.Count + Math.Max(0, CsvDocument.MaxRows - _allRows.Count));

    /// <summary>Columns the grid shows (A to XFD).</summary>
    public int ViewColumnCount => CsvDocument.MaxColumns;

    /// <summary>The row number shown in a grid row's header (its file row, counting from 1).</summary>
    public int RowNumberAt(int viewRow) => _largeFile is not null
        ? viewRow + 1
        : viewRow < Rows.Count ? Rows[viewRow].SourceIndex + 1 : _allRows.Count + (viewRow - Rows.Count) + 1;

    /// <summary>A column's header text: the CSV header, or the column letter past the data.</summary>
    public string HeaderAt(int column) => column < Columns.Count ? Columns[column] : CsvDocument.ColumnName(column);

    /// <summary>What a cell shows (a formula's result); empty past the data.</summary>
    public string DisplayAt(int row, int column) => _largeFile is not null
        ? GetCell(row, column)
        : IsCell(row, column) ? Rows[row].Display[column] : string.Empty;

    private bool[]? _columnHasData;

    /// <summary>True when any cell in the column has text.</summary>
    public bool ColumnHasData(int column)
    {
        if (column < 0 || column >= Columns.Count) return false;
        if (_columnHasData is null || _columnHasData.Length != Columns.Count)
        {
            var has = new bool[Columns.Count];
            int remaining = has.Length;
            foreach (var row in _document.Rows)
            {
                for (int c = 0; c < has.Length && c < row.Count; c++)
                {
                    if (has[c] || row[c].Length == 0) continue;
                    has[c] = true;
                    remaining--;
                }
                if (remaining == 0) break;
            }
            _columnHasData = has;
        }
        return _columnHasData[column];
    }

    /// <summary>
    /// Whether a column header shows the sort/filter dropdown: when the column has data, or when it is
    /// filtered or sorted (so that can be cleared).
    /// </summary>
    public bool ShowsFilterButton(int column) =>
        ColumnHasData(column) || ViewState.IsFiltered(column) || ViewState.SortDirectionOf(column) is not null;

    /// <summary>
    /// The most cells the sheet grows to by editing past the data. A CSV file is a full rectangle, so
    /// one value at XFD1048576 would mean 17 billion cells (a file of many gigabytes); files that are
    /// already bigger still open and edit normally.
    /// </summary>
    public const long MaxGrowCells = 10_000_000;

    private bool CanGrowTo(int lastRow, int lastColumn)
    {
        long rows = Math.Max(_allRows.Count, _allRows.Count + (lastRow - Rows.Count) + 1);
        long columns = Math.Max(Columns.Count, lastColumn + 1);
        long current = (long)_allRows.Count * Columns.Count;
        if (rows * columns <= Math.Max(MaxGrowCells, current)) return true;
        StatusText = $"That cell is too far from the data: the file would need {rows:N0} rows × {columns:N0} columns. " +
                     $"MagicCSV grows a CSV file up to {MaxGrowCells:N0} cells.";
        return false;
    }

    /// <summary>Grows the document (rows at the end, columns at the right) so the grid cell exists.</summary>
    private void EnsureCell(int viewRow, int column)
    {
        column = Math.Min(column, CsvDocument.MaxColumns - 1);
        bool columnsChanged = false;
        while (_document.ColumnCount <= column)
        {
            _document.InsertColumn(_document.ColumnCount);
            columnsChanged = true;
        }
        if (columnsChanged)
        {
            Columns.Clear();
            foreach (var h in _document.Headers) Columns.Add(h);
        }

        int add = Math.Min(viewRow - Rows.Count + 1, CsvDocument.MaxRows - _allRows.Count);
        for (int i = 0; i < add; i++)
        {
            int source = _allRows.Count;
            _document.Rows.Add(Enumerable.Repeat(string.Empty, _document.ColumnCount).ToList());
            var row = new RowViewModel(_document.Rows[source], OnCellChanged, DisplayText) { SourceIndex = source };
            _allRows.Add(row);
            Rows.Add(row);
        }

        if (columnsChanged) RefreshAfterColumnChange();
        else if (add > 0) Touch();
    }

    /// <summary>
    /// Runs a change to the cells up to (<paramref name="lastRow"/>, <paramref name="lastColumn"/>) as one
    /// undo step. If that reaches past the data, the document grows first, and undo shrinks it again.
    /// </summary>
    private void ChangeCells(string description, int lastRow, int lastColumn, Action change)
    {
        if (lastRow < Rows.Count && lastColumn < Columns.Count)
        {
            RecordCells(description, change);
            return;
        }
        if (!CanGrowTo(lastRow, lastColumn)) return;
        RecordStructural(description, () =>
        {
            EnsureCell(lastRow, lastColumn);
            // The snapshot taken by RecordStructural restores these cells too, so they need no entries of their own.
            var outer = _batch;
            _batch = [];
            try { change(); }
            finally { _batch = outer; }
        });
    }

    public string GetCell(int row, int column)
    {
        if (_largeFile is { } large)
        {
            if (row < 0 || row >= large.RowCount || column < 0 || column >= Columns.Count) return string.Empty;
            if (large.TryGetCell(row, column, out var value)) return value;
            RequestLargeRow(large, row);
            return string.Empty;
        }
        return IsCell(row, column) ? Rows[row][column] : string.Empty;
    }

    /// <summary>Returns a raw document cell, or null while a large-file row is loading.</summary>
    public string? TryGetDocumentCell(int row, int column)
    {
        if (row < 0 || row >= TotalRowCount || column < 0 || column >= Columns.Count)
            return string.Empty;
        if (_largeFile is { } large)
        {
            if (large.TryGetCell(row, column, out string value))
                return value;
            RequestLargeRow(large, row);
            return null;
        }
        return _document.Rows[row][column];
    }

    /// <summary>Returns a cell in file order, with formulas shown as their calculated values.</summary>
    public string DocumentDisplayAt(int row, int column)
    {
        if (row < 0 || row >= TotalRowCount || column < 0 || column >= Columns.Count)
            return string.Empty;
        if (_largeFile is not null)
            return TryGetDocumentCell(row, column) ?? string.Empty;
        return _allRows[row].Display[column];
    }

    private void RequestLargeRow(CsvFileIndex file, int row)
    {
        if (_largeRowsFailed.Contains(row)) return;
        if (_largeRowsLoading.Count >= 128) return;
        if (!_largeRowsLoading.Add(row)) return;
        _ = LoadLargeRowAsync(file, row);
    }

    private async Task LoadLargeRowAsync(CsvFileIndex file, int row)
    {
        string? error = null;
        try
        {
            await file.LoadRowAsync(row);
        }
        catch (Exception ex)
        {
            error = ex.Message;
        }

        Dispatcher.UIThread.Post(() =>
        {
            _largeRowsLoading.Remove(row);
            if (!ReferenceEquals(_largeFile, file)) return;
            if (error is not null)
            {
                _largeRowsFailed.Add(row);
                StatusText = $"Could not read row {row + 1}: {error}";
            }
            OnPropertyChanged(nameof(CurrentCellText));
            SheetChanged?.Invoke(this, EventArgs.Empty);
        });
    }

    /// <summary>
    /// Text to put on the clipboard for one cell: what the cell shows (a formula's result), like
    /// Excel does for other apps. Pasting it back into MagicCSV restores the formula.
    /// </summary>
    public string CopyCell(int row, int column)
    {
        var text = DisplayAt(row, column);
        RememberCopy(text, [row], [column]);
        return text;
    }

    public bool HasCopiedFormulas => _copied is not null;

    private void RememberCopy(string text, IReadOnlyList<int> rows, IReadOnlyList<int> columns)
    {
        if (rows.Count == 0 || columns.Count == 0) { _copied = null; return; }
        var raw = rows.Select(r => columns.Select(c => GetCell(r, c)).ToArray()).ToArray();
        // Only worth remembering when there is a formula to restore.
        _copied = raw.Any(r => r.Any(FormulaEngine.LooksLikeFormula))
            ? new CopiedBlock(text, raw, RowNumberAt(rows[0]) - 1, columns[0])
            : null;
    }

    /// <summary>Sets a cell; a cell past the data grows the document to reach it.</summary>
    public void SetCell(int row, int column, string value)
    {
        if (!IsEditable) return;
        value ??= string.Empty;
        if (IsCell(row, column))
        {
            Rows[row][column] = value;
            return;
        }
        if (row < 0 || column < 0 || row >= ViewRowCount || column >= ViewColumnCount || value.Length == 0)
            return;
        ChangeCells("Edit", row, column, () => Rows[row][column] = value);
        if (IsCell(row, column) && FormulaEngine.LooksLikeFormula(value) && !_formulas.TryParse(value, out _, out var error))
            StatusText = $"Not a valid formula ({error}), so it is kept as text.";
    }

    private bool IsCell(int row, int column) => _largeFile is not null
        ? row >= 0 && row < _largeFile.RowCount && column >= 0 && column < Columns.Count
        : row >= 0 && row < Rows.Count && column >= 0 && column < Columns.Count;

    /// <summary>
    /// Inserts a blank row at a grid position. In the file it goes directly above the row it is
    /// inserted above, or directly below the row it is inserted below, so it lands in the expected
    /// place even when the view is filtered or sorted.
    /// </summary>
    private void InsertRow(int index, bool select = true, bool below = false)
    {
        if (index > Rows.Count) return; // past the data: there is nothing below to move down
        index = Math.Max(index, 0);
        int source = below && index > 0 ? Rows[index - 1].SourceIndex + 1
            : index < Rows.Count ? Rows[index].SourceIndex
            : _allRows.Count;

        _document.InsertRow(source);
        var row = new RowViewModel(_document.Rows[source], OnCellChanged, DisplayText);
        _allRows.Insert(source, row);
        Rows.Insert(index, row);
        Renumber(source);
        if (select) SelectedRowIndex = index;
        Touch();
    }

    private void InsertColumn(int index)
    {
        if (index > Columns.Count) return; // past the data: there is nothing to the right to move
        index = Math.Max(index, 0);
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

    private void LoadLargeFile(CsvFileIndex index, IStorageFile file)
    {
        _largeFile?.Dispose();
        _largeFile = index;
        _largeRowsLoading.Clear();
        _largeRowsFailed.Clear();
        _document = new CsvDocument { Options = index.Options };
        _document.Headers.AddRange(index.Headers);
        _currentFile = file;
        _formulas = new FormulaEngine(_document);
        _batch = null;
        _inCellEdit = false;
        _copied = null;
        _hasFormulas = false;

        Columns.Clear();
        foreach (var header in index.Headers) Columns.Add(header);
        _allRows.Clear();
        Rows = [];
        ViewState.Clear();
        FrozenColumnCount = 0;
        FileName = file.Name;
        IsLargeFile = true;
        _columnHasData = null;
        SelectedRowIndex = 0;
        CurrentColumnIndex = 0;

        DocumentLoaded?.Invoke(this, EventArgs.Empty);
        ColumnsReset?.Invoke(this, EventArgs.Empty);
        RefreshView();
        _undo.Clear();
        IsDirty = false;
        OnPropertyChanged(nameof(ColumnCount));
        OnPropertyChanged(nameof(TotalRowCount));
        OnPropertyChanged(nameof(DelimiterName));
    }

    private void LoadDocument(CsvDocument doc, IStorageFile? file)
    {
        _largeFile?.Dispose();
        _largeFile = null;
        _largeRowsLoading.Clear();
        _largeRowsFailed.Clear();
        IsLargeFile = false;
        _document = doc;
        _currentFile = file;
        _formulas = new FormulaEngine(doc);
        _batch = null;
        _inCellEdit = false;
        _copied = null;
        _hasFormulas = ScanForFormulas();

        Columns.Clear();
        foreach (var h in doc.Headers) Columns.Add(h);

        _allRows.Clear();
        foreach (var cells in doc.Rows)
            _allRows.Add(new RowViewModel(cells, OnCellChanged, DisplayText) { SourceIndex = _allRows.Count });

        ViewState.Clear();
        FrozenColumnCount = 0;
        FileName = file?.Name ?? "Untitled.csv";
        _columnHasData = null;
        DocumentLoaded?.Invoke(this, EventArgs.Empty);
        ColumnsReset?.Invoke(this, EventArgs.Empty);
        RefreshView();
        _undo.Clear();
        IsDirty = false;
        OnPropertyChanged(nameof(ColumnCount));
        OnPropertyChanged(nameof(TotalRowCount));
        OnPropertyChanged(nameof(DelimiterName));
    }

    public void Dispose()
    {
        _largeFile?.Dispose();
        _largeFile = null;
        _largeRowsLoading.Clear();
        _largeRowsFailed.Clear();
    }

    private static Stream CreateOutputStream(IStorageFolder folder, string name)
    {
        var completion = new TaskCompletionSource<Stream>(TaskCreationOptions.RunContinuationsAsynchronously);
        Dispatcher.UIThread.Post(async () =>
        {
            try
            {
                var file = await folder.CreateFileAsync(name)
                    ?? throw new IOException($"Could not create output file '{name}'.");
                var stream = await file.OpenWriteAsync();
                stream.SetLength(0);
                completion.SetResult(stream);
            }
            catch (Exception ex)
            {
                completion.SetException(ex);
            }
        });
        return completion.Task.GetAwaiter().GetResult();
    }

    private static bool SameFile(IStorageFile first, IStorageFile second)
    {
        string? firstPath = first.Path?.AbsoluteUri;
        string? secondPath = second.Path?.AbsoluteUri;
        return firstPath is not null && secondPath is not null &&
            string.Equals(firstPath, secondPath, StringComparison.OrdinalIgnoreCase);
    }

    private async Task WriteToAsync(IStorageFile file)
    {
        try
        {
            await using var stream = await file.OpenWriteAsync();
            stream.SetLength(0);
            bool asValues = !SaveFormulas && _hasFormulas && ScanForFormulas(parsedOnly: true);
            await _document.SaveAsync(stream, asValues ? _formulas : null, usedRangeOnly: true);
            _currentFile = file;
            FileName = file.Name;
            _undo.MarkSaved();
            StatusText = ViewState.IsActive
                ? $"Saved {file.Name} (all rows, original order; filters and sorting only affect the view)"
                : $"Saved {file.Name}";
            if (asValues)
                StatusText += ". Formulas were saved as their results; turn on File > Save Formulas in File to keep them.";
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
        _columnHasData = null;
        SheetChanged?.Invoke(this, EventArgs.Empty);
        FormulasChanged();
        OnPropertyChanged(nameof(RowCount));
        OnPropertyChanged(nameof(TotalRowCount));
        OnPropertyChanged(nameof(RowSummary));
    }

    // ----- Formulas -----

    /// <summary>What a cell shows: the result of its formula, or its text.</summary>
    private string DisplayText(int sourceRow, int column) => _formulas.GetDisplayText(sourceRow, column);

    /// <summary>
    /// Every row as displayed (formula results instead of formulas), for sorting and filtering.
    /// Without formulas this is just the document's rows.
    /// </summary>
    private IReadOnlyList<IReadOnlyList<string>> DisplayRows()
    {
        if (!_hasFormulas) return _document.Rows;
        return _document.Rows.Select((row, r) => (IReadOnlyList<string>)row
            .Select((cell, c) => FormulaEngine.LooksLikeFormula(cell) ? _formulas.GetDisplayText(r, c) : cell)
            .ToList()).ToList();
    }

    private bool ScanForFormulas(bool parsedOnly = false) =>
        _document.Rows.Any(row => row.Any(cell => parsedOnly ? _formulas.IsFormula(cell) : FormulaEngine.LooksLikeFormula(cell)));

    /// <summary>
    /// Called after any change. Cached results are dropped at once; visible cells are told to
    /// re-read their values once the current operation finishes, so a 10,000-cell paste refreshes once.
    /// </summary>
    private void FormulasChanged()
    {
        _formulas?.Invalidate();
        UpdateFormulaBar();
        if (!_hasFormulas || _displayRefreshPosted) return;
        _displayRefreshPosted = true;
        Dispatcher.UIThread.Post(() =>
        {
            _displayRefreshPosted = false;
            SheetChanged?.Invoke(this, EventArgs.Empty);
        }, DispatcherPriority.Background);
    }

    /// <summary>
    /// When on, saving writes formulas as typed (=LEFT(A1,3)); when off (the default), each formula
    /// cell is saved as its result, which is what other programs reading the CSV expect.
    /// </summary>
    public bool SaveFormulas
    {
        get => DisplaySettings.Current.SaveFormulas;
        set
        {
            if (value == SaveFormulas) return;
            DisplaySettings.Apply(DisplaySettings.Current with { SaveFormulas = value });
            OnPropertyChanged();
            StatusText = value
                ? "Formulas will be saved as formulas (e.g. =LEFT(A1,3))."
                : "Formulas will be saved as their results.";
        }
    }

    /// <summary>Replaces every formula with its current result (one undo step).</summary>
    [RelayCommand]
    private void ConvertFormulasToValues()
    {
        var changes = new List<(RowViewModel Row, int Column, string Value)>();
        foreach (var row in _allRows)
            for (int c = 0; c < row.Cells.Count; c++)
                if (_formulas.IsFormula(row.Cells[c]))
                    changes.Add((row, c, _formulas.GetDisplayText(row.SourceIndex, c)));

        if (changes.Count == 0)
        {
            StatusText = "There are no formulas to convert.";
            return;
        }
        RecordCells("Convert Formulas to Values", () =>
        {
            foreach (var (row, column, value) in changes) row[column] = value;
        });
        StatusText = $"Converted {changes.Count} formula{(changes.Count == 1 ? "" : "s")} to values";
    }

    // ----- Formula bar -----

    /// <summary>Address of the current cell, e.g. "B3" (column letter and file row number).</summary>
    [ObservableProperty]
    public partial string CurrentCellName { get; private set; } = string.Empty;

    /// <summary>The current cell as typed: the formula itself for a formula cell.</summary>
    [ObservableProperty]
    public partial string CurrentCellText { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial bool HasCurrentCell { get; private set; }

    partial void OnSelectedRowIndexChanged(int value) => UpdateFormulaBar();
    partial void OnCurrentColumnIndexChanged(int value) => UpdateFormulaBar();

    private void UpdateFormulaBar()
    {
        int row = SelectedRowIndex, column = CurrentColumnIndex;
        HasCurrentCell = row >= 0 && column >= 0 && row < ViewRowCount && column < ViewColumnCount;
        CurrentCellName = HasCurrentCell ? $"{CsvDocument.ColumnName(column)}{RowNumberAt(row)}" : string.Empty;
        CurrentCellText = GetCell(row, column);
    }

    /// <summary>Stores text typed in the formula bar into the current cell.</summary>
    public void CommitFormulaBar(string? text)
    {
        if (!HasCurrentCell) return;
        SetCell(SelectedRowIndex, CurrentColumnIndex, text ?? string.Empty);
        UpdateFormulaBar();
    }
}
