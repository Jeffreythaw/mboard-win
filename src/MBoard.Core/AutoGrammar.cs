using System.Text.RegularExpressions;

namespace MBoard.Core;

/// <summary>Port of mboard-mac AutoGrammar.swift (sentence extraction, gates, decisions, placeholder restore).</summary>
public static class AutoGrammar
{
    public static readonly HashSet<char> Terminators = new() { '။', '.', '?', '!', '…' };
    public static readonly HashSet<char> Closers = new() { '"', '\'', '”', '’', ')', ']', '»' };
    public const int MinLetters = 4;
    public const int MinLettersUnfinished = 8;

    /// <param name="Text">The sentence exactly as in the document (no leading space).</param>
    /// <param name="Trailing">Text between the extracted sentence and the caret (kept, not replaced).
    /// May be trailing spaces, or spaces plus a half-typed last word when <see cref="ExcludesTrailingWord"/>.</param>
    /// <param name="ExcludesTrailingWord">True when a half-typed last word was left out of <see cref="Text"/>.</param>
    public sealed record Extracted(string Text, string Trailing, bool Unfinished, bool ExcludesTrailingWord = false);

    private static bool IsNewline(char c) => c is '\n' or '\r' or '\u2028' or '\u2029';

    /// <summary>Last complete sentence at the end of <paramref name="window"/> (text right before the caret).</summary>
    public static Extracted? ExtractLast(string window)
    {
        if (window.Length == 0) return null;
        int end = window.Length;
        while (end > 0 && Closers.Contains(window[end - 1])) end--;
        if (end == 0 || !Terminators.Contains(window[end - 1])) return null;
        int i = end - 1;
        while (i > 0 && Terminators.Contains(window[i - 1])) i--;
        int start = 0;
        for (int j = i - 1; j >= 0; j--)
        {
            char c = window[j];
            if (IsNewline(c)) { start = j + 1; break; }
            if (Terminators.Contains(c))
            {
                char next = j + 1 < window.Length ? window[j + 1] : ' ';
                if (c == '။' || char.IsWhiteSpace(next) || Closers.Contains(next)) { start = j + 1; break; }
            }
        }
        while (start < window.Length && (char.IsWhiteSpace(window[start]) || Closers.Contains(window[start]))) start++;
        if (start >= window.Length) return null;
        var text = window[start..];
        if (text.Count(char.IsLetter) < MinLetters) return null;
        return new Extracted(text, "", false);
    }

    /// <summary>The sentence the caret sits at the end of, finished or not (idle trigger).</summary>
    public static Extracted? ExtractCurrent(string window)
    {
        if (ExtractLast(window) is Extracted finished) return finished;
        int end = window.Length;
        while (end > 0 && (window[end - 1] == ' ' || window[end - 1] == ' ')) end--;
        if (end == 0 || IsNewline(window[end - 1])) return null;
        var trailing = window[end..];
        if (ExtractLast(window[..end]) is Extracted f) return f with { Trailing = trailing };
        int start = 0;
        for (int j = end - 1; j >= 0; j--)
        {
            char c = window[j];
            if (IsNewline(c)) { start = j + 1; break; }
            if (Terminators.Contains(c))
            {
                char next = j + 1 < window.Length ? window[j + 1] : ' ';
                if (c == '။' || char.IsWhiteSpace(next) || Closers.Contains(next)) { start = j + 1; break; }
            }
        }
        while (start < end && (char.IsWhiteSpace(window[start]) || Closers.Contains(window[start]))) start++;
        if (start >= end) return null;
        // No space before the caret: the last word may still be half typed ("ကျေး", "quo").
        // Leave it out of what is read, sent and replaced; it is the user's, not the model's.
        if (trailing.Length == 0)
        {
            int cut = end;
            while (cut > start && !char.IsWhiteSpace(window[cut - 1])) cut--;
            int kept = cut;
            while (cut > start && char.IsWhiteSpace(window[cut - 1])) cut--;
            if (cut <= start) return null;
            var keptText = window[start..cut];
            if (keptText.Count(char.IsLetter) < MinLettersUnfinished) return null;
            return new Extracted(keptText, window[cut..], true, ExcludesTrailingWord: kept < end);
        }
        var text = window[start..end];
        if (text.Count(char.IsLetter) < MinLettersUnfinished) return null;
        return new Extracted(text, trailing, true);
    }

    private static readonly HashSet<string> RomanizedTokens = new(StringComparer.Ordinal)
    {
        "lar", "nai", "bu", "pyan", "kyay", "zu", "pyu", "thwe", "tal", "mal", "yin", "naw",
        "hma", "par", "nay", "bal", "lal", "kwa", "gyi", "lay", "khin", "myo", "ywar", "sar",
        "thar", "nya", "sone", "kaung", "tae", "phyit", "pee", "shi", "ma", "net", "ko", "ar",
    };

    public static bool LooksRomanizedBurmese(string text)
    {
        if (text.Any(c => c >= 'က' && c <= '႟')) return false;
        var tokens = Regex.Split(text.ToLowerInvariant(), @"[^\p{L}]+").Where(t => t.Length > 0).ToList();
        if (tokens.Count == 0) return false;
        int hits = tokens.Count(RomanizedTokens.Contains);
        return hits >= 2 && hits * 3 >= tokens.Count;
    }

    public static string KeepTrailingPunctuation(string original, string corrected)
    {
        var o = original.Trim(' ', '\t');
        if (o.Length == 0 || Terminators.Contains(o[^1])) return corrected;
        var c = corrected;
        while (c.Length > 0 && Terminators.Contains(c[^1])) c = c[..^1];
        return c.Length == 0 ? corrected : c;
    }

    public static bool IsSafeForAutoApply(string original, string corrected)
    {
        int o = Completions.ScalarCount(original);
        return o > 0 && Completions.ScalarCount(corrected) >= o * 0.6;
    }

    public static string NormalizeWhitespace(string s) => string.Join(' ', s.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    public static bool ShouldShow(string original, string corrected, bool changed) =>
        changed && NormalizeWhitespace(original) != NormalizeWhitespace(corrected);

    /// <summary>
    /// Grammar fixes only: refuse a result that continues the text (completes the last word,
    /// adds words at the end) or brings in content words the writer never used.
    /// Port of Mac <c>AutoGrammarDecision.addsContent</c> (0.7.4).
    /// </summary>
    public static bool AddsContent(string original, string corrected)
    {
        static string Core(string s)
        {
            var t = NormalizeWhitespace(s);
            while (t.Length > 0 && (Terminators.Contains(t[^1]) || Closers.Contains(t[^1]) || t[^1] is ',' or '၊'))
                t = t[..^1];
            return t.Trim();
        }
        var o = Core(original);
        var c = Core(corrected);
        if (o.Length == 0) return true;
        // Pure continuation: same text with more after it.
        if (c.Length > o.Length && c.StartsWith(o, StringComparison.OrdinalIgnoreCase)) return true;
        // Myanmar has no spaces between words, so count Myanmar letters instead of words.
        static int MyanmarLetters(string s) =>
            s.Count(ch => (ch >= '\u1000' && ch <= '\u102A') || (ch >= '\u103F' && ch <= '\u104F'));
        int mo = MyanmarLetters(o), mc = MyanmarLetters(c);
        if (mc > mo + Math.Max(2, mo / 5)) return true;
        return LocalEditCheck.AddedWords(o, c).Count > 0;
    }

    /// <summary>Exact surface text for each placeholder, recovered by aligning masked text with the original.</summary>
    public static Dictionary<string, string>? SurfaceMap(string original, string masked)
    {
        var matches = Regex.Matches(masked, @"\{([NTC]\d+)\}");
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        if (matches.Count == 0) return map;
        var literals = new List<string>();
        var ids = new List<string>();
        int cursor = 0;
        foreach (Match m in matches)
        {
            literals.Add(masked[cursor..m.Index]);
            ids.Add(m.Groups[1].Value);
            cursor = m.Index + m.Length;
        }
        literals.Add(masked[cursor..]);
        if (!original.StartsWith(literals[0], StringComparison.Ordinal)) return null;
        var rest = original[literals[0].Length..];
        for (int k = 0; k < ids.Count; k++)
        {
            var nextLiteral = literals[k + 1];
            string surface;
            if (k == ids.Count - 1)
            {
                if (!rest.EndsWith(nextLiteral, StringComparison.Ordinal)) return null;
                surface = rest[..^nextLiteral.Length];
                rest = "";
            }
            else
            {
                if (nextLiteral.Length == 0) return null;
                int r = rest.IndexOf(nextLiteral, StringComparison.Ordinal);
                if (r < 0) return null;
                surface = rest[..r];
                rest = rest[(r + nextLiteral.Length)..];
            }
            if (surface.Length == 0) return null;
            if (map.TryGetValue(ids[k], out var existing) && existing != surface) return null;
            map[ids[k]] = surface;
        }
        return map;
    }

    private static bool SurfaceIsConsistent(Dictionary<string, string> surface, MaskResult mask)
    {
        if (!surface.Keys.ToHashSet().SetEquals(mask.Map.Keys)) return false;
        foreach (var (id, text) in surface)
        {
            var value = mask.Map[id];
            if (value.Kind == "custom") { if (text != value.Original) return false; continue; }
            var kind = id.StartsWith('T') ? "T" : "N";
            if (RewriteMasking.Mask(text).Masked != "{" + kind + "1}") return false;
        }
        return true;
    }

    /// <summary>Put the user's own digits / times / terms back exactly as typed.</summary>
    public static string? Restore(string corrected, string original, MaskResult mask)
    {
        if (SurfaceMap(original, mask.Masked) is Dictionary<string, string> surface && SurfaceIsConsistent(surface, mask))
        {
            var result = corrected;
            foreach (var key in surface.Keys.OrderByDescending(k => k.Length).ThenByDescending(k => k, StringComparer.Ordinal))
                result = result.Replace("{" + key + "}", surface[key]);
            return Regex.IsMatch(result, @"\{[NTC]\d+\}") ? null : result;
        }
        bool myanmar = original.Any(c => c >= 'က' && c <= '႟');
        return RewriteMasking.Unmask(corrected, mask.Map, targetEnglish: !myanmar);
    }
}

/// <summary>Sliding one-minute window.</summary>
public sealed class RateLimiter
{
    private readonly List<DateTime> _sent = new();
    public int MaxPerMinute { get; set; }
    public RateLimiter(int maxPerMinute) => MaxPerMinute = maxPerMinute;

    public bool TryAcquire(DateTime now)
    {
        _sent.RemoveAll(t => (now - t).TotalSeconds >= 60);
        if (MaxPerMinute <= 0 || _sent.Count >= MaxPerMinute) return false;
        _sent.Add(now);
        return true;
    }
}

/// <summary>Session-only hashes of sentences already checked (never the text itself).</summary>
public sealed class RecentSentences
{
    private readonly Queue<int> _order = new();
    private readonly HashSet<int> _set = new();
    private static int Key(string s) => AutoGrammar.NormalizeWhitespace(s).GetHashCode();
    public bool Contains(string s) => _set.Contains(Key(s));
    public void Insert(string s)
    {
        int k = Key(s);
        if (!_set.Add(k)) return;
        _order.Enqueue(k);
        while (_order.Count > 64) _set.Remove(_order.Dequeue());
    }
}
