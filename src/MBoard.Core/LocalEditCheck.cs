using System.Text.RegularExpressions;

namespace MBoard.Core;

/// <summary>
/// Port of mboard-mac LocalEditCheck helpers used by Auto Grammar 0.7.4
/// (<c>addedWords</c>). Full Local Writing assess/verdict lands with the AI Writing panel slice.
/// </summary>
public static class LocalEditCheck
{
    private static readonly HashSet<string> Stopwords = new(StringComparer.Ordinal)
    {
        "a", "an", "the", "and", "or", "but", "so", "if", "then", "than", "that", "this", "these", "those",
        "i", "me", "my", "we", "us", "our", "you", "your", "he", "him", "his", "she", "her", "it", "its",
        "they", "them", "their", "there", "here", "what", "which", "who", "whom", "whose", "when", "where",
        "why", "how", "is", "am", "are", "was", "were", "be", "been", "being", "do", "does", "did", "done",
        "have", "has", "had", "will", "would", "shall", "should", "can", "could", "may", "might", "must",
        "to", "of", "in", "on", "at", "by", "for", "with", "from", "about", "as", "into", "onto", "up",
        "down", "out", "over", "under", "again", "also", "just", "very", "too", "please", "kindly", "let",
        "know", "get", "got", "not", "no", "yes", "all", "any", "some", "each", "both", "more", "most",
        "much", "many", "such", "own", "same", "other", "now", "still", "yet", "already", "however",
        "hi", "hello", "dear", "thanks", "thank", "regards", "best", "s", "t", "ll", "re", "ve", "d", "m",
    };

    private static readonly Regex WordRe = new(@"[a-z]+", RegexOptions.Compiled);

    private static List<string> Words(string text)
    {
        var normal = text.Replace('’', '\'').ToLowerInvariant();
        return WordRe.Matches(normal).Select(m => m.Value).ToList();
    }

    public static string Stem(string word)
    {
        foreach (var suffix in new[] { "ing", "ed", "es", "ly", "s" })
        {
            if (word.Length > suffix.Length + 2 && word.EndsWith(suffix, StringComparison.Ordinal))
                return word[..^suffix.Length];
        }
        return word;
    }

    /// <summary>Edit distance where swapping two neighbouring letters ("recieve") counts as one edit.</summary>
    private static int Distance(string a, string b)
    {
        if (a.Length == 0) return b.Length;
        if (b.Length == 0) return a.Length;
        var aa = a.ToCharArray();
        var bb = b.ToCharArray();
        var d = new int[aa.Length + 1, bb.Length + 1];
        for (int i = 0; i <= aa.Length; i++) d[i, 0] = i;
        for (int j = 0; j <= bb.Length; j++) d[0, j] = j;
        for (int i = 1; i <= aa.Length; i++)
        {
            for (int j = 1; j <= bb.Length; j++)
            {
                int cost = aa[i - 1] == bb[j - 1] ? 0 : 1;
                d[i, j] = Math.Min(Math.Min(d[i - 1, j] + 1, d[i, j - 1] + 1), d[i - 1, j - 1] + cost);
                if (i > 1 && j > 1 && aa[i - 1] == bb[j - 2] && aa[i - 2] == bb[j - 1])
                    d[i, j] = Math.Min(d[i, j], d[i - 2, j - 2] + 1);
            }
        }
        return d[aa.Length, bb.Length];
    }

    /// <summary>
    /// Content words in <paramref name="result"/> that the writer never used.
    /// Spelling fixes and word forms ("donut" → "donuts") do not count.
    /// </summary>
    public static List<string> AddedWords(string source, string result)
    {
        var sourceWords = Words(source).ToHashSet(StringComparer.Ordinal);
        var sourceStems = sourceWords.Select(Stem).ToHashSet(StringComparer.Ordinal);
        var added = new List<string>();
        foreach (var word in Words(result))
        {
            if (Stopwords.Contains(word) || word.Length <= 2) continue;
            var s = Stem(word);
            if (sourceWords.Contains(word) || sourceStems.Contains(s)) continue;
            bool near = sourceWords.Any(src =>
                src.Length >= 3 && (src.StartsWith(s, StringComparison.Ordinal)
                    || s.StartsWith(Stem(src), StringComparison.Ordinal)
                    || Distance(src, word) <= (word.Length >= 6 ? 2 : 1)));
            if (!near && !added.Contains(word)) added.Add(word);
        }
        return added;
    }
}
