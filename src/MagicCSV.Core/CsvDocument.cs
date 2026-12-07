using System.Text;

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

    public string ToText()
    {
        IEnumerable<IReadOnlyList<string>> records = Options.HasHeader ? [Headers, .. Rows] : Rows;
        return CsvWriter.Write(records, Options);
    }

    public async Task SaveAsync(Stream stream, CancellationToken ct = default)
    {
        await using var writer = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        await writer.WriteAsync(ToText().AsMemory(), ct);
    }

    public void InsertRow(int index)
    {
        Rows.Insert(index, Enumerable.Repeat(string.Empty, ColumnCount).ToList());
    }

    public void RemoveRow(int index) => Rows.RemoveAt(index);

    public void InsertColumn(int index, string? header = null)
    {
        Headers.Insert(index, header ?? ColumnName(index));
        foreach (var row in Rows)
            row.Insert(index, string.Empty);
    }

    public void RemoveColumn(int index)
    {
        Headers.RemoveAt(index);
        foreach (var row in Rows)
            row.RemoveAt(index);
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
