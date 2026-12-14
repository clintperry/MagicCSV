using MagicCSV.Core;

namespace MagicCSV.Core.Tests;

public class CellSearchTests
{
    private static readonly string[][] Grid =
    [
        ["Name", "City"],
        ["Ann", "Paris"],
        ["Bob", "London"],
        ["ann", "Rome"],
    ];

    private static string Cell(int row, int column) => Grid[row][column];

    [Fact]
    public void Plain_text_matches_anywhere_and_ignores_case_by_default()
    {
        var search = new CellSearch("an");

        Assert.True(search.IsMatch("Ann"));
        Assert.True(search.IsMatch("Joanna"));
        Assert.False(search.IsMatch("Bob"));
    }

    [Fact]
    public void Match_case_and_entire_cell_narrow_the_search()
    {
        Assert.False(new CellSearch("ann", new CellSearchOptions(MatchCase: true)).IsMatch("Ann"));
        Assert.False(new CellSearch("an", new CellSearchOptions(EntireCell: true)).IsMatch("Ann"));
        Assert.True(new CellSearch("ann", new CellSearchOptions(EntireCell: true)).IsMatch("Ann"));
    }

    [Fact]
    public void Plain_text_treats_regex_characters_literally()
    {
        Assert.True(new CellSearch("a.b").IsMatch("a.b"));
        Assert.False(new CellSearch("a.b").IsMatch("axb"));
        Assert.True(new CellSearch("a.b", new CellSearchOptions(UseRegex: true)).IsMatch("axb"));
    }

    [Fact]
    public void Regex_entire_cell_anchors_the_whole_pattern()
    {
        var search = new CellSearch("a|b", new CellSearchOptions(EntireCell: true, UseRegex: true));

        Assert.True(search.IsMatch("b"));
        Assert.False(search.IsMatch("ab"));
    }

    [Fact]
    public void Find_next_searches_by_rows_and_wraps_around()
    {
        var search = new CellSearch("ann", new CellSearchOptions(EntireCell: true));

        Assert.Equal((1, 0), search.FindNext(Cell, 4, 2, 0, 0));
        Assert.Equal((3, 0), search.FindNext(Cell, 4, 2, 1, 0));
        Assert.Equal((1, 0), search.FindNext(Cell, 4, 2, 3, 0));
    }

    [Fact]
    public void Find_previous_goes_backwards_and_wraps()
    {
        var search = new CellSearch("ann", new CellSearchOptions(EntireCell: true));

        Assert.Equal((3, 0), search.FindNext(Cell, 4, 2, 1, 0, forward: false));
        Assert.Equal((1, 0), search.FindNext(Cell, 4, 2, 3, 0, forward: false));
    }

    [Fact]
    public void Find_next_returns_the_start_cell_when_it_is_the_only_match()
    {
        var search = new CellSearch("Rome");

        Assert.Equal((3, 1), search.FindNext(Cell, 4, 2, 3, 1));
        Assert.Null(new CellSearch("Tokyo").FindNext(Cell, 4, 2, 0, 0));
    }

    [Fact]
    public void Count_reports_matches_and_the_position_of_a_cell()
    {
        var search = new CellSearch("o");

        Assert.Equal((3, 2), search.Count(Cell, 4, 2, 2, 1));
        Assert.Equal((3, 0), search.Count(Cell, 4, 2, 0, 0));
    }

    [Fact]
    public void Rejects_empty_text_and_invalid_regex()
    {
        Assert.Throws<ArgumentException>(() => new CellSearch(""));
        Assert.ThrowsAny<ArgumentException>(() => new CellSearch("(", new CellSearchOptions(UseRegex: true)));
    }
}
