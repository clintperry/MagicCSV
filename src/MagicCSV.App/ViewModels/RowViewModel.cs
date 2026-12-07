using CommunityToolkit.Mvvm.ComponentModel;

namespace MagicCSV.App.ViewModels;

/// <summary>
/// One grid row. Cells are exposed through an indexer so columns can be created
/// dynamically with bindings like "[0]", "[1]", ... The underlying list is shared
/// with the <see cref="Core.CsvDocument"/>, so edits flow straight into the model.
/// </summary>
public sealed class RowViewModel(List<string> cells, Action onChanged) : ObservableObject
{
    public List<string> Cells { get; } = cells;

    public string this[int column]
    {
        get => column < Cells.Count ? Cells[column] : string.Empty;
        set
        {
            if (column >= Cells.Count || Cells[column] == value)
                return;
            Cells[column] = value ?? string.Empty;
            OnPropertyChanged("Item[]");
            onChanged();
        }
    }

    /// <summary>Raise after the column layout changes so bindings re-read their cell.</summary>
    public void Refresh() => OnPropertyChanged("Item[]");
}
