using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace MagicCSV.Core;

/// <summary>Comparison used by Excel's Custom AutoFilter.</summary>
public enum FilterOperator
{
    Equals,
    DoesNotEqual,
    GreaterThan,
    GreaterThanOrEqual,
    LessThan,
    LessThanOrEqual,
    BeginsWith,
    DoesNotBeginWith,
    EndsWith,
    DoesNotEndWith,
    Contains,
    DoesNotContain,
    MatchesRegex,
    DoesNotMatchRegex,
}

/// <summary>
/// A column filter, like the options in Excel's AutoFilter dropdown. Some filters (Top 10,
/// Above Average) depend on the whole column, so a filter is first <see cref="Prepare"/>d
/// against the column's values and then tested cell by cell.
/// </summary>
public abstract record ColumnFilter
{
    /// <summary>Builds the test for one cell, given every value in the column.</summary>
    public abstract Func<string, bool> Prepare(IReadOnlyList<string> columnValues);

    /// <summary>Short description for the status bar, e.g. "contains \"inc\"".</summary>
    public abstract string Describe();

    internal static bool TryNumber(string? s, out double value) =>
        double.TryParse(s?.Trim(), NumberStyles.Float | NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out value) ||
        double.TryParse(s?.Trim(), NumberStyles.Float | NumberStyles.AllowThousands, CultureInfo.CurrentCulture, out value);
}

/// <summary>The checklist filter: show only rows whose value is one of <see cref="Allowed"/>.</summary>
public sealed record ValueListFilter(IReadOnlySet<string> Allowed) : ColumnFilter
{
    public ValueListFilter(IEnumerable<string> allowed) : this(new HashSet<string>(allowed, StringComparer.Ordinal)) { }

    public override Func<string, bool> Prepare(IReadOnlyList<string> columnValues) => Allowed.Contains;

    public override string Describe() => Allowed.Count == 1 ? $"= \"{Allowed.First()}\"" : $"{Allowed.Count} values";
}

/// <summary>One condition: an operator and the value typed next to it.</summary>
public sealed record FilterCondition(FilterOperator Operator, string Value)
{
    public static readonly IReadOnlyList<FilterOperator> TextOperators =
    [
        FilterOperator.Equals, FilterOperator.DoesNotEqual,
        FilterOperator.BeginsWith, FilterOperator.EndsWith,
        FilterOperator.Contains, FilterOperator.DoesNotContain,
        FilterOperator.MatchesRegex, FilterOperator.DoesNotMatchRegex,
    ];

    public static readonly IReadOnlyList<FilterOperator> NumberOperators =
    [
        FilterOperator.Equals, FilterOperator.DoesNotEqual,
        FilterOperator.GreaterThan, FilterOperator.GreaterThanOrEqual,
        FilterOperator.LessThan, FilterOperator.LessThanOrEqual,
    ];

    /// <summary>Wording from Excel's Custom AutoFilter dialog, e.g. "is greater than or equal to".</summary>
    public static string Label(FilterOperator op) => op switch
    {
        FilterOperator.Equals => "equals",
        FilterOperator.DoesNotEqual => "does not equal",
        FilterOperator.GreaterThan => "is greater than",
        FilterOperator.GreaterThanOrEqual => "is greater than or equal to",
        FilterOperator.LessThan => "is less than",
        FilterOperator.LessThanOrEqual => "is less than or equal to",
        FilterOperator.BeginsWith => "begins with",
        FilterOperator.DoesNotBeginWith => "does not begin with",
        FilterOperator.EndsWith => "ends with",
        FilterOperator.DoesNotEndWith => "does not end with",
        FilterOperator.Contains => "contains",
        FilterOperator.DoesNotContain => "does not contain",
        FilterOperator.MatchesRegex => "matches regular expression",
        FilterOperator.DoesNotMatchRegex => "does not match regular expression",
        _ => op.ToString(),
    };

    public string Describe() => $"{Label(Operator)} \"{Value}\"";

    /// <summary>
    /// Builds the test for this condition. Like Excel: text comparisons ignore case, * and ? are
    /// wildcards (~* and ~? match them literally), and numbers compare as numbers when both sides are numeric.
    /// </summary>
    public Func<string, bool> Build()
    {
        string value = Value ?? string.Empty;
        bool valueIsNumber = ColumnFilter.TryNumber(value, out double number);

        switch (Operator)
        {
            case FilterOperator.Equals:
            case FilterOperator.DoesNotEqual:
            {
                bool negate = Operator == FilterOperator.DoesNotEqual;
                var pattern = WildcardRegex(value, "^", "$");
                return cell =>
                {
                    cell ??= string.Empty;
                    bool equal = valueIsNumber && ColumnFilter.TryNumber(cell, out var n)
                        ? n == number
                        : pattern.IsMatch(cell);
                    return equal != negate;
                };
            }
            case FilterOperator.GreaterThan:
            case FilterOperator.GreaterThanOrEqual:
            case FilterOperator.LessThan:
            case FilterOperator.LessThanOrEqual:
            {
                var op = Operator;
                return cell =>
                {
                    if (string.IsNullOrWhiteSpace(cell)) return false;
                    int cmp;
                    bool cellIsNumber = ColumnFilter.TryNumber(cell, out var n);
                    if (valueIsNumber && cellIsNumber) cmp = n.CompareTo(number);
                    else if (valueIsNumber != cellIsNumber) return false; // Excel never matches text against a number
                    else cmp = string.Compare(cell, value, CultureInfo.CurrentCulture, CompareOptions.IgnoreCase);
                    return op switch
                    {
                        FilterOperator.GreaterThan => cmp > 0,
                        FilterOperator.GreaterThanOrEqual => cmp >= 0,
                        FilterOperator.LessThan => cmp < 0,
                        _ => cmp <= 0,
                    };
                };
            }
            case FilterOperator.MatchesRegex:
            case FilterOperator.DoesNotMatchRegex:
            {
                var regex = new Regex(value, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Singleline,
                    TimeSpan.FromMilliseconds(100));
                bool negate = Operator == FilterOperator.DoesNotMatchRegex;
                return cell => regex.IsMatch(cell ?? string.Empty) != negate;
            }
            default:
            {
                var (prefix, suffix, negate) = Operator switch
                {
                    FilterOperator.BeginsWith => ("^", "", false),
                    FilterOperator.DoesNotBeginWith => ("^", "", true),
                    FilterOperator.EndsWith => ("", "$", false),
                    FilterOperator.DoesNotEndWith => ("", "$", true),
                    FilterOperator.Contains => ("", "", false),
                    _ => ("", "", true), // DoesNotContain
                };
                var pattern = WildcardRegex(value, prefix, suffix);
                return cell => pattern.IsMatch(cell ?? string.Empty) != negate;
            }
        }
    }

    /// <summary>Excel wildcards: * any run, ? any one character, ~ escapes the next character.</summary>
    private static Regex WildcardRegex(string value, string prefix, string suffix)
    {
        var sb = new StringBuilder(prefix);
        for (int i = 0; i < value.Length; i++)
        {
            char ch = value[i];
            if (ch == '~' && i + 1 < value.Length && value[i + 1] is '*' or '?' or '~')
                sb.Append(Regex.Escape(value[++i].ToString()));
            else if (ch == '*') sb.Append(".*");
            else if (ch == '?') sb.Append('.');
            else sb.Append(Regex.Escape(ch.ToString()));
        }
        sb.Append(suffix);
        return new Regex(sb.ToString(), RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Singleline);
    }
}

/// <summary>Excel's Custom AutoFilter: one or two conditions joined by And / Or.</summary>
public sealed record ConditionFilter(FilterCondition First, FilterCondition? Second = null, bool MatchAll = true) : ColumnFilter
{
    /// <summary>Excel's "Between…": greater than or equal to <paramref name="low"/> and less than or equal to <paramref name="high"/>.</summary>
    public static ConditionFilter Between(string low, string high) =>
        new(new FilterCondition(FilterOperator.GreaterThanOrEqual, low), new FilterCondition(FilterOperator.LessThanOrEqual, high), MatchAll: true);

    public override Func<string, bool> Prepare(IReadOnlyList<string> columnValues)
    {
        var first = First.Build();
        if (Second is null || string.IsNullOrEmpty(Second.Value) && Second.Operator is not (FilterOperator.Equals or FilterOperator.DoesNotEqual))
            return first;
        var second = Second.Build();
        return MatchAll ? cell => first(cell) && second(cell) : cell => first(cell) || second(cell);
    }

    public override string Describe() =>
        Second is null ? First.Describe() : $"{First.Describe()} {(MatchAll ? "and" : "or")} {Second.Describe()}";
}

/// <summary>Excel's "Top 10…" filter: the largest or smallest N items, or N percent of items.</summary>
public sealed record TopFilter(int Count, bool Top = true, bool Percent = false) : ColumnFilter
{
    public override Func<string, bool> Prepare(IReadOnlyList<string> columnValues)
    {
        var numbers = columnValues.Select(v => TryNumber(v, out var n) ? n : (double?)null)
            .Where(n => n.HasValue).Select(n => n!.Value).ToList();
        if (numbers.Count == 0 || Count <= 0) return _ => false;

        int take = Percent
            ? Math.Max(1, (int)Math.Floor(numbers.Count * Math.Min(Count, 100) / 100.0))
            : Math.Min(Count, numbers.Count);
        numbers.Sort();
        // Ties with the cut-off value are included, as in Excel.
        double cutoff = Top ? numbers[^take] : numbers[take - 1];
        return cell => TryNumber(cell, out var n) && (Top ? n >= cutoff : n <= cutoff);
    }

    public override string Describe() => $"{(Top ? "top" : "bottom")} {Count}{(Percent ? "%" : " items")}";
}

/// <summary>Excel's "Above Average" / "Below Average" number filters.</summary>
public sealed record AverageFilter(bool Above) : ColumnFilter
{
    public override Func<string, bool> Prepare(IReadOnlyList<string> columnValues)
    {
        var numbers = columnValues.Select(v => TryNumber(v, out var n) ? n : (double?)null)
            .Where(n => n.HasValue).Select(n => n!.Value).ToList();
        if (numbers.Count == 0) return _ => false;
        double average = numbers.Average();
        return cell => TryNumber(cell, out var n) && (Above ? n > average : n < average);
    }

    public override string Describe() => Above ? "above average" : "below average";
}
