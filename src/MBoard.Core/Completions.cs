using System.Globalization;
using System.Text;

namespace MBoard.Core;

/// <summary>What accepting a candidate does (ported from mboard-mac Completion.Action).</summary>
public enum CandidateKind
{
    /// Insert <see cref="SuggestionItem.Suffix"/> at the caret (word completion / next word).
    Append,
    /// Replace the text right before the caret (<see cref="SuggestionItem.Replace"/>) with the title
    /// (typo fix, contraction, joined phrase, text replacement, arithmetic result).
    Replace,
    /// AI Rewrite variant: replaces the snapshotted draft.
    RewriteVariant,
    /// Auto Grammar suggestion: replaces the just-finished sentence.
    Grammar,
    /// Non-insertable row (error / guidance / confirm). Tab runs <see cref="SuggestionItem.ActionId"/>.
    Action,
    /// Tap-to-correct "keep" row (Mac <c>.keep</c>): the typed spelling (<see cref="SuggestionItem.Replace"/>)
    /// is intended. Inserts nothing, stops autocorrect from changing it and learns it.
    Keep,
}

public readonly record struct SuggestionItem(string Title, string Suffix, bool Learned = false, bool IsAI = false)
{
    public CandidateKind Kind { get; init; } = CandidateKind.Append;
    /// <summary>For Replace rows: the exact text immediately before the caret that the title replaces.</summary>
    public string? Replace { get; init; }
    /// <summary>Short label shown on the right of the row (Friendly / Professional / Brief / Grammar …).</summary>
    public string? Label { get; init; }
    /// <summary>For Action rows: confirm-app / dismiss / configure …</summary>
    public string? ActionId { get; init; }
    /// <summary>User text-shortcut row (Mac <c>Completion.isShortcut</c>) — accepted without learning.</summary>
    public bool IsShortcut { get; init; }

    public bool IsInsertable => Kind != CandidateKind.Action;

    public static SuggestionItem ReplaceWith(string replacement, string input, string? label = null) =>
        new(replacement, "") { Kind = CandidateKind.Replace, Replace = input, Label = label };

    /// <summary>Keep row shown as “typed” beside a spelling fix.</summary>
    public static SuggestionItem KeepSpelling(string typed) =>
        new($"“{typed}”", "") { Kind = CandidateKind.Keep, Replace = typed };

    public static SuggestionItem ActionRow(string message, string actionId = "dismiss") =>
        new(message, "", IsAI: true) { Kind = CandidateKind.Action, ActionId = actionId };
}

/// <summary>
/// Offline English / Burmese completion rules ported from mboard-mac Completions.swift:
/// joined phrases, common typos, contractions, everyday + work vocabulary and the
/// conversational Burmese allowlist with its speech-ending ranking.
/// </summary>
public static class Completions
{
    public static string Key(string word) => word.ToLowerInvariant().Replace('’', '\'');

    // ---------------- English

    private static readonly Dictionary<string, string> CommonTypos =
        MacData.CommonTypos.ToDictionary(t => t.Typo, t => t.Fix, StringComparer.Ordinal);

    private static readonly Dictionary<string, string> ContractionMap = BuildContractions();
    private static readonly HashSet<string> Ambiguous = new(MacData.AmbiguousContractions, StringComparer.Ordinal);

    private static Dictionary<string, string> BuildContractions()
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var form in MacData.Contractions)
            map[Key(form).Replace("'", "")] = form;
        return map;
    }

    private static readonly Dictionary<string, string> JoinedPrefixes = BuildJoinedPrefixes();

    private static Dictionary<string, string> BuildJoinedPrefixes()
    {
        var index = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var phrase in MacData.JoinedPhrases)
        {
            var words = phrase.Split(' ');
            var prefix = words[0];
            foreach (var letter in words[1])
            {
                prefix += letter;
                if (!index.ContainsKey(prefix) || prefix.Length == phrase.Length - 1)
                    index[prefix] = phrase;
            }
        }
        return index;
    }

    private static readonly HashSet<string> Everyday = new(MacData.EverydayEnglish.Select(Key), StringComparer.Ordinal);

    public static readonly string[] WorkEnglishWords = BuildWorkEnglish();
    private static readonly HashSet<string> WorkSet = new(WorkEnglishWords.Select(Key), StringComparer.Ordinal);
    private static readonly Dictionary<string, int> WorkOrder =
        WorkEnglishWords.Select((w, i) => (Key(w), i)).ToDictionary(x => x.Item1, x => x.i, StringComparer.Ordinal);

    private static string[] BuildWorkEnglish()
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var ordered = new List<string>();
        foreach (var word in MacData.WorkEnglishCurated)
        {
            var k = Key(word);
            if (k.Length < 2 || !k.All(char.IsLetter) || !seen.Add(k)) continue;
            ordered.Add(word);
        }
        return ordered.ToArray();
    }

    public static IReadOnlyList<string> EverydayEnglishWords => MacData.EverydayEnglish;
    public static bool IsEverydayEnglish(string word) => Everyday.Contains(Key(word));
    public static bool IsWorkEnglish(string word) => WorkSet.Contains(Key(word));
    public static bool IsPreferredEnglish(string word) => IsEverydayEnglish(word) || IsWorkEnglish(word);

    public static bool IsCommonEnglishTypo(string word)
    {
        var k = Key(word);
        return CommonTypos.ContainsKey(k) || (ContractionMap.ContainsKey(k) && !Ambiguous.Contains(k));
    }

    public static string? CommonEnglishTypoCorrection(string word) =>
        CommonTypos.TryGetValue(Key(word), out var fix) ? fix : null;

    /// <summary>Unambiguous contraction restore (apostrophe omitted), or null.</summary>
    public static string? EnglishContraction(string word)
    {
        var k = Key(word).Replace("'", "");
        return ContractionMap.TryGetValue(k, out var form) && !Ambiguous.Contains(k) ? form : null;
    }

    /// <summary>Lower is better: prefer shorter completions (list order only breaks ties).</summary>
    public static int EnglishWorkRankScore(string word, string prefix)
    {
        var needle = Key(prefix);
        var spelling = Key(word);
        if (!spelling.StartsWith(needle, StringComparison.Ordinal) || spelling == needle) return int.MaxValue;
        int added = Math.Max(1, spelling.Length - needle.Length);
        int score = added;
        if (added > 6) score += added - 6;
        if (added > 10) score += (added - 10) * 2;
        return score;
    }

    public static List<string> RankedWorkEnglish(string prefix, int limit = 8)
    {
        var needle = Key(prefix);
        if (needle.Length == 0) return new List<string>();
        return WorkEnglishWords
            .Where(w => { var k = Key(w); return k.StartsWith(needle, StringComparison.Ordinal) && k != needle; })
            .OrderBy(w => EnglishWorkRankScore(w, prefix))
            .ThenBy(w => WorkOrder.TryGetValue(Key(w), out var i) ? i : int.MaxValue)
            .Take(limit)
            .ToList();
    }

    public static string ApplyCase(string typed, string target)
    {
        if (typed.Length > 1 && typed == typed.ToUpperInvariant() && typed.Any(char.IsLetter))
            return target.ToUpperInvariant();
        if (typed.Length > 0 && char.IsUpper(typed[0]) && target.Length > 0)
            return char.ToUpperInvariant(target[0]) + target[1..];
        return target;
    }

    /// <summary>"seeyou" → "see you" (only after the second word has been started).</summary>
    public static SuggestionItem? JoinedPhrase(string source)
    {
        if (!JoinedPrefixes.TryGetValue(Key(source), out var phrase)) return null;
        int space = phrase.IndexOf(' ');
        if (space < 0) return null;
        var joined = phrase.Replace(" ", "");
        var title = source[..space] + " " + source[space..] + joined[source.Length..];
        if (source.Length > 1 && source == source.ToUpperInvariant()) title = title.ToUpperInvariant();
        return SuggestionItem.ReplaceWith(title, source);
    }

    /// <summary>
    /// Correction rows for the word before the caret, most useful first (mboard-mac englishSuggestions):
    /// joined phrase ("seeyou" → "see you"), common typo fix, unambiguous contraction ("dont" → "don't").
    /// Ambiguous contractions ("ill", "its", "well" …) come back in <paramref name="secondary"/> so the caller
    /// can offer them after ordinary completions. <paramref name="known"/>: the user taught this exact spelling.
    /// </summary>
    public static List<SuggestionItem> EnglishCorrections(string source, bool known, out SuggestionItem? secondary,
                                                          IReadOnlyDictionary<string, string>? personalCase = null)
    {
        secondary = null;
        var choices = new List<SuggestionItem>();
        if (source.Length == 0) return choices;
        var seen = new HashSet<string>(StringComparer.Ordinal) { Key(source) };
        bool allCaps = source.Length > 1 && source == source.ToUpperInvariant();

        SuggestionItem Cased(string spelling)
        {
            string title = allCaps ? spelling.ToUpperInvariant()
                : char.IsUpper(source[0]) ? char.ToUpperInvariant(spelling[0]) + spelling[1..]
                : spelling;
            return SuggestionItem.ReplaceWith(title, source);
        }

        void Offer(string spelling)
        {
            if (choices.Count >= 3 || !seen.Add(Key(spelling))) return;
            choices.Add(Cased(spelling));
        }

        if (JoinedPhrase(source) is SuggestionItem phrase)
        {
            choices.Add(phrase);
            seen.Add(Key(phrase.Title));
        }
        var literal = Key(source);
        string? preferred = null;
        personalCase?.TryGetValue(literal, out preferred);
        bool sameSpelling = known && (preferred ?? source) == source;
        if (!sameSpelling && CommonTypos.TryGetValue(literal, out var fix)) Offer(fix);

        var noApostrophe = literal.Replace("'", "");
        if (noApostrophe == literal && ContractionMap.TryGetValue(noApostrophe, out var contraction))
        {
            if (Ambiguous.Contains(noApostrophe) || known)
            {
                if (seen.Add(Key(contraction))) secondary = Cased(contraction);
            }
            else Offer(contraction);
        }
        if (source == "i") choices.Insert(0, SuggestionItem.ReplaceWith("I", source));
        // Learned personal capitalisation (e.g. "iphone" → "iPhone").
        if (known && !allCaps && preferred is not null && preferred != source
            && string.Equals(preferred, source, StringComparison.OrdinalIgnoreCase))
            choices.Add(SuggestionItem.ReplaceWith(preferred, source) with { Learned = true });
        return choices;
    }

    // ---------------- Burmese

    private static readonly Dictionary<string, int> ConversationalOrder = BuildConversationalOrder();

    private static Dictionary<string, int> BuildConversationalOrder()
    {
        var map = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int i = 0; i < MacData.ConversationalBurmese.Length; i++)
            map.TryAdd(MacData.ConversationalBurmese[i], i);
        return map;
    }

    public static bool IsConversationalBurmese(string word) => ConversationalOrder.ContainsKey(word);

    /// <summary>Unicode scalar count (Swift unicodeScalars.count).</summary>
    public static int ScalarCount(string s)
    {
        int n = 0;
        for (int i = 0; i < s.Length; i++)
        {
            n++;
            if (char.IsHighSurrogate(s[i]) && i + 1 < s.Length && char.IsLowSurrogate(s[i + 1])) i++;
        }
        return n;
    }

    /// <summary>Lower is better. Short spoken endings first.</summary>
    public static int BurmeseConversationalRankScore(string word, string prefix)
    {
        int prefixLen = ScalarCount(prefix);
        int scalars = ScalarCount(word);
        int added = Math.Max(1, scalars - prefixLen);
        int score = added;
        if (word.EndsWith("ပါတယ်", StringComparison.Ordinal) || word.EndsWith("တယ်", StringComparison.Ordinal)
            || word.EndsWith("လား", StringComparison.Ordinal) || word.EndsWith("ဘူး", StringComparison.Ordinal)
            || word.EndsWith("မယ်", StringComparison.Ordinal) || word.EndsWith("ပါပြီ", StringComparison.Ordinal)
            || word.EndsWith("ပါ", StringComparison.Ordinal) || word.EndsWith("နော်", StringComparison.Ordinal))
            score -= 2;
        if (prefixLen <= 2 && scalars > 10) score += scalars - 10;
        return score;
    }

    public static List<string> ConversationalMatches(string prefix)
    {
        return MacData.ConversationalBurmese
            .Distinct()
            .Where(w => w.StartsWith(prefix, StringComparison.Ordinal) && w != prefix)
            .OrderBy(w => BurmeseConversationalRankScore(w, prefix))
            .ThenBy(w => ConversationalOrder[w])
            .ToList();
    }

    private static readonly string[] FormalSuffixes = { "သည်", "သော", "ခြင်း", "၏", "၍", "နှင့်", "သော်", "မည်" };

    /// <summary>
    /// Corpus counts from myWord (MIT) loaded from <c>BurmeseWordFreq.txt</c>.
    /// See <c>resources/BurmeseWordFreq-LICENSE.txt</c>.
    /// </summary>
    private static Dictionary<string, int> _burmeseFrequencies = new(StringComparer.Ordinal);

    /// <summary>Load tab-separated <c>word\tcount</c> lines (Mac <c>BurmeseWordFreq.txt</c>).</summary>
    public static void LoadBurmeseFrequencies(string? filePath)
    {
        var next = new Dictionary<string, int>(StringComparer.Ordinal);
        if (!string.IsNullOrEmpty(filePath) && File.Exists(filePath))
        {
            next.EnsureCapacity(16_000);
            foreach (var line in File.ReadLines(filePath, Encoding.UTF8))
            {
                int tab = line.IndexOf('\t');
                if (tab <= 0) continue;
                if (!int.TryParse(line.AsSpan(tab + 1), NumberStyles.Integer, CultureInfo.InvariantCulture, out int count))
                    continue;
                next[line[..tab]] = count;
            }
        }
        _burmeseFrequencies = next;
    }

    public static int BurmeseFrequency(string word) =>
        _burmeseFrequencies.TryGetValue(word, out int count) ? count : 0;

    /// <summary>
    /// Bonus subtracted from the length penalty: ~log2(count), capped so a very common long
    /// word still cannot beat a short exact continuation by too much (Mac Completions.swift).
    /// </summary>
    public const int MaxFrequencyBonus = 14;

    public static int FrequencyBonus(int count)
    {
        if (count <= 1) return 0;
        return Math.Min(MaxFrequencyBonus, (int)Math.Log2(count));
    }

    /// <summary>
    /// Lower is better. Length / formal penalties minus myWord corpus frequency bonus
    /// (Mac <c>rankScore − frequencyBonus</c>).
    /// </summary>
    public static int BurmeseDictionaryRankScore(string word, string prefix)
    {
        int prefixLen = ScalarCount(prefix);
        int scalars = ScalarCount(word);
        int added = Math.Max(1, scalars - prefixLen);
        int penalty = added;
        if (added > 4) penalty += (added - 4) * 2;
        if (added > 8) penalty += (added - 8) * 3;
        if (scalars > 5 && FormalSuffixes.Any(s => word.EndsWith(s, StringComparison.Ordinal))) penalty += 18;
        if (scalars > 12) penalty += (scalars - 12) * 3;
        return penalty - FrequencyBonus(BurmeseFrequency(word));
    }

    public static bool IsMyanmar(char c) => c >= 'က' && c <= '႟';

    /// <summary>Trailing English word in <paramref name="text"/> (letters + apostrophes, leading apostrophes dropped).</summary>
    public static string EnglishPrefix(string text)
    {
        int i = text.Length;
        while (i > 0 && (IsAsciiLetter(text[i - 1]) || text[i - 1] == '\'' || text[i - 1] == '’')) i--;
        var tail = text[i..];
        int j = 0;
        while (j < tail.Length && !IsAsciiLetter(tail[j])) j++;
        return tail[j..];
    }

    public static bool IsAsciiLetter(char c) => (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z');
}
