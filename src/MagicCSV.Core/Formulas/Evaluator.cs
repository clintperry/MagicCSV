namespace MagicCSV.Core.Formulas;

/// <summary>Evaluates one formula's syntax tree in the context of the cell that holds it.</summary>
internal sealed class Evaluator(FormulaEngine engine, int row, int column)
{
    public FormulaEngine Engine { get; } = engine;
    public int Row { get; } = row;
    public int Column { get; } = column;

    public FormulaValue Evaluate(FormulaNode node) => node switch
    {
        LiteralNode literal => literal.Value,
        CellNode cell => Engine.ValueOf(cell.Address.Row, cell.Address.Column),
        RangeNode range => SingleCell(range),
        NameNode => Errors.Name,
        UnaryNode unary => EvaluateUnary(unary),
        BinaryNode binary => EvaluateBinary(binary),
        FunctionNode function => FormulaFunctions.Call(this, function),
        _ => Errors.Value,
    };

    /// <summary>A range used where one value is expected: fine if it is one cell, otherwise #VALUE!.</summary>
    private FormulaValue SingleCell(RangeNode range)
    {
        var cells = Cells(range).Take(2).ToList();
        return cells.Count == 1 ? Engine.ValueOf(cells[0].Row, cells[0].Column) : Errors.Value;
    }

    /// <summary>Every cell a range covers, limited to the sheet's used area.</summary>
    public IEnumerable<(int Row, int Column)> Cells(RangeNode range)
    {
        var source = Engine.Cells;
        int c1 = Math.Min(range.From.Column, range.To.Column);
        int c2 = Math.Min(Math.Max(range.From.Column, range.To.Column), source.ColumnCount - 1);
        int r1, r2;
        if (range.From.IsWholeColumn)
        {
            r1 = 0;
            r2 = source.RowCount - 1;
        }
        else
        {
            r1 = Math.Min(range.From.Row, range.To.Row);
            r2 = Math.Min(Math.Max(range.From.Row, range.To.Row), source.RowCount - 1);
        }

        for (int r = r1; r <= r2; r++)
            for (int c = c1; c <= c2; c++)
                yield return (r, c);
    }

    /// <summary>All values of an argument: each cell of a range, or the single value of anything else.</summary>
    public IEnumerable<FormulaValue> Flatten(FormulaNode node)
    {
        if (node is RangeNode range)
        {
            foreach (var (r, c) in Cells(range))
                yield return Engine.ValueOf(r, c);
        }
        else
        {
            yield return Evaluate(node);
        }
    }

    private FormulaValue EvaluateUnary(UnaryNode node)
    {
        var value = Evaluate(node.Operand);
        if (!Coerce.TryNumber(value, out var n, out var error)) return error;
        return node.Operator == "%" ? FormulaValue.FromNumber(n / 100) : FormulaValue.FromNumber(-n);
    }

    private FormulaValue EvaluateBinary(BinaryNode node)
    {
        var left = Evaluate(node.Left);
        if (left.IsError) return left;
        var right = Evaluate(node.Right);
        if (right.IsError) return right;

        switch (node.Operator)
        {
            case "&":
                return FormulaValue.FromText(Coerce.Text(left) + Coerce.Text(right));
            case "=" or "<>" or "<" or ">" or "<=" or ">=":
            {
                int cmp = Coerce.Compare(left, right);
                return FormulaValue.FromBool(node.Operator switch
                {
                    "=" => cmp == 0,
                    "<>" => cmp != 0,
                    "<" => cmp < 0,
                    ">" => cmp > 0,
                    "<=" => cmp <= 0,
                    _ => cmp >= 0,
                });
            }
        }

        if (!Coerce.TryNumber(left, out var a, out var e1)) return e1;
        if (!Coerce.TryNumber(right, out var b, out var e2)) return e2;
        return node.Operator switch
        {
            "+" => FormulaValue.FromNumber(a + b),
            "-" => FormulaValue.FromNumber(a - b),
            "*" => FormulaValue.FromNumber(a * b),
            "/" => b == 0 ? Errors.Div0 : FormulaValue.FromNumber(a / b),
            "^" => a == 0 && b < 0 ? Errors.Div0 : FormulaValue.FromNumber(Math.Pow(a, b)),
            _ => Errors.Value,
        };
    }
}

/// <summary>Excel's rules for turning values into numbers, text and booleans, and for comparing them.</summary>
internal static class Coerce
{
    public static string Text(FormulaValue value) => value.Kind switch
    {
        FormulaValueKind.Blank => string.Empty,
        _ => value.ToDisplayText(),
    };

    public static bool TryText(FormulaValue value, out string text, out FormulaValue error)
    {
        error = default;
        if (value.IsError) { text = string.Empty; error = value; return false; }
        text = Text(value);
        return true;
    }

    public static bool TryNumber(FormulaValue value, out double number, out FormulaValue error)
    {
        error = default;
        number = 0;
        switch (value.Kind)
        {
            case FormulaValueKind.Number:
            case FormulaValueKind.Boolean:
                number = value.Number;
                return true;
            case FormulaValueKind.Blank:
                return true;
            case FormulaValueKind.Text:
                if (FormulaValue.TryParseNumber(value.Text!, out number)) return true;
                error = Errors.Value;
                return false;
            default:
                error = value;
                return false;
        }
    }

    public static bool TryBool(FormulaValue value, out bool result, out FormulaValue error)
    {
        error = default;
        result = false;
        switch (value.Kind)
        {
            case FormulaValueKind.Boolean:
            case FormulaValueKind.Number:
                result = value.Number != 0;
                return true;
            case FormulaValueKind.Blank:
                return true;
            case FormulaValueKind.Text when value.Text!.Equals("TRUE", StringComparison.OrdinalIgnoreCase):
                result = true;
                return true;
            case FormulaValueKind.Text when value.Text!.Equals("FALSE", StringComparison.OrdinalIgnoreCase):
                return true;
            case FormulaValueKind.Error:
                error = value;
                return false;
            default:
                error = Errors.Value;
                return false;
        }
    }

    /// <summary>
    /// Compares like Excel: blank matches 0, "" and FALSE; numbers sort before text, text before booleans;
    /// text compares case-insensitively. A number read from a cell compares as its text against text,
    /// so a cell holding 007 equals "007".
    /// </summary>
    public static int Compare(FormulaValue a, FormulaValue b)
    {
        if (a.Kind == FormulaValueKind.Blank) a = BlankLike(b);
        if (b.Kind == FormulaValueKind.Blank) b = BlankLike(a);

        if (a.Kind == FormulaValueKind.Number && b.Kind == FormulaValueKind.Text && a.Text is not null)
            a = FormulaValue.FromText(a.Text);
        else if (b.Kind == FormulaValueKind.Number && a.Kind == FormulaValueKind.Text && b.Text is not null)
            b = FormulaValue.FromText(b.Text);

        if (a.Kind != b.Kind)
            return Rank(a.Kind).CompareTo(Rank(b.Kind));

        return a.Kind switch
        {
            FormulaValueKind.Text => string.Compare(a.Text, b.Text, StringComparison.InvariantCultureIgnoreCase),
            _ => a.Number.CompareTo(b.Number),
        };
    }

    private static FormulaValue BlankLike(FormulaValue other) => other.Kind switch
    {
        FormulaValueKind.Text => FormulaValue.FromText(string.Empty),
        FormulaValueKind.Boolean => FormulaValue.False,
        _ => FormulaValue.FromNumber(0),
    };

    private static int Rank(FormulaValueKind kind) => kind switch
    {
        FormulaValueKind.Number => 0,
        FormulaValueKind.Text => 1,
        FormulaValueKind.Boolean => 2,
        _ => 3,
    };
}
