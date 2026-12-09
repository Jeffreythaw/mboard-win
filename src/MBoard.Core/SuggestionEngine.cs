using System.Text;

namespace MBoard.Core;

/// <summary>
/// Offline Burmese + English suggestion engine (port of mboard-mac SmartSuggester + Completions):
/// learned words (decay + context) → personal bigrams → conversational allowlist → BurmeseWords.txt;
/// English learned → bigrams → typo / contraction / joined-phrase fixes → work + everyday vocabulary;
/// next-word: bigrams → trigrams → built-in phrase continuations.
/// Not thread-safe: <see cref="KeyboardEngine"/> calls it under its lock.
/// </summary>
public sealed class SuggestionEngine
{
    private readonly List<string> _burmeseDict = new();

    public LearnedWords Learned { get; private set; } = new();
    public BigramStore Bigrams { get; private set; } = new();

    public void LoadBurmeseDictionary(string filePath)
    {
        _burmeseDict.Clear();
        if (!File.Exists(filePath)) return;
        foreach (var line in File.ReadLines(filePath, Encoding.UTF8))
        {
            var trimmed = line.Trim();
            if (trimmed.Length > 0) _burmeseDict.Add(trimmed);
        }
        // Prefix lookup uses a binary search, so the list must be in ordinal order.
        _burmeseDict.Sort(StringComparer.Ordinal);
    }

    public void SetLearned(LearnedWords learned) => Learned = learned;
    public void SetBigrams(BigramStore bigrams) => Bigrams = bigrams;

    public bool DictionaryContains(string word)
    {
        int i = LowerBound(_burmeseDict, word);
        return i < _burmeseDict.Count && _burmeseDict[i] == word;
    }

    // ---------------- learning

    public void RecordBigram(string? previous, string current) => Bigrams.Record(previous, current);

    public void RecordWord(string word, bool isBurmese, string? previous, bool typed)
    {
        if (string.IsNullOrWhiteSpace(word)) return;
        if (isBurmese)
        {
            if (!word.All(c => Completions.IsMyanmar(c)) || Completions.ScalarCount(word) > 48) return;
            Learned.Record(word, WordLanguage.Burmese, previous, typed);
        }
        else
        {
            var w = word.Trim();
            if (w.Length < 2 || !w.All(c => Completions.IsAsciiLetter(c) || c == '\'')) return;
            bool intentionalCase = w != w.ToLowerInvariant() && !(w.Length > 1 && w == w.ToUpperInvariant())
                                   && !(char.IsUpper(w[0]) && w[1..] == w[1..].ToLowerInvariant());
            Learned.Record(w, WordLanguage.English, previous, typed, intentionalCase);
        }
    }

    // ---------------- Burmese

    public List<SuggestionItem> SuggestBurmese(string text, string? previousWord = null, int limit = 5)
    {
        if (string.IsNullOrEmpty(text)) return new List<SuggestionItem>();
        var ranking = Learned.GetRanking(WordLanguage.Burmese, previousWord);
        // Try the whole unspaced run first, then each later syllable start (mboard-mac burmesePrefixes).
        foreach (var prefix in BurmesePrefixes(text))
        {
            var results = SuggestBurmesePrefix(prefix, previousWord, ranking.Words, limit);
            if (results.Count > 0) return results;
        }
        return new List<SuggestionItem>();
    }

    public static List<string> BurmesePrefixes(string text)
    {
        // Trailing Myanmar run (max 48 chars), then every syllable start not preceded by a virama.
        int start = text.Length;
        while (start > 0 && text.Length - start < 48 && text[start - 1] >= 'က' && text[start - 1] <= 'ဿ') start--;
        var run = text[start..];
        var result = new List<string>();
        for (int i = 0; i < run.Length; i++)
        {
            char c = run[i];
            if (c >= 'က' && c <= 'ဪ' && (i == 0 || run[i - 1] != '္'))
                result.Add(run[i..]);
        }
        return result;
    }

    private List<SuggestionItem> SuggestBurmesePrefix(string prefix, string? previousWord, List<string> learned, int limit)
    {
        var results = new List<SuggestionItem>();
        var seen = new HashSet<string>(StringComparer.Ordinal) { prefix };

        void Add(string candidate, bool isLearned)
        {
            if (results.Count >= limit || !candidate.StartsWith(prefix, StringComparison.Ordinal) || !seen.Add(candidate)) return;
            results.Add(new SuggestionItem(candidate, candidate[prefix.Length..], isLearned));
        }

        foreach (var w in learned) Add(w, true);
        foreach (var w in Bigrams.Next(previousWord)) Add(w, true);
        foreach (var w in Completions.ConversationalMatches(prefix)) Add(w, false);
        if (results.Count < limit && _burmeseDict.Count > 0)
        {
            int idx = LowerBound(_burmeseDict, prefix);
            var candidates = new List<string>();
            for (int i = idx; i < _burmeseDict.Count && candidates.Count < 96; i++)
            {
                if (!_burmeseDict[i].StartsWith(prefix, StringComparison.Ordinal)) break;
                if (_burmeseDict[i] != prefix) candidates.Add(_burmeseDict[i]);
            }
            foreach (var w in candidates.Select((w, i) => (w, i))
                         .OrderBy(x => Completions.BurmeseDictionaryRankScore(x.w, prefix)).ThenBy(x => x.i).Select(x => x.w))
                Add(w, false);
        }
        return results;
    }

    // ---------------- English

    public List<SuggestionItem> SuggestEnglish(string word, string? previousWord = null, bool canReplace = true, int limit = 5)
    {
        var results = new List<SuggestionItem>();
        if (string.IsNullOrEmpty(word)) return results;
        var lower = word.ToLowerInvariant();
        var seen = new HashSet<string>(StringComparer.Ordinal) { lower };
        var ranking = Learned.GetRanking(WordLanguage.English, previousWord);

        void AddPrefix(string candidate, bool learned)
        {
            if (results.Count >= limit) return;
            var cl = candidate.ToLowerInvariant();
            if (!cl.StartsWith(lower, StringComparison.Ordinal) || !seen.Add(cl)) return;
            var preferred = ranking.PersonalCase.TryGetValue(Completions.Key(candidate), out var p) ? p : candidate;
            var cased = Completions.ApplyCase(word, preferred);
            if (cased.Length <= word.Length) return;
            results.Add(new SuggestionItem(word + cased[word.Length..], cased[word.Length..], learned));
        }

        // 1–2. Learned words (context first), then personal bigrams.
        foreach (var w in ranking.Words) AddPrefix(w, true);
        foreach (var w in Bigrams.Next(previousWord)) AddPrefix(w, true);

        // 3. Typo / contraction / joined-phrase fixes (replace the typed word).
        SuggestionItem? secondary = null;
        if (canReplace)
        {
            bool known = ranking.Words.Any(w => Completions.Key(w) == Completions.Key(word));
            foreach (var fix in Completions.EnglishCorrections(word, known, out secondary, ranking.PersonalCase))
                if (results.Count < limit && seen.Add(fix.Title.ToLowerInvariant())) results.Add(fix);
        }

        // 4. Ranked work / engineering vocabulary, then everyday words.
        foreach (var w in Completions.RankedWorkEnglish(word, Math.Max(limit * 2, 8))) AddPrefix(w, false);
        foreach (var w in Completions.EverydayEnglishWords.Where(w => w.StartsWith(lower, StringComparison.OrdinalIgnoreCase))
                     .OrderBy(w => w.Length))
            AddPrefix(w, false);

        if (secondary is SuggestionItem s && results.Count < limit && seen.Add(s.Title.ToLowerInvariant()))
            results.Add(s);
        return results;
    }

    // ---------------- next word

    public List<SuggestionItem> SuggestNextWord(string previousWord, bool isBurmese, string? beforePrevious = null, int limit = 5)
    {
        var results = new List<SuggestionItem>();
        var key = previousWord.Trim();
        if (key.Length == 0) return results;
        var seen = new HashSet<string>(StringComparer.Ordinal);

        void Add(string w, bool learned)
        {
            if (results.Count < limit && seen.Add(Completions.Key(w))) results.Add(new SuggestionItem(w, w, learned));
        }

        foreach (var w in Bigrams.Next(key)) Add(w, true);
        var trigrams = isBurmese ? MacData.BurmeseTrigrams : MacData.EnglishTrigrams;
        if (!string.IsNullOrWhiteSpace(beforePrevious)
            && trigrams.TryGetValue(Completions.Key(beforePrevious.Trim()) + "|" + Completions.Key(key), out var chain))
            foreach (var w in chain) Add(w, false);
        var builtin = isBurmese ? MacData.BurmeseNextWords : MacData.EnglishNextWords;
        if (builtin.TryGetValue(isBurmese ? key : Completions.Key(key), out var list))
            foreach (var w in list) Add(w, false);
        return results;
    }

    private static int LowerBound(List<string> list, string target)
    {
        int lo = 0, hi = list.Count;
        while (lo < hi)
        {
            int mid = lo + (hi - lo) / 2;
            if (string.CompareOrdinal(list[mid], target) < 0) lo = mid + 1;
            else hi = mid;
        }
        return lo;
    }
}
