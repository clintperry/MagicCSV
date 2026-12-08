using System.Globalization;
using MagicCSV.Core;

namespace MagicCSV.Core.Tests;

public class CsvTableOperationsTests
{
    [Fact]
    public void Trim_column_removes_surrounding_whitespace_only()
    {
        var document = CsvDocument.FromText("name,notes\n  Alice  , keep \n\t,\n");

        int changed = CsvTableOperations.TrimColumn(document, 0);

        Assert.Equal(2, changed);
        Assert.Equal("Alice", document.Rows[0][0]);
        Assert.Equal(" keep ", document.Rows[0][1]);
        Assert.Equal("", document.Rows[1][0]);
    }

    [Theory]
    [InlineData(CsvTextCase.Upper, "ÉCOLE DES ARTS")]
    [InlineData(CsvTextCase.Lower, "école des arts")]
    [InlineData(CsvTextCase.Title, "École Des Arts")]
    public void Change_column_case_converts_values(CsvTextCase textCase, string expected)
    {
        var document = CsvDocument.FromText("name\nÉcole des arts\n");

        int changed = CsvTableOperations.ChangeColumnCase(document, 0, textCase, CultureInfo.InvariantCulture);

        Assert.Equal(1, changed);
        Assert.Equal(expected, document.Rows[0][0]);
    }

    [Fact]
    public void Merge_columns_keeps_table_order_and_removes_selected_columns()
    {
        var document = CsvDocument.FromText("first,middle,last,keep\nA,,C,x\nD,E,F,y\n");

        int removed = CsvTableOperations.MergeColumns(document, [2, 0], " / ");

        Assert.Equal(1, removed);
        Assert.Equal(["first", "middle", "keep"], document.Headers);
        Assert.Equal(["A / C", "", "x"], document.Rows[0]);
        Assert.Equal(["D / F", "E", "y"], document.Rows[1]);
    }

    [Fact]
    public void Remove_duplicate_rows_matches_selected_columns_and_keeps_first()
    {
        var document = CsvDocument.FromText("id,name,detail\n1,Alice,x\n1,Alice,y\n2,Alice,x\n1,Alice,x\n");

        int removed = CsvTableOperations.RemoveDuplicateRows(document, [0, 1]);

        Assert.Equal(2, removed);
        Assert.Equal([["1", "Alice", "x"], ["2", "Alice", "x"]], document.Rows);
    }

    [Fact]
    public void Transpose_includes_headers_as_the_first_transposed_row()
    {
        var document = CsvDocument.FromText("name,age\nAlice,30\nBob,40\n");

        bool changed = CsvTableOperations.Transpose(document);

        Assert.True(changed);
        Assert.Equal(["name", "Alice", "Bob"], document.Headers);
        Assert.Equal([["age", "30", "40"]], document.Rows);
    }

    [Fact]
    public void Transpose_without_headers_transposes_data_only()
    {
        var document = CsvDocument.FromText("a,b\nc,d\n", new CsvOptions { HasHeader = false });

        bool changed = CsvTableOperations.Transpose(document);

        Assert.True(changed);
        Assert.Equal(["A", "B"], document.Headers);
        Assert.Equal([["a", "c"], ["b", "d"]], document.Rows);
    }

    [Fact]
    public void Transpose_header_only_table_retains_each_original_header_as_a_row()
    {
        var document = CsvDocument.FromText("a,b,c\n");

        CsvTableOperations.Transpose(document);

        Assert.Equal(["a"], document.Headers);
        Assert.Equal([["b"], ["c"]], document.Rows);
    }
}
