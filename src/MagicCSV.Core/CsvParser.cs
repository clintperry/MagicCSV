using System.Text;

namespace MagicCSV.Core;

/// <summary>
/// RFC 4180 style CSV reader. Handles quoted fields, escaped quotes ("") and
/// line breaks inside quoted fields. Accepts \r\n, \n and \r line endings.
/// </summary>
public static class CsvParser
{
    private const int MaxDetectionCharacters = 64 * 1024;

    public static List<string[]> Parse(string text, CsvOptions? options = null)
    {
        options ??= CsvOptions.Default;
        long? unmatchedQuote = FindUnmatchedOpeningQuote(text, options);
        using var reader = new StringReader(text);
        return ReadRecords(reader, options, unmatchedQuote).ToList();
    }

    public static List<string[]> Parse(TextReader reader, CsvOptions? options = null) =>
        ReadRecords(reader, options).ToList();

    public static CsvOptions DetectOptions(string sample, Encoding? textEncoding = null)
    {
        if (sample.Length > MaxDetectionCharacters)
            sample = sample[..MaxDetectionCharacters];

        var (delimiter, quote) = DetectFormat(sample);
        return CsvOptions.Default with
        {
            Delimiter = delimiter,
            Quote = quote,
            NewLine = DetectNewLine(sample, delimiter, quote),
            TextEncoding = textEncoding ?? CsvOptions.Default.TextEncoding,
        };
    }

    /// <summary>Reads one parsed record at a time without retaining the whole file.</summary>
    public static IEnumerable<string[]> ReadRecords(TextReader reader, CsvOptions? options = null)
        => ReadRecords(reader, options, literalQuotePosition: null);

    private static IEnumerable<string[]> ReadRecords(TextReader reader, CsvOptions? options, long? literalQuotePosition)
    {
        options ??= CsvOptions.Default;
        char delimiter = options.Delimiter;
        char quote = options.Quote;

        var record = new List<string>();
        var field = new StringBuilder();
        bool inQuotes = false;
        bool fieldStarted = false; // true once any char (or a delimiter) has been seen on this record
        long characterPosition = 0;

        int c;
        while ((c = reader.Read()) != -1)
        {
            char ch = (char)c;
            long currentPosition = characterPosition++;

            if (inQuotes)
            {
                if (ch == quote)
                {
                    if (reader.Peek() == quote)
                    {
                        reader.Read();
                        characterPosition++;
                        field.Append(quote);
                    }
                    else if (IsQuoteTerminator(reader.Peek(), delimiter))
                    {
                        inQuotes = false;
                    }
                    else
                    {
                        field.Append(quote);
                    }
                }
                else
                {
                    field.Append(ch);
                }
                continue;
            }

            if (ch == quote && field.Length == 0 && currentPosition != literalQuotePosition)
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
                {
                    reader.Read();
                    characterPosition++;
                }

                if (fieldStarted || field.Length > 0)
                {
                    record.Add(field.ToString());
                    yield return [.. record];
                }
                else
                {
                    // Blank line: keep it as a single empty field so row counts stay faithful.
                    yield return [string.Empty];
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
            yield return [.. record];
        }
    }

    private static long? FindUnmatchedOpeningQuote(string text, CsvOptions options)
    {
        bool inQuotes = false, fieldStart = true;
        long openingQuote = -1;
        for (int i = 0; i < text.Length; i++)
        {
            char current = text[i];
            int next = i + 1 < text.Length ? text[i + 1] : -1;
            if (inQuotes)
            {
                if (current == options.Quote)
                {
                    if (next == options.Quote)
                        i++;
                    else if (IsQuoteTerminator(next, options.Delimiter))
                    {
                        inQuotes = false;
                        openingQuote = -1;
                    }
                }
            }
            else if (current == options.Quote && fieldStart)
            {
                inQuotes = true;
                openingQuote = i;
                fieldStart = false;
            }
            else if (current == options.Delimiter || current is '\r' or '\n')
            {
                fieldStart = true;
            }
            else
            {
                fieldStart = false;
            }
        }

        return inQuotes ? openingQuote : null;
    }

    private static bool IsQuoteTerminator(int next, char delimiter) =>
        next == -1 || next == delimiter || next is '\r' or '\n';

    /// <summary>
    /// Guesses the delimiter by parsing the first few records and selecting the most consistent one.
    /// </summary>
    public static char DetectDelimiter(string sample, char quote = '"')
    {
        return DetectDelimiterForQuote(sample, quote);
    }

    private static (char Delimiter, char Quote) DetectFormat(string sample)
    {
        char bestDelimiter = ',';
        char bestQuote = '"';
        int bestScore = 0;
        int bestQuotedFields = -1;
        foreach (char quote in new[] { '"', '\'' })
        {
            foreach (char delimiter in new[] { ',', '\t', ';', '|' })
            {
                int score = ScoreDelimiter(sample, delimiter, quote);
                int quotedFields = CountQuotedFields(sample, delimiter, quote);
                if (score > bestScore || score == bestScore && quotedFields > bestQuotedFields)
                {
                    bestDelimiter = delimiter;
                    bestQuote = quote;
                    bestScore = score;
                    bestQuotedFields = quotedFields;
                }
            }
        }
        return (bestDelimiter, bestQuote);
    }

    private static char DetectDelimiterForQuote(string sample, char quote)
    {
        char best = ',';
        int bestScore = 0;
        foreach (char candidate in new[] { ',', '\t', ';', '|' })
        {
            int score = ScoreDelimiter(sample, candidate, quote);
            if (score > bestScore)
            {
                best = candidate;
                bestScore = score;
            }
        }
        return best;
    }

    private static int ScoreDelimiter(string sample, char delimiter, char quote)
    {
        var records = Parse(sample, new CsvOptions { Delimiter = delimiter, Quote = quote })
            .Take(10)
            .Where(record => record.Any(field => field.Length > 0))
            .Select(record => record.Length - 1)
            .ToArray();
        if (records.Length == 0 || records.All(count => count == 0))
            return 0;

        int minimum = records.Min();
        if (minimum == 0)
            return 0;
        bool consistent = records.All(count => count == records[0]);
        return minimum * 100 + (consistent ? 50 : 0) + records.Length;
    }

    private static int CountQuotedFields(string sample, char delimiter, char quote)
    {
        int count = 0;
        bool inQuotes = false, fieldStart = true;
        for (int i = 0; i < sample.Length; i++)
        {
            char current = sample[i];
            char next = i + 1 < sample.Length ? sample[i + 1] : '\0';
            if (inQuotes)
            {
                if (current == quote)
                {
                    if (next == quote) i++;
                    else inQuotes = false;
                }
            }
            else if (current == quote && fieldStart)
            {
                inQuotes = true;
                fieldStart = false;
                count++;
            }
            else if (current == delimiter)
            {
                fieldStart = true;
            }
            else if (current is '\r' or '\n')
            {
                fieldStart = true;
            }
            else
            {
                fieldStart = false;
            }
        }
        return count;
    }

    private static string DetectNewLine(string sample, char delimiter, char quote)
    {
        bool inQuotes = false, fieldStart = true;
        for (int i = 0; i < sample.Length; i++)
        {
            char current = sample[i];
            char next = i + 1 < sample.Length ? sample[i + 1] : '\0';
            if (inQuotes)
            {
                if (current == quote)
                {
                    if (next == quote) i++;
                    else inQuotes = false;
                }
            }
            else if (current == quote && fieldStart)
            {
                inQuotes = true;
                fieldStart = false;
            }
            else if (current == delimiter)
            {
                fieldStart = true;
            }
            else if (current == '\r')
            {
                return next == '\n' ? "\r\n" : "\r";
            }
            else if (current == '\n')
            {
                return "\n";
            }
            else
            {
                fieldStart = false;
            }
        }
        return CsvOptions.Default.NewLine;
    }
}
