using System.ComponentModel;

namespace MagicCSV.Core;

/// <summary>One value in a column's filter list.</summary>
public sealed class FilterItem : INotifyPropertyChanged
{
    private static readonly PropertyChangedEventArgs IsCheckedChanged = new(nameof(IsChecked));

    private readonly FilterChecklist _owner;
    private bool _isChecked;

    internal FilterItem(FilterChecklist owner, string value, bool isChecked)
    {
        _owner = owner;
        Value = value;
        _isChecked = isChecked;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public string Value { get; }
    public string Display => Value.Length == 0 ? "(Blanks)" : Value;

    public bool IsChecked
    {
        get => _isChecked;
        set
        {
            if (SetChecked(value)) _owner.OnItemChanged();
        }
    }

    /// <summary>Changes the check mark without telling the list, which reports a batch of changes once.</summary>
    internal bool SetChecked(bool value)
    {
        if (_isChecked == value) return false;
        _isChecked = value;
        PropertyChanged?.Invoke(this, IsCheckedChanged);
        return true;
    }
}

/// <summary>
/// The searchable checklist of a column's distinct values. A column can have a value per row, so
/// every operation is a single pass over the list and raises <see cref="Changed"/> at most once.
/// </summary>
public sealed class FilterChecklist
{
    private readonly List<FilterItem> _items;

    public FilterChecklist(IReadOnlyList<string> values, IReadOnlySet<string>? allowed)
    {
        _items = new List<FilterItem>(values.Count);
        foreach (var value in values)
            _items.Add(new FilterItem(this, value, allowed is null || allowed.Contains(value)));
        Visible = _items;
        Count();
    }

    /// <summary>Raised after the check marks or the visible items change.</summary>
    public event Action? Changed;

    /// <summary>Every value, whether or not it matches the search.</summary>
    public IReadOnlyList<FilterItem> Items => _items;

    /// <summary>The values matching the search.</summary>
    public IReadOnlyList<FilterItem> Visible { get; private set; }

    /// <summary>How many of all the values are checked.</summary>
    public int CheckedCount { get; private set; }

    /// <summary>Whether the visible values are all checked, all unchecked, or (null) a mix.</summary>
    public bool? VisibleChecked { get; private set; }

    /// <summary>
    /// Shows the values containing <paramref name="text"/>. Like Excel, searching checks exactly the
    /// matches; an empty search shows everything and leaves the check marks alone.
    /// </summary>
    public void Search(string? text)
    {
        var term = text?.Trim() ?? string.Empty;
        if (term.Length == 0)
        {
            Visible = _items;
        }
        else
        {
            var matches = new List<FilterItem>();
            foreach (var item in _items)
            {
                bool match = item.Display.Contains(term, StringComparison.CurrentCultureIgnoreCase);
                if (match) matches.Add(item);
                item.SetChecked(match);
            }
            Visible = matches;
        }
        OnItemChanged();
    }

    /// <summary>Checks or unchecks every visible value.</summary>
    public void SetVisibleChecked(bool isChecked)
    {
        foreach (var item in Visible) item.SetChecked(isChecked);
        OnItemChanged();
    }

    /// <summary>The checked values, or null when everything is checked (no filter needed).</summary>
    public IReadOnlyCollection<string>? BuildFilter() =>
        CheckedCount == _items.Count ? null : _items.Where(i => i.IsChecked).Select(i => i.Value).ToList();

    internal void OnItemChanged()
    {
        Count();
        Changed?.Invoke();
    }

    private void Count()
    {
        CheckedCount = _items.Count(i => i.IsChecked);
        int visible = ReferenceEquals(Visible, _items) ? CheckedCount : Visible.Count(i => i.IsChecked);
        VisibleChecked = visible == 0 ? false : visible == Visible.Count ? true : null;
    }
}
