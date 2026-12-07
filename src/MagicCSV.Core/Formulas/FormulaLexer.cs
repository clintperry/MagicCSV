using System.Globalization;

namespace MagicCSV.Core.Formulas;

public enum TokenKind
{
    Number,
    String,
    Boolean,
    Error,
    /// <summary>A single cell: A1, $B$2.</summary>
    Cell,
    /// <summary>A block of cells: A1:B3.</summary>
    Range,
    /// <summary>Whole columns: A:A, B:D.</summary>
    ColumnRange,
    Function,
    Name,
    Operator,
    LeftParen,
    RightParen,
    Comma,
    End,
}

/// <summary>A cell address inside a formula. Row and Column are zero-based; Row is -1 for a whole-column reference.</summary>
public readonly record struct CellAddress(int Row, int Column, bool AbsoluteRow = false, bool AbsoluteColumn = false)
{
    public const int MaxColumns = 16384; // XFD
    public const int MaxRows = 1048576;

    public bool IsWholeColumn => Row < 0;

    public override string ToString() =>
        (AbsoluteColumn ? "$" : "") + CsvDocument.ColumnName(Column) +
        (IsWholeColumn ? "" : (AbsoluteRow ? "$" : "") + (Row + 1).ToString(CultureInfo.InvariantCulture));

    /// <summary>Parses "B3" or "$B$3" (or just "B" when <paramref name="allowColumnOnly"/>).</summary>
    public static bool TryParse(string text, out CellAddress address, bool allowColumnOnly = false)
    {
        address = default;
        int i = 0;
        bool absCol = i < text.Length && text[i] == '$';
        if (absCol) i++;
        int letterStart = i;
        while (i < text.Length && char.IsAsciiLetter(text[i])) i++;
        int letters = i - letterStart;
        if (letters is < 1 or > 3) return false;

        int column = 0;
        for (int k = letterStart; k < i; k++)
            column = column * 26 + (char.ToUpperInvariant(text[k]) - 'A' + 1);
        column--;
        if (column >= MaxColumns) return false;

        if (i == text.Length)
        {
            if (!allowColumnOnly) return false;
            address = new CellAddress(-1, column, false, absCol);
            return true;
        }

        bool absRow = text[i] == '$';
        if (absRow) i++;
        int digitStart = i;
        while (i < text.Length && char.IsAsciiDigit(text[i])) i++;
        if (i != text.Length || i == digitStart || text[digitStart] == '0') return false;
        if (!int.TryParse(text.AsSpan(digitStart), NumberStyles.None, CultureInfo.InvariantCulture, out int row) || row > MaxRows)
            return false;

        address = new CellAddress(row - 1, column, absRow, absCol);
        return true;
    }
}

public readonly record struct Token(TokenKind Kind, string Text, int Start, int Length)
{
    public double Number { get; init; }
    public CellAddress From { get; init; }
    public CellAddress To { get; init; }
}

public sealed class FormulaSyntaxException(string message, int position) : Exception(message)
{
    public int Position { get; } = position;
}

/// <summary>Splits formula text (without the leading '=') into tokens, keeping each token's position.</summary>
public static class FormulaLexer
{
    public static List<Token> Tokenize(string text)
    {
        var tokens = new List<Token>();
        int i = 0;
        while (true)
        {
            while (i < text.Length && char.IsWhiteSpace(text[i])) i++;
            if (i >= text.Length)
            {
                tokens.Add(new Token(TokenKind.End, "", text.Length, 0));
                return tokens;
            }

            char c = text[i];
            int start = i;

            if (c == '"')
            {
                var sb = new System.Text.StringBuilder();
                i++;
                while (true)
                {
                    if (i >= text.Length) throw new FormulaSyntaxException("Missing closing quote", start);
                    if (text[i] == '"')
                    {
                        if (i + 1 < text.Length && text[i + 1] == '"') { sb.Append('"'); i += 2; continue; }
                        i++;
                        break;
                    }
                    sb.Append(text[i++]);
                }
                tokens.Add(new Token(TokenKind.String, sb.ToString(), start, i - start));
                continue;
            }

            if (char.IsAsciiDigit(c) || c == '.' && i + 1 < text.Length && char.IsAsciiDigit(text[i + 1]))
            {
                // A row range like 1:3 is not supported; numbers are plain numbers.
                while (i < text.Length && (char.IsAsciiDigit(text[i]) || text[i] == '.')) i++;
                if (i < text.Length && (text[i] is 'e' or 'E'))
                {
                    int save = i;
                    i++;
                    if (i < text.Length && text[i] is '+' or '-') i++;
                    if (i < text.Length && char.IsAsciiDigit(text[i]))
                        while (i < text.Length && char.IsAsciiDigit(text[i])) i++;
                    else
                        i = save;
                }
                var numText = text[start..i];
                if (!double.TryParse(numText, NumberStyles.Float, CultureInfo.InvariantCulture, out var number))
                    throw new FormulaSyntaxException($"Invalid number '{numText}'", start);
                tokens.Add(new Token(TokenKind.Number, numText, start, i - start) { Number = number });
                continue;
            }

            if (c == '#')
            {
                foreach (var code in Errors.AllCodes)
                {
                    if (string.Compare(text, i, code, 0, code.Length, StringComparison.OrdinalIgnoreCase) == 0)
                    {
                        i += code.Length;
                        tokens.Add(new Token(TokenKind.Error, code.ToUpperInvariant(), start, code.Length));
                        goto next;
                    }
                }
                throw new FormulaSyntaxException("Unknown error value", start);
            }

            if (char.IsAsciiLetter(c) || c is '$' or '_')
            {
                while (i < text.Length && (char.IsAsciiLetterOrDigit(text[i]) || text[i] is '$' or '_' or '.')) i++;
                var word = text[start..i];

                int j = i;
                while (j < text.Length && char.IsWhiteSpace(text[j])) j++;
                if (j < text.Length && text[j] == '(' && !word.Contains('$'))
                {
                    tokens.Add(new Token(TokenKind.Function, word.ToUpperInvariant(), start, i - start));
                    continue;
                }

                // Range: A1:B2 or A:C (no spaces around the colon).
                if (i < text.Length && text[i] == ':' && TryReadRange(text, start, i, out var rangeToken, out int end))
                {
                    tokens.Add(rangeToken);
                    i = end;
                    continue;
                }

                if (CellAddress.TryParse(word, out var cell))
                {
                    tokens.Add(new Token(TokenKind.Cell, word, start, i - start) { From = cell, To = cell });
                    continue;
                }

                if (word.Equals("TRUE", StringComparison.OrdinalIgnoreCase) || word.Equals("FALSE", StringComparison.OrdinalIgnoreCase))
                {
                    tokens.Add(new Token(TokenKind.Boolean, word.ToUpperInvariant(), start, i - start) { Number = word.Length == 4 ? 1 : 0 });
                    continue;
                }

                if (word.Contains('$'))
                    throw new FormulaSyntaxException($"Invalid reference '{word}'", start);
                tokens.Add(new Token(TokenKind.Name, word, start, i - start));
                continue;
            }

            switch (c)
            {
                case '(':
                    tokens.Add(new Token(TokenKind.LeftParen, "(", start, 1)); i++; continue;
                case ')':
                    tokens.Add(new Token(TokenKind.RightParen, ")", start, 1)); i++; continue;
                case ',':
                case ';':
                    tokens.Add(new Token(TokenKind.Comma, ",", start, 1)); i++; continue;
                case '<':
                    if (i + 1 < text.Length && text[i + 1] is '=' or '>')
                    {
                        tokens.Add(new Token(TokenKind.Operator, text.Substring(i, 2), start, 2)); i += 2; continue;
                    }
                    tokens.Add(new Token(TokenKind.Operator, "<", start, 1)); i++; continue;
                case '>':
                    if (i + 1 < text.Length && text[i + 1] == '=')
                    {
                        tokens.Add(new Token(TokenKind.Operator, ">=", start, 2)); i += 2; continue;
                    }
                    tokens.Add(new Token(TokenKind.Operator, ">", start, 1)); i++; continue;
                case '+' or '-' or '*' or '/' or '^' or '&' or '=' or '%':
                    tokens.Add(new Token(TokenKind.Operator, c.ToString(), start, 1)); i++; continue;
            }

            throw new FormulaSyntaxException($"Unexpected character '{c}'", start);
        next:;
        }
    }

    private static bool TryReadRange(string text, int start, int colon, out Token token, out int end)
    {
        token = default;
        end = colon + 1;
        while (end < text.Length && (char.IsAsciiLetterOrDigit(text[end]) || text[end] == '$')) end++;
        var left = text[start..colon];
        var right = text[(colon + 1)..end];

        if (CellAddress.TryParse(left, out var a) && CellAddress.TryParse(right, out var b))
        {
            token = new Token(TokenKind.Range, text[start..end], start, end - start) { From = a, To = b };
            return true;
        }
        if (CellAddress.TryParse(left, out a, allowColumnOnly: true) && a.IsWholeColumn &&
            CellAddress.TryParse(right, out b, allowColumnOnly: true) && b.IsWholeColumn)
        {
            token = new Token(TokenKind.ColumnRange, text[start..end], start, end - start) { From = a, To = b };
            return true;
        }
        return false;
    }
}
