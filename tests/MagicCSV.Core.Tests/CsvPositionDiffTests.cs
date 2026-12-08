using MagicCSV.Core;

namespace MagicCSV.Core.Tests;

public class CsvPositionDiffTests
{
    [Fact]
    public void Compares_cells_and_headers_by_position()
    {
        string[][] leftRows = [["1", "Alice"], ["2", "Bob"]];
        string[][] rightRows = [["1", "Alice"], ["2", "Robert"]];
        var diff = CreateDiff(["id", "name"], leftRows, ["id", "person"], rightRows);

        Assert.False(diff.IsHeaderDifferent(0));
        Assert.True(diff.IsHeaderDifferent(1));
        Assert.False(diff.IsCellDifferent(0, 1));
        Assert.True(diff.IsCellDifferent(1, 1));
        Assert.False(diff.IsCellDifferent(1, 2));
    }

    [Fact]
    public void Marks_added_rows_and_columns()
    {
        string[][] leftRows = [["1"]];
        string[][] rightRows = [["1", "extra"], ["2", "new"]];
        var diff = CreateDiff(["id"], leftRows, ["id", "note"], rightRows);

        Assert.True(diff.IsHeaderDifferent(1));
        Assert.True(diff.IsCellDifferent(0, 1));
        Assert.True(diff.IsRowAddedOrRemoved(1));
        Assert.True(diff.IsCellDifferent(1, 0));
        Assert.False(diff.IsRowAddedOrRemoved(0));
    }

    [Fact]
    public void Reports_pending_source_rows_without_claiming_they_match()
    {
        var diff = new CsvPositionDiff(1, 1, ["id"], (_, _) => null, 1, 1, ["id"], (_, _) => "value");

        Assert.Null(diff.IsCellDifferent(0, 0));
    }

    private static CsvPositionDiff CreateDiff(
        IReadOnlyList<string> leftHeaders,
        string[][] leftRows,
        IReadOnlyList<string> rightHeaders,
        string[][] rightRows) =>
        new(
            leftRows.Length,
            leftHeaders.Count,
            leftHeaders,
            (row, column) => leftRows[row][column],
            rightRows.Length,
            rightHeaders.Count,
            rightHeaders,
            (row, column) => rightRows[row][column]);
}
