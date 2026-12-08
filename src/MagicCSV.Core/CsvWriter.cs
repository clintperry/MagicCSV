using System.Text;

namespace MagicCSV.Core;

/// <summary>
/// Writes records as CSV, quoting only the fields that need it.
/// </summary>
public static class CsvWriter
{
    public static string Write(IEnumerable<IReadOnlyList<string>> records, CsvOptions? options = null)
    {
        using var writer = new StringWriter();
        Write(writer, records, options);
        return writer.ToString();
    }

    public static void Write(TextWriter writer, IEnumerable<IReadOnlyList<string>> records, CsvOptions? options = null)
    {
        options ??= CsvOptions.Default;
        bool first = true;
        foreach (var record in records)
        {
            WriteRecord(writer, record, options, prependNewLine: !first);
            first = false;
        }
    }

    /// <summary>Writes one record, optionally separating it from the previous record.</summary>
    public static void WriteRecord(TextWriter writer, IReadOnlyList<string> record, CsvOptions? options = null, bool prependNewLine = false)
    {
        options ??= CsvOptions.Default;
        if (prependNewLine)
            writer.Write(options.NewLine);

        for (int i = 0; i < record.Count; i++)
        {
            if (i > 0)
                writer.Write(options.Delimiter);
            writer.Write(Escape(record[i] ?? string.Empty, options));
        }
    }

    public static string Escape(string value, CsvOptions options)
    {
        bool needsQuotes = value.Length > 0 &&
            (value.Contains(options.Delimiter) ||
             value.Contains(options.Quote) ||
             value.Contains('\r') ||
             value.Contains('\n') ||
             char.IsWhiteSpace(value[0]) ||
             char.IsWhiteSpace(value[^1]));

        if (!needsQuotes)
            return value;

        var q = options.Quote.ToString();
        var sb = new StringBuilder(value.Length + 2);
        sb.Append(options.Quote);
        sb.Append(value.Replace(q, q + q));
        sb.Append(options.Quote);
        return sb.ToString();
    }
}
