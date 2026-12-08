namespace MagicCSV.Core;

/// <summary>Scores case-insensitive subsequence matches for quick action search.</summary>
public static class FuzzyMatcher
{
    public static int? Score(string query, string candidate)
    {
        if (string.IsNullOrWhiteSpace(query)) return 0;
        int previous = -1;
        int score = 0;
        foreach (char character in query)
        {
            if (char.IsWhiteSpace(character)) continue;

            int match = -1;
            for (int i = previous + 1; i < candidate.Length; i++)
            {
                if (char.ToUpperInvariant(candidate[i]) == char.ToUpperInvariant(character))
                {
                    match = i;
                    break;
                }
            }

            if (match < 0) return null;

            score += match - previous - 1;
            if (match == 0 || !char.IsLetterOrDigit(candidate[match - 1]))
                score -= 3;
            if (match == previous + 1)
                score -= 2;
            previous = match;
        }

        return score + candidate.Length / 20;
    }
}
