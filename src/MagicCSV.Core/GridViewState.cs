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
    private readonly Dictionary<int, HashSet<string>> _filters = [];

    /// <summary>Allowed values per filtered column.</summary>
    public IReadOnlyDictionary<int, HashSet<string>> Filters => _filters;

    public SortSpec? Sort { get; set; }

    public bool HasFilters => _filters.Count > 0;

    /// <summary>Copy of the filters and sort, e.g. to restore alongside an undo snapshot.</summary>
    public GridViewState Clone()
    {
        var copy = new GridViewState { Sort = Sort };
        foreach (var (column, allowed) in _filters)
            copy._filters[column] = new HashSet<string>(allowed, StringComparer.Ordinal);
        return copy;
    }

    /// <summary>Replaces this state's filters and sort with another's.</summary>
    public void CopyFrom(GridViewState other)
    {
        _filters.Clear();
        foreach (var (column, allowed) in other._filters)
            _filters[column] = new HashSet<string>(allowed, StringComparer.Ordinal);
        Sort = other.Sort;
    }
    public bool IsActive => HasFilters || Sort is not null;

    public bool IsFiltered(int column) => _filters.ContainsKey(column);

    public SortDirection? SortDirectionOf(int column) => Sort?.Column == column ? Sort.Direction : null;

    /// <summary>Shows only rows whose value in <paramref name="column"/> is one of <paramref name="allowed"/>. Null clears.</summary>
    public void SetFilter(int column, IEnumerable<string>? allowed)
    {
        if (allowed is null)
            _filters.Remove(column);
        else
            _filters[column] = new HashSet<string>(allowed, StringComparer.Ordinal);
    }

    public void ClearFilters() => _filters.Clear();

    public void Clear()
    {
        _filters.Clear();
        Sort = null;
    }

    /// <summary>True if the row passes every filter (optionally ignoring one column's filter).</summary>
    public bool Passes(IReadOnlyList<string> row, int? exceptColumn = null)
    {
        foreach (var (column, allowed) in _filters)
        {
            if (column == exceptColumn)
                continue;
            if (!allowed.Contains(CellText(row, column)))
                return false;
        }
        return true;
    }

    /// <summary>Indices of the rows to show, in display order.</summary>
    public int[] Apply(IReadOnlyList<IReadOnlyList<string>> rows)
    {
        var indices = new List<int>(rows.Count);
        for (int i = 0; i < rows.Count; i++)
            if (Passes(rows[i]))
                indices.Add(i);

        if (Sort is not null)
            return SortIndices(rows, indices, Sort);
        return [.. indices];
    }

    /// <summary>
    /// Row order for the whole table under the current sort, ignoring filters. Used to make a sort permanent.
    /// </summary>
    public int[] SortedOrder(IReadOnlyList<IReadOnlyList<string>> rows) =>
        Sort is null
            ? [.. Enumerable.Range(0, rows.Count)]
            : SortIndices(rows, [.. Enumerable.Range(0, rows.Count)], Sort);

    /// <summary>
    /// The distinct values offered in a column's filter list: values from rows that pass the
    /// <em>other</em> columns' filters, sorted with blanks last.
    /// </summary>
    public IReadOnlyList<string> DistinctValues(IReadOnlyList<IReadOnlyList<string>> rows, int column)
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        foreach (var row in rows)
            if (Passes(row, exceptColumn: column))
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
        if (Sort?.Column == index)
            Sort = null;
        Remap(c => c > index ? c - 1 : c);
    }

    private void Remap(Func<int, int> map)
    {
        var old = _filters.ToList();
        _filters.Clear();
        foreach (var (column, allowed) in old)
            _filters[map(column)] = allowed;
        if (Sort is not null)
            Sort = Sort with { Column = map(Sort.Column) };
    }

    private static int[] SortIndices(IReadOnlyList<IReadOnlyList<string>> rows, List<int> indices, SortSpec sort)
    {
        // Blanks always go last (like Excel); OrderBy is stable so ties keep file order.
        var comparer = CellValueComparer.Instance;
        var filled = indices.Where(i => !string.IsNullOrWhiteSpace(CellText(rows[i], sort.Column)));
        var blanks = indices.Where(i => string.IsNullOrWhiteSpace(CellText(rows[i], sort.Column)));

        var ordered = sort.Direction == SortDirection.Ascending
            ? filled.OrderBy(i => CellText(rows[i], sort.Column), comparer)
            : filled.OrderByDescending(i => CellText(rows[i], sort.Column), comparer);
        return [.. ordered, .. blanks];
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

    private static bool TryNumber(string s, out double value) =>
        double.TryParse(s.Trim(), NumberStyles.Float | NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out value);
}
