using System.Text;
using MagicCSV.Core;

namespace MagicCSV.Core.Tests;

public class CsvFileIndexTests
{
    [Fact]
    public async Task Indexes_quoted_records_and_loads_rows_on_demand()
    {
        var stream = new MemoryStream(Encoding.UTF8.GetBytes("name,note\r\nAlice,\"line1\r\nline2\"\r\nBob,\"a\"\"b\"\r\n"));
        await using var index = await CsvFileIndex.CreateAsync(stream, TestContext.Current.CancellationToken);

        Assert.Equal(2, index.RowCount);
        Assert.Equal(["name", "note"], index.Headers);
        Assert.False(index.TryGetCell(0, 0, out _));

        await index.LoadRowAsync(1, TestContext.Current.CancellationToken);

        Assert.True(index.TryGetCell(1, 0, out var name));
        Assert.Equal("Bob", name);
        Assert.True(index.TryGetCell(1, 1, out var note));
        Assert.Equal("a\"b", note);
    }

    [Fact]
    public async Task Handles_escaped_quotes_across_index_buffer_boundary()
    {
        const int bufferSize = 1024 * 1024;
        var csv = "value\n\"" + new string('x', bufferSize - 8) + "\"\"z\"\n";
        var stream = new MemoryStream(Encoding.UTF8.GetBytes(csv));
        await using var index = await CsvFileIndex.CreateAsync(stream, TestContext.Current.CancellationToken);

        await index.LoadRowAsync(0, TestContext.Current.CancellationToken);

        Assert.True(index.TryGetCell(0, 0, out var value));
        Assert.Equal(new string('x', bufferSize - 8) + "\"z", value);
    }

    [Fact]
    public async Task Decodes_utf16_files_and_indexes_non_comma_delimiters()
    {
        var encoding = new UnicodeEncoding(bigEndian: true, byteOrderMark: true);
        byte[] content = [.. encoding.GetPreamble(), .. encoding.GetBytes("name;city\r\nZoë;Montréal\r\n")];
        var stream = new MemoryStream(content);
        await using var index = await CsvFileIndex.CreateAsync(stream, TestContext.Current.CancellationToken);

        Assert.Equal(';', index.Options.Delimiter);
        Assert.Equal(1, index.RowCount);
        await index.LoadRowAsync(0, TestContext.Current.CancellationToken);

        Assert.True(index.TryGetCell(0, 0, out var name));
        Assert.Equal("Zoë", name);
        Assert.True(index.TryGetCell(0, 1, out var city));
        Assert.Equal("Montréal", city);
    }

    [Fact]
    public async Task Detects_single_quote_and_lf_in_indexed_files()
    {
        var stream = new MemoryStream(Encoding.UTF8.GetBytes("name;note\nAlice;'has;separator'\n"));
        await using var index = await CsvFileIndex.CreateAsync(stream, TestContext.Current.CancellationToken);

        Assert.Equal(';', index.Options.Delimiter);
        Assert.Equal('\'', index.Options.Quote);
        Assert.Equal("\n", index.Options.NewLine);
        await index.LoadRowAsync(0, TestContext.Current.CancellationToken);
        Assert.True(index.TryGetCell(0, 1, out var note));
        Assert.Equal("has;separator", note);
    }

    [Fact]
    public async Task Recovers_index_rows_after_an_unclosed_quote()
    {
        var stream = new MemoryStream(Encoding.UTF8.GetBytes("name,note\nAlice,\"unfinished\nBob,ok\nCarol,also,extra"));
        await using var index = await CsvFileIndex.CreateAsync(stream, TestContext.Current.CancellationToken);

        Assert.Equal(3, index.RowCount);
        Assert.Equal(3, index.ColumnCount);
        await index.LoadRowAsync(0, TestContext.Current.CancellationToken);
        await index.LoadRowAsync(1, TestContext.Current.CancellationToken);
        await index.LoadRowAsync(2, TestContext.Current.CancellationToken);

        Assert.True(index.TryGetCell(0, 0, out var firstName));
        Assert.Equal("Alice", firstName);
        Assert.True(index.TryGetCell(0, 1, out var firstNote));
        Assert.Equal("\"unfinished", firstNote);
        Assert.True(index.TryGetCell(1, 0, out var secondName));
        Assert.Equal("Bob", secondName);
        Assert.True(index.TryGetCell(2, 1, out var thirdNote));
        Assert.Equal("also", thirdNote);
        Assert.True(index.TryGetCell(2, 2, out var extraCell));
        Assert.Equal("extra", extraCell);
    }

    [Fact]
    public async Task Indexes_records_with_different_column_counts()
    {
        var stream = new MemoryStream(Encoding.UTF8.GetBytes("a,b\n1\n2,3,4"));
        await using var index = await CsvFileIndex.CreateAsync(stream, TestContext.Current.CancellationToken);

        Assert.Equal(3, index.ColumnCount);
        Assert.Equal(["a", "b", "C"], index.Headers);
        await index.LoadRowAsync(0, TestContext.Current.CancellationToken);
        await index.LoadRowAsync(1, TestContext.Current.CancellationToken);
        Assert.True(index.TryGetCell(0, 1, out var missingCell));
        Assert.Equal(string.Empty, missingCell);
        Assert.True(index.TryGetCell(1, 2, out var extraCell));
        Assert.Equal("4", extraCell);
    }

    [Fact]
    public async Task Indexes_millions_of_rows_without_loading_their_cells()
    {
        const int rows = 1_000_000;
        var content = new byte[2 + rows * 2];
        content[0] = (byte)'h';
        content[1] = (byte)'\n';
        for (int i = 2; i < content.Length; i += 2)
        {
            content[i] = (byte)'x';
            content[i + 1] = (byte)'\n';
        }

        await using var index = await CsvFileIndex.CreateAsync(new MemoryStream(content), TestContext.Current.CancellationToken);

        Assert.Equal(rows, index.RowCount);
        Assert.False(index.TryGetCell(rows - 1, 0, out _));
        await index.LoadRowAsync(rows - 1, TestContext.Current.CancellationToken);
        Assert.True(index.TryGetCell(rows - 1, 0, out var value));
        Assert.Equal("x", value);
    }
}
