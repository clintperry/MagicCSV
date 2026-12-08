using MagicCSV.Core;

namespace MagicCSV.Core.Tests;

public class ColumnFilterTests
{
    private static bool Test(FilterOperator op, string value, string cell) =>
        new FilterCondition(op, value).Build()(cell);

    [Theory]
    [InlineData(FilterOperator.Equals, "apple", "Apple", true)]
    [InlineData(FilterOperator.Equals, "apple", "apples", false)]
    [InlineData(FilterOperator.Equals, "a*e", "apple", true)]
    [InlineData(FilterOperator.Equals, "?pple", "apple", true)]
    [InlineData(FilterOperator.Equals, "1", "1.0", true)]
    [InlineData(FilterOperator.Equals, "", "", true)]
    [InlineData(FilterOperator.Equals, "a~*", "a*", true)]
    [InlineData(FilterOperator.Equals, "a~*", "ab", false)]
    [InlineData(FilterOperator.DoesNotEqual, "apple", "pear", true)]
    [InlineData(FilterOperator.DoesNotEqual, "apple", "APPLE", false)]
    [InlineData(FilterOperator.BeginsWith, "ap", "Apple", true)]
    [InlineData(FilterOperator.BeginsWith, "pl", "apple", false)]
    [InlineData(FilterOperator.DoesNotBeginWith, "ap", "pear", true)]
    [InlineData(FilterOperator.EndsWith, "LE", "apple", true)]
    [InlineData(FilterOperator.DoesNotEndWith, "le", "apple", false)]
    [InlineData(FilterOperator.Contains, "pp", "apple", true)]
    [InlineData(FilterOperator.Contains, "p*e", "grape", true)]
    [InlineData(FilterOperator.Contains, "(1)", "item (1)", true)]
    [InlineData(FilterOperator.DoesNotContain, "pp", "pear", true)]
    [InlineData(FilterOperator.DoesNotContain, "pp", "apple", false)]
    public void Text_operators_match_like_excel(FilterOperator op, string value, string cell, bool expected) =>
        Assert.Equal(expected, Test(op, value, cell));

    [Theory]
    [InlineData(FilterOperator.GreaterThan, "10", "9", false)]
    [InlineData(FilterOperator.GreaterThan, "10", "100", true)]
    [InlineData(FilterOperator.GreaterThanOrEqual, "10", "10.0", true)]
    [InlineData(FilterOperator.LessThan, "10", "-5", true)]
    [InlineData(FilterOperator.LessThanOrEqual, "2.5", "2.5", true)]
    [InlineData(FilterOperator.GreaterThan, "10", "abc", false)]
    [InlineData(FilterOperator.GreaterThan, "10", "", false)]
    [InlineData(FilterOperator.GreaterThan, "b", "C", true)]
    [InlineData(FilterOperator.LessThan, "b", "a", true)]
    public void Comparisons_are_numeric_for_numbers(FilterOperator op, string value, string cell, bool expected) =>
        Assert.Equal(expected, Test(op, value, cell));

    [Fact]
    public void And_and_or_combine_conditions()
    {
        var and = new ConditionFilter(new(FilterOperator.BeginsWith, "a"), new(FilterOperator.EndsWith, "e"), MatchAll: true).Prepare([]);
        Assert.True(and("apple"));
        Assert.False(and("apricot"));

        var or = new ConditionFilter(new(FilterOperator.Equals, "x"), new(FilterOperator.Equals, "y"), MatchAll: false).Prepare([]);
        Assert.True(or("Y"));
        Assert.False(or("z"));
    }

    [Fact]
    public void Empty_second_condition_is_ignored()
    {
        var filter = new ConditionFilter(new(FilterOperator.Contains, "a"), new(FilterOperator.Contains, ""), MatchAll: false).Prepare([]);
        Assert.False(filter("xyz"));
    }

    [Fact]
    public void Regex_conditions_match_case_insensitively()
    {
        Assert.True(Test(FilterOperator.MatchesRegex, @"^item-\d+$", "ITEM-42"));
        Assert.False(Test(FilterOperator.MatchesRegex, @"^item-\d+$", "item-x"));
        Assert.True(Test(FilterOperator.DoesNotMatchRegex, @"^item-\d+$", "item-x"));
    }

    [Fact]
    public void Invalid_regex_condition_is_rejected_when_prepared()
    {
        Assert.ThrowsAny<ArgumentException>(() => new FilterCondition(FilterOperator.MatchesRegex, "[").Build());
    }

    [Fact]
    public void Between_is_inclusive()
    {
        var between = ConditionFilter.Between("5", "10").Prepare([]);
        Assert.True(between("5"));
        Assert.True(between("10"));
        Assert.False(between("10.5"));
        Assert.False(between("4"));
    }

    private static readonly string[] Numbers = ["5", "1", "9", "3", "9", "x", "", "7"];

    [Fact]
    public void Top_items_include_ties()
    {
        var top2 = new TopFilter(2).Prepare(Numbers);
        Assert.Equal(["9", "9"], Numbers.Where(top2));
        var top3 = new TopFilter(3).Prepare(Numbers);
        Assert.Equal(["9", "9", "7"], Numbers.Where(top3));
    }

    [Fact]
    public void Bottom_items_and_percent()
    {
        var bottom2 = new TopFilter(2, Top: false).Prepare(Numbers);
        Assert.Equal(["1", "3"], Numbers.Where(bottom2));
        var top50pct = new TopFilter(50, Percent: true).Prepare(Numbers); // 6 numbers → 3 items
        Assert.Equal(["9", "9", "7"], Numbers.Where(top50pct));
    }

    [Fact]
    public void Above_and_below_average_ignore_text()
    {
        // numbers 5,1,9,3,9,7 → average 5.67
        Assert.Equal(["9", "9", "7"], Numbers.Where(new AverageFilter(Above: true).Prepare(Numbers)));
        Assert.Equal(["5", "1", "3"], Numbers.Where(new AverageFilter(Above: false).Prepare(Numbers)));
    }

    [Fact]
    public void GridViewState_applies_condition_and_top_filters()
    {
        List<IReadOnlyList<string>> rows = [["a", "10"], ["b", "30"], ["c", "20"], ["bb", "5"]];
        var state = new GridViewState();
        state.SetFilter(0, new ConditionFilter(new(FilterOperator.BeginsWith, "b")));
        Assert.Equal([1, 3], state.Apply(rows));

        state.SetFilter(1, new TopFilter(1));
        Assert.Equal([1], state.Apply(rows));

        // Distinct values for column 0 respect the other column's filter only.
        Assert.Equal(["b"], state.DistinctValues(rows, 0));
    }

    [Fact]
    public void Descriptions_read_like_excel()
    {
        Assert.Equal("contains \"inc\"", new ConditionFilter(new(FilterOperator.Contains, "inc")).Describe());
        Assert.Equal("is greater than or equal to \"5\" and is less than or equal to \"10\"", ConditionFilter.Between("5", "10").Describe());
        Assert.Equal("top 10 items", new TopFilter(10).Describe());
        Assert.Equal("below average", new AverageFilter(false).Describe());
    }
}
