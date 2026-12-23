using MagicCSV.Core;

namespace MagicCSV.Core.Tests;

public class FilterChecklistTests
{
    private static string[] CheckedValues(FilterChecklist list) =>
        [.. list.Items.Where(i => i.IsChecked).Select(i => i.Value)];

    [Fact]
    public void Search_ShowsAndChecksExactlyTheMatches()
    {
        var list = new FilterChecklist(["Apple", "Grape", "Pear"], null);

        list.Search(" AP ");

        Assert.Equal(["Apple", "Grape"], list.Visible.Select(i => i.Value));
        Assert.Equal(["Apple", "Grape"], CheckedValues(list));
        Assert.Equal(2, list.CheckedCount);
        Assert.True(list.VisibleChecked);
        Assert.Equal(["Apple", "Grape"], list.BuildFilter());
    }

    [Fact]
    public void Search_ChangingTheTermRechecksFromAllValues()
    {
        var list = new FilterChecklist(["Apple", "Grape", "Pear"], null);

        list.Search("apple");
        list.Search("pea");

        Assert.Equal(["Pear"], CheckedValues(list));
    }

    [Fact]
    public void Search_ClearingTheTermShowsEverythingAndKeepsTheChecks()
    {
        var list = new FilterChecklist(["Apple", "Grape", "Pear"], null);

        list.Search("pear");
        list.Search("");

        Assert.Equal(3, list.Visible.Count);
        Assert.Equal(["Pear"], CheckedValues(list));
        Assert.Null(list.VisibleChecked);
    }

    [Fact]
    public void Search_NoMatchesUnchecksEverything()
    {
        var list = new FilterChecklist(["Apple", "Pear"], null);

        list.Search("zzz");

        Assert.Empty(list.Visible);
        Assert.Equal(0, list.CheckedCount);
        Assert.False(list.VisibleChecked);
    }

    [Fact]
    public void Search_FindsBlanksByTheirLabel()
    {
        var list = new FilterChecklist(["Apple", ""], null);

        list.Search("blank");

        Assert.Equal([""], list.BuildFilter());
    }

    [Fact]
    public void StartsFromTheCurrentFilter()
    {
        var list = new FilterChecklist(["Apple", "Pear"], new HashSet<string> { "Pear" });

        Assert.Equal(["Pear"], list.BuildFilter());
        Assert.Null(list.VisibleChecked);
    }

    [Fact]
    public void BuildFilter_IsNullWhenEverythingIsChecked() =>
        Assert.Null(new FilterChecklist(["Apple", "Pear"], null).BuildFilter());

    [Fact]
    public void SetVisibleChecked_OnlyTouchesTheMatches()
    {
        var list = new FilterChecklist(["Apple", "Grape", "Pear"], null);
        list.Search("ap");

        list.SetVisibleChecked(false);
        Assert.Equal(0, list.CheckedCount);

        list.SetVisibleChecked(true);
        Assert.Equal(["Apple", "Grape"], CheckedValues(list));
    }

    [Fact]
    public void ItemChange_UpdatesTheCountsAndNotifiesTheRow()
    {
        var list = new FilterChecklist(["Apple", "Pear"], null);
        int changes = 0, rowChanges = 0;
        list.Changed += () => changes++;
        list.Items[0].PropertyChanged += (_, _) => rowChanges++;

        list.Items[0].IsChecked = false;

        Assert.Equal(1, changes);
        Assert.Equal(1, rowChanges);
        Assert.Equal(1, list.CheckedCount);
        Assert.Null(list.VisibleChecked);
    }

    /// <summary>
    /// Every check mark used to recount the whole list, which froze typing for a minute on a column
    /// with 150,000 distinct values. Each operation must report its changes once.
    /// </summary>
    [Fact]
    public void LargeLists_ReportEachSearchAndSelectAllOnce()
    {
        var list = new FilterChecklist([.. Enumerable.Range(0, 150_000).Select(i => $"Value {i}")], null);
        int changes = 0;
        list.Changed += () => changes++;

        list.Search("9");
        list.SetVisibleChecked(false);
        list.Search("99");

        Assert.Equal(3, changes);
        Assert.Equal(list.Visible.Count, list.CheckedCount);
    }
}
