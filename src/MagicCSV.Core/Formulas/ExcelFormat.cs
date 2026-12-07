using System.Globalization;
using System.Text;

namespace MagicCSV.Core.Formulas;

/// <summary>
/// Formats numbers for the TEXT function. Number formats ("0.00", "#,##0", "0%", "000-00-0000")
/// map onto .NET custom numeric formats, which use the same symbols. Date and time formats
/// ("yyyy-mm-dd", "mmm d", "h:mm AM/PM") treat the number as an Excel date serial.
/// Formatting always uses invariant culture, matching how formulas read numbers.
/// </summary>
internal static class ExcelFormat
{
    public static bool TryFormat(double value, string format, out string result)
    {
        result = string.Empty;
        if (format.Length == 0) return true;
        if (format.Equals("General", StringComparison.OrdinalIgnoreCase))
        {
            result = FormulaValue.FormatNumber(value);
            return true;
        }
        if (format == "@")
        {
            result = FormulaValue.FormatNumber(value);
            return true;
        }

        try
        {
            if (IsDateFormat(format))
            {
                if (value < 0 || value > 2958465) return false; // 9999-12-31
                result = DateTime.FromOADate(value).ToString(TranslateDate(format), CultureInfo.InvariantCulture);
            }
            else
            {
                result = value.ToString(StripColors(format), CultureInfo.InvariantCulture);
            }
            return true;
        }
        catch (FormatException)
        {
            return false;
        }
    }

    /// <summary>Reads text like "2024-01-31" or "1/31/2024 13:05" as an Excel date serial.</summary>
    public static bool TryParseDate(string text, out double serial)
    {
        serial = 0;
        if (!DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out var date))
            return false;
        serial = date.ToOADate();
        return true;
    }

    /// <summary>Removes [Red]-style color/condition sections, which have no meaning in text.</summary>
    private static string StripColors(string format)
    {
        var sb = new StringBuilder();
        bool inQuotes = false;
        for (int i = 0; i < format.Length; i++)
        {
            char c = format[i];
            if (c == '"') inQuotes = !inQuotes;
            if (!inQuotes && c == '[')
            {
                int close = format.IndexOf(']', i);
                if (close > i) { i = close; continue; }
            }
            sb.Append(c);
        }
        return sb.ToString();
    }

    private static bool IsDateFormat(string format)
    {
        bool inQuotes = false;
        bool hasDigitPlaceholder = false, hasDatePart = false;
        for (int i = 0; i < format.Length; i++)
        {
            char c = format[i];
            if (c == '"') { inQuotes = !inQuotes; continue; }
            if (inQuotes) continue;
            if (c == '\\') { i++; continue; }
            switch (char.ToLowerInvariant(c))
            {
                case 'y' or 'd' or 'h' or 's' or 'm': hasDatePart = true; break;
                case '0' or '#': hasDigitPlaceholder = true; break;
            }
        }
        return hasDatePart && !hasDigitPlaceholder;
    }

    /// <summary>Turns an Excel date format into a .NET one: m is month unless it follows h or precedes s.</summary>
    private static string TranslateDate(string format)
    {
        bool twelveHour = format.Contains("AM/PM", StringComparison.OrdinalIgnoreCase) || format.Contains("A/P", StringComparison.OrdinalIgnoreCase);
        var sb = new StringBuilder();
        char lastPart = ' ';
        int i = 0;
        while (i < format.Length)
        {
            char c = format[i];
            if (c == '"')
            {
                int close = format.IndexOf('"', i + 1);
                if (close < 0) close = format.Length;
                sb.Append('\'').Append(format, i + 1, Math.Max(0, close - i - 1)).Append('\'');
                i = close + 1;
                continue;
            }
            if (c == '\\' && i + 1 < format.Length)
            {
                sb.Append('\\').Append(format[i + 1]);
                i += 2;
                continue;
            }
            if (string.Compare(format, i, "AM/PM", 0, 5, StringComparison.OrdinalIgnoreCase) == 0) { sb.Append("tt"); i += 5; continue; }
            if (string.Compare(format, i, "A/P", 0, 3, StringComparison.OrdinalIgnoreCase) == 0) { sb.Append('t'); i += 3; continue; }

            char lower = char.ToLowerInvariant(c);
            if (lower is 'y' or 'd' or 'h' or 's' or 'm')
            {
                int run = 1;
                while (i + run < format.Length && char.ToLowerInvariant(format[i + run]) == lower) run++;
                string part = lower switch
                {
                    'y' => run <= 2 ? "yy" : "yyyy",
                    'd' => new string('d', Math.Min(run, 4)),
                    'h' => new string(twelveHour ? 'h' : 'H', Math.Min(run, 2)),
                    's' => new string('s', Math.Min(run, 2)),
                    _ => IsMinute(format, i, run, lastPart) ? new string('m', Math.Min(run, 2)) : new string('M', Math.Min(run, 4)),
                };
                sb.Append(part);
                lastPart = lower;
                i += run;
                continue;
            }

            // Characters .NET would treat as format specifiers are quoted; everything else is literal.
            if (char.IsLetter(c) || c is '%' or '/' or ':')
                sb.Append('\\');
            sb.Append(c);
            i++;
        }
        return sb.ToString();
    }

    private static bool IsMinute(string format, int index, int run, char lastPart)
    {
        if (run > 2) return false;
        if (lastPart == 'h') return true;
        for (int j = index + run; j < format.Length; j++)
        {
            char c = char.ToLowerInvariant(format[j]);
            if (c == 's') return true;
            if (c is 'y' or 'd' or 'h' or 'm') return false;
        }
        return false;
    }
}
