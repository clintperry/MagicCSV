namespace MagicCSV.Core.Formulas;

/// <summary>
/// Help for one worksheet function: its arguments (optional ones in [brackets], "..." for "more of the
/// same") and a one-line description, as Excel shows while you type.
/// </summary>
public sealed record FunctionHelp(string Name, IReadOnlyList<string> Arguments, string Description)
{
    /// <summary>"LEFT(text, [num_chars])".</summary>
    public string Signature => $"{Name}({string.Join(", ", Arguments)})";

    /// <summary>
    /// Which entry of <see cref="Arguments"/> describes the argument at <paramref name="index"/>,
    /// so CONCAT(a, b, c, d) still highlights "[text2]" for the fourth argument. -1 if there is none.
    /// </summary>
    public int ArgumentFor(int index)
    {
        if (index < 0 || Arguments.Count == 0) return -1;
        bool repeats = Arguments[^1] == "...";
        int last = repeats ? Arguments.Count - 2 : Arguments.Count - 1;
        if (index <= last) return index;
        return repeats ? RepeatedArgument(index, last) : -1;
    }

    // IFS(condition1, value1, [condition2, value2], ...) repeats a pair; everything else repeats one argument.
    private int RepeatedArgument(int index, int last)
    {
        int pairStart = Arguments.Count >= 4 && Arguments[last - 1].StartsWith('[') && Arguments[last].EndsWith(']') && !Arguments[last].StartsWith('[') ? last - 1 : -1;
        if (pairStart >= 0) return pairStart + (index - pairStart) % 2;
        return last;
    }
}

/// <summary>Where the caret is in a formula being typed, for inline help.</summary>
/// <param name="Function">Help for the innermost function whose parentheses contain the caret, or null.</param>
/// <param name="ArgumentIndex">Zero-based argument of <paramref name="Function"/> the caret is in.</param>
/// <param name="Prefix">A partly typed name just before the caret ("SUB" in "=SUB|"), or empty.</param>
/// <param name="PrefixStart">Index in the text where <paramref name="Prefix"/> starts.</param>
/// <param name="Suggestions">Functions whose names start with <paramref name="Prefix"/>.</param>
public sealed record FormulaContext(
    FunctionHelp? Function,
    int ArgumentIndex,
    string Prefix,
    int PrefixStart,
    IReadOnlyList<FunctionHelp> Suggestions)
{
    public static readonly FormulaContext None = new(null, -1, string.Empty, -1, []);
}

/// <summary>Function descriptions and the caret analysis used for autocomplete and argument tips.</summary>
public static class FormulaHelp
{
    private static readonly FunctionHelp[] Entries =
    [
        // Text
        F("LEFT", "Returns the first characters of a text.", "text", "[num_chars]"),
        F("RIGHT", "Returns the last characters of a text.", "text", "[num_chars]"),
        F("MID", "Returns characters from the middle of a text, starting at a position.", "text", "start_num", "num_chars"),
        F("LEN", "Returns the number of characters in a text.", "text"),
        F("FIND", "Finds one text inside another (case-sensitive) and returns its position.", "find_text", "within_text", "[start_num]"),
        F("SEARCH", "Finds one text inside another (not case-sensitive, allows ? and * wildcards) and returns its position.", "find_text", "within_text", "[start_num]"),
        F("SUBSTITUTE", "Replaces existing text with new text; optionally only one occurrence.", "text", "old_text", "new_text", "[instance_num]"),
        F("REPLACE", "Replaces part of a text, by position, with different text.", "old_text", "start_num", "num_chars", "new_text"),
        F("TRIM", "Removes spaces from the start and end of a text and turns runs of spaces into one.", "text"),
        F("CLEAN", "Removes non-printable characters (such as line breaks) from a text.", "text"),
        F("UPPER", "Converts a text to uppercase.", "text"),
        F("LOWER", "Converts a text to lowercase.", "text"),
        F("PROPER", "Capitalizes the first letter of each word.", "text"),
        F("CONCAT", "Joins texts and ranges together.", "text1", "[text2]", "..."),
        F("CONCATENATE", "Joins texts together.", "text1", "[text2]", "..."),
        F("TEXTJOIN", "Joins texts and ranges with a delimiter between them, optionally skipping empty cells.", "delimiter", "ignore_empty", "text1", "[text2]", "..."),
        F("TEXTBEFORE", "Returns the text before a delimiter.", "text", "delimiter", "[instance_num]", "[match_mode]", "[match_end]", "[if_not_found]"),
        F("TEXTAFTER", "Returns the text after a delimiter.", "text", "delimiter", "[instance_num]", "[match_mode]", "[match_end]", "[if_not_found]"),
        F("REPT", "Repeats a text a number of times.", "text", "number_times"),
        F("EXACT", "Checks whether two texts are exactly the same, including case.", "text1", "text2"),
        F("VALUE", "Converts a text that looks like a number into a number.", "text"),
        F("NUMBERVALUE", "Converts text to a number using the given decimal and group separators.", "text", "[decimal_separator]", "[group_separator]"),
        F("TEXT", "Formats a number as text, e.g. \"0.00\", \"#,##0\", \"0%\" or \"yyyy-mm-dd\".", "value", "format_text"),
        F("FIXED", "Rounds a number and formats it as text with a fixed number of decimals.", "number", "[decimals]", "[no_commas]"),
        F("CHAR", "Returns the character for a code from 1 to 255.", "number"),
        F("CODE", "Returns the code of the first character of a text.", "text"),
        F("UNICHAR", "Returns the Unicode character for a number.", "number"),
        F("UNICODE", "Returns the Unicode number of the first character of a text.", "text"),
        F("T", "Returns the value if it is text, otherwise empty text.", "value"),
        F("REGEXTEST", "Checks whether a text matches a regular expression.", "text", "pattern", "[case_sensitivity]"),
        F("REGEXEXTRACT", "Returns the first part of a text that matches a regular expression.", "text", "pattern", "[return_mode]", "[case_sensitivity]"),
        F("REGEXREPLACE", "Replaces the parts of a text that match a regular expression ($1 inserts a group).", "text", "pattern", "replacement", "[occurrence]", "[case_sensitivity]"),

        // Logical and information
        F("IF", "Returns one value if a condition is TRUE and another if it is FALSE.", "logical_test", "[value_if_true]", "[value_if_false]"),
        F("IFS", "Returns the value for the first condition that is TRUE.", "logical_test1", "value_if_true1", "[logical_test2", "value_if_true2]", "..."),
        F("SWITCH", "Compares a value against a list and returns the result for the first match.", "expression", "value1", "result1", "[default_or_value2]", "[result2]", "..."),
        F("IFERROR", "Returns a fallback if a value is an error, otherwise the value.", "value", "value_if_error"),
        F("IFNA", "Returns a fallback if a value is #N/A, otherwise the value.", "value", "value_if_na"),
        F("AND", "Returns TRUE if all arguments are TRUE.", "logical1", "[logical2]", "..."),
        F("OR", "Returns TRUE if any argument is TRUE.", "logical1", "[logical2]", "..."),
        F("NOT", "Reverses TRUE and FALSE.", "logical"),
        F("TRUE", "Returns the logical value TRUE."),
        F("FALSE", "Returns the logical value FALSE."),
        F("NA", "Returns the #N/A error."),
        F("ISBLANK", "Checks whether a cell is empty.", "value"),
        F("ISNUMBER", "Checks whether a value is a number.", "value"),
        F("ISTEXT", "Checks whether a value is text.", "value"),
        F("ISNONTEXT", "Checks whether a value is not text.", "value"),
        F("ISLOGICAL", "Checks whether a value is TRUE or FALSE.", "value"),
        F("ISERROR", "Checks whether a value is any error.", "value"),
        F("ISERR", "Checks whether a value is an error other than #N/A.", "value"),
        F("ISNA", "Checks whether a value is #N/A.", "value"),
        F("ROW", "Returns the row number of a reference, or of this cell.", "[reference]"),
        F("COLUMN", "Returns the column number of a reference, or of this cell.", "[reference]"),

        // Math
        F("SUM", "Adds numbers and ranges.", "number1", "[number2]", "..."),
        F("AVERAGE", "Returns the average of numbers and ranges.", "number1", "[number2]", "..."),
        F("MIN", "Returns the smallest number.", "number1", "[number2]", "..."),
        F("MAX", "Returns the largest number.", "number1", "[number2]", "..."),
        F("COUNT", "Counts the cells that contain numbers.", "value1", "[value2]", "..."),
        F("COUNTA", "Counts the cells that are not empty.", "value1", "[value2]", "..."),
        F("ROUND", "Rounds a number to a number of digits.", "number", "num_digits"),
        F("ROUNDUP", "Rounds a number up, away from zero.", "number", "num_digits"),
        F("ROUNDDOWN", "Rounds a number down, toward zero.", "number", "num_digits"),
        F("INT", "Rounds a number down to the nearest whole number.", "number"),
        F("ABS", "Returns the absolute value of a number.", "number"),
        F("MOD", "Returns the remainder after division.", "number", "divisor"),
    ];

    private static readonly Dictionary<string, FunctionHelp> ByName =
        Entries.ToDictionary(e => e.Name, StringComparer.OrdinalIgnoreCase);

    /// <summary>Every function with help, alphabetically.</summary>
    public static IReadOnlyList<FunctionHelp> All { get; } = [.. Entries.OrderBy(e => e.Name, StringComparer.Ordinal)];

    public static FunctionHelp? Find(string name) => ByName.GetValueOrDefault(name);

    private static FunctionHelp F(string name, string description, params string[] args) => new(name, args, description);

    /// <summary>
    /// Works out what to offer while <paramref name="text"/> is being typed with the caret at
    /// <paramref name="caret"/>: matching function names for a partly typed name, and the
    /// function and argument the caret is inside. Text that doesn't start with '=' gets nothing.
    /// </summary>
    public static FormulaContext Analyze(string? text, int caret)
    {
        if (string.IsNullOrEmpty(text) || text[0] != '=') return FormulaContext.None;
        caret = Math.Clamp(caret, 0, text.Length);
        if (caret == 0) return FormulaContext.None;

        // Walk up to the caret, tracking open function calls and skipping string literals.
        var calls = new Stack<(string Name, int Argument)>();
        bool inString = false;
        int i = 1;
        while (i < caret)
        {
            char c = text[i];
            if (inString)
            {
                if (c == '"') inString = false; // "" inside a string toggles twice, which is fine
                i++;
                continue;
            }
            switch (c)
            {
                case '"':
                    inString = true;
                    break;
                case '(':
                    calls.Push((NameBefore(text, i), 0));
                    break;
                case ')':
                    if (calls.Count > 0) calls.Pop();
                    break;
                case ',' or ';':
                    if (calls.Count > 0)
                    {
                        var top = calls.Pop();
                        calls.Push((top.Name, top.Argument + 1));
                    }
                    break;
            }
            i++;
        }

        if (inString)
            return Context(calls, string.Empty, -1);

        // A name being typed: letters (then letters, digits, '.' or '_') right before the caret,
        // not part of a longer token such as $A or 2A.
        int start = caret;
        while (start > 1 && (char.IsAsciiLetterOrDigit(text[start - 1]) || text[start - 1] is '.' or '_')) start--;
        while (start < caret && !char.IsAsciiLetter(text[start])) start++; // "2AB" is not a name
        bool startsName = start < caret && (start == 1 || !(char.IsAsciiLetterOrDigit(text[start - 1]) || text[start - 1] is '$' or '.' or '_'));
        string prefix = startsName ? text[start..caret] : string.Empty;
        // Typing a name directly before '(' would replace an existing call, so stop offering then.
        if (caret < text.Length && (char.IsAsciiLetterOrDigit(text[caret]) || text[caret] == '(')) prefix = string.Empty;

        return Context(calls, prefix, prefix.Length > 0 ? start : -1);
    }

    private static FormulaContext Context(Stack<(string Name, int Argument)> calls, string prefix, int prefixStart)
    {
        FunctionHelp? function = null;
        int argument = -1;
        foreach (var call in calls) // innermost first; skip plain parentheses like (A1&B1)
        {
            if (Find(call.Name) is { } help)
            {
                function = help;
                argument = call.Argument;
                break;
            }
            if (call.Name.Length > 0) break; // an unknown function: no tip rather than the outer one
        }

        IReadOnlyList<FunctionHelp> suggestions = prefix.Length == 0
            ? []
            : All.Where(f => f.Name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                .ToList();
        return new FormulaContext(function, argument, prefix, prefixStart, suggestions);
    }

    /// <summary>The identifier just before an opening parenthesis (spaces allowed between), or "".</summary>
    private static string NameBefore(string text, int paren)
    {
        int end = paren;
        while (end > 1 && char.IsWhiteSpace(text[end - 1])) end--;
        int start = end;
        while (start > 1 && (char.IsAsciiLetterOrDigit(text[start - 1]) || text[start - 1] is '.' or '_')) start--;
        return start < end && char.IsAsciiLetter(text[start]) ? text[start..end] : string.Empty;
    }
}
