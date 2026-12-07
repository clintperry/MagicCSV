using System.Globalization;

namespace MagicCSV.Core.Formulas;

public enum FormulaValueKind
{
    Blank,
    Number,
    Text,
    Boolean,
    Error,
}

/// <summary>
/// The result of evaluating a formula or reading a cell, using Excel's value types.
/// A number read from a cell keeps the cell's original text, so text functions see
/// exactly what is in the file (LEN of "0.50" is 4, not 3).
/// </summary>
public readonly record struct FormulaValue
{
    private FormulaValue(FormulaValueKind kind, double number, string? text)
    {
        Kind = kind;
        Number = number;
        Text = text;
    }

    public FormulaValueKind Kind { get; }

    /// <summary>The number (Number), or 1/0 (Boolean).</summary>
    public double Number { get; }

    /// <summary>The text (Text), the error code (Error), or a number's original cell text if it came from a cell.</summary>
    public string? Text { get; }

    public bool IsError => Kind == FormulaValueKind.Error;

    public static readonly FormulaValue Blank = new(FormulaValueKind.Blank, 0, null);
    public static readonly FormulaValue True = new(FormulaValueKind.Boolean, 1, null);
    public static readonly FormulaValue False = new(FormulaValueKind.Boolean, 0, null);

    public static FormulaValue FromNumber(double value, string? originalText = null) =>
        double.IsFinite(value) ? new(FormulaValueKind.Number, value, originalText) : Errors.Num;

    public static FormulaValue FromText(string value) => new(FormulaValueKind.Text, 0, value);

    public static FormulaValue FromBool(bool value) => value ? True : False;

    public static FormulaValue Error(string code) => new(FormulaValueKind.Error, 0, code);

    /// <summary>
    /// How a plain (non-formula) cell's text is seen by formulas: empty is blank, text that is
    /// a number is a number (keeping its text), anything else is text.
    /// </summary>
    public static FormulaValue FromCellText(string? text)
    {
        if (string.IsNullOrEmpty(text)) return Blank;
        return TryParseNumber(text, out var number) ? FromNumber(number, text) : FromText(text);
    }

    /// <summary>Parses a number the way formulas read cells and text: invariant culture, optional sign and exponent.</summary>
    public static bool TryParseNumber(string text, out double number)
    {
        number = 0;
        if (string.IsNullOrWhiteSpace(text) || !text.Any(char.IsAsciiDigit)) return false;
        var span = text.AsSpan().Trim();
        bool percent = span.EndsWith("%");
        if (percent) span = span[..^1];
        if (!double.TryParse(span, NumberStyles.Float | NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out number) || !double.IsFinite(number))
            return false;
        // Thousands separators only make sense in the integer part ("1,234.5"), not "1,2".
        if (span.Contains(',') && !ThousandsLookValid(span)) return false;
        if (percent) number /= 100;
        return true;
    }

    private static bool ThousandsLookValid(ReadOnlySpan<char> span)
    {
        int dot = span.IndexOfAny('.', 'e', 'E');
        var integer = dot < 0 ? span : span[..dot];
        integer = integer.TrimStart("+-");
        var groups = integer.ToString().Split(',');
        return groups[0].Length is >= 1 and <= 3 && groups.Skip(1).All(g => g.Length == 3);
    }

    /// <summary>Formats a number like Excel's General format (up to 15 significant digits).</summary>
    public static string FormatNumber(double value)
    {
        if (value == 0) return "0";
        var text = value.ToString("G15", CultureInfo.InvariantCulture);
        return text;
    }

    /// <summary>The text a cell shows for this value.</summary>
    public string ToDisplayText() => Kind switch
    {
        FormulaValueKind.Blank => "0", // Excel shows 0 for a formula that returns an empty cell (=A1)
        FormulaValueKind.Number => Text ?? FormatNumber(Number),
        FormulaValueKind.Text => Text ?? string.Empty,
        FormulaValueKind.Boolean => Number != 0 ? "TRUE" : "FALSE",
        _ => Text ?? Errors.ValueCode,
    };

    public override string ToString() => $"{Kind}: {ToDisplayText()}";
}

/// <summary>Excel error values.</summary>
public static class Errors
{
    public const string ValueCode = "#VALUE!";
    public const string RefCode = "#REF!";
    public const string NameCode = "#NAME?";
    public const string DivCode = "#DIV/0!";
    public const string NaCode = "#N/A";
    public const string NumCode = "#NUM!";
    public const string NullCode = "#NULL!";

    /// <summary>Not an Excel error: shown when formulas refer to each other in a loop.</summary>
    public const string CircularCode = "#CIRCULAR!";

    public static readonly FormulaValue Value = FormulaValue.Error(ValueCode);
    public static readonly FormulaValue Ref = FormulaValue.Error(RefCode);
    public static readonly FormulaValue Name = FormulaValue.Error(NameCode);
    public static readonly FormulaValue Div0 = FormulaValue.Error(DivCode);
    public static readonly FormulaValue NA = FormulaValue.Error(NaCode);
    public static readonly FormulaValue Num = FormulaValue.Error(NumCode);
    public static readonly FormulaValue Circular = FormulaValue.Error(CircularCode);

    public static readonly IReadOnlySet<string> AllCodes =
        new HashSet<string>([ValueCode, RefCode, NameCode, DivCode, NaCode, NumCode, NullCode, CircularCode], StringComparer.OrdinalIgnoreCase);
}
