using System.Text;

namespace MagicCSV.Core;

public enum SplitMode
{
    /// <summary>Split wherever one of the delimiter characters appears.</summary>
    Delimited,

    /// <summary>Split at fixed character positions.</summary>
    FixedWidth,
}

/// <summary>Settings for <see cref="TextToColumns"/>, mirroring Excel's Convert Text to Columns wizard.</summary>
public sealed record TextToColumnsOptions
{
    public SplitMode Mode { get; init; } = SplitMode.Delimited;

    /// <summary>Delimiter characters (Delimited mode).</summary>
    public IReadOnlyCollection<char> Delimiters { get; init; } = [','];

    /// <summary>Collapse runs of delimiters into one and ignore leading/trailing ones (Delimited mode).</summary>
    public bool TreatConsecutiveDelimitersAsOne { get; init; }

    /// <summary>Character that wraps text containing delimiters, or null for none (Delimited mode).</summary>
    public char? TextQualifier { get; init; } = '"';

    /// <summary>Character positions to break at, e.g. [3, 8] splits "abcdefghij" into "abc", "defgh", "ij" (FixedWidth mode).</summary>
    public IReadOnlyList<int> ColumnBreaks { get; init; } = [];

    /// <summary>Trim leading and trailing whitespace from every resulting piece.</summary>
    public bool TrimWhitespace { get; init; }
}

/// <summary>
/// Excel style "Text to Columns": splits the values of one column into several columns.
/// </summary>
public static class TextToColumns
{
    public static string[] Split(string? value, TextToColumnsOptions options)
    {
        value ??= string.Empty;
        var parts = options.Mode == SplitMode.FixedWidth
            ? SplitFixed(value, options.ColumnBreaks)
            : SplitDelimited(value, options);

        if (options.TrimWhitespace)
            for (int i = 0; i < parts.Count; i++)
                parts[i] = parts[i].Trim();

        return [.. parts];
    }

    /// <summary>
    /// Splits <paramref name="column"/> of <paramref name="document"/> in place. Cells to the right are
    /// never overwritten: the extra pieces go into newly inserted columns. Returns how many columns were added.
    /// </summary>
    /// <param name="splitHeader">Also split the header text; otherwise new columns are named after the original.</param>
    public static int Apply(CsvDocument document, int column, TextToColumnsOptions options, bool splitHeader = false)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(column);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(column, document.ColumnCount);

        var split = document.Rows.Select(r => Split(r[column], options)).ToList();
        var headerParts = splitHeader ? Split(document.Headers[column], options) : [document.Headers[column]];

        int width = Math.Max(1, Math.Max(headerParts.Length, split.Count == 0 ? 0 : split.Max(p => p.Length)));
        int added = width - 1;

        for (int i = 1; i <= added; i++)
        {
            string header = i < headerParts.Length && headerParts[i].Length > 0
                ? headerParts[i]
                : $"{document.Headers[column]} ({i + 1})";
            document.InsertColumn(column + i, header);
        }
        if (splitHeader && headerParts.Length > 0)
            document.Headers[column] = headerParts[0];

        for (int r = 0; r < document.RowCount; r++)
        {
            var row = document.Rows[r];
            var parts = split[r];
            for (int i = 0; i < width; i++)
                row[column + i] = i < parts.Length ? parts[i] : string.Empty;
        }
        return added;
    }

    private static List<string> SplitFixed(string value, IReadOnlyList<int> breaks)
    {
        var parts = new List<string>();
        int start = 0;
        foreach (int b in breaks.Where(b => b > 0).Distinct().Order())
        {
            if (b >= value.Length)
                break;
            parts.Add(value[start..b]);
            start = b;
        }
        parts.Add(value[start..]);
        return parts;
    }

    private static List<string> SplitDelimited(string value, TextToColumnsOptions options)
    {
        var delimiters = options.Delimiters;
        char? qualifier = options.TextQualifier;
        bool collapse = options.TreatConsecutiveDelimitersAsOne;

        var parts = new List<string>();
        var field = new StringBuilder();
        bool inQuotes = false;
        bool fieldHasContent = false; // distinguishes an empty field from "no field yet" when collapsing

        for (int i = 0; i < value.Length; i++)
        {
            char ch = value[i];

            if (inQuotes)
            {
                if (ch == qualifier)
                {
                    if (i + 1 < value.Length && value[i + 1] == qualifier)
                    {
                        field.Append(ch);
                        i++;
                    }
                    else
                    {
                        inQuotes = false;
                    }
                }
                else
                {
                    field.Append(ch);
                }
                continue;
            }

            if (qualifier is not null && ch == qualifier && field.Length == 0)
            {
                inQuotes = true;
                fieldHasContent = true;
            }
            else if (delimiters.Contains(ch))
            {
                if (!collapse || fieldHasContent)
                    parts.Add(field.ToString());
                field.Clear();
                fieldHasContent = false;
            }
            else
            {
                field.Append(ch);
                fieldHasContent = true;
            }
        }

        if (!collapse || fieldHasContent || parts.Count == 0)
            parts.Add(field.ToString());
        return parts;
    }
}
