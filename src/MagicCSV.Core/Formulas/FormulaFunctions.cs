using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace MagicCSV.Core.Formulas;

/// <summary>The worksheet functions formulas can call. Names, arguments and results follow Excel.</summary>
public static class FormulaFunctions
{
    private delegate FormulaValue Function(Args args);

    private sealed record Spec(int MinArgs, int MaxArgs, Function Body);

    private static readonly TimeSpan RegexTimeout = TimeSpan.FromSeconds(1);
    private const int MaxTextLength = 32767; // Excel's cell limit

    private static readonly Dictionary<string, Spec> Functions = new(StringComparer.OrdinalIgnoreCase)
    {
        // ----- Text -----
        ["LEFT"] = new(1, 2, Left),
        ["RIGHT"] = new(1, 2, Right),
        ["MID"] = new(3, 3, Mid),
        ["LEN"] = new(1, 1, a => a.Text(0, out var s, out var e) ? Num(s.Length) : e),
        ["FIND"] = new(2, 3, a => FindOrSearch(a, caseSensitive: true)),
        ["SEARCH"] = new(2, 3, a => FindOrSearch(a, caseSensitive: false)),
        ["SUBSTITUTE"] = new(3, 4, Substitute),
        ["REPLACE"] = new(4, 4, Replace),
        ["TRIM"] = new(1, 1, a => a.Text(0, out var s, out var e) ? Txt(Trim(s)) : e),
        ["CLEAN"] = new(1, 1, a => a.Text(0, out var s, out var e) ? Txt(new string(s.Where(ch => ch >= 32).ToArray())) : e),
        ["UPPER"] = new(1, 1, a => a.Text(0, out var s, out var e) ? Txt(s.ToUpperInvariant()) : e),
        ["LOWER"] = new(1, 1, a => a.Text(0, out var s, out var e) ? Txt(s.ToLowerInvariant()) : e),
        ["PROPER"] = new(1, 1, a => a.Text(0, out var s, out var e) ? Txt(Proper(s)) : e),
        ["CONCAT"] = new(1, 255, Concat),
        ["CONCATENATE"] = new(1, 255, Concat),
        ["TEXTJOIN"] = new(3, 255, TextJoin),
        ["REPT"] = new(2, 2, Rept),
        ["EXACT"] = new(2, 2, a => a.Text(0, out var x, out var e1) ? a.Text(1, out var y, out var e2) ? Bool(x == y) : e2 : e1),
        ["VALUE"] = new(1, 1, Value),
        ["NUMBERVALUE"] = new(1, 3, NumberValue),
        ["TEXT"] = new(2, 2, TextFormat),
        ["FIXED"] = new(1, 3, Fixed),
        ["CHAR"] = new(1, 1, a => a.Int(0, out var n, out var e) ? n is >= 1 and <= 255 ? Txt(((char)n).ToString()) : Errors.Value : e),
        ["CODE"] = new(1, 1, a => a.Text(0, out var s, out var e) ? s.Length == 0 ? Errors.Value : Num(s[0]) : e),
        ["UNICHAR"] = new(1, 1, UniChar),
        ["UNICODE"] = new(1, 1, a => a.Text(0, out var s, out var e) ? s.Length == 0 ? Errors.Value : Num(char.ConvertToUtf32(s, 0)) : e),
        ["TEXTBEFORE"] = new(2, 6, a => TextBeforeAfter(a, before: true)),
        ["TEXTAFTER"] = new(2, 6, a => TextBeforeAfter(a, before: false)),
        ["T"] = new(1, 1, a => a.Value(0) is { Kind: FormulaValueKind.Text or FormulaValueKind.Error } v ? v : Txt("")),
        ["REGEXTEST"] = new(2, 3, RegexTest),
        ["REGEXEXTRACT"] = new(2, 4, RegexExtract),
        ["REGEXREPLACE"] = new(3, 5, RegexReplace),

        // ----- Logical and information -----
        ["IF"] = new(1, 3, If),
        ["IFS"] = new(2, 254, Ifs),
        ["SWITCH"] = new(3, 254, Switch),
        ["IFERROR"] = new(2, 2, a => a.Value(0) is { IsError: true } ? a.Value(1) : a.Value(0)),
        ["IFNA"] = new(2, 2, a => a.Value(0) is { IsError: true, Text: Errors.NaCode } ? a.Value(1) : a.Value(0)),
        ["AND"] = new(1, 255, a => AndOr(a, and: true)),
        ["OR"] = new(1, 255, a => AndOr(a, and: false)),
        ["NOT"] = new(1, 1, a => a.Bool(0, out var b, out var e) ? Bool(!b) : e),
        ["TRUE"] = new(0, 0, _ => FormulaValue.True),
        ["FALSE"] = new(0, 0, _ => FormulaValue.False),
        ["NA"] = new(0, 0, _ => Errors.NA),
        ["ISBLANK"] = new(1, 1, a => Bool(a.Value(0).Kind == FormulaValueKind.Blank)),
        ["ISNUMBER"] = new(1, 1, a => Bool(a.Value(0).Kind == FormulaValueKind.Number)),
        ["ISTEXT"] = new(1, 1, a => Bool(a.Value(0).Kind == FormulaValueKind.Text)),
        ["ISNONTEXT"] = new(1, 1, a => Bool(a.Value(0).Kind != FormulaValueKind.Text)),
        ["ISLOGICAL"] = new(1, 1, a => Bool(a.Value(0).Kind == FormulaValueKind.Boolean)),
        ["ISERROR"] = new(1, 1, a => Bool(a.Value(0).IsError)),
        ["ISERR"] = new(1, 1, a => Bool(a.Value(0) is { IsError: true } v && v.Text != Errors.NaCode)),
        ["ISNA"] = new(1, 1, a => Bool(a.Value(0) is { IsError: true, Text: Errors.NaCode })),
        ["ROW"] = new(0, 1, a => a.Count == 0 ? Num(a.Evaluator.Row + 1) : a.Node(0) switch
        {
            CellNode c => Num(c.Address.Row + 1),
            RangeNode { From.IsWholeColumn: false } r => Num(Math.Min(r.From.Row, r.To.Row) + 1),
            _ => Errors.Value,
        }),
        ["COLUMN"] = new(0, 1, a => a.Count == 0 ? Num(a.Evaluator.Column + 1) : a.Node(0) switch
        {
            CellNode c => Num(c.Address.Column + 1),
            RangeNode r => Num(Math.Min(r.From.Column, r.To.Column) + 1),
            _ => Errors.Value,
        }),

        // ----- Math -----
        ["SUM"] = new(1, 255, a => Aggregate(a, nums => nums.Sum())),
        ["AVERAGE"] = new(1, 255, a => Aggregate(a, nums => nums.Count == 0 ? Errors.Div0 : Num(nums.Average()))),
        ["MIN"] = new(1, 255, a => Aggregate(a, nums => nums.Count == 0 ? 0 : nums.Min())),
        ["MAX"] = new(1, 255, a => Aggregate(a, nums => nums.Count == 0 ? 0 : nums.Max())),
        ["COUNT"] = new(1, 255, a => Num(a.All().Count(v => v.Kind == FormulaValueKind.Number))),
        ["COUNTA"] = new(1, 255, a => Num(a.All().Count(v => v.Kind != FormulaValueKind.Blank))),
        ["ROUND"] = new(2, 2, a => Round(a, MidpointRounding.AwayFromZero)),
        ["ROUNDUP"] = new(2, 2, a => Round(a, MidpointRounding.AwayFromZero, up: true)),
        ["ROUNDDOWN"] = new(2, 2, a => Round(a, MidpointRounding.ToZero)),
        ["INT"] = new(1, 1, a => a.Number(0, out var n, out var e) ? Num(Math.Floor(n)) : e),
        ["ABS"] = new(1, 1, a => a.Number(0, out var n, out var e) ? Num(Math.Abs(n)) : e),
        ["MOD"] = new(2, 2, a =>
        {
            if (!a.Number(0, out var n, out var e1)) return e1;
            if (!a.Number(1, out var d, out var e2)) return e2;
            return d == 0 ? Errors.Div0 : Num(n - d * Math.Floor(n / d));
        }),
    };

    /// <summary>Names of every supported function, for help text.</summary>
    public static IReadOnlyCollection<string> Names => Functions.Keys;

    public static bool IsKnown(string name) => Functions.ContainsKey(name);

    internal static FormulaValue Call(Evaluator evaluator, FunctionNode node)
    {
        var name = node.Name.StartsWith("_XLFN.", StringComparison.OrdinalIgnoreCase) ? node.Name[6..] : node.Name;
        if (!Functions.TryGetValue(name, out var spec))
            return Errors.Name;
        if (node.Arguments.Count < spec.MinArgs || node.Arguments.Count > spec.MaxArgs)
            return Errors.Value;
        try
        {
            return spec.Body(new Args(evaluator, node.Arguments));
        }
        catch (RegexMatchTimeoutException)
        {
            return Errors.Value;
        }
        catch (ArgumentException)
        {
            return Errors.Value; // e.g. an invalid regular expression or format
        }
    }

    // ----- Argument access -----

    private sealed class Args(Evaluator evaluator, IReadOnlyList<FormulaNode> nodes)
    {
        private readonly FormulaValue?[] _values = new FormulaValue?[nodes.Count];

        public Evaluator Evaluator { get; } = evaluator;
        public int Count => nodes.Count;
        public FormulaNode Node(int i) => nodes[i];

        /// <summary>True when the argument is present and not left empty (e.g. the middle of F(a,,c)).</summary>
        public bool Has(int i) => i < nodes.Count && nodes[i] is not LiteralNode { Value.Kind: FormulaValueKind.Blank };

        /// <summary>Evaluates an argument (once) as a single value.</summary>
        public FormulaValue Value(int i) => _values[i] ??= Evaluator.Evaluate(nodes[i]);

        public IEnumerable<FormulaValue> Flatten(int i) => Evaluator.Flatten(nodes[i]);

        public IEnumerable<FormulaValue> All() => Enumerable.Range(0, Count).SelectMany(Flatten);

        public bool Text(int i, out string text, out FormulaValue error) => Coerce.TryText(Value(i), out text, out error);

        public bool Number(int i, out double number, out FormulaValue error) => Coerce.TryNumber(Value(i), out number, out error);

        public bool Bool(int i, out bool value, out FormulaValue error) => Coerce.TryBool(Value(i), out value, out error);

        /// <summary>A number truncated to a whole number, like Excel does for counts and positions.</summary>
        public bool Int(int i, out int value, out FormulaValue error)
        {
            value = 0;
            if (!Number(i, out var n, out error)) return false;
            n = Math.Truncate(n);
            if (n is < int.MinValue or > int.MaxValue) { error = Errors.Value; return false; }
            value = (int)n;
            return true;
        }

        /// <summary>An optional whole-number argument.</summary>
        public bool OptionalInt(int i, int fallback, out int value, out FormulaValue error)
        {
            if (!Has(i)) { value = fallback; error = default; return true; }
            return Int(i, out value, out error);
        }

        public bool OptionalBool(int i, bool fallback, out bool value, out FormulaValue error)
        {
            if (!Has(i)) { value = fallback; error = default; return true; }
            return Bool(i, out value, out error);
        }
    }

    private static FormulaValue Num(double n) => FormulaValue.FromNumber(n);
    private static FormulaValue Txt(string s) => s.Length > MaxTextLength ? Errors.Value : FormulaValue.FromText(s);
    private static FormulaValue Bool(bool b) => FormulaValue.FromBool(b);

    // ----- Text functions -----

    private static FormulaValue Left(Args a)
    {
        if (!a.Text(0, out var s, out var e)) return e;
        if (!a.OptionalInt(1, 1, out var n, out e)) return e;
        return n < 0 ? Errors.Value : Txt(s[..Math.Min(n, s.Length)]);
    }

    private static FormulaValue Right(Args a)
    {
        if (!a.Text(0, out var s, out var e)) return e;
        if (!a.OptionalInt(1, 1, out var n, out e)) return e;
        return n < 0 ? Errors.Value : Txt(s[(s.Length - Math.Min(n, s.Length))..]);
    }

    private static FormulaValue Mid(Args a)
    {
        if (!a.Text(0, out var s, out var e)) return e;
        if (!a.Int(1, out var start, out e)) return e;
        if (!a.Int(2, out var n, out e)) return e;
        if (start < 1 || n < 0) return Errors.Value;
        if (start > s.Length) return Txt("");
        return Txt(s.Substring(start - 1, Math.Min(n, s.Length - start + 1)));
    }

    private static FormulaValue FindOrSearch(Args a, bool caseSensitive)
    {
        if (!a.Text(0, out var find, out var e)) return e;
        if (!a.Text(1, out var within, out e)) return e;
        if (!a.OptionalInt(2, 1, out var start, out e)) return e;
        if (start < 1 || start > within.Length + 1) return Errors.Value;
        if (find.Length == 0) return Num(start);

        int index;
        if (caseSensitive)
        {
            index = within.IndexOf(find, start - 1, StringComparison.Ordinal);
        }
        else
        {
            var regex = new Regex(WildcardToRegex(find), RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Singleline, RegexTimeout);
            var match = regex.Match(within, start - 1);
            index = match.Success ? match.Index : -1;
        }
        return index < 0 ? Errors.Value : Num(index + 1);
    }

    /// <summary>Excel wildcards: ? is one character, * is any run, ~ escapes the next character.</summary>
    internal static string WildcardToRegex(string pattern)
    {
        var sb = new StringBuilder();
        for (int i = 0; i < pattern.Length; i++)
        {
            char c = pattern[i];
            if (c == '~' && i + 1 < pattern.Length && pattern[i + 1] is '?' or '*' or '~')
                sb.Append(Regex.Escape(pattern[++i].ToString()));
            else if (c == '?')
                sb.Append('.');
            else if (c == '*')
                sb.Append(".*?");
            else
                sb.Append(Regex.Escape(c.ToString()));
        }
        return sb.ToString();
    }

    private static FormulaValue Substitute(Args a)
    {
        if (!a.Text(0, out var text, out var e)) return e;
        if (!a.Text(1, out var oldText, out e)) return e;
        if (!a.Text(2, out var newText, out e)) return e;
        if (oldText.Length == 0) return Txt(text);

        if (!a.Has(3)) return Txt(text.Replace(oldText, newText, StringComparison.Ordinal));

        if (!a.Int(3, out var instance, out e)) return e;
        if (instance < 1) return Errors.Value;
        int index = -1, searchFrom = 0;
        for (int k = 0; k < instance; k++)
        {
            index = text.IndexOf(oldText, searchFrom, StringComparison.Ordinal);
            if (index < 0) return Txt(text);
            searchFrom = index + oldText.Length;
        }
        return Txt(string.Concat(text.AsSpan(0, index), newText, text.AsSpan(index + oldText.Length)));
    }

    private static FormulaValue Replace(Args a)
    {
        if (!a.Text(0, out var text, out var e)) return e;
        if (!a.Int(1, out var start, out e)) return e;
        if (!a.Int(2, out var count, out e)) return e;
        if (!a.Text(3, out var newText, out e)) return e;
        if (start < 1 || count < 0) return Errors.Value;
        int from = Math.Min(start - 1, text.Length);
        int len = Math.Min(count, text.Length - from);
        return Txt(string.Concat(text.AsSpan(0, from), newText, text.AsSpan(from + len)));
    }

    /// <summary>Excel's TRIM: removes leading and trailing spaces and collapses runs of spaces inside to one.</summary>
    internal static string Trim(string s)
    {
        var sb = new StringBuilder(s.Length);
        bool pendingSpace = false;
        foreach (char c in s)
        {
            if (c == ' ')
            {
                pendingSpace = sb.Length > 0;
                continue;
            }
            if (pendingSpace) sb.Append(' ');
            pendingSpace = false;
            sb.Append(c);
        }
        return sb.ToString();
    }

    /// <summary>Excel's PROPER: a letter is capitalized when it follows anything that is not a letter.</summary>
    internal static string Proper(string s)
    {
        var chars = s.ToCharArray();
        bool previousIsLetter = false;
        for (int i = 0; i < chars.Length; i++)
        {
            bool isLetter = char.IsLetter(chars[i]);
            if (isLetter)
                chars[i] = previousIsLetter ? char.ToLowerInvariant(chars[i]) : char.ToUpperInvariant(chars[i]);
            previousIsLetter = isLetter;
        }
        return new string(chars);
    }

    private static FormulaValue Concat(Args a)
    {
        var sb = new StringBuilder();
        foreach (var v in a.All())
        {
            if (!Coerce.TryText(v, out var s, out var e)) return e;
            sb.Append(s);
            if (sb.Length > MaxTextLength) return Errors.Value;
        }
        return Txt(sb.ToString());
    }

    private static FormulaValue TextJoin(Args a)
    {
        var delimiters = new List<string>();
        foreach (var v in a.Flatten(0))
        {
            if (!Coerce.TryText(v, out var d, out var e)) return e;
            delimiters.Add(d);
        }
        if (delimiters.Count == 0) delimiters.Add("");
        if (!a.Bool(1, out var ignoreEmpty, out var err)) return err;

        var sb = new StringBuilder();
        int joined = 0;
        for (int i = 2; i < a.Count; i++)
        {
            foreach (var v in a.Flatten(i))
            {
                if (!Coerce.TryText(v, out var s, out var e)) return e;
                if (ignoreEmpty && s.Length == 0) continue;
                if (joined > 0) sb.Append(delimiters[(joined - 1) % delimiters.Count]);
                sb.Append(s);
                joined++;
                if (sb.Length > MaxTextLength) return Errors.Value;
            }
        }
        return Txt(sb.ToString());
    }

    private static FormulaValue Rept(Args a)
    {
        if (!a.Text(0, out var s, out var e)) return e;
        if (!a.Int(1, out var n, out e)) return e;
        if (n < 0 || (long)s.Length * n > MaxTextLength) return Errors.Value;
        return Txt(string.Concat(Enumerable.Repeat(s, n)));
    }

    private static FormulaValue Value(Args a)
    {
        var v = a.Value(0);
        return v.Kind switch
        {
            FormulaValueKind.Number => Num(v.Number),
            FormulaValueKind.Blank => Num(0),
            FormulaValueKind.Text => FormulaValue.TryParseNumber(v.Text!.TrimStart('$'), out var n) ? Num(n) : Errors.Value,
            FormulaValueKind.Error => v,
            _ => Errors.Value,
        };
    }

    private static FormulaValue NumberValue(Args a)
    {
        if (!a.Text(0, out var s, out var e)) return e;
        string dec = ".", group = ",";
        if (a.Has(1) && !a.Text(1, out dec, out e)) return e;
        if (a.Has(2) && !a.Text(2, out group, out e)) return e;
        if (dec.Length == 0 || group.Length == 0) return Errors.Value;
        var cleaned = new string(s.Where(c => !char.IsWhiteSpace(c)).ToArray());
        cleaned = cleaned.Replace(group[0].ToString(), "").Replace(dec[0], '.');
        return FormulaValue.TryParseNumber(cleaned, out var n) ? Num(n) : Errors.Value;
    }

    private static FormulaValue TextFormat(Args a)
    {
        var v = a.Value(0);
        if (v.IsError) return v;
        if (!a.Text(1, out var format, out var e)) return e;

        double number;
        if (v.Kind is FormulaValueKind.Number or FormulaValueKind.Boolean or FormulaValueKind.Blank)
            number = v.Number;
        else if (FormulaValue.TryParseNumber(v.Text!, out var parsed))
            number = parsed;
        else if (ExcelFormat.TryParseDate(v.Text!, out var serial))
            number = serial;
        else
            return Txt(v.Text!); // TEXT leaves text that is not a number alone

        return ExcelFormat.TryFormat(number, format, out var result) ? Txt(result) : Errors.Value;
    }

    private static FormulaValue Fixed(Args a)
    {
        if (!a.Number(0, out var n, out var e)) return e;
        if (!a.OptionalInt(1, 2, out var decimals, out e)) return e;
        if (!a.OptionalBool(2, false, out var noCommas, out e)) return e;
        decimals = Math.Min(decimals, 127);
        if (decimals < 0)
        {
            var factor = Math.Pow(10, -decimals);
            n = Math.Round(n / factor, MidpointRounding.AwayFromZero) * factor;
            decimals = 0;
        }
        else
        {
            n = Math.Round(n, Math.Min(decimals, 15), MidpointRounding.AwayFromZero);
        }
        return Txt(n.ToString((noCommas ? "F" : "N") + decimals.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture));
    }

    private static FormulaValue UniChar(Args a)
    {
        if (!a.Int(0, out var n, out var e)) return e;
        if (n < 1 || n > 0x10FFFF || n is >= 0xD800 and <= 0xDFFF) return Errors.Value;
        return Txt(char.ConvertFromUtf32(n));
    }

    /// <summary>TEXTBEFORE / TEXTAFTER(text, delimiter, [instance_num], [match_mode], [match_end], [if_not_found]).</summary>
    private static FormulaValue TextBeforeAfter(Args a, bool before)
    {
        if (!a.Text(0, out var text, out var e)) return e;
        if (!a.Text(1, out var delimiter, out e)) return e;
        if (!a.OptionalInt(2, 1, out var instance, out e)) return e;
        if (!a.OptionalInt(3, 0, out var matchMode, out e)) return e;
        if (!a.OptionalBool(4, false, out var matchEnd, out e)) return e;
        if (instance == 0 || Math.Abs(instance) > Math.Max(text.Length, 1)) return Errors.Value;

        var comparison = matchMode == 1 ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        int start = -1, length = delimiter.Length; // where the chosen delimiter sits

        if (delimiter.Length == 0)
        {
            start = instance > 0 ? 0 : text.Length;
        }
        else if (instance > 0)
        {
            int index = -delimiter.Length, found = 0;
            while (found < instance)
            {
                index = text.IndexOf(delimiter, index + delimiter.Length, comparison);
                if (index < 0) break;
                found++;
            }
            if (found == instance) start = index;
            else if (matchEnd && found == instance - 1) { start = text.Length; length = 0; }
        }
        else
        {
            int index = -1, found = 0, searchEnd = text.Length;
            while (found < -instance && searchEnd >= delimiter.Length)
            {
                index = text.LastIndexOf(delimiter, searchEnd - 1, searchEnd, comparison);
                if (index < 0) break;
                found++;
                searchEnd = index;
            }
            if (found == -instance) start = index;
            else if (matchEnd && found == -instance - 1) { start = 0; length = 0; }
        }

        if (start < 0)
            return a.Has(5) ? a.Value(5) : Errors.NA;
        return Txt(before ? text[..start] : text[(start + length)..]);
    }

    private static RegexOptions RegexFlags(Args a, int caseArg, out FormulaValue error)
    {
        error = default;
        if (!a.OptionalInt(caseArg, 0, out var mode, out error)) return (RegexOptions)(-1);
        return RegexOptions.CultureInvariant | (mode == 1 ? RegexOptions.IgnoreCase : RegexOptions.None);
    }

    private static FormulaValue RegexTest(Args a)
    {
        if (!a.Text(0, out var text, out var e)) return e;
        if (!a.Text(1, out var pattern, out e)) return e;
        var flags = RegexFlags(a, 2, out e);
        if ((int)flags == -1) return e;
        return Bool(Regex.IsMatch(text, pattern, flags, RegexTimeout));
    }

    /// <summary>REGEXEXTRACT(text, pattern, [return_mode], [case_sensitivity]). Only return_mode 0 (first match) is supported, because cells here cannot spill arrays.</summary>
    private static FormulaValue RegexExtract(Args a)
    {
        if (!a.Text(0, out var text, out var e)) return e;
        if (!a.Text(1, out var pattern, out e)) return e;
        if (!a.OptionalInt(2, 0, out var mode, out e)) return e;
        var flags = RegexFlags(a, 3, out e);
        if ((int)flags == -1) return e;
        if (mode != 0) return Errors.Value;
        var match = Regex.Match(text, pattern, flags, RegexTimeout);
        return match.Success ? Txt(match.Value) : Errors.NA;
    }

    /// <summary>REGEXREPLACE(text, pattern, replacement, [occurrence], [case_sensitivity]). Occurrence 0 replaces all; negative counts from the end.</summary>
    private static FormulaValue RegexReplace(Args a)
    {
        if (!a.Text(0, out var text, out var e)) return e;
        if (!a.Text(1, out var pattern, out e)) return e;
        if (!a.Text(2, out var replacement, out e)) return e;
        if (!a.OptionalInt(3, 0, out var occurrence, out e)) return e;
        var flags = RegexFlags(a, 4, out e);
        if ((int)flags == -1) return e;

        var regex = new Regex(pattern, flags, RegexTimeout);
        if (occurrence == 0) return Txt(regex.Replace(text, replacement));

        var matches = regex.Matches(text);
        int index = occurrence > 0 ? occurrence - 1 : matches.Count + occurrence;
        if (index < 0 || index >= matches.Count) return Txt(text);
        var m = matches[index];
        return Txt(string.Concat(text.AsSpan(0, m.Index), m.Result(replacement), text.AsSpan(m.Index + m.Length)));
    }

    // ----- Logical -----

    private static FormulaValue If(Args a)
    {
        if (!a.Bool(0, out var condition, out var e)) return e;
        if (condition) return a.Count > 1 ? a.Value(1) : FormulaValue.True;
        return a.Count > 2 ? a.Value(2) : FormulaValue.False;
    }

    private static FormulaValue Ifs(Args a)
    {
        if (a.Count % 2 != 0) return Errors.Value;
        for (int i = 0; i < a.Count; i += 2)
        {
            if (!a.Bool(i, out var condition, out var e)) return e;
            if (condition) return a.Value(i + 1);
        }
        return Errors.NA;
    }

    private static FormulaValue Switch(Args a)
    {
        var value = a.Value(0);
        if (value.IsError) return value;
        int pairs = (a.Count - 1) / 2;
        for (int p = 0; p < pairs; p++)
        {
            var candidate = a.Value(1 + p * 2);
            if (candidate.IsError) return candidate;
            if (Coerce.Compare(value, candidate) == 0) return a.Value(2 + p * 2);
        }
        return (a.Count - 1) % 2 == 1 ? a.Value(a.Count - 1) : Errors.NA;
    }

    private static FormulaValue AndOr(Args a, bool and)
    {
        bool any = false, result = and;
        for (int i = 0; i < a.Count; i++)
        {
            bool fromRange = a.Node(i) is RangeNode;
            foreach (var v in a.Flatten(i))
            {
                if (v.IsError) return v;
                if (v.Kind == FormulaValueKind.Blank || fromRange && v.Kind == FormulaValueKind.Text) continue;
                if (!Coerce.TryBool(v, out var b, out var e)) return e;
                any = true;
                result = and ? result && b : result || b;
            }
        }
        return any ? Bool(result) : Errors.Value;
    }

    // ----- Math -----

    /// <summary>Numbers from all arguments: ranges contribute only their numeric cells, direct arguments are converted.</summary>
    private static FormulaValue Aggregate(Args a, Func<List<double>, FormulaValue> body)
    {
        var numbers = new List<double>();
        for (int i = 0; i < a.Count; i++)
        {
            if (a.Node(i) is RangeNode)
            {
                foreach (var v in a.Flatten(i))
                {
                    if (v.IsError) return v;
                    if (v.Kind == FormulaValueKind.Number) numbers.Add(v.Number);
                }
            }
            else
            {
                if (!a.Has(i)) continue;
                if (!a.Number(i, out var n, out var e)) return e;
                numbers.Add(n);
            }
        }
        return body(numbers);
    }

    private static FormulaValue Aggregate(Args a, Func<List<double>, double> body) =>
        Aggregate(a, nums => Num(body(nums)));

    private static FormulaValue Round(Args a, MidpointRounding mode, bool up = false)
    {
        if (!a.Number(0, out var n, out var e)) return e;
        if (!a.Int(1, out var digits, out e)) return e;
        digits = Math.Clamp(digits, -15, 15);
        double factor = Math.Pow(10, digits);
        double scaled = n * factor;
        // Remove floating point noise (2.675 * 100 = 267.49999999999997) before rounding.
        scaled = Math.Round(scaled, 9);
        double rounded = up
            ? Math.Sign(scaled) * Math.Ceiling(Math.Abs(scaled))
            : Math.Round(scaled, mode);
        return Num(rounded / factor);
    }
}
