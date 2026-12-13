using MagicCSV.Core;

namespace MagicCSV.Core.Tests;

public class FillSeriesTests
{
    [Theory]
    [InlineData("1", 1, "2")]
    [InlineData("9", 1, "10")]
    [InlineData("-3", 1, "-2")]
    [InlineData("1.50", 1, "2.50")]
    [InlineData("0.5", 2, "2.5")]
    [InlineData("Item 9", 1, "Item 10")]
    [InlineData("A007", 1, "A008")]
    [InlineData("007", 1, "008")]
    [InlineData("v1.9", 1, "v1.10")]
    [InlineData("Item 3", -1, "Item 2")]
    [InlineData("Item 1", -2, "Item 1")]
    [InlineData("hello", 5, "hello")]
    [InlineData("", 3, "")]
    [InlineData("12345678901234567890123", 1, "12345678901234567890124")]
    public void Offset_steps_numbers_and_trailing_numbers(string seed, long steps, string expected) =>
        Assert.Equal(expected, FillSeries.Offset(seed, steps));

    [Theory]
    [InlineData("42", true)]
    [InlineData("Row 1", true)]
    [InlineData("abc", false)]
    [InlineData("", false)]
    [InlineData("1a", false)]
    public void CanIncrement_detects_numeric_endings(string value, bool expected) =>
        Assert.Equal(expected, FillSeries.CanIncrement(value));

    [Fact]
    public void Generate_series_counts_up()
    {
        Assert.Equal(["Item 2", "Item 3", "Item 4"], FillSeries.Generate("Item 1", 3, FillMode.Series));
    }

    [Fact]
    public void Generate_series_counts_down_when_filling_up()
    {
        Assert.Equal(["4", "3"], FillSeries.Generate("5", 2, FillMode.Series, direction: -1));
    }

    [Fact]
    public void Generate_copy_repeats_the_seed()
    {
        Assert.Equal(["7", "7", "7"], FillSeries.Generate("7", 3, FillMode.Copy));
    }

    private static List<IReadOnlyList<string>> Table(params string[][] rows) => [.. rows];

    [Fact]
    public void FindFillDownEnd_follows_left_neighbor()
    {
        var rows = Table(["a", "1"], ["b", ""], ["c", ""], ["", ""], ["e", ""]);
        Assert.Equal(2, FillSeries.FindFillDownEnd(rows, 0, 1));
    }

    [Fact]
    public void FindFillDownEnd_falls_back_to_right_neighbor()
    {
        var rows = Table(["1", "x"], ["", "y"], ["", "z"], ["", "w"]);
        Assert.Equal(3, FillSeries.FindFillDownEnd(rows, 0, 0));
    }

    [Fact]
    public void FindFillDownEnd_returns_start_when_no_adjacent_data()
    {
        var rows = Table(["1", ""], ["", ""], ["", ""]);
        Assert.Equal(0, FillSeries.FindFillDownEnd(rows, 0, 0));
    }

    [Fact]
    public void FindFillDownEnd_for_a_row_selection_uses_the_columns_beside_it()
    {
        // Columns 1 and 2 selected on row 0; column 0 has data down to row 3.
        var rows = Table(["a", "1", "x", ""], ["b", "", "", ""], ["c", "", "", ""], ["d", "", "", ""], ["", "", "", ""]);
        Assert.Equal(3, FillSeries.FindFillDownEnd(rows, 0, 1, 2));
    }

    [Fact]
    public void FindFillDownEnd_for_a_selection_falls_back_to_the_right_side()
    {
        var rows = Table(["1", "2", "k"], ["", "", "k"], ["", "", ""]);
        Assert.Equal(1, FillSeries.FindFillDownEnd(rows, 0, 0, 1));
    }
}
