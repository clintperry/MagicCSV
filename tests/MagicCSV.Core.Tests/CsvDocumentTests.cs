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
        Assert.Equal("a;b\r\n1;2", doc.ToText());
    }

    [Theory]
    [InlineData(0, "A")]
    [InlineData(25, "Z")]
    [InlineData(26, "AA")]
    [InlineData(701, "ZZ")]
    [InlineData(702, "AAA")]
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
}
