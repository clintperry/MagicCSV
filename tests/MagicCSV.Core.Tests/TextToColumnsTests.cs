using MagicCSV.Core;

namespace MagicCSV.Core.Tests;

public class TextToColumnsTests
{
    [Fact]
    public void Splits_on_any_delimiter()
    {
        var options = new TextToColumnsOptions { Delimiters = [',', ';'] };
        Assert.Equal(["a", "b", "c"], TextToColumns.Split("a,b;c", options));
    }

    [Fact]
    public void Keeps_empty_fields_by_default()
    {
        var options = new TextToColumnsOptions { Delimiters = [' '] };
        Assert.Equal(["a", "", "b"], TextToColumns.Split("a  b", options));
    }

    [Fact]
    public void Treats_consecutive_delimiters_as_one()
    {
        var options = new TextToColumnsOptions { Delimiters = [' '], TreatConsecutiveDelimitersAsOne = true };
        Assert.Equal(["a", "b"], TextToColumns.Split("  a   b ", options));
    }

    [Fact]
    public void Honors_text_qualifier()
    {
        var options = new TextToColumnsOptions { Delimiters = [','] };
        Assert.Equal(["Smith, John", "say \"hi\"", "x"], TextToColumns.Split("\"Smith, John\",\"say \"\"hi\"\"\",x", options));
    }

    [Fact]
    public void No_qualifier_splits_inside_quotes()
    {
        var options = new TextToColumnsOptions { Delimiters = [','], TextQualifier = null };
        Assert.Equal(["\"a", "b\""], TextToColumns.Split("\"a,b\"", options));
    }

    [Fact]
    public void Fixed_width_splits_at_breaks()
    {
        var options = new TextToColumnsOptions { Mode = SplitMode.FixedWidth, ColumnBreaks = [8, 3] };
        Assert.Equal(["abc", "defgh", "ij"], TextToColumns.Split("abcdefghij", options));
        Assert.Equal(["ab"], TextToColumns.Split("ab", options));
    }

    [Fact]
    public void Trim_option_trims_pieces()
    {
        var options = new TextToColumnsOptions { Mode = SplitMode.FixedWidth, ColumnBreaks = [4], TrimWhitespace = true };
        Assert.Equal(["ab", "cd"], TextToColumns.Split("ab  cd  ", options));
    }

    [Fact]
    public void Apply_inserts_columns_without_overwriting_neighbors()
    {
        var doc = CsvDocument.FromText("Name,Age\nJohn Smith,30\nCher,70\nA B C,1");
        int added = TextToColumns.Apply(doc, 0, new TextToColumnsOptions { Delimiters = [' '] });

        Assert.Equal(2, added);
        Assert.Equal(["Name", "Name (2)", "Name (3)", "Age"], doc.Headers);
        Assert.Equal(["John", "Smith", "", "30"], doc.Rows[0]);
        Assert.Equal(["Cher", "", "", "70"], doc.Rows[1]);
        Assert.Equal(["A", "B", "C", "1"], doc.Rows[2]);
    }

    [Fact]
    public void Apply_can_split_header()
    {
        var doc = CsvDocument.FromText("First Last,Age\nJohn Smith,30");
        TextToColumns.Apply(doc, 0, new TextToColumnsOptions { Delimiters = [' '] }, splitHeader: true);
        Assert.Equal(["First", "Last", "Age"], doc.Headers);
    }

    [Fact]
    public void Apply_keeps_row_list_instances()
    {
        var doc = CsvDocument.FromText("a\nx-y");
        var row = doc.Rows[0];
        TextToColumns.Apply(doc, 0, new TextToColumnsOptions { Delimiters = ['-'] });
        Assert.Same(row, doc.Rows[0]);
        Assert.Equal(["x", "y"], row);
    }
}
