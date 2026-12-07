using MagicCSV.Core;
using MagicCSV.Core.Formulas;

namespace MagicCSV.Core.Tests;

public class FormulaTests
{
    /// <summary>Sheet used by most tests (A1 is the first data row, below the header).</summary>
    private static CsvDocument Sheet() => CsvDocument.FromText(
        "name,email,code,amount\n" +
        "  john   smith  ,john.smith@example.com,007,12.50\n" +
        "Mary-Ann o'neil,mary@test.org,A-42-B,3\n" +
        ",,,\n");

    private static string Eval(string formula, CsvDocument? doc = null, int row = 5, int column = 5) =>
        new FormulaEngine(doc ?? Sheet()).Evaluate(formula, row, column).ToDisplayText();

    [Theory]
    [InlineData("=LEFT(\"Hello\",2)", "He")]
    [InlineData("=LEFT(\"Hello\")", "H")]
    [InlineData("=RIGHT(\"Hello\",3)", "llo")]
    [InlineData("=RIGHT(\"Hi\",10)", "Hi")]
    [InlineData("=MID(\"Hello world\",7,5)", "world")]
    [InlineData("=MID(\"Hello\",10,2)", "")]
    [InlineData("=LEN(\"Hello\")", "5")]
    [InlineData("=LEN(C1)", "3")]
    [InlineData("=LEN(D1)", "5")]
    [InlineData("=UPPER(\"abc\")", "ABC")]
    [InlineData("=LOWER(\"ABC\")", "abc")]
    [InlineData("=PROPER(\"hello WORLD 2nd-place o'neil\")", "Hello World 2Nd-Place O'Neil")]
    [InlineData("=TRIM(A1)", "john smith")]
    [InlineData("=SUBSTITUTE(\"a-b-c\",\"-\",\"/\")", "a/b/c")]
    [InlineData("=SUBSTITUTE(\"a-b-c\",\"-\",\"/\",2)", "a-b/c")]
    [InlineData("=SUBSTITUTE(\"a-b-c\",\"-\",\"/\",5)", "a-b-c")]
    [InlineData("=REPLACE(\"abcdef\",2,3,\"XY\")", "aXYef")]
    [InlineData("=REPT(\"ab\",3)", "ababab")]
    [InlineData("=CONCAT(\"a\",\"b\",1)", "ab1")]
    [InlineData("=CONCATENATE(\"a\",\"b\")", "ab")]
    [InlineData("=\"a\"&\"b\"&C1", "ab007")]
    [InlineData("=EXACT(\"a\",\"A\")", "FALSE")]
    [InlineData("=CLEAN(\"a\"&CHAR(10)&\"b\")", "ab")]
    [InlineData("=CODE(\"A\")", "65")]
    [InlineData("=CHAR(65)", "A")]
    [InlineData("=UNICODE(\"€\")", "8364")]
    [InlineData("=T(\"x\")&T(5)", "x")]
    public void Text_functions(string formula, string expected) => Assert.Equal(expected, Eval(formula));

    [Theory]
    [InlineData("=FIND(\"@\",B1)", "11")]
    [InlineData("=FIND(\"o\",\"foo boo\",4)", "6")]
    [InlineData("=FIND(\"O\",\"foo\")", "#VALUE!")]
    [InlineData("=SEARCH(\"O\",\"foo\")", "2")]
    [InlineData("=SEARCH(\"b?d\",\"a bad bid\")", "3")]
    [InlineData("=SEARCH(\"*@\",\"x@y\")", "1")]
    [InlineData("=SEARCH(\"~?\",\"what?\")", "5")]
    [InlineData("=LEFT(B1,FIND(\"@\",B1)-1)", "john.smith")]
    [InlineData("=MID(B1,FIND(\"@\",B1)+1,100)", "example.com")]
    [InlineData("=IFERROR(FIND(\"z\",\"abc\"),\"none\")", "none")]
    [InlineData("=IF(ISNUMBER(SEARCH(\"test\",B2)),\"yes\",\"no\")", "yes")]
    public void Find_and_search(string formula, string expected) => Assert.Equal(expected, Eval(formula));

    [Theory]
    [InlineData("=TEXTBEFORE(B1,\"@\")", "john.smith")]
    [InlineData("=TEXTAFTER(B1,\"@\")", "example.com")]
    [InlineData("=TEXTAFTER(\"a.b.c\",\".\",2)", "c")]
    [InlineData("=TEXTBEFORE(\"a.b.c\",\".\",-1)", "a.b")]
    [InlineData("=TEXTAFTER(\"a.b.c\",\".\",-1)", "c")]
    [InlineData("=TEXTBEFORE(\"abc\",\"-\")", "#N/A")]
    [InlineData("=TEXTBEFORE(\"abc\",\"-\",1,0,0,\"n/a\")", "n/a")]
    [InlineData("=TEXTBEFORE(\"abc\",\"-\",1,0,1)", "abc")]
    [InlineData("=TEXTAFTER(\"A-x\",\"a\",1,1)", "-x")]
    public void Text_before_and_after(string formula, string expected) => Assert.Equal(expected, Eval(formula));

    [Theory]
    [InlineData("=TEXTJOIN(\", \",TRUE,A1:A3)", "  john   smith  , Mary-Ann o'neil")]
    [InlineData("=TEXTJOIN(\"-\",FALSE,C1:C3)", "007-A-42-B-")]
    [InlineData("=CONCAT(C1:C2)", "007A-42-B")]
    [InlineData("=TEXTJOIN(\"|\",TRUE,C:C)", "007|A-42-B")]
    [InlineData("=COUNTA(A1:D3)", "8")]
    [InlineData("=SUM(D1:D3)", "15.5")]
    [InlineData("=D1*2", "25")]
    [InlineData("=D1+C1", "19.5")]
    public void Ranges(string formula, string expected) => Assert.Equal(expected, Eval(formula));

    [Theory]
    [InlineData("=REGEXTEST(B2,\"\\.org$\")", "TRUE")]
    [InlineData("=REGEXEXTRACT(C2,\"\\d+\")", "42")]
    [InlineData("=REGEXEXTRACT(\"abc\",\"\\d+\")", "#N/A")]
    [InlineData("=REGEXREPLACE(\"a1b22c333\",\"\\d+\",\"#\")", "a#b#c#")]
    [InlineData("=REGEXREPLACE(\"a1b22c333\",\"\\d+\",\"#\",2)", "a1b#c333")]
    [InlineData("=REGEXREPLACE(\"John Smith\",\"(\\w+) (\\w+)\",\"$2, $1\")", "Smith, John")]
    [InlineData("=REGEXTEST(\"ABC\",\"abc\",1)", "TRUE")]
    [InlineData("=REGEXTEST(\"ABC\",\"(\")", "#VALUE!")]
    public void Regex_functions(string formula, string expected) => Assert.Equal(expected, Eval(formula));

    [Theory]
    [InlineData("=TEXT(1234.5,\"#,##0.00\")", "1,234.50")]
    [InlineData("=TEXT(0.256,\"0.0%\")", "25.6%")]
    [InlineData("=TEXT(7,\"000\")", "007")]
    [InlineData("=TEXT(45292,\"yyyy-mm-dd\")", "2024-01-01")]
    [InlineData("=TEXT(\"2024-03-05\",\"mmm d, yyyy\")", "Mar 5, 2024")]
    [InlineData("=TEXT(0.75,\"h:mm AM/PM\")", "6:00 PM")]
    [InlineData("=TEXT(\"abc\",\"0.00\")", "abc")]
    [InlineData("=FIXED(1234.567,1)", "1,234.6")]
    [InlineData("=FIXED(1234.567,1,TRUE)", "1234.6")]
    [InlineData("=VALUE(\"1,234.5\")+1", "1235.5")]
    [InlineData("=VALUE(\"abc\")", "#VALUE!")]
    [InlineData("=NUMBERVALUE(\"1.234,5\",\",\",\".\")", "1234.5")]
    public void Number_formatting(string formula, string expected) => Assert.Equal(expected, Eval(formula));

    [Theory]
    [InlineData("=IF(C1=\"007\",\"match\",\"no\")", "match")]
    [InlineData("=IF(A3=\"\",\"empty\",\"full\")", "empty")]
    [InlineData("=IF(1>2,\"a\")", "FALSE")]
    [InlineData("=IFS(LEN(C2)>5,\"long\",TRUE,\"short\")", "long")]
    [InlineData("=SWITCH(C2,\"x\",1,\"A-42-B\",2,0)", "2")]
    [InlineData("=AND(TRUE,1=1)", "TRUE")]
    [InlineData("=OR(FALSE,\"a\"=\"A\")", "TRUE")]
    [InlineData("=NOT(ISBLANK(A1))", "TRUE")]
    [InlineData("=ISBLANK(A3)", "TRUE")]
    [InlineData("=ISTEXT(A1)", "TRUE")]
    [InlineData("=ISNUMBER(C1)", "TRUE")]
    [InlineData("=ISNA(NA())", "TRUE")]
    [InlineData("=1/0", "#DIV/0!")]
    [InlineData("=-2^2", "4")]
    [InlineData("=2+3*4", "14")]
    [InlineData("=50%", "0.5")]
    [InlineData("=\"a\"<\"B\"", "TRUE")]
    [InlineData("=ROUND(2.675,2)", "2.68")]
    [InlineData("=MOD(-3,2)", "1")]
    [InlineData("=ROW()", "6")]
    [InlineData("=COLUMN(C1)", "3")]
    public void Logic_and_operators(string formula, string expected) => Assert.Equal(expected, Eval(formula));

    [Theory]
    [InlineData("=NOPE(1)", "#NAME?")]
    [InlineData("=foo", "#NAME?")]
    [InlineData("=LEFT()", "#VALUE!")]
    [InlineData("=LEFT(\"a\",-1)", "#VALUE!")]
    [InlineData("=1+\"x\"", "#VALUE!")]
    [InlineData("=LEN(1/0)", "#DIV/0!")]
    [InlineData("=A3", "0")]
    [InlineData("=#REF!", "#REF!")]
    public void Errors_follow_excel(string formula, string expected) => Assert.Equal(expected, Eval(formula));

    [Theory]
    [InlineData("=LEFT(A1,2")]
    [InlineData("=== Notes ===")]
    [InlineData("=\"unterminated")]
    [InlineData("=1+")]
    [InlineData("=$A")]
    public void Invalid_syntax_is_not_a_formula(string text)
    {
        var engine = new FormulaEngine(Sheet());
        Assert.False(engine.IsFormula(text));
        Assert.False(engine.TryParse(text, out _, out var error));
        Assert.False(string.IsNullOrEmpty(error));
    }

    [Fact]
    public void Display_text_shows_results_and_leaves_plain_cells_alone()
    {
        var doc = Sheet();
        doc.Rows[2][0] = "=UPPER(TRIM(A1))";
        doc.Rows[2][1] = "=== heading ===";
        doc.Rows[2][2] = "=";
        var engine = new FormulaEngine(doc);

        Assert.Equal("JOHN SMITH", engine.GetDisplayText(2, 0));
        Assert.Equal("=== heading ===", engine.GetDisplayText(2, 1));
        Assert.Equal("=", engine.GetDisplayText(2, 2));
        Assert.Equal("007", engine.GetDisplayText(0, 2));
    }

    [Fact]
    public void Formulas_can_use_other_formulas_and_see_changes_after_invalidate()
    {
        var doc = Sheet();
        doc.Rows[0][3] = "=LEFT(B1,4)";
        doc.Rows[1][3] = "=D1&\"!\"";
        var engine = new FormulaEngine(doc);
        Assert.Equal("john!", engine.GetDisplayText(1, 3));

        doc.Rows[0][1] = "jane@x.com";
        Assert.Equal("john!", engine.GetDisplayText(1, 3)); // cached until invalidated
        engine.Invalidate();
        Assert.Equal("jane!", engine.GetDisplayText(1, 3));
    }

    [Fact]
    public void Circular_references_show_an_error()
    {
        var doc = CsvDocument.FromText("a,b\n=B1,=A1\n=A1&\"x\",ok");
        var engine = new FormulaEngine(doc);
        Assert.Equal(Errors.CircularCode, engine.GetDisplayText(0, 0));
        Assert.Equal(Errors.CircularCode, engine.GetDisplayText(0, 1));
        Assert.Equal(Errors.CircularCode, engine.GetDisplayText(1, 0));
        Assert.Equal("ok", engine.GetDisplayText(1, 1));
    }

    [Fact]
    public void Self_reference_is_circular()
    {
        var doc = CsvDocument.FromText("a\n=LEN(A1)");
        Assert.Equal(Errors.CircularCode, new FormulaEngine(doc).GetDisplayText(0, 0));
    }

    [Fact]
    public void Long_chains_evaluate_without_overflowing_the_stack()
    {
        var doc = CsvDocument.CreateEmpty(columns: 1, rows: 20_000);
        doc.Rows[0][0] = "1";
        for (int r = 1; r < doc.RowCount; r++)
            doc.Rows[r][0] = $"=A{r}+1";
        var engine = new FormulaEngine(doc);
        Assert.Equal("20000", engine.GetDisplayText(19_999, 0));
    }

    [Fact]
    public void Long_circular_chains_are_detected()
    {
        var doc = CsvDocument.CreateEmpty(columns: 1, rows: 1_000);
        for (int r = 0; r < doc.RowCount; r++)
            doc.Rows[r][0] = $"=A{(r + 1) % doc.RowCount + 1}";
        Assert.Equal(Errors.CircularCode, new FormulaEngine(doc).GetDisplayText(0, 0));
    }

    [Fact]
    public void Saving_writes_results_or_formulas()
    {
        var doc = CsvDocument.FromText("first,last,full\nada,lovelace,=PROPER(A1&\" \"&B1)\nx,y,=== not a formula");

        var formulas = doc.ToText();
        Assert.Contains("\"=PROPER(A1&\"\" \"\"&B1)\"", formulas); // quoted because it contains quotes
        Assert.Contains("x,y,=== not a formula", formulas);

        var values = doc.ToText(new FormulaEngine(doc));
        Assert.Contains("ada,lovelace,Ada Lovelace", values);
        Assert.Contains("x,y,=== not a formula", values);
    }

    // ----- Reference adjustment -----

    [Theory]
    [InlineData("=A1&B2", ReferenceAxis.Row, 1, 1, "=A1&B3")]
    [InlineData("=A1&B2", ReferenceAxis.Row, 0, 2, "=A3&B4")]
    [InlineData("=$A$2", ReferenceAxis.Row, 0, 1, "=$A$3")]
    [InlineData("=A1&C1", ReferenceAxis.Column, 1, 1, "=A1&D1")]
    [InlineData("=A2", ReferenceAxis.Row, 1, -1, "=#REF!")]
    [InlineData("=A3", ReferenceAxis.Row, 1, -1, "=A2")]
    [InlineData("=TEXTJOIN(\",\",TRUE,A1:A5)", ReferenceAxis.Row, 1, -2, "=TEXTJOIN(\",\",TRUE,A1:A3)")]
    [InlineData("=CONCAT(A2:A3)", ReferenceAxis.Row, 1, -2, "=CONCAT(#REF!)")]
    [InlineData("=CONCAT(B:D)", ReferenceAxis.Column, 0, 1, "=CONCAT(C:E)")]
    [InlineData("=CONCAT(B:D)", ReferenceAxis.Row, 0, 1, "=CONCAT(B:D)")]
    [InlineData("=\"A1\"&LEN(A1)", ReferenceAxis.Row, 0, 1, "=\"A1\"&LEN(A2)")]
    [InlineData("=== text", ReferenceAxis.Row, 0, 1, "=== text")]
    public void Shift_adjusts_references(string formula, ReferenceAxis axis, int index, int count, string expected) =>
        Assert.Equal(expected, FormulaReferences.Shift(formula, axis, index, count));

    [Theory]
    [InlineData("=LEFT(A1,3)", 1, 0, "=LEFT(A2,3)")]
    [InlineData("=A1&$B$1&B$1&$B1", 2, 1, "=B3&$B$1&C$1&$B3")]
    [InlineData("=TEXTJOIN(\",\",TRUE,A1:B2)", 0, 1, "=TEXTJOIN(\",\",TRUE,B1:C2)")]
    [InlineData("=A1", -1, 0, "=#REF!")]
    public void Offset_moves_relative_references(string formula, int rows, int columns, string expected) =>
        Assert.Equal(expected, FormulaReferences.Offset(formula, rows, columns));

    [Fact]
    public void Document_inserts_and_deletes_update_formulas()
    {
        var doc = CsvDocument.FromText("a,b\nx,=UPPER(A1)\ny,=A2&A1");

        doc.InsertRow(0);
        Assert.Equal("=UPPER(A2)", doc.Rows[1][1]);
        Assert.Equal("=A3&A2", doc.Rows[2][1]);

        doc.InsertColumn(0);
        Assert.Equal("=UPPER(B2)", doc.Rows[1][2]);

        doc.RemoveRow(1); // the row that held x and =UPPER(...)
        Assert.Equal("=B2&#REF!", doc.Rows[1][2]);

        // Appending at the end moves nothing.
        doc.InsertRow(doc.RowCount);
        doc.InsertColumn(doc.ColumnCount);
        Assert.Equal("=B2&#REF!", doc.Rows[1][2]);
    }

    [Fact]
    public void Lexer_reads_references_and_ranges()
    {
        var tokens = FormulaLexer.Tokenize("LEFT($A$1, 2) & B2:C3 & D:D & XFD1048576 & XFE1");
        Assert.Contains(tokens, t => t.Kind == TokenKind.Cell && t.From == new CellAddress(0, 0, true, true));
        Assert.Contains(tokens, t => t.Kind == TokenKind.Range && t.To == new CellAddress(2, 2));
        Assert.Contains(tokens, t => t.Kind == TokenKind.ColumnRange && t.From.Column == 3);
        Assert.Contains(tokens, t => t.Kind == TokenKind.Cell && t.From == new CellAddress(1048575, 16383));
        Assert.Contains(tokens, t => t.Kind == TokenKind.Name && t.Text == "XFE1");
    }
}
