using MagicCSV.Core;

namespace MagicCSV.Core.Tests;

public class GridViewStateTests
{
    private static readonly List<IReadOnlyList<string>> Rows =
    [
        ["banana", "10", "x"],
        ["apple", "9", "y"],
        ["", "100", "x"],
        ["Cherry", "abc", "y"],
        ["apple", "2", "x"],
    ];

    [Fact]
    public void No_filters_or_sort_keeps_file_order()
    {
        Assert.Equal([0, 1, 2, 3, 4], new GridViewState().Apply(Rows));
    }

    [Fact]
    public void Filter_keeps_only_allowed_values()
    {
        var state = new GridViewState();
        state.SetFilter(0, ["apple"]);
        Assert.Equal([1, 4], state.Apply(Rows));
    }

    [Fact]
    public void Filters_on_multiple_columns_combine()
    {
        var state = new GridViewState();
        state.SetFilter(0, ["apple", ""]);
        state.SetFilter(2, ["x"]);
        Assert.Equal([2, 4], state.Apply(Rows));
    }

    [Fact]
    public void Sort_numbers_numerically_before_text_with_blanks_last()
    {
        var state = new GridViewState { Sort = new SortSpec(1, SortDirection.Ascending) };
        Assert.Equal([4, 1, 0, 2, 3], state.Apply(Rows));
    }

    [Fact]
    public void Sort_text_case_insensitively_blanks_last_even_descending()
    {
        var state = new GridViewState { Sort = new SortSpec(0, SortDirection.Descending) };
        Assert.Equal([3, 0, 1, 4, 2], state.Apply(Rows));
    }

    [Fact]
    public void Sort_is_stable_for_equal_values()
    {
        var state = new GridViewState { Sort = new SortSpec(2, SortDirection.Ascending) };
        Assert.Equal([0, 2, 4, 1, 3], state.Apply(Rows));
    }

    [Fact]
    public void Sorts_by_multiple_columns_in_priority_order()
    {
        var state = new GridViewState();
        state.SetSorts([new SortSpec(0, SortDirection.Ascending), new SortSpec(1, SortDirection.Descending)]);

        Assert.Equal([1, 4, 0, 3, 2], state.Apply(Rows));
        Assert.Equal(SortDirection.Descending, state.SortDirectionOf(1));
    }

    [Fact]
    public void DistinctValues_ignores_own_filter_but_respects_others()
    {
        var state = new GridViewState();
        state.SetFilter(0, ["apple"]);
        state.SetFilter(2, ["x"]);
        Assert.Equal(["", "apple", "banana"], state.DistinctValues(Rows, 0).OrderBy(v => v).ToList());
        Assert.Equal(["apple", "banana", ""], state.DistinctValues(Rows, 0));
    }

    [Fact]
    public void SortedOrder_ignores_filters()
    {
        var state = new GridViewState { Sort = new SortSpec(0, SortDirection.Ascending) };
        state.SetFilter(0, ["apple"]);
        Assert.Equal([1, 4, 0, 3, 2], state.SortedOrder(Rows));
    }

    [Fact]
    public void Column_insert_and_remove_shift_filters_and_sort()
    {
        var state = new GridViewState { Sort = new SortSpec(2, SortDirection.Ascending) };
        state.SetFilter(1, ["9"]);

        state.ColumnInserted(0);
        Assert.True(state.IsFiltered(2));
        Assert.Equal(3, state.Sort!.Column);

        state.ColumnRemoved(2);
        Assert.False(state.HasFilters);
        Assert.Equal(2, state.Sort!.Column);

        state.ColumnRemoved(2);
        Assert.Null(state.Sort);
    }

    [Fact]
    public void Column_insert_and_remove_remap_all_sort_levels()
    {
        var state = new GridViewState();
        state.SetSorts([new SortSpec(1, SortDirection.Ascending), new SortSpec(3, SortDirection.Descending)]);

        state.ColumnInserted(2);
        Assert.Equal([new SortSpec(1, SortDirection.Ascending), new SortSpec(4, SortDirection.Descending)], state.Sorts);

        state.ColumnRemoved(1);
        Assert.Equal([new SortSpec(3, SortDirection.Descending)], state.Sorts);
    }

    [Fact]
    public void Document_reorder_applies_permutation()
    {
        var doc = CsvDocument.FromText("h\nb\na\nc");
        doc.ReorderRows([1, 0, 2]);
        Assert.Equal(["a", "b", "c"], doc.Rows.Select(r => r[0]));
        Assert.Throws<ArgumentException>(() => doc.ReorderRows([0, 0, 1]));
    }
}
