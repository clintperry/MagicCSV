using Avalonia.Controls;
using Avalonia.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using Avalonia.Controls.Primitives;
using MagicCSV.Core;

namespace MagicCSV.App.Views;

/// <summary>The items in the Text Filters / Number Filters submenu.</summary>
public enum FilterMenuChoice
{
    Equals, DoesNotEqual, BeginsWith, EndsWith, Contains, DoesNotContain,
    GreaterThan, GreaterThanOrEqual, LessThan, LessThanOrEqual, Between,
    Top10, AboveAverage, BelowAverage, Custom,
}

/// <summary>One value in a column's filter list.</summary>
public sealed partial class FilterItem(string value, bool isChecked) : ObservableObject
{
    public string Value { get; } = value;
    public string Display => Value.Length == 0 ? "(Blanks)" : Value;

    [ObservableProperty]
    public partial bool IsChecked { get; set; } = isChecked;
}

/// <summary>
/// Excel style dropdown shown from a column header: sort buttons, a searchable checklist of
/// the column's distinct values, and OK / Cancel.
/// </summary>
public partial class ColumnFilterPanel : UserControl
{
    private readonly List<FilterItem> _items = [];
    private List<FilterItem> _visible = [];
    private bool _updatingSelectAll;

    /// <summary>Design-time constructor.</summary>
    public ColumnFilterPanel() : this("Column", [], null, null) { }

    public ColumnFilterPanel(string columnName, IReadOnlyList<string> values, IReadOnlySet<string>? allowed, SortDirection? sort,
        ColumnFilter? currentFilter = null, bool isNumeric = false)
    {
        InitializeComponent();
        BuildConditionMenu(isNumeric, currentFilter);

        foreach (var v in values)
        {
            var item = new FilterItem(v, allowed is null || allowed.Contains(v));
            item.PropertyChanged += (_, _) => UpdateSelectAll();
            _items.Add(item);
        }

        ClearFilterButton.Content = $"Clear filter from \"{columnName}\"";
        ClearFilterButton.IsEnabled = allowed is not null;
        ClearSortButton.IsEnabled = sort is not null;
        SortAscendingButton.FontWeight = sort == SortDirection.Ascending ? Avalonia.Media.FontWeight.SemiBold : Avalonia.Media.FontWeight.Normal;
        SortDescendingButton.FontWeight = sort == SortDirection.Descending ? Avalonia.Media.FontWeight.SemiBold : Avalonia.Media.FontWeight.Normal;

        SortAscendingButton.Click += (_, _) => Finish(() => SortRequested?.Invoke(SortDirection.Ascending));
        SortDescendingButton.Click += (_, _) => Finish(() => SortRequested?.Invoke(SortDirection.Descending));
        ClearSortButton.Click += (_, _) => Finish(() => SortRequested?.Invoke(null));
        ClearFilterButton.Click += (_, _) => Finish(() => FilterRequested?.Invoke(null));
        OkButton.Click += (_, _) => Finish(() => FilterRequested?.Invoke(BuildFilter()));
        CancelButton.Click += (_, _) => Finish(null);

        SearchBox.TextChanged += (_, _) => ApplySearch();
        SearchBox.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) { Finish(() => FilterRequested?.Invoke(BuildFilter())); e.Handled = true; }
        };
        SelectAllBox.IsCheckedChanged += (_, _) => OnSelectAllChanged();

        ApplySearch();
    }

    /// <summary>Raised with the new sort direction, or null to clear the sort.</summary>
    public event Action<SortDirection?>? SortRequested;

    /// <summary>Raised with the values to show, or null to clear the filter.</summary>
    public event Action<IReadOnlyCollection<string>?>? FilterRequested;

    /// <summary>Raised when an item in the Text Filters / Number Filters submenu is picked.</summary>
    public event Action<FilterMenuChoice>? ConditionFilterRequested;

    /// <summary>Raised when the panel is done (any button) so the host can close it.</summary>
    public event EventHandler? Closed;

    public void FocusSearch() => SearchBox.Focus();

    /// <summary>Excel's submenu: Text Filters for text columns, Number Filters for numeric ones.</summary>
    private void BuildConditionMenu(bool isNumeric, ColumnFilter? current)
    {
        ConditionFiltersText.Text = isNumeric ? "Number Filters" : "Text Filters";
        ConditionCheck.IsVisible = current is ConditionFilter or TopFilter or AverageFilter;

        (string Header, FilterMenuChoice Choice)?[] entries = isNumeric
            ?
            [
                ("Equals…", FilterMenuChoice.Equals), ("Does Not Equal…", FilterMenuChoice.DoesNotEqual), null,
                ("Greater Than…", FilterMenuChoice.GreaterThan), ("Greater Than Or Equal To…", FilterMenuChoice.GreaterThanOrEqual),
                ("Less Than…", FilterMenuChoice.LessThan), ("Less Than Or Equal To…", FilterMenuChoice.LessThanOrEqual),
                ("Between…", FilterMenuChoice.Between), null,
                ("Top 10…", FilterMenuChoice.Top10), ("Above Average", FilterMenuChoice.AboveAverage), ("Below Average", FilterMenuChoice.BelowAverage), null,
                ("Custom Filter…", FilterMenuChoice.Custom),
            ]
            :
            [
                ("Equals…", FilterMenuChoice.Equals), ("Does Not Equal…", FilterMenuChoice.DoesNotEqual), null,
                ("Begins With…", FilterMenuChoice.BeginsWith), ("Ends With…", FilterMenuChoice.EndsWith), null,
                ("Contains…", FilterMenuChoice.Contains), ("Does Not Contain…", FilterMenuChoice.DoesNotContain), null,
                ("Custom Filter…", FilterMenuChoice.Custom),
            ];

        var menu = new MenuFlyout { Placement = PlacementMode.RightEdgeAlignedTop };
        foreach (var entry in entries)
        {
            if (entry is not { } e)
            {
                menu.Items.Add(new Separator());
                continue;
            }
            var item = new MenuItem { Header = e.Header };
            item.Click += (_, _) => Finish(() => ConditionFilterRequested?.Invoke(e.Choice));
            menu.Items.Add(item);
        }
        ConditionFiltersButton.Flyout = menu;
    }

    private void Finish(Action? action)
    {
        Closed?.Invoke(this, EventArgs.Empty);
        action?.Invoke();
    }

    private void ApplySearch()
    {
        var term = SearchBox.Text?.Trim() ?? string.Empty;
        _visible = term.Length == 0
            ? _items
            : _items.Where(i => i.Display.Contains(term, StringComparison.CurrentCultureIgnoreCase)).ToList();

        // Like Excel: searching selects exactly the matches; OK then filters to them.
        if (term.Length > 0)
            foreach (var item in _items) item.IsChecked = _visible.Contains(item);

        ValuesList.ItemsSource = _visible;
        UpdateSelectAll();
    }

    private void OnSelectAllChanged()
    {
        if (_updatingSelectAll || SelectAllBox.IsChecked is null) return;
        bool check = SelectAllBox.IsChecked == true;
        _updatingSelectAll = true;
        foreach (var item in _visible) item.IsChecked = check;
        _updatingSelectAll = false;
        UpdateSelectAll();
    }

    private void UpdateSelectAll()
    {
        if (_updatingSelectAll) return;
        _updatingSelectAll = true;
        int checkedCount = _visible.Count(i => i.IsChecked);
        SelectAllBox.IsChecked = checkedCount == 0 ? false : checkedCount == _visible.Count ? true : null;
        _updatingSelectAll = false;

        OkButton.IsEnabled = _items.Any(i => i.IsChecked);
        CountText.Text = $"{_items.Count(i => i.IsChecked)} of {_items.Count} values selected";
    }

    /// <summary>Null when everything is checked (no filter needed).</summary>
    private IReadOnlyCollection<string>? BuildFilter()
    {
        var selected = _items.Where(i => i.IsChecked).Select(i => i.Value).ToList();
        return selected.Count == _items.Count ? null : selected;
    }
}
