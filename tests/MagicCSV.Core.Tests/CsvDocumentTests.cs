using System.Text;
using MagicCSV.Core;

namespace MagicCSV.Core.Tests;

public class CsvDocumentTests
{
    [Fact]
    public void Pads_ragged_rows_to_rectangular()
    {
        var doc = CsvDocument.FromText("a,b,c\n1\n1,2,3,4");
        Assert.Equal(4, doc.ColumnCount);
        Assert.Equal(["a", "b", "c", "D"], doc.Headers);
        Assert.All(doc.Rows, r => Assert.Equal(4, r.Count));
    }

    [Fact]
    public void Insert_and_remove_columns_keep_rows_aligned()
    {
        var doc = CsvDocument.FromText("a,b\n1,2");
        doc.InsertColumn(1, "mid");
        Assert.Equal(["a", "mid", "b"], doc.Headers);
        Assert.Equal(["1", "", "2"], doc.Rows[0]);

        doc.RemoveColumn(0);
        Assert.Equal(["mid", "b"], doc.Headers);
        Assert.Equal(["", "2"], doc.Rows[0]);
    }

    [Fact]
    public void ToText_preserves_detected_delimiter()
    {
        var doc = CsvDocument.FromText("a;b\n1;2");
        Assert.Equal("a;b\n1;2", doc.ToText());
    }

    [Fact]
    public void Load_and_save_preserve_zip_codes_phone_numbers_and_timestamps_as_text()
    {
        const string input = "zip,phone,timestamp,id\n00501,+1-212-555-0100,2026-02-03T04:05:06Z,12345678901234567890";

        var document = CsvDocument.FromText(input);

        Assert.Equal(["00501", "+1-212-555-0100", "2026-02-03T04:05:06Z", "12345678901234567890"], document.Rows[0]);
        Assert.Equal(input, document.ToText());
    }

    [Theory]
    [InlineData(0, "A")]
    [InlineData(25, "Z")]
    [InlineData(26, "AA")]
    [InlineData(701, "ZZ")]
    [InlineData(702, "AAA")]
    [InlineData(CsvDocument.MaxColumns - 1, "XFD")]
    public void ColumnName_matches_spreadsheet_convention(int index, string expected)
    {
        Assert.Equal(expected, CsvDocument.ColumnName(index));
    }

    [Fact]
    public async Task Save_and_load_round_trip()
    {
        var doc = CsvDocument.CreateEmpty(3, 2);
        doc.Rows[0][1] = "hello, world";
        using var ms = new MemoryStream();
        await doc.SaveAsync(new NonClosingStream(ms), TestContext.Current.CancellationToken);
        ms.Position = 0;

        var loaded = await CsvDocument.LoadAsync(ms, ct: TestContext.Current.CancellationToken);
        Assert.Equal(doc.Headers, loaded.Headers);
        Assert.Equal("hello, world", loaded.Rows[0][1]);
    }

    [Fact]
    public async Task Load_and_save_preserve_utf16_encoding_and_lf_line_endings()
    {
        var encoding = new UnicodeEncoding(bigEndian: false, byteOrderMark: true);
        const string input = "name,note\nZoë,hello";
        byte[] bytes = [.. encoding.GetPreamble(), .. encoding.GetBytes(input)];

        var document = await CsvDocument.LoadAsync(new MemoryStream(bytes), ct: TestContext.Current.CancellationToken);
        using var output = new MemoryStream();
        await document.SaveAsync(new NonClosingStream(output), TestContext.Current.CancellationToken);

        Assert.Equal("\n", document.Options.NewLine);
        Assert.Equal(encoding.CodePage, document.Options.TextEncoding.CodePage);
        Assert.Equal(bytes, output.ToArray());
    }

    private sealed class NonClosingStream(Stream inner) : Stream
    {
        public override bool CanRead => inner.CanRead;
        public override bool CanSeek => inner.CanSeek;
        public override bool CanWrite => inner.CanWrite;
        public override long Length => inner.Length;
        public override long Position { get => inner.Position; set => inner.Position = value; }
        public override void Flush() => inner.Flush();
        public override int Read(byte[] buffer, int offset, int count) => inner.Read(buffer, offset, count);
        public override long Seek(long offset, SeekOrigin origin) => inner.Seek(offset, origin);
        public override void SetLength(long value) => inner.SetLength(value);
        public override void Write(byte[] buffer, int offset, int count) => inner.Write(buffer, offset, count);
        protected override void Dispose(bool disposing) { }
    }

    [Fact]
    public void Sheet_limits_match_excel()
    {
        Assert.Equal(1_048_576, CsvDocument.MaxRows);
        Assert.Equal("XFD", CsvDocument.ColumnName(CsvDocument.MaxColumns - 1));
    }

    [Fact]
    public void UsedRange_ignores_trailing_empty_rows_and_default_columns()
    {
        var doc = CsvDocument.CreateEmpty(5, 10);
        doc.Rows[3][1] = "x";
        doc.Rows[1][2] = "y";
        Assert.Equal((4, 3), doc.UsedRange());
    }

    [Fact]
    public void UsedRange_keeps_named_headers()
    {
        var doc = CsvDocument.FromText("Name,Age,Notes\nBob,,\n,,\n");
        Assert.Equal((1, 3), doc.UsedRange());
    }

    [Fact]
    public void UsedRange_of_empty_sheet_is_one_column()
    {
        Assert.Equal((0, 1), CsvDocument.CreateEmpty(1, 0).UsedRange());
        Assert.Equal((0, 1), CsvDocument.CreateEmpty(4, 30).UsedRange());
    }

    [Fact]
    public void ToText_used_range_only_trims_the_unused_part()
    {
        var doc = CsvDocument.CreateEmpty(6, 50);
        doc.Rows[0][0] = "a";
        doc.Rows[2][1] = "b";
        Assert.Equal("A,B\r\na,\r\n,\r\n,b", doc.ToText(usedRangeOnly: true));
        // Without the option every row and column is written.
        Assert.Equal(51, doc.ToText().Split("\r\n").Length);
    }
}
