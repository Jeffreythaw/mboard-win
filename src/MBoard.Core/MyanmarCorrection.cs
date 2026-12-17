namespace MBoard.Core;

/// <summary>
/// Optional Myanmar spelling fixes (port of mboard-mac <c>TypingOptions.correction</c>): a few common
/// misspellings, a doubled vowel sign / medial typed twice, and asat + dot-below in the wrong order.
/// </summary>
public static class MyanmarCorrection
{
    private static readonly Dictionary<string, string> Spellings = new(StringComparer.Ordinal)
    {
        ["တာဝံ"] = "တာဝန်",
        ["ကျေးဇူးတင်ပါတယ"] = "ကျေးဇူးတင်ပါတယ်",
        ["အဆင်ပြေပါတယ"] = "အဆင်ပြေပါတယ်",
        ["မနက်ဖန်"] = "မနက်ဖြန်",
        ["ကျနော်"] = "ကျွန်တော်",
        ["အဆင်ပြေလာ"] = "အဆင်ပြေလား",
    };

    /// <summary>The corrected word, or null when there is nothing to fix.</summary>
    public static string? Fix(string raw)
    {
        if (string.IsNullOrEmpty(raw)) return null;
        if (Spellings.TryGetValue(raw, out var fixedWord)) return fixedWord;
        var sb = new System.Text.StringBuilder(raw.Length);
        foreach (var c in raw)
        {
            // The same vowel sign / medial / mark twice in a row (U+102B–U+103E) is a slip.
            if (sb.Length > 0 && sb[^1] == c && c is >= '\u102B' and <= '\u103E') continue;
            sb.Append(c);
        }
        var result = sb.ToString().Replace("\u103A\u1037", "\u1037\u103A", StringComparison.Ordinal);
        return result == raw ? null : result;
    }
}
