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

    [Fact]
    public void Detects_quote_character_and_line_ending_without_confusing_quoted_content()
    {
        var options = CsvParser.DetectOptions("name;note\nAlice;'has;separator'\nBob;'line1\nline2'");

        Assert.Equal(';', options.Delimiter);
        Assert.Equal('\'', options.Quote);
        Assert.Equal("\n", options.NewLine);
        Assert.Equal(["Alice", "has;separator"], CsvParser.Parse("Alice;'has;separator'", options)[0]);
    }

    [Fact]
    public void Detects_crlf_even_when_quoted_fields_contain_lf()
    {
        var options = CsvParser.DetectOptions("name,note\r\nAlice,\"line1\nline2\"\r\nBob,ok");

        Assert.Equal(',', options.Delimiter);
        Assert.Equal('"', options.Quote);
        Assert.Equal("\r\n", options.NewLine);
    }

    [Fact]
    public void Recovers_rows_after_an_unclosed_quote()
    {
        var rows = CsvParser.Parse("name,note\nAlice,\"unfinished\nBob,ok\nCarol,also,extra");

        Assert.Equal([["name", "note"], ["Alice", "\"unfinished"], ["Bob", "ok"], ["Carol", "also", "extra"]], rows);
    }

    [Fact]
    public void Recovers_unclosed_quotes_after_escaped_quotes_and_crlf()
    {
        var rows = CsvParser.Parse("name,note\r\nAlice,\"say \"\"hi\"\"\"\r\nBob,\"unfinished\r\nCarol,ok");

        Assert.Equal([["name", "note"], ["Alice", "say \"hi\""], ["Bob", "\"unfinished"], ["Carol", "ok"]], rows);
    }

    [Fact]
    public void Treats_unescaped_quotes_inside_a_quoted_value_as_text()
    {
        var rows = CsvParser.Parse("name,note\nAlice,\"He said \"hello\" today\"");

        Assert.Equal(["Alice", "He said \"hello\" today"], rows[1]);
    }
}
