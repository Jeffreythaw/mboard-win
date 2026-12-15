using System.Text.RegularExpressions;

namespace MBoard.Core;

/// <summary>
/// Port of mboard-mac LocalEditCheck: Auto Grammar <c>addedWords</c>, Local Translate
/// fact guards, and AI Writing panel assess/verdict (numbers/times/codes/weekdays).
/// </summary>
public static class LocalEditCheck
{
    public const string ChangedFactMessage = "A number, reference code or weekday changed. Nothing was replaced.";
    public const string ChangedQualifierMessage = "The edit may have changed a fact or qualifier. Nothing was replaced.";

    public abstract record Verdict
    {
        public sealed record Ok : Verdict;
        /// <summary>Shown under the preview; the user still decides with Tab.</summary>
        public sealed record Warn(IReadOnlyList<string> Messages) : Verdict;
        /// <summary>Nothing is shown to insert.</summary>
        public sealed record Block(string Message) : Verdict;
    }

    private static readonly Regex FactRe = new(
        @"[A-Z][A-Z0-9]*(?:[-/][A-Z0-9]+)+|[0-9]+(?:[.,:/-][0-9]+)*",
        RegexOptions.Compiled);

    private static readonly Regex QualifierRe = new(
        @"\b(?:not|no|never|none|without|except|unless|if|tentative|estimated|pending|only|may|might|could|must|subject to|excluding|including|sgd|usd|myr|gst|vat)\b",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly (string English, string Myanmar)[] WeekdayPairs =
    {
        ("monday", "တနင်္လာ"), ("tuesday", "အင်္ဂါ"), ("wednesday", "ဗုဒ္ဓဟူး"),
        ("thursday", "ကြာသပတေး"), ("friday", "သောကြာ"), ("saturday", "စနေ"), ("sunday", "တနင်္ဂနွေ"),
    };

    /// <summary>Numbers (Myanmar digits folded to ASCII) and reference codes such as "AHU-3/B".</summary>
    public static List<string> ProtectedFacts(string text)
    {
        var sb = new System.Text.StringBuilder(text.Length);
        foreach (var c in text)
        {
            if (c is >= '\u1040' and <= '\u1049') sb.Append((char)('0' + (c - '\u1040')));
            else sb.Append(c);
        }
        var ascii = sb.ToString();
        var facts = FactRe.Matches(ascii).Select(m => m.Value).ToList();
        facts.Sort(StringComparer.Ordinal);
        return facts;
    }

    /// <summary>Indices of English/Myanmar weekday names present in <paramref name="text"/>.</summary>
    public static List<int> Weekdays(string text)
    {
        var value = text.ToLowerInvariant().Normalize(System.Text.NormalizationForm.FormC);
        var found = new List<int>();
        for (int i = 0; i < WeekdayPairs.Length; i++)
        {
            var (english, myanmar) = WeekdayPairs[i];
            bool en = Regex.IsMatch(value, @"\b" + Regex.Escape(english) + @"\b");
            if (en || value.Contains(myanmar, StringComparison.Ordinal))
                found.Add(i);
        }
        return found;
    }

    /// <summary>Negations, conditions, hedges and currencies whose loss changes meaning.</summary>
    public static List<string> Qualifiers(string input)
    {
        var normal = input.Replace('’', '\'').ToLowerInvariant();
        normal = Regex.Replace(normal, @"[a-z]+n't\b", "not");
        var found = QualifierRe.Matches(normal).Select(m => m.Value.ToLowerInvariant()).ToList();
        found.Sort(StringComparer.Ordinal);
        return found;
    }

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

    /// <summary>Per AI Writing option (see <see cref="LocalWritingAction"/> check).</summary>
    public static Verdict Assess(string source, string result, LocalWritingCheck check)
    {
        switch (check)
        {
            case LocalWritingCheck.Grammar:
                return Assess(source, result, rewrite: false);
            case LocalWritingCheck.Faithful:
                return Assess(source, result, rewrite: true);
            case LocalWritingCheck.Reworded:
            {
                var trimmed = result.Trim();
                if (trimmed.Length == 0)
                    return new Verdict.Block("The local model returned nothing. Nothing was replaced.");
                if (!ProtectedFacts(source).SequenceEqual(ProtectedFacts(trimmed))
                    || !Weekdays(source).SequenceEqual(Weekdays(trimmed)))
                    return new Verdict.Block(ChangedFactMessage);
                // Tone/style may add "could" or "please"; only a changed negation matters.
                var negations = new HashSet<string>(StringComparer.Ordinal)
                    { "not", "no", "never", "none", "without", "except", "unless" };
                var before = Qualifiers(source).Where(negations.Contains).ToList();
                var after = Qualifiers(trimmed).Where(negations.Contains).ToList();
                return before.SequenceEqual(after)
                    ? new Verdict.Ok()
                    : new Verdict.Warn(new[] { "⚠ Check: a negation such as “not” changed" });
            }
            case LocalWritingCheck.Reply:
            {
                var trimmed = result.Trim();
                if (trimmed.Length == 0)
                    return new Verdict.Block("The local model returned nothing.");
                var known = ProtectedFacts(source).ToHashSet(StringComparer.Ordinal);
                var days = Weekdays(source).ToHashSet();
                var invented = ProtectedFacts(trimmed).Where(f => !known.Contains(f)).ToList();
                if (invented.Count > 0 || Weekdays(trimmed).Any(d => !days.Contains(d)))
                    return new Verdict.Block("The reply made up a number, time or day. Nothing was inserted.");
                return trimmed.Contains("[ ]", StringComparison.Ordinal)
                    ? new Verdict.Warn(new[] { "⚠ Fill in the [ ] before sending" })
                    : new Verdict.Ok();
            }
            default:
                throw new ArgumentOutOfRangeException(nameof(check), check, null);
        }
    }

    public static Verdict Assess(string source, string result, bool rewrite)
    {
        var trimmed = result.Trim();
        if (trimmed.Length == 0)
            return new Verdict.Block("The local model returned nothing. Nothing was replaced.");
        // Hard block in every mode: numbers, reference codes and weekdays must survive.
        if (!ProtectedFacts(source).SequenceEqual(ProtectedFacts(trimmed))
            || !Weekdays(source).SequenceEqual(Weekdays(trimmed)))
            return new Verdict.Block(ChangedFactMessage);

        var ratio = (double)trimmed.Length / Math.Max(1, source.Length);
        var lengthOk = source.Length < 40 || (ratio <= 1.5 && ratio >= 0.65);
        var qualifiersOk = Qualifiers(source).SequenceEqual(Qualifiers(trimmed));
        var added = AddedWords(source, trimmed);

        if (!rewrite)
        {
            if (!lengthOk || !qualifiersOk) return new Verdict.Block(ChangedQualifierMessage);
            return added.Count == 0
                ? new Verdict.Ok()
                : new Verdict.Warn(new[] { "⚠ Check: added " + Quoted(added) });
        }

        var warnings = new List<string>();
        if (added.Count > 0) warnings.Add("⚠ Check: added " + Quoted(added));
        if (!qualifiersOk)
        {
            var before = Qualifiers(source);
            var after = Qualifiers(trimmed);
            var lost = before.Where(q => before.Count(x => x == q) > after.Count(x => x == q)).ToList();
            var gained = after.Where(q => after.Count(x => x == q) > before.Count(x => x == q)).ToList();
            var changed = lost.Concat(gained).Distinct(StringComparer.Ordinal).ToList();
            warnings.Add("⚠ Check: changed " + Quoted(changed.Count == 0 ? new List<string> { "a qualifier" } : changed));
        }
        // Rewrites are meant to trim filler, so only a drastic length change is worth a note.
        if (source.Length >= 40 && (ratio < 0.4 || ratio > 2))
            warnings.Add(ratio < 1 ? "⚠ Check: much shorter than your text" : "⚠ Check: much longer than your text");

        return warnings.Count == 0 ? new Verdict.Ok() : new Verdict.Warn(warnings);
    }

    private static string Quoted(IReadOnlyList<string> words) =>
        string.Join(", ", words.Take(4).Select(w => "“" + w + "”")) + (words.Count > 4 ? "…" : "");
}
