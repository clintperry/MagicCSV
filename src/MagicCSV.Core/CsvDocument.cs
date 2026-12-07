using System.Text;
using MagicCSV.Core.Formulas;

namespace MagicCSV.Core;

/// <summary>
/// In-memory, editable CSV table. Every row is kept at <see cref="ColumnCount"/> cells
/// so the grid is always rectangular.
/// </summary>
public sealed class CsvDocument
{
    public List<string> Headers { get; } = [];
    public List<List<string>> Rows { get; } = [];
    public CsvOptions Options { get; set; } = CsvOptions.Default;

    public int ColumnCount => Headers.Count;
    public int RowCount => Rows.Count;

    public static CsvDocument CreateEmpty(int columns = 5, int rows = 20)
    {
        var doc = new CsvDocument();
        for (int c = 0; c < columns; c++)
            doc.Headers.Add(ColumnName(c));
        for (int r = 0; r < rows; r++)
            doc.Rows.Add(Enumerable.Repeat(string.Empty, columns).ToList());
        return doc;
    }

    public static CsvDocument FromText(string text, CsvOptions? options = null)
    {
        options ??= CsvOptions.Default with { Delimiter = CsvParser.DetectDelimiter(text) };
        var records = CsvParser.Parse(text, options);
        var doc = new CsvDocument { Options = options };

        int width = records.Count == 0 ? 0 : records.Max(r => r.Length);
        int start = 0;

        if (options.HasHeader && records.Count > 0)
        {
            doc.Headers.AddRange(records[0]);
            start = 1;
        }
        while (doc.Headers.Count < width)
            doc.Headers.Add(ColumnName(doc.Headers.Count));

        for (int i = start; i < records.Count; i++)
        {
            var row = new List<string>(records[i]);
            while (row.Count < width) row.Add(string.Empty);
            doc.Rows.Add(row);
        }
        return doc;
    }

    public static async Task<CsvDocument> LoadAsync(Stream stream, CsvOptions? options = null, CancellationToken ct = default)
    {
        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        var text = await reader.ReadToEndAsync(ct);
        return FromText(text, options);
    }

    /// <summary>
    /// The file's text. Cells hold what the user typed, so formulas are written as formulas
    /// unless <paramref name="formulaValues"/> is given: then each formula cell is written as its result.
    /// </summary>
    public string ToText(FormulaEngine? formulaValues = null)
    {
        IEnumerable<IReadOnlyList<string>> rows = Rows;
        if (formulaValues is not null)
        {
            formulaValues.Invalidate();
            rows = Rows.Select((row, r) => (IReadOnlyList<string>)row
                .Select((cell, c) => formulaValues.IsFormula(cell) ? formulaValues.GetDisplayText(r, c) : cell)
                .ToList());
        }
        IEnumerable<IReadOnlyList<string>> records = Options.HasHeader ? [Headers, .. rows] : rows;
        return CsvWriter.Write(records, Options);
    }

    public async Task SaveAsync(Stream stream, CancellationToken ct = default) => await SaveAsync(stream, null, ct);

    /// <summary>Writes the file; see <see cref="ToText"/> for how formulas are written.</summary>
    public async Task SaveAsync(Stream stream, FormulaEngine? formulaValues, CancellationToken ct = default)
    {
        await using var writer = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        await writer.WriteAsync(ToText(formulaValues).AsMemory(), ct);
    }

    // Inserting or deleting rows and columns adjusts the references in formulas, like Excel.
    // Adding at the very end (e.g. growing the sheet for a paste) moves nothing.

    public void InsertRow(int index)
    {
        bool inside = index < Rows.Count;
        Rows.Insert(index, Enumerable.Repeat(string.Empty, ColumnCount).ToList());
        if (inside) ShiftFormulas(ReferenceAxis.Row, index, 1);
    }

    public void RemoveRow(int index)
    {
        Rows.RemoveAt(index);
        ShiftFormulas(ReferenceAxis.Row, index, -1);
    }

    public void InsertColumn(int index, string? header = null)
    {
        bool inside = index < ColumnCount;
        Headers.Insert(index, header ?? ColumnName(index));
        foreach (var row in Rows)
            row.Insert(index, string.Empty);
        if (inside) ShiftFormulas(ReferenceAxis.Column, index, 1);
    }

    public void RemoveColumn(int index)
    {
        Headers.RemoveAt(index);
        foreach (var row in Rows)
            row.RemoveAt(index);
        ShiftFormulas(ReferenceAxis.Column, index, -1);
    }

    /// <summary>Rewrites references in every formula cell after rows or columns were inserted (count &gt; 0) or removed.</summary>
    public void ShiftFormulas(ReferenceAxis axis, int index, int count)
    {
        foreach (var row in Rows)
        {
            for (int c = 0; c < row.Count; c++)
            {
                if (FormulaEngine.LooksLikeFormula(row[c]))
                    row[c] = FormulaReferences.Shift(row[c], axis, index, count);
            }
        }
    }

    /// <summary>
    /// Puts the rows in a new order: <paramref name="order"/>[i] is the current index of the row that
    /// should end up at position i. Must be a permutation of all row indices.
    /// </summary>
    public void ReorderRows(IReadOnlyList<int> order)
    {
        if (order.Count != Rows.Count || order.Distinct().Count() != Rows.Count || order.Any(i => i < 0 || i >= Rows.Count))
            throw new ArgumentException("Order must be a permutation of all row indices.", nameof(order));

        var reordered = order.Select(i => Rows[i]).ToList();
        Rows.Clear();
        Rows.AddRange(reordered);
    }

    /// <summary>Spreadsheet style column name: 0 → A, 25 → Z, 26 → AA.</summary>
    public static string ColumnName(int index)
    {
        var sb = new StringBuilder();
        index++;
        while (index > 0)
        {
            int rem = (index - 1) % 26;
            sb.Insert(0, (char)('A' + rem));
            index = (index - 1) / 26;
        }
        return sb.ToString();
    }
}
