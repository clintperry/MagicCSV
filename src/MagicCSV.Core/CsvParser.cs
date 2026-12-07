using System.Text;

namespace MagicCSV.Core;

/// <summary>
/// RFC 4180 style CSV reader. Handles quoted fields, escaped quotes ("") and
/// line breaks inside quoted fields. Accepts \r\n, \n and \r line endings.
/// </summary>
public static class CsvParser
{
    public static List<string[]> Parse(string text, CsvOptions? options = null)
    {
        using var reader = new StringReader(text);
        return Parse(reader, options);
    }

    public static List<string[]> Parse(TextReader reader, CsvOptions? options = null)
    {
        options ??= CsvOptions.Default;
        char delimiter = options.Delimiter;
        char quote = options.Quote;

        var records = new List<string[]>();
        var record = new List<string>();
        var field = new StringBuilder();
        bool inQuotes = false;
        bool fieldStarted = false; // true once any char (or a delimiter) has been seen on this record

        int c;
        while ((c = reader.Read()) != -1)
        {
            char ch = (char)c;

            if (inQuotes)
            {
                if (ch == quote)
                {
                    if (reader.Peek() == quote)
                    {
                        reader.Read();
                        field.Append(quote);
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

            if (ch == quote && field.Length == 0)
            {
                inQuotes = true;
                fieldStarted = true;
            }
            else if (ch == delimiter)
            {
                record.Add(field.ToString());
                field.Clear();
                fieldStarted = true;
            }
            else if (ch == '\r' || ch == '\n')
            {
                if (ch == '\r' && reader.Peek() == '\n')
                    reader.Read();

                if (fieldStarted || field.Length > 0)
                {
                    record.Add(field.ToString());
                    records.Add([.. record]);
                }
                else
                {
                    // Blank line: keep it as a single empty field so row counts stay faithful.
                    records.Add([string.Empty]);
                }

                record.Clear();
                field.Clear();
                fieldStarted = false;
            }
            else
            {
                field.Append(ch);
                fieldStarted = true;
            }
        }

        if (fieldStarted || field.Length > 0 || inQuotes)
        {
            record.Add(field.ToString());
            records.Add([.. record]);
        }

        return records;
    }

    /// <summary>
    /// Guesses the delimiter by counting candidate characters (outside quotes)
    /// on the first few lines and picking the most consistent one.
    /// </summary>
    public static char DetectDelimiter(string sample, char quote = '"')
    {
        char[] candidates = [',', ';', '\t', '|'];
        var lines = sample.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).Take(10).ToArray();
        if (lines.Length == 0)
            return ',';

        char best = ',';
        double bestScore = 0;
        foreach (var candidate in candidates)
        {
            var counts = lines.Select(l => CountOutsideQuotes(l, candidate, quote)).ToArray();
            int min = counts.Min();
            if (min == 0)
                continue;
            // Reward delimiters that appear the same number of times on every line.
            double score = min * (counts.All(n => n == counts[0]) ? 2.0 : 1.0);
            if (score > bestScore)
            {
                bestScore = score;
                best = candidate;
            }
        }
        return best;
    }

    private static int CountOutsideQuotes(string line, char candidate, char quote)
    {
        int count = 0;
        bool inQuotes = false;
        foreach (var ch in line)
        {
            if (ch == quote) inQuotes = !inQuotes;
            else if (ch == candidate && !inQuotes) count++;
        }
        return count;
    }
}
