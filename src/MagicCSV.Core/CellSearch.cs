using System.Text.RegularExpressions;

namespace MagicCSV.Core;

/// <summary>What to look for with Find: plain text (the default) or a regular expression.</summary>
public sealed record CellSearchOptions(bool MatchCase = false, bool EntireCell = false, bool UseRegex = false);

/// <summary>
/// Finds cells whose text matches a search, row by row like Excel's Find ("Search: By Rows"),
/// starting after a cell and wrapping around the end of the table.
/// </summary>
public sealed class CellSearch
{
    private static readonly TimeSpan MatchTimeout = TimeSpan.FromMilliseconds(100);
    private readonly Regex? _regex;
    private readonly string _text;
    private readonly CellSearchOptions _options;

    /// <exception cref="ArgumentException">The text is empty, or the regular expression is invalid.</exception>
    public CellSearch(string text, CellSearchOptions? options = null)
    {
        if (string.IsNullOrEmpty(text))
            throw new ArgumentException("Enter text to find.", nameof(text));
        _text = text;
        _options = options ?? new CellSearchOptions();

        if (_options.UseRegex)
        {
            var regexOptions = RegexOptions.CultureInvariant | RegexOptions.Singleline;
            if (!_options.MatchCase) regexOptions |= RegexOptions.IgnoreCase;
            string pattern = _options.EntireCell ? $"^(?:{text})$" : text;
            _regex = new Regex(pattern, regexOptions, MatchTimeout);
        }
    }

    public bool IsMatch(string? value)
    {
        value ??= string.Empty;
        if (_regex is not null) return _regex.IsMatch(value);
        var comparison = _options.MatchCase ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        return _options.EntireCell
            ? string.Equals(value, _text, comparison)
            : value.Contains(_text, comparison);
    }

    /// <summary>
    /// The next matching cell after (<paramref name="row"/>, <paramref name="column"/>), or before it when
    /// <paramref name="forward"/> is false, wrapping around. The starting cell itself is checked last.
    /// Returns null when no cell matches.
    /// </summary>
    public (int Row, int Column)? FindNext(Func<int, int, string> getCell, int rowCount, int columnCount,
        int row, int column, bool forward = true)
    {
        if (rowCount <= 0 || columnCount <= 0) return null;
        long total = (long)rowCount * columnCount;
        long start = Math.Clamp(row, 0, rowCount - 1) * (long)columnCount + Math.Clamp(column, 0, columnCount - 1);
        int step = forward ? 1 : -1;
        for (long i = 1; i <= total; i++)
        {
            long index = ((start + step * i) % total + total) % total;
            int r = (int)(index / columnCount), c = (int)(index % columnCount);
            if (IsMatch(getCell(r, c))) return (r, c);
        }
        return null;
    }

    /// <summary>How many cells match, and the 1-based position of (<paramref name="row"/>, <paramref name="column"/>) among them (0 if it doesn't match).</summary>
    public (int Count, int Position) Count(Func<int, int, string> getCell, int rowCount, int columnCount, int row, int column)
    {
        int count = 0, position = 0;
        for (int r = 0; r < rowCount; r++)
            for (int c = 0; c < columnCount; c++)
            {
                if (!IsMatch(getCell(r, c))) continue;
                count++;
                if (r == row && c == column) position = count;
            }
        return (count, position);
    }
}
