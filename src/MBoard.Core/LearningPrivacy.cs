namespace MBoard.Core;

/// <summary>
/// Never persist secrets or numbers into learned-words / bigrams.
/// Complements AI <see cref="AISuggester.IsSafePrefix"/> and <see cref="RewriteSecretGuard"/>.
/// </summary>
public static class LearningPrivacy
{
    /// <summary>False when the token looks like a secret, number, email/URL/path fragment, or empty.</summary>
    public static bool MayLearn(string word)
    {
        if (string.IsNullOrWhiteSpace(word)) return false;
        var t = word.Trim();
        if (t.Length == 0) return false;

        foreach (char c in t)
        {
            if (char.IsDigit(c) || (c >= '\u1040' && c <= '\u1049')) return false;
            if ("@:/\\#_?=&%$".Contains(c)) return false;
        }

        // Dots appear in host names ("gmail.com") and version-like tokens — skip those fragments.
        if (t.Contains('.') && t.Any(char.IsAsciiLetter)) return false;

        // URL / scheme crumbs often learned from emails ("https", "www", "com").
        if (t.Equals("http", StringComparison.OrdinalIgnoreCase)
            || t.Equals("https", StringComparison.OrdinalIgnoreCase)
            || t.Equals("www", StringComparison.OrdinalIgnoreCase)
            || t.Equals("com", StringComparison.OrdinalIgnoreCase)
            || t.Equals("org", StringComparison.OrdinalIgnoreCase)
            || t.Equals("net", StringComparison.OrdinalIgnoreCase))
            return false;

        if (RewriteSecretGuard.Refuses(t)) return false;
        if (RewriteSecretGuard.ContainsApiKeyPrefix(t)) return false;
        return true;
    }

    /// <summary>Same as <see cref="MayLearn"/> but also requires the language-specific shape checks.</summary>
    public static bool MayLearnWord(string word, bool isBurmese)
    {
        if (!MayLearn(word)) return false;
        if (isBurmese)
            return word.All(Completions.IsMyanmar) && Completions.ScalarCount(word) <= 48;
        var w = word.Trim();
        return w.Length >= 2 && w.All(c => Completions.IsAsciiLetter(c) || c == '\'');
    }
}
