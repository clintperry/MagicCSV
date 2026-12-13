using System.Globalization;
using System.Numerics;
using System.Text.RegularExpressions;

namespace MagicCSV.Core;

/// <summary>How the fill handle propagates a cell's value.</summary>
public enum FillMode
{
    /// <summary>Numbers, and text ending in a number, step by one per cell. Other text is copied.</summary>
    Series,

    /// <summary>Every target cell gets exactly the source value.</summary>
    Copy,
}

/// <summary>
/// Spreadsheet style "fill handle" logic: generating a series from a seed value and
/// finding how far a double-click fill should reach.
/// </summary>
public static partial class FillSeries
{
    [GeneratedRegex(@"^[+-]?(\d+(\.\d*)?|\.\d+)$", RegexOptions.CultureInvariant)]
    private static partial Regex NumberPattern();

    [GeneratedRegex(@"^(?<prefix>.*?)(?<digits>\d+)$", RegexOptions.CultureInvariant | RegexOptions.Singleline)]
    private static partial Regex TrailingNumberPattern();

    /// <summary>True when <see cref="Offset"/> would change the value (it is numeric or ends with digits).</summary>
    public static bool CanIncrement(string? value) =>
        !string.IsNullOrEmpty(value) && (IsPlainNumber(value) || TrailingNumberPattern().IsMatch(value));

    /// <summary>
    /// Returns <paramref name="value"/> moved by <paramref name="steps"/> (each step is 1).
    /// "9" → "10", "1.50" → "2.50", "Item 9" → "Item 10", "A007" → "A008".
    /// Values that are neither numbers nor end in digits are returned unchanged.
    /// </summary>
    public static string Offset(string? value, long steps)
    {
        if (string.IsNullOrEmpty(value) || steps == 0)
            return value ?? string.Empty;

        if (IsPlainNumber(value))
        {
            var number = decimal.Parse(value, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture);
            int dot = value.IndexOf('.');
            int decimals = dot < 0 ? 0 : value.Length - dot - 1;
            var result = number + steps;
            return result.ToString("F" + decimals, CultureInfo.InvariantCulture);
        }

        var match = TrailingNumberPattern().Match(value);
        if (!match.Success)
            return value;

        var digits = match.Groups["digits"].Value;
        var next = BigInteger.Abs(BigInteger.Parse(digits, CultureInfo.InvariantCulture) + steps);
        return match.Groups["prefix"].Value + next.ToString(CultureInfo.InvariantCulture).PadLeft(digits.Length, '0');
    }

    /// <summary>
    /// Values for <paramref name="count"/> cells filled away from the seed. A positive
    /// <paramref name="direction"/> counts up (fill down/right), negative counts down (fill up/left).
    /// </summary>
    public static IReadOnlyList<string> Generate(string? seed, int count, FillMode mode, int direction = 1)
    {
        seed ??= string.Empty;
        var result = new string[Math.Max(count, 0)];
        long step = Math.Sign(direction == 0 ? 1 : direction);
        for (int i = 0; i < result.Length; i++)
            result[i] = mode == FillMode.Copy ? seed : Offset(seed, step * (i + 1));
        return result;
    }

    /// <summary>
    /// Finds the last row a double-click fill should reach, the way Excel does: down to the end
    /// of the contiguous block of data in the column to the left (or, failing that, to the right).
    /// Returns <paramref name="row"/> itself when there is nothing to fill.
    /// </summary>
    public static int FindFillDownEnd(IReadOnlyList<IReadOnlyList<string>> rows, int row, int column) =>
        FindFillDownEnd(rows, row, column, column);

    /// <summary>
    /// The same for a selection spanning columns <paramref name="left"/> to <paramref name="right"/>,
    /// whose last row is <paramref name="row"/>: the column left of the selection decides, or else the one to its right.
    /// </summary>
    public static int FindFillDownEnd(IReadOnlyList<IReadOnlyList<string>> rows, int row, int left, int right)
    {
        if (row < 0 || row >= rows.Count - 1)
            return row;

        foreach (int neighbor in (ReadOnlySpan<int>)[left - 1, right + 1])
        {
            if (neighbor < 0 || !HasValue(rows[row + 1], neighbor))
                continue;

            int end = row + 1;
            while (end + 1 < rows.Count && HasValue(rows[end + 1], neighbor))
                end++;
            return end;
        }
        return row;
    }

    private static bool HasValue(IReadOnlyList<string> row, int column) =>
        column < row.Count && !string.IsNullOrWhiteSpace(row[column]);

    /// <summary>Plain decimal number without zero padding ("007" is treated as text ending in digits).</summary>
    private static bool IsPlainNumber(string value)
    {
        if (!NumberPattern().IsMatch(value))
            return false;
        var unsigned = value.TrimStart('+', '-');
        bool zeroPadded = unsigned.Length > 1 && unsigned[0] == '0' && unsigned[1] != '.';
        return !zeroPadded;
    }
}
