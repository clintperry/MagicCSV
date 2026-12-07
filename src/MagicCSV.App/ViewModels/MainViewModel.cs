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

    /// <summary>Design-time constructor.</summary>
    public MainViewModel() : this(null) { }

    public MainViewModel(IFileDialogService? files)
    {
        _files = files;
        LoadDocument(_document, null);
    }

    public ObservableCollection<RowViewModel> Rows { get; } = [];

    /// <summary>Header text for each column, in order.</summary>
    public ObservableCollection<string> Columns { get; } = [];

    /// <summary>Raised when columns are added, removed or replaced so the view can rebuild grid columns.</summary>
    public event EventHandler? ColumnsReset;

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
    public int ColumnCount => Columns.Count;

    [RelayCommand]
    private void New() => LoadDocument(CsvDocument.CreateEmpty(), null);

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
    private void InsertRowAbove() => InsertRow(Math.Max(SelectedRowIndex, 0));

    [RelayCommand]
    private void InsertRowBelow() => InsertRow(SelectedRowIndex < 0 ? Rows.Count : SelectedRowIndex + 1);

    [RelayCommand]
    private void DeleteRow()
    {
        int index = SelectedRowIndex;
        if (index < 0 || index >= Rows.Count) return;
        _document.RemoveRow(index);
        Rows.RemoveAt(index);
        SelectedRowIndex = Math.Min(index, Rows.Count - 1);
        Touch();
    }

    [RelayCommand]
    private void InsertColumnLeft() => InsertColumn(Math.Max(CurrentColumnIndex, 0));

    [RelayCommand]
    private void InsertColumnRight() => InsertColumn(CurrentColumnIndex < 0 ? Columns.Count : CurrentColumnIndex + 1);

    [RelayCommand]
    private void DeleteColumn()
    {
        int index = CurrentColumnIndex;
        if (index < 0 || index >= Columns.Count || Columns.Count == 1) return;
        _document.RemoveColumn(index);
        Columns.RemoveAt(index);
        RefreshAfterColumnChange();
    }

    /// <summary>
    /// Pastes a tab/newline separated block (the format Excel and most spreadsheets put
    /// on the clipboard) starting at the given cell, growing the sheet if needed.
    /// </summary>
    public void PasteBlock(int startRow, int startColumn, string text)
    {
        if (string.IsNullOrEmpty(text) || startRow < 0 || startColumn < 0) return;

        var block = CsvParser.Parse(text.TrimEnd('\r', '\n'), new CsvOptions { Delimiter = '\t', HasHeader = false });
        if (block.Count == 0) return;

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
                row.Cells[startColumn + c] = block[r][c];
            row.Refresh();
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

    private void InsertRow(int index, bool select = true)
    {
        index = Math.Clamp(index, 0, Rows.Count);
        _document.InsertRow(index);
        Rows.Insert(index, new RowViewModel(_document.Rows[index], Touch));
        if (select) SelectedRowIndex = index;
        Touch();
    }

    private void InsertColumn(int index)
    {
        index = Math.Clamp(index, 0, Columns.Count);
        _document.InsertColumn(index, $"Column {_document.ColumnCount + 1}");
        Columns.Insert(index, _document.Headers[index]);
        RefreshAfterColumnChange();
    }

    private void RefreshAfterColumnChange()
    {
        foreach (var row in Rows) row.Refresh();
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

        Rows.Clear();
        foreach (var cells in doc.Rows) Rows.Add(new RowViewModel(cells, Touch));

        FileName = file?.Name ?? "Untitled.csv";
        IsDirty = false;
        ColumnsReset?.Invoke(this, EventArgs.Empty);
        OnPropertyChanged(nameof(RowCount));
        OnPropertyChanged(nameof(ColumnCount));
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
            IsDirty = false;
            StatusText = $"Saved {file.Name}";
        }
        catch (Exception ex)
        {
            StatusText = $"Could not save {file.Name}: {ex.Message}";
        }
    }

    private void Touch()
    {
        IsDirty = true;
        OnPropertyChanged(nameof(RowCount));
    }
}
