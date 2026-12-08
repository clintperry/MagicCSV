using System.Globalization;

namespace MagicCSV.Core;

public enum CsvTextCase
{
    Upper,
    Lower,
    Title,
}

/// <summary>In-memory table transformations used by the editable CSV sheet.</summary>
public static class CsvTableOperations
{
    public static int TrimColumn(CsvDocument document, int column)
    {
        ValidateColumn(document, column);
        int changed = 0;
        foreach (var row in document.Rows)
        {
            string value = row[column];
            string trimmed = value.Trim();
            if (value == trimmed) continue;
            row[column] = trimmed;
            changed++;
        }
        return changed;
    }

    public static int ChangeColumnCase(CsvDocument document, int column, CsvTextCase textCase, CultureInfo? culture = null)
    {
        ValidateColumn(document, column);
        culture ??= CultureInfo.CurrentCulture;
        var textInfo = culture.TextInfo;
        int changed = 0;
        foreach (var row in document.Rows)
        {
            string value = row[column];
            string converted = textCase switch
            {
                CsvTextCase.Upper => textInfo.ToUpper(value),
                CsvTextCase.Lower => textInfo.ToLower(value),
                CsvTextCase.Title => textInfo.ToTitleCase(textInfo.ToLower(value)),
                _ => throw new ArgumentOutOfRangeException(nameof(textCase)),
            };
            if (value == converted) continue;
            row[column] = converted;
            changed++;
        }
        return changed;
    }

    /// <summary>Merges selected columns, in table order, into the leftmost selected column.</summary>
    public static int MergeColumns(CsvDocument document, IReadOnlyCollection<int> columns, string separator)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(columns);
        ArgumentNullException.ThrowIfNull(separator);

        int[] selected = columns.Distinct().Order().ToArray();
        if (selected.Length < 2)
            throw new ArgumentException("Select at least two columns to merge.", nameof(columns));
        foreach (int column in selected)
            ValidateColumn(document, column);

        foreach (var row in document.Rows)
            row[selected[0]] = string.Join(separator, selected.Select(column => row[column]));

        for (int i = selected.Length - 1; i > 0; i--)
            document.RemoveColumn(selected[i]);
        return selected.Length - 1;
    }

    /// <summary>Removes later rows that match on every selected column; the first occurrence is kept.</summary>
    public static int RemoveDuplicateRows(CsvDocument document, IReadOnlyCollection<int> columns)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(columns);

        int[] selected = columns.Distinct().Order().ToArray();
        if (selected.Length == 0)
            throw new ArgumentException("Select at least one column for duplicate detection.", nameof(columns));
        foreach (int column in selected)
            ValidateColumn(document, column);

        var seen = new HashSet<string[]>(RowComparer.Instance);
        var duplicates = new List<int>();
        for (int row = 0; row < document.RowCount; row++)
        {
            var key = selected.Select(column => document.Rows[row][column]).ToArray();
            if (!seen.Add(key))
                duplicates.Add(row);
        }

        for (int i = duplicates.Count - 1; i >= 0; i--)
            document.RemoveRow(duplicates[i]);
        return duplicates.Count;
    }

    /// <summary>Transposes all data, including the header row when the CSV has one.</summary>
    public static bool Transpose(CsvDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        int columnCount = document.ColumnCount;
        if (columnCount == 0) return false;

        string[] oldHeaders = [.. document.Headers];
        string[][] oldRows = [.. document.Rows.Select(row => row.ToArray())];
        List<string> newHeaders;
        List<List<string>> newRows = [];

        if (document.Options.HasHeader)
        {
            if (oldRows.Length + 1 > CsvDocument.MaxColumns || columnCount - 1 > CsvDocument.MaxRows)
                throw new InvalidDataException("The transposed table would exceed the supported row or column limit.");

            newHeaders = new List<string>(oldRows.Length + 1) { oldHeaders[0] };
            newHeaders.AddRange(oldRows.Select(row => row[0]));
            for (int column = 1; column < columnCount; column++)
            {
                var row = new List<string>(oldRows.Length + 1) { oldHeaders[column] };
                row.AddRange(oldRows.Select(values => values[column]));
                newRows.Add(row);
            }
        }
        else
        {
            if (oldRows.Length == 0) return false;
            if (oldRows.Length > CsvDocument.MaxColumns || columnCount > CsvDocument.MaxRows)
                throw new InvalidDataException("The transposed table would exceed the supported row or column limit.");

            newHeaders = Enumerable.Range(0, oldRows.Length)
                .Select(CsvDocument.ColumnName)
                .ToList();
            for (int column = 0; column < columnCount; column++)
                newRows.Add(oldRows.Select(values => values[column]).ToList());
        }

        document.Headers.Clear();
        document.Headers.AddRange(newHeaders);
        document.Rows.Clear();
        document.Rows.AddRange(newRows);
        return true;
    }

    private static void ValidateColumn(CsvDocument document, int column)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentOutOfRangeException.ThrowIfNegative(column);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(column, document.ColumnCount);
    }

    private sealed class RowComparer : IEqualityComparer<string[]>
    {
        public static RowComparer Instance { get; } = new();

        public bool Equals(string[]? left, string[]? right) =>
            ReferenceEquals(left, right) || left is not null && right is not null && left.SequenceEqual(right, StringComparer.Ordinal);

        public int GetHashCode(string[] values)
        {
            var hash = new HashCode();
            foreach (string value in values)
                hash.Add(value, StringComparer.Ordinal);
            return hash.ToHashCode();
        }
    }
}
