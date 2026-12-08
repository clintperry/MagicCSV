using System.Globalization;

namespace MagicCSV.Core;

public enum SortDirection
{
    Ascending,
    Descending,
}

public sealed record SortSpec(int Column, SortDirection Direction);

/// <summary>
/// Excel style per-column filters and a sort order. This only decides which rows are shown
/// and in what order; it never changes the document, so saving writes rows in their original order.
/// </summary>
public sealed class GridViewState
{
    private readonly Dictionary<int, ColumnFilter> _filters = [];
    private readonly List<SortSpec> _sorts = [];

    /// <summary>The filter on each filtered column.</summary>
    public IReadOnlyDictionary<int, ColumnFilter> Filters => _filters;

    /// <summary>Sort levels in priority order.</summary>
    public IReadOnlyList<SortSpec> Sorts => _sorts;

    /// <summary>The primary sort, retained for the column-header menu and compatibility.</summary>
    public SortSpec? Sort
    {
        get => _sorts.Count == 0 ? null : _sorts[0];
        set
        {
            _sorts.Clear();
            if (value is not null) _sorts.Add(value);
        }
    }

    public bool HasFilters => _filters.Count > 0;
    public bool HasSort => _sorts.Count > 0;

    /// <summary>Copy of the filters and sort, e.g. to restore alongside an undo snapshot.</summary>
    public GridViewState Clone()
    {
        var copy = new GridViewState();
        copy.SetSorts(_sorts);
        foreach (var (column, filter) in _filters)
            copy._filters[column] = filter; // filters are immutable records
        return copy;
    }

    /// <summary>Replaces this state's filters and sort with another's.</summary>
    public void CopyFrom(GridViewState other)
    {
        _filters.Clear();
        foreach (var (column, filter) in other._filters)
            _filters[column] = filter;
        SetSorts(other._sorts);
    }
    public bool IsActive => HasFilters || HasSort;

    public bool IsFiltered(int column) => _filters.ContainsKey(column);

    public SortDirection? SortDirectionOf(int column) =>
        _sorts.FirstOrDefault(sort => sort.Column == column)?.Direction;

    /// <summary>Replaces all sort levels, keeping the first occurrence of each column.</summary>
    public void SetSorts(IEnumerable<SortSpec> sorts)
    {
        _sorts.Clear();
        var seen = new HashSet<int>();
        foreach (var sort in sorts)
            if (seen.Add(sort.Column))
                _sorts.Add(sort);
    }

    /// <summary>Shows only rows whose value in <paramref name="column"/> is one of <paramref name="allowed"/>. Null clears.</summary>
    public void SetFilter(int column, IEnumerable<string>? allowed) =>
        SetFilter(column, allowed is null ? null : new ValueListFilter(allowed));

    /// <summary>Sets any kind of filter on a column (value list, condition, top 10, average). Null clears.</summary>
    public void SetFilter(int column, ColumnFilter? filter)
    {
        if (filter is null)
            _filters.Remove(column);
        else
            _filters[column] = filter;
    }

    /// <summary>The cell tests for every filtered column, prepared against the current data.</summary>
    public IReadOnlyDictionary<int, Func<string, bool>> PrepareFilters(IReadOnlyList<IReadOnlyList<string>> rows)
    {
        var prepared = new Dictionary<int, Func<string, bool>>();
        foreach (var (column, filter) in _filters)
        {
            var values = new string[rows.Count];
            for (int i = 0; i < rows.Count; i++) values[i] = CellText(rows[i], column);
            prepared[column] = filter.Prepare(values);
        }
        return prepared;
    }

    public void ClearFilters() => _filters.Clear();

    public void Clear()
    {
        _filters.Clear();
        _sorts.Clear();
    }

    /// <summary>True if the row passes every prepared filter (optionally ignoring one column's filter).</summary>
    public static bool Passes(IReadOnlyList<string> row, IReadOnlyDictionary<int, Func<string, bool>> prepared, int? exceptColumn = null)
    {
        foreach (var (column, test) in prepared)
        {
            if (column == exceptColumn)
                continue;
            if (!test(CellText(row, column)))
                return false;
        }
        return true;
    }

    /// <summary>Indices of the rows to show, in display order.</summary>
    public int[] Apply(IReadOnlyList<IReadOnlyList<string>> rows)
    {
        var prepared = PrepareFilters(rows);
        var indices = new List<int>(rows.Count);
        for (int i = 0; i < rows.Count; i++)
            if (Passes(rows[i], prepared))
                indices.Add(i);

        if (HasSort)
            return SortIndices(rows, indices, _sorts);
        return [.. indices];
    }

    /// <summary>
    /// Row order for the whole table under the current sort, ignoring filters. Used to make a sort permanent.
    /// </summary>
    public int[] SortedOrder(IReadOnlyList<IReadOnlyList<string>> rows) =>
        !HasSort
            ? [.. Enumerable.Range(0, rows.Count)]
            : SortIndices(rows, [.. Enumerable.Range(0, rows.Count)], _sorts);

    /// <summary>
    /// The distinct values offered in a column's filter list: values from rows that pass the
    /// <em>other</em> columns' filters, sorted with blanks last.
    /// </summary>
    public IReadOnlyList<string> DistinctValues(IReadOnlyList<IReadOnlyList<string>> rows, int column)
    {
        var prepared = PrepareFilters(rows);
        var set = new HashSet<string>(StringComparer.Ordinal);
        foreach (var row in rows)
            if (Passes(row, prepared, exceptColumn: column))
                set.Add(CellText(row, column));

        var list = set.ToList();
        list.Sort(CellValueComparer.Instance);
        return list;
    }

    /// <summary>Keeps filters and sort attached to the right columns after a column is inserted.</summary>
    public void ColumnInserted(int index)
    {
        Remap(c => c >= index ? c + 1 : c);
    }

    /// <summary>Drops the removed column's filter/sort and shifts the rest left.</summary>
    public void ColumnRemoved(int index)
    {
        _filters.Remove(index);
        _sorts.RemoveAll(sort => sort.Column == index);
        Remap(c => c > index ? c - 1 : c);
    }

    private void Remap(Func<int, int> map)
    {
        var old = _filters.ToList();
        _filters.Clear();
        foreach (var (column, filter) in old)
            _filters[map(column)] = filter;
        for (int i = 0; i < _sorts.Count; i++)
            _sorts[i] = _sorts[i] with { Column = map(_sorts[i].Column) };
    }

    private readonly record struct SortValue(string Text, bool IsBlank, bool IsNumber, double Number);

    private static int[] SortIndices(IReadOnlyList<IReadOnlyList<string>> rows, List<int> indices, IReadOnlyList<SortSpec> sorts)
    {
        var keys = new SortValue[rows.Count][];
        foreach (int rowIndex in indices)
        {
            var rowKeys = new SortValue[sorts.Count];
            for (int level = 0; level < sorts.Count; level++)
            {
                string text = CellText(rows[rowIndex], sorts[level].Column);
                bool isNumber = CellValueComparer.TryNumber(text, out double number);
                rowKeys[level] = new SortValue(text, string.IsNullOrWhiteSpace(text), isNumber, number);
            }
            keys[rowIndex] = rowKeys;
        }

        var ordered = indices.ToArray();
        Array.Sort(ordered, (left, right) =>
        {
            for (int level = 0; level < sorts.Count; level++)
            {
                var x = keys[left][level];
                var y = keys[right][level];
                int comparison;
                if (x.IsBlank || y.IsBlank)
                    comparison = x.IsBlank.CompareTo(y.IsBlank);
                else
                {
                    comparison = CompareNonBlank(x, y);
                    if (sorts[level].Direction == SortDirection.Descending)
                        comparison = -comparison;
                }

                if (comparison != 0) return comparison;
            }
            return left.CompareTo(right);
        });
        return ordered;
    }

    private static int CompareNonBlank(SortValue x, SortValue y)
    {
        if (x.IsNumber && y.IsNumber)
        {
            int byValue = x.Number.CompareTo(y.Number);
            return byValue != 0 ? byValue : string.CompareOrdinal(x.Text, y.Text);
        }
        if (x.IsNumber != y.IsNumber) return x.IsNumber ? -1 : 1;
        int text = string.Compare(x.Text, y.Text, CultureInfo.CurrentCulture, CompareOptions.IgnoreCase);
        return text != 0 ? text : string.CompareOrdinal(x.Text, y.Text);
    }

    private static string CellText(IReadOnlyList<string> row, int column) =>
        column < row.Count ? row[column] ?? string.Empty : string.Empty;
}

/// <summary>
/// Orders cell text the way a spreadsheet does: numbers (numerically) before text,
/// text case-insensitively, blanks last.
/// </summary>
public sealed class CellValueComparer : IComparer<string>
{
    public static CellValueComparer Instance { get; } = new();

    public int Compare(string? x, string? y)
    {
        bool xBlank = string.IsNullOrWhiteSpace(x), yBlank = string.IsNullOrWhiteSpace(y);
        if (xBlank || yBlank)
            return xBlank.CompareTo(yBlank);

        bool xNum = TryNumber(x!, out var xv), yNum = TryNumber(y!, out var yv);
        if (xNum && yNum)
        {
            int byValue = xv.CompareTo(yv);
            return byValue != 0 ? byValue : string.CompareOrdinal(x, y);
        }
        if (xNum != yNum)
            return xNum ? -1 : 1;

        int text = string.Compare(x, y, CultureInfo.CurrentCulture, CompareOptions.IgnoreCase);
        return text != 0 ? text : string.CompareOrdinal(x, y);
    }

    /// <summary>True if the text reads as a number (the same rule sorting uses).</summary>
    public static bool IsNumber(string? s) => s is not null && TryNumber(s, out _);

    internal static bool TryNumber(string s, out double value) =>
        double.TryParse(s.Trim(), NumberStyles.Float | NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out value);
}
