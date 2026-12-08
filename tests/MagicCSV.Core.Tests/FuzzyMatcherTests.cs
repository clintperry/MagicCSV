using MagicCSV.Core;

namespace MagicCSV.Core.Tests;

public class FuzzyMatcherTests
{
    [Fact]
    public void Matches_subsequences_without_case_sensitivity()
    {
        Assert.NotNull(FuzzyMatcher.Score("srt", "Sort"));
        Assert.NotNull(FuzzyMatcher.Score("fr", "Find and Replace"));
        Assert.Null(FuzzyMatcher.Score("sz", "Sort"));
    }

    [Fact]
    public void Prefers_compact_prefix_matches()
    {
        Assert.True(FuzzyMatcher.Score("sav", "Save") < FuzzyMatcher.Score("sav", "Quick Save"));
    }
}
