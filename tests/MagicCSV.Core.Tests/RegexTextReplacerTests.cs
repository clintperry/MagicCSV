using MagicCSV.Core;

namespace MagicCSV.Core.Tests;

public class RegexTextReplacerTests
{
    [Fact]
    public void Replaces_matches_and_supports_capture_groups()
    {
        var replacer = new RegexTextReplacer(@"([A-Z]+)-(\d+)", "$2:$1");

        Assert.Equal("42:ITEM and 7:ROW", replacer.Replace("ITEM-42 and ROW-7"));
    }

    [Fact]
    public void Ignore_case_is_optional()
    {
        var sensitive = new RegexTextReplacer("cat", "dog");
        var insensitive = new RegexTextReplacer("cat", "dog", ignoreCase: true);

        Assert.Equal("Cat", sensitive.Replace("Cat"));
        Assert.Equal("dog", insensitive.Replace("Cat"));
    }

    [Fact]
    public void Rejects_an_empty_pattern()
    {
        Assert.Throws<ArgumentException>(() => new RegexTextReplacer("", "replace"));
    }
}
