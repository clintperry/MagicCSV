namespace MagicCSV.Core;

/// <summary>Compares two CSV tables by their row and column positions without materializing either table.</summary>
public sealed class CsvPositionDiff
{
    private readonly int _leftRows;
    private readonly int _rightRows;
    private readonly int _leftColumns;
    private readonly int _rightColumns;
    private readonly IReadOnlyList<string> _leftHeaders;
    private readonly IReadOnlyList<string> _rightHeaders;
    private readonly Func<int, int, string?> _leftCell;
    private readonly Func<int, int, string?> _rightCell;

    public int RowCount => Math.Max(_leftRows, _rightRows);
    public int ColumnCount => Math.Max(_leftColumns, _rightColumns);

    public CsvPositionDiff(
        int leftRows,
        int leftColumns,
        IReadOnlyList<string> leftHeaders,
        Func<int, int, string?> leftCell,
        int rightRows,
        int rightColumns,
        IReadOnlyList<string> rightHeaders,
        Func<int, int, string?> rightCell)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(leftRows);
        ArgumentOutOfRangeException.ThrowIfNegative(leftColumns);
        ArgumentOutOfRangeException.ThrowIfNegative(rightRows);
        ArgumentOutOfRangeException.ThrowIfNegative(rightColumns);
        ArgumentNullException.ThrowIfNull(leftHeaders);
        ArgumentNullException.ThrowIfNull(leftCell);
        ArgumentNullException.ThrowIfNull(rightHeaders);
        ArgumentNullException.ThrowIfNull(rightCell);

        _leftRows = leftRows;
        _leftColumns = leftColumns;
        _leftHeaders = leftHeaders;
        _leftCell = leftCell;
        _rightRows = rightRows;
        _rightColumns = rightColumns;
        _rightHeaders = rightHeaders;
        _rightCell = rightCell;
    }

    public bool IsRowAddedOrRemoved(int row) =>
        row >= 0 && ((_leftRows > row) != (_rightRows > row));

    public bool IsHeaderDifferent(int column)
    {
        if (column < 0 || column >= ColumnCount) return false;
        bool leftExists = column < _leftColumns;
        bool rightExists = column < _rightColumns;
        if (leftExists != rightExists) return true;

        string left = leftExists && column < _leftHeaders.Count
            ? _leftHeaders[column]
            : CsvDocument.ColumnName(column);
        string right = rightExists && column < _rightHeaders.Count
            ? _rightHeaders[column]
            : CsvDocument.ColumnName(column);
        return !string.Equals(left, right, StringComparison.Ordinal);
    }

    /// <summary>Null means one of the source rows is still loading.</summary>
    public bool? IsCellDifferent(int row, int column)
    {
        if (row < 0 || row >= RowCount || column < 0 || column >= ColumnCount) return false;
        bool leftExists = row < _leftRows;
        bool rightExists = row < _rightRows;
        if (leftExists != rightExists) return true;
        if (!leftExists) return false;

        string? left = column < _leftColumns ? _leftCell(row, column) : string.Empty;
        string? right = column < _rightColumns ? _rightCell(row, column) : string.Empty;
        if (left is null || right is null) return null;
        return !string.Equals(left, right, StringComparison.Ordinal);
    }
}
