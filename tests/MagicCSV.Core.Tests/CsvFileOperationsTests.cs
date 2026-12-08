using System.Text;
using MagicCSV.Core;

namespace MagicCSV.Core.Tests;

public class CsvFileOperationsTests
{
    [Fact]
    public void Split_streams_rows_into_chunks_and_repeats_headers()
    {
        using var input = Utf8("id,note\r\n1,\"a,b\"\r\n2,\"line\r\nline2\"\r\n3,z\r\n");
        var outputs = new List<MemoryStream>();

        var result = CsvFileOperations.Split(input, _ =>
        {
            var output = new MemoryStream();
            outputs.Add(output);
            return output;
        }, rowsPerChunk: 2, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(new CsvSplitResult(2, 3), result);
        Assert.True(input.CanRead);
        Assert.Equal(3, CsvParser.Parse(Encoding.UTF8.GetString(outputs[0].ToArray())).Count);
        Assert.Equal(
            [["id", "note"], ["1", "a,b"], ["2", "line\r\nline2"]],
            CsvParser.Parse(Encoding.UTF8.GetString(outputs[0].ToArray())));
        Assert.Equal(
            [["id", "note"], ["3", "z"]],
            CsvParser.Parse(Encoding.UTF8.GetString(outputs[1].ToArray())));
    }

    [Fact]
    public void Split_without_repeating_headers_keeps_header_in_first_chunk()
    {
        var outputs = new List<MemoryStream>();
        var result = CsvFileOperations.SplitRows(
            ["id"], [["1"], ["2"], ["3"]], CsvOptions.Default,
            _ => { var output = new MemoryStream(); outputs.Add(output); return output; },
            rowsPerChunk: 2,
            repeatHeader: false,
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(new CsvSplitResult(2, 3), result);
        Assert.Equal([["id"], ["1"], ["2"]], CsvParser.Parse(Encoding.UTF8.GetString(outputs[0].ToArray())));
        Assert.Equal([["3"]], CsvParser.Parse(Encoding.UTF8.GetString(outputs[1].ToArray())));
    }

    [Fact]
    public void Split_preserves_detected_utf16_encoding_and_lf_line_endings()
    {
        var encoding = new UnicodeEncoding(bigEndian: false, byteOrderMark: true);
        using var input = new MemoryStream([.. encoding.GetPreamble(), .. encoding.GetBytes("id;name\n1;Zoë")]);
        var outputs = new List<MemoryStream>();

        CsvFileOperations.Split(input, _ =>
        {
            var output = new MemoryStream();
            outputs.Add(output);
            return output;
        }, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Single(outputs);
        Assert.Equal(
            [.. encoding.GetPreamble(), .. encoding.GetBytes("id;name\n1;Zoë")],
            outputs[0].ToArray());
    }

    [Fact]
    public void Merge_emits_matching_header_once_and_combines_rows()
    {
        using var first = Utf8("id,name\r\n1,Alice\r\n");
        using var second = Utf8("id,name\r\n2,\"Bob, B\"\r\n");
        using var output = new MemoryStream();

        var result = CsvFileOperations.Merge([first, second], output, TestContext.Current.CancellationToken);

        Assert.Equal(new CsvMergeResult(2, 2), result);
        Assert.True(first.CanRead);
        Assert.True(second.CanRead);
        Assert.True(output.CanWrite);
        Assert.Equal(
            [["id", "name"], ["1", "Alice"], ["2", "Bob, B"]],
            CsvParser.Parse(Encoding.UTF8.GetString(output.ToArray())));
    }

    [Fact]
    public void Merge_rejects_mismatched_headers_before_writing()
    {
        using var first = Utf8("id,name\r\n1,Alice\r\n");
        using var second = Utf8("name,id\r\nBob,2\r\n");
        using var output = new MemoryStream();

        Assert.Throws<InvalidDataException>(() => CsvFileOperations.Merge([first, second], output, TestContext.Current.CancellationToken));
        Assert.Empty(output.ToArray());
    }

    [Fact]
    public void Export_view_writes_header_and_rows_in_supplied_display_order()
    {
        using var output = new MemoryStream();
        long count = CsvFileOperations.ExportView(
            output,
            ["name"],
            [["second"], ["first"]],
            CsvOptions.Default,
            TestContext.Current.CancellationToken);

        Assert.Equal(2, count);
        Assert.True(output.CanWrite);
        Assert.Equal(
            [["name"], ["second"], ["first"]],
            CsvParser.Parse(Encoding.UTF8.GetString(output.ToArray())));
    }

    private static MemoryStream Utf8(string text) => new(Encoding.UTF8.GetBytes(text));
}
