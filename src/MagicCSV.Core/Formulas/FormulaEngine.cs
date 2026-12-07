namespace MagicCSV.Core.Formulas;

/// <summary>The cells formulas can read. Row and column are zero-based; row 0 is the first data row (A1).</summary>
public interface ICellSource
{
    int RowCount { get; }
    int ColumnCount { get; }
    string GetCell(int row, int column);
}

/// <summary>Reads cells straight from a <see cref="CsvDocument"/>'s rows (file order, header excluded).</summary>
public sealed class DocumentCellSource(CsvDocument document) : ICellSource
{
    public int RowCount => document.RowCount;
    public int ColumnCount => document.ColumnCount;

    public string GetCell(int row, int column)
    {
        if (row < 0 || row >= document.Rows.Count) return string.Empty;
        var cells = document.Rows[row];
        return column >= 0 && column < cells.Count ? cells[column] : string.Empty;
    }
}

/// <summary>
/// Evaluates the formulas in a sheet. A cell is a formula when its text starts with '=' and the rest
/// parses as a formula; anything else (including text like "=== Notes ===") is plain text. Results are
/// cached until <see cref="Invalidate"/> is called, which the editor does after every change.
/// </summary>
public sealed class FormulaEngine
{
    /// <summary>How many formula cells may be evaluated inside one another before the engine takes a detour (see <see cref="GetValue"/>).</summary>
    private const int MaxDepth = 200;

    private readonly ICellSource _cells;
    private readonly Dictionary<(int Row, int Column), FormulaValue> _values = [];
    private readonly HashSet<(int Row, int Column)> _inProgress = [];
    private readonly Dictionary<string, ParseResult> _parsed = new(StringComparer.Ordinal);
    private int _depth;

    private readonly record struct ParseResult(FormulaNode? Node, string? Error);

    private sealed class DepthExceededException((int Row, int Column) cell) : Exception
    {
        public (int Row, int Column) Cell { get; } = cell;
    }

    public FormulaEngine(ICellSource cells) => _cells = cells;

    public FormulaEngine(CsvDocument document) : this(new DocumentCellSource(document)) { }

    internal ICellSource Cells => _cells;

    /// <summary>True when the text starts with '=' and has something after it. It may still fail to parse.</summary>
    public static bool LooksLikeFormula(string? text) => text is { Length: > 1 } && text[0] == '=';

    /// <summary>Forgets every computed value. Call after any cell or structural change.</summary>
    public void Invalidate()
    {
        _values.Clear();
        _inProgress.Clear();
        if (_parsed.Count > 20_000) _parsed.Clear();
    }

    /// <summary>Parses formula text (with its '='). Returns false, with a short reason, if it is not a valid formula.</summary>
    public bool TryParse(string text, out FormulaNode? node, out string? error)
    {
        if (!_parsed.TryGetValue(text, out var result))
        {
            try { result = new ParseResult(FormulaParser.Parse(text), null); }
            catch (FormulaSyntaxException ex) { result = new ParseResult(null, ex.Message); }
            _parsed[text] = result;
        }
        node = result.Node;
        error = result.Error;
        return node is not null;
    }

    /// <summary>True when the cell holds a formula that parses.</summary>
    public bool IsFormula(string? text) => LooksLikeFormula(text) && TryParse(text!, out _, out _);

    /// <summary>What a cell shows: a formula's result, or the cell's own text.</summary>
    public string GetDisplayText(int row, int column)
    {
        var raw = _cells.GetCell(row, column);
        return IsFormula(raw) ? GetValue(row, column).ToDisplayText() : raw;
    }

    /// <summary>
    /// The value of a cell. Long chains of formulas (B2 =B1&amp;"x", B3 =B2&amp;"x", … thousands of rows)
    /// would overflow the stack if evaluated purely recursively, so when the chain gets too deep the
    /// engine evaluates the deepest cell first, caches it, and resumes.
    /// </summary>
    public FormulaValue GetValue(int row, int column)
    {
        var target = (row, column);
        if (_values.TryGetValue(target, out var cached)) return cached;

        var pending = new Stack<(int Row, int Column)>();
        var pendingSet = new HashSet<(int Row, int Column)>();
        pending.Push(target);
        pendingSet.Add(target);

        while (pending.Count > 0)
        {
            var cell = pending.Peek();
            try
            {
                _depth = 0;
                ValueOf(cell.Row, cell.Column);
                pending.Pop();
                pendingSet.Remove(cell);
            }
            catch (DepthExceededException ex)
            {
                _inProgress.Clear();
                if (!pendingSet.Add(ex.Cell))
                    return Errors.Circular; // the detour came back to a cell it is already waiting on: a loop
                pending.Push(ex.Cell);
            }
        }
        return _values.TryGetValue(target, out var value) ? value : Errors.Circular;
    }

    /// <summary>Evaluates formula text as if it were in the given cell (used by tests and previews).</summary>
    public FormulaValue Evaluate(string formula, int row = 0, int column = 0)
    {
        if (!TryParse(formula, out var node, out _)) return Errors.Name;
        _depth = 0;
        try { return new Evaluator(this, row, column).Evaluate(node!); }
        catch (DepthExceededException ex)
        {
            _inProgress.Clear();
            GetValue(ex.Cell.Row, ex.Cell.Column);
            return Evaluate(formula, row, column);
        }
    }

    /// <summary>Value of a referenced cell, during evaluation.</summary>
    internal FormulaValue ValueOf(int row, int column)
    {
        if (row < 0 || column < 0 || row >= _cells.RowCount || column >= _cells.ColumnCount)
            return FormulaValue.Blank;

        var key = (row, column);
        if (_values.TryGetValue(key, out var cached)) return cached;

        var raw = _cells.GetCell(row, column);
        if (!LooksLikeFormula(raw) || !TryParse(raw, out var node, out _))
            return FormulaValue.FromCellText(raw); // plain cells are cheap; no need to cache

        if (!_inProgress.Add(key))
            return Errors.Circular;

        if (_depth >= MaxDepth)
        {
            _inProgress.Remove(key);
            throw new DepthExceededException(key);
        }

        _depth++;
        try
        {
            var value = new Evaluator(this, row, column).Evaluate(node!);
            _values[key] = value;
            return value;
        }
        finally
        {
            _depth--;
            _inProgress.Remove(key);
        }
    }
}
