using MagicCSV.Core.Formulas;

namespace MagicCSV.Core.Tests;

public class FormulaHelpTests
{
    /// <summary>Splits "=LEFT(A1,|" into the text and caret position.</summary>
    private static FormulaContext At(string withCaret)
    {
        int caret = withCaret.IndexOf('|');
        return FormulaHelp.Analyze(withCaret.Remove(caret, 1), caret);
    }

    [Fact]
    public void Every_function_has_help_and_every_help_entry_is_a_function()
    {
        var helped = FormulaHelp.All.Select(f => f.Name).ToHashSet();
        Assert.DoesNotContain(FormulaFunctions.Names, n => !helped.Contains(n));
        Assert.All(FormulaHelp.All, f => Assert.True(FormulaFunctions.IsKnown(f.Name), f.Name));
    }

    [Fact]
    public void Suggests_functions_for_a_partly_typed_name()
    {
        var ctx = At("=SU|");
        Assert.Equal("SU", ctx.Prefix);
        Assert.Equal(1, ctx.PrefixStart);
        Assert.Equal(["SUBSTITUTE", "SUM"], ctx.Suggestions.Select(s => s.Name));

        Assert.Equal(["TEXT", "TEXTAFTER", "TEXTBEFORE", "TEXTJOIN"], At("=LEN(text|").Suggestions.Select(s => s.Name));
        Assert.Contains(At("=A1&le|").Suggestions, s => s.Name == "LEFT");
    }

    [Theory]
    [InlineData("=|")]
    [InlineData("LE|")]                 // not a formula
    [InlineData("=\"LE|")]              // inside a string
    [InlineData("=$LE|")]               // part of a reference
    [InlineData("=12|")]
    [InlineData("=LE|FT(A1)")]          // editing the middle of an existing name
    [InlineData("=LEFT(A1, 2)|")]
    public void Offers_no_names_where_none_belong(string text) => Assert.Empty(At(text).Suggestions);

    [Theory]
    [InlineData("=LEFT(|", "LEFT", 0)]
    [InlineData("=LEFT(A1,|", "LEFT", 1)]
    [InlineData("=LEFT(A1; 3|", "LEFT", 1)]
    [InlineData("=LEFT(MID(A1,2,|", "MID", 2)]
    [InlineData("=LEFT(MID(A1,2,3),|", "LEFT", 1)]
    [InlineData("=SUBSTITUTE(A1,\",\",|", "SUBSTITUTE", 2)]   // the comma inside quotes doesn't count
    [InlineData("=TRIM((A1&B1)|", "TRIM", 0)]                 // plain parentheses are skipped
    [InlineData("=textjoin(\"-\",TRUE,A1,B1,C1|", "TEXTJOIN", 4)]
    public void Finds_the_function_and_argument_at_the_caret(string text, string function, int argument)
    {
        var ctx = At(text);
        Assert.Equal(function, ctx.Function?.Name);
        Assert.Equal(argument, ctx.ArgumentIndex);
    }

    [Theory]
    [InlineData("=LEFT(A1)|")]
    [InlineData("=NOPE(|")]
    [InlineData("=A1&B1|")]
    public void No_tip_outside_a_known_function(string text) => Assert.Null(At(text).Function);

    [Fact]
    public void Repeated_arguments_map_to_the_last_listed_one()
    {
        var concat = FormulaHelp.Find("CONCAT")!;
        Assert.Equal("CONCAT(text1, [text2], ...)", concat.Signature);
        Assert.Equal(0, concat.ArgumentFor(0));
        Assert.Equal(1, concat.ArgumentFor(1));
        Assert.Equal(1, concat.ArgumentFor(7));

        var ifs = FormulaHelp.Find("IFS")!;
        Assert.Equal(2, ifs.ArgumentFor(4));
        Assert.Equal(3, ifs.ArgumentFor(5));

        Assert.Equal(-1, FormulaHelp.Find("LEN")!.ArgumentFor(1));
    }
}
