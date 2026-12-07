using CommunityToolkit.Mvvm.ComponentModel;

namespace MagicCSV.App.ViewModels;

/// <summary>
/// One grid row. Cells are exposed through an indexer so columns can be created
/// dynamically with bindings like "[0]", "[1]", ... The underlying list is shared
/// with the <see cref="Core.CsvDocument"/>, so edits flow straight into the model.
/// The indexer is the cell's text as typed (a formula stays "=LEFT(A1,3)"); <see cref="Display"/>
/// is what the cell shows (the formula's result).
/// </summary>
public sealed partial class RowViewModel : ObservableObject
{
    private readonly Action<RowViewModel, int, string, string> _onCellChanged;

    public RowViewModel(List<string> cells, Action<RowViewModel, int, string, string> onCellChanged, Func<int, int, string>? display = null)
    {
        Cells = cells;
        _onCellChanged = onCellChanged;
        Display = new CellDisplay(this, display);
    }

    public List<string> Cells { get; }

    /// <summary>What each cell shows, bound as "Display[0]", "Display[1]", ...</summary>
    public CellDisplay Display { get; }

    /// <summary>
    /// Zero-based position of this row in the document (file order). Differs from the grid
    /// position when the view is filtered or sorted.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RowNumber))]
    public partial int SourceIndex { get; set; }

    /// <summary>One-based row number shown in the row header, like a spreadsheet.</summary>
    public int RowNumber => SourceIndex + 1;

    public string this[int column]
    {
        get => column < Cells.Count ? Cells[column] : string.Empty;
        set
        {
            value ??= string.Empty;
            if (column >= Cells.Count || Cells[column] == value)
                return;
            var old = Cells[column];
            Cells[column] = value;
            OnPropertyChanged("Item[]");
            Display.Refresh();
            _onCellChanged(this, column, old, value);
        }
    }

    /// <summary>Sets a cell without reporting a change (used when undoing or redoing).</summary>
    public void SetSilently(int column, string value)
    {
        if (column >= Cells.Count || Cells[column] == value)
            return;
        Cells[column] = value;
        OnPropertyChanged("Item[]");
        Display.Refresh();
    }

    /// <summary>Raise after the column layout changes so bindings re-read their cell.</summary>
    public void Refresh()
    {
        OnPropertyChanged("Item[]");
        Display.Refresh();
    }
}

/// <summary>
/// The displayed values of a row's cells: a formula's result, or the cell's own text.
/// Read-only; editing goes through the row's indexer.
/// </summary>
public sealed class CellDisplay(RowViewModel row, Func<int, int, string>? display) : ObservableObject
{
    public string this[int column] =>
        display is null || column >= row.Cells.Count ? row[column] : display(row.SourceIndex, column);

    /// <summary>Makes bindings re-read the displayed values (after any change a formula might depend on).</summary>
    public void Refresh() => OnPropertyChanged("Item[]");
}
