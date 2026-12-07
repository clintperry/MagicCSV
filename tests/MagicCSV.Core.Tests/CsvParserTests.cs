using MagicCSV.Core;

namespace MagicCSV.Core.Tests;

public class CsvParserTests
{
    [Fact]
    public void Parses_simple_records()
    {
        var rows = CsvParser.Parse("a,b,c\r\n1,2,3");
        Assert.Equal(2, rows.Count);
        Assert.Equal(["a", "b", "c"], rows[0]);
        Assert.Equal(["1", "2", "3"], rows[1]);
    }

    [Fact]
    public void Handles_quoted_fields_with_delimiters_quotes_and_newlines()
    {
        var rows = CsvParser.Parse("\"x,y\",\"say \"\"hi\"\"\",\"line1\nline2\"\n");
        Assert.Single(rows);
        Assert.Equal(["x,y", "say \"hi\"", "line1\nline2"], rows[0]);
    }

    [Fact]
    public void Keeps_empty_fields()
    {
        var rows = CsvParser.Parse("a,,c\n,,");
        Assert.Equal(["a", "", "c"], rows[0]);
        Assert.Equal(["", "", ""], rows[1]);
    }

    [Fact]
    public void Trailing_newline_does_not_add_a_record()
    {
        Assert.Single(CsvParser.Parse("a,b\n"));
    }

    [Theory]
    [InlineData("a,b,c\n1,2,3", ',')]
    [InlineData("a;b;c\n1;2;3", ';')]
    [InlineData("a\tb\tc\n1\t2\t3", '\t')]
    [InlineData("a|b\n1|2", '|')]
    public void Detects_delimiter(string sample, char expected)
    {
        Assert.Equal(expected, CsvParser.DetectDelimiter(sample));
    }

    [Fact]
    public void Uses_custom_delimiter()
    {
        var rows = CsvParser.Parse("a;\"b;c\"", new CsvOptions { Delimiter = ';' });
        Assert.Equal(["a", "b;c"], rows[0]);
    }
}
