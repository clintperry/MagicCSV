using System.Text.RegularExpressions;

namespace MagicCSV.Core;

/// <summary>Applies one regular-expression replacement with a bounded match time.</summary>
public sealed class RegexTextReplacer
{
    private static readonly TimeSpan MatchTimeout = TimeSpan.FromMilliseconds(100);
    private readonly Regex _regex;
    private readonly string _replacement;

    public RegexTextReplacer(string pattern, string replacement, bool ignoreCase = false)
    {
        if (pattern.Length == 0)
            throw new ArgumentException("Enter a regular expression.", nameof(pattern));

        var options = RegexOptions.CultureInvariant | RegexOptions.Singleline;
        if (ignoreCase) options |= RegexOptions.IgnoreCase;
        _regex = new Regex(pattern, options, MatchTimeout);
        _replacement = replacement;
    }

    public string Replace(string text) => _regex.Replace(text ?? string.Empty, _replacement);
}
