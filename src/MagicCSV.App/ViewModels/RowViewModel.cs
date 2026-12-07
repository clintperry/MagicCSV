using CommunityToolkit.Mvvm.ComponentModel;

namespace MagicCSV.App.ViewModels;

/// <summary>
/// One grid row. Cells are exposed through an indexer so columns can be created
/// dynamically with bindings like "[0]", "[1]", ... The underlying list is shared
/// with the <see cref="Core.CsvDocument"/>, so edits flow straight into the model.
/// </summary>
public sealed partial class RowViewModel(List<string> cells, Action<RowViewModel, int, string, string> onCellChanged) : ObservableObject
{
    public List<string> Cells { get; } = cells;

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
            onCellChanged(this, column, old, value);
        }
    }

    /// <summary>Sets a cell without reporting a change (used when undoing or redoing).</summary>
    public void SetSilently(int column, string value)
    {
        if (column >= Cells.Count || Cells[column] == value)
            return;
        Cells[column] = value;
        OnPropertyChanged("Item[]");
    }

    /// <summary>Raise after the column layout changes so bindings re-read their cell.</summary>
    public void Refresh() => OnPropertyChanged("Item[]");
}
