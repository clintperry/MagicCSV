using System.Text;

namespace MagicCSV.Core.Formulas;

public enum ReferenceAxis
{
    Row,
    Column,
}

/// <summary>
/// Rewrites the cell references inside formula text, the way Excel does when rows or columns are
/// inserted or deleted, or when a formula is filled to another cell.
/// </summary>
public static class FormulaReferences
{
    /// <summary>
    /// Adjusts references after <paramref name="count"/> rows or columns were inserted at <paramref name="index"/>
    /// (count &gt; 0) or deleted starting at <paramref name="index"/> (count &lt; 0). References past the change move;
    /// a reference to a deleted cell becomes #REF!; a range that loses some of its cells shrinks.
    /// Returns the text unchanged if it is not a valid formula or nothing moved.
    /// </summary>
    public static string Shift(string formula, ReferenceAxis axis, int index, int count)
    {
        if (count == 0) return formula;
        return Rewrite(formula, (first, last, isRange) =>
        {
            if (isRange)
            {
                var (s, e) = Order(axis == ReferenceAxis.Row ? (first.Row, last.Row) : (first.Column, last.Column));
                if (axis == ReferenceAxis.Row && first.IsWholeColumn) return (first, last); // A:A is unaffected by row changes
                int ns, ne;
                if (count > 0)
                {
                    ns = s >= index ? s + count : s;
                    ne = e >= index ? e + count : e;
                }
                else
                {
                    int deletedEnd = index - count; // exclusive
                    if (s >= index && e < deletedEnd) return null; // the whole range was deleted
                    ns = s < index ? s : s >= deletedEnd ? s + count : index;
                    ne = e < index ? e : e >= deletedEnd ? e + count : index - 1;
                }
                bool swapped = (axis == ReferenceAxis.Row ? first.Row : first.Column) > (axis == ReferenceAxis.Row ? last.Row : last.Column);
                var (newFrom, newTo) = swapped ? (ne, ns) : (ns, ne);
                return axis == ReferenceAxis.Row
                    ? (first with { Row = newFrom }, last with { Row = newTo })
                    : (first with { Column = newFrom }, last with { Column = newTo });
            }

            int v = axis == ReferenceAxis.Row ? first.Row : first.Column;
            if (count > 0)
            {
                if (v < index) return (first, last);
                v += count;
            }
            else
            {
                if (v < index) return (first, last);
                if (v < index - count) return null;
                v += count;
            }
            var moved = axis == ReferenceAxis.Row ? first with { Row = v } : first with { Column = v };
            return (moved, moved);
        });
    }

    /// <summary>
    /// Moves the relative parts of every reference by the given offset, as when a formula is filled or
    /// copied <paramref name="rows"/> down and <paramref name="columns"/> right. Parts marked with $ stay put.
    /// A reference pushed off the sheet becomes #REF!.
    /// </summary>
    public static string Offset(string formula, int rows, int columns)
    {
        if (rows == 0 && columns == 0) return formula;
        return Rewrite(formula, (first, last, _) =>
        {
            var a = Move(first);
            var b = Move(last);
            return a is null || b is null ? null : (a.Value, b.Value);
        });

        CellAddress? Move(CellAddress address)
        {
            int row = address.IsWholeColumn || address.AbsoluteRow ? address.Row : address.Row + rows;
            int column = address.AbsoluteColumn ? address.Column : address.Column + columns;
            if (column < 0 || column >= CellAddress.MaxColumns || !address.IsWholeColumn && (row < 0 || row >= CellAddress.MaxRows))
                return null;
            return address with { Row = row, Column = column };
        }
    }

    private static (int, int) Order((int A, int B) pair) => pair.A <= pair.B ? pair : (pair.B, pair.A);

    /// <summary>Replaces each reference token with what <paramref name="map"/> returns (null = #REF!).</summary>
    private static string Rewrite(string formula, Func<CellAddress, CellAddress, bool, (CellAddress From, CellAddress To)?> map)
    {
        if (!FormulaEngine.LooksLikeFormula(formula)) return formula;
        List<Token> tokens;
        try { tokens = FormulaLexer.Tokenize(formula[1..]); }
        catch (FormulaSyntaxException) { return formula; }

        var sb = new StringBuilder("=");
        int copied = 1;
        bool changed = false;
        foreach (var token in tokens)
        {
            if (token.Kind is not (TokenKind.Cell or TokenKind.Range or TokenKind.ColumnRange)) continue;

            var result = map(token.From, token.To, token.Kind != TokenKind.Cell);
            string replacement = result switch
            {
                null => Errors.RefCode,
                var (first, _) when token.Kind == TokenKind.Cell => first.ToString(),
                var (first, last) => $"{first}:{last}",
            };
            int start = token.Start + 1;
            if (replacement == formula.Substring(start, token.Length)) continue;

            sb.Append(formula, copied, start - copied).Append(replacement);
            copied = start + token.Length;
            changed = true;
        }
        if (!changed) return formula;
        sb.Append(formula, copied, formula.Length - copied);
        return sb.ToString();
    }
}
