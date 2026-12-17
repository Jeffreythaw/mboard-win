using System.Text;

namespace MBoard.Core;

/// <summary>
/// Offline Burmese + English suggestion engine (port of mboard-mac SmartSuggester + Completions):
/// learned words (decay + context) → personal bigrams → conversational allowlist → BurmeseWords.txt;
/// English: exact shortcuts → learned → engineering glossary → bigrams / typos / work + everyday vocabulary;
/// next-word: bigrams → trigrams → built-in phrase continuations.
/// Not thread-safe: <see cref="KeyboardEngine"/> calls it under its lock.
/// </summary>
public sealed class SuggestionEngine
{
    private readonly List<string> _burmeseDict = new();
    private List<(string Trigger, string Value)> _glossary = new();
    private List<(string Trigger, string Value)> _shortcuts = new();
    private bool _engineeringEnabled = true;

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

        // Sibling myWord frequency table (Mac BurmeseWordFreq.txt) for dictionary ranking.
        var dir = Path.GetDirectoryName(filePath);
        var freqPath = string.IsNullOrEmpty(dir) ? "BurmeseWordFreq.txt" : Path.Combine(dir, "BurmeseWordFreq.txt");
        Completions.LoadBurmeseFrequencies(freqPath);
    }

    /// <summary>
    /// Dictionary-only Burmese matches (length + myWord frequency ranking). For tests / headless checks.
    /// Port of Mac <c>Completions.burmeseDictionaryMatches</c> / <c>BurmeseWordList.matches</c>.
    /// </summary>
    public List<string> DictionaryMatches(string prefix, int limit = 6)
    {
        if (string.IsNullOrEmpty(prefix) || limit <= 0 || _burmeseDict.Count == 0)
            return new List<string>();
        return RankDictionaryPrefix(prefix, limit);
    }

    public void SetLearned(LearnedWords learned) => Learned = learned;
    public void SetBigrams(BigramStore bigrams) => Bigrams = bigrams;

    /// <summary>
    /// Install user shortcuts + engineering glossary (Mac <c>TypingOptions.shortcuts</c> /
    /// <c>TypingOptions.glossary</c>). When <paramref name="engineeringEnabled"/> is false the glossary is ignored.
    /// </summary>
    public void SetTypingOptions(
        IEnumerable<(string Trigger, string Value)>? glossary,
        IEnumerable<(string Trigger, string Value)>? shortcuts,
        bool engineeringEnabled = true)
    {
        _glossary = glossary?.ToList() ?? new List<(string, string)>();
        _shortcuts = shortcuts?.ToList() ?? new List<(string, string)>();
        _engineeringEnabled = engineeringEnabled;
    }

    public bool DictionaryContains(string word)
    {
        int i = LowerBound(_burmeseDict, word);
        return i < _burmeseDict.Count && _burmeseDict[i] == word;
    }

    // ---------------- learning

    public void RecordBigram(string? previous, string current)
    {
        if (!LearningPrivacy.MayLearn(current)) return;
        if (previous is not null && !LearningPrivacy.MayLearn(previous)) previous = null;
        Bigrams.Record(previous, current);
    }

    public void RecordWord(string word, bool isBurmese, string? previous, bool typed)
    {
        if (!LearningPrivacy.MayLearnWord(word, isBurmese)) return;
        if (previous is not null && !LearningPrivacy.MayLearn(previous)) previous = null;
        if (isBurmese)
        {
            Learned.Record(word, WordLanguage.Burmese, previous, typed);
        }
        else
        {
            var w = word.Trim();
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
        // Offline AI-distilled personal Burmese phrases (Mac 2b).
        if (Personal is { HasProfileData: true } personal)
            foreach (var item in personal.PrefixMatches(prefix, isBurmese: true, limit: 2))
                if (results.Count < limit && seen.Add(item.Title)) results.Add(item);
        foreach (var w in Completions.ConversationalMatches(prefix)) Add(w, false);
        if (results.Count < limit && _burmeseDict.Count > 0)
        {
            foreach (var w in RankDictionaryPrefix(prefix, limit))
                Add(w, false);
        }
        return results;
    }

    /// <summary>
    /// Top-<paramref name="limit"/> dictionary words for <paramref name="prefix"/> by
    /// <see cref="Completions.BurmeseDictionaryRankScore"/> (length penalty − myWord frequency bonus).
    /// Scans the full UTF-8-sorted prefix range (Mac <c>BurmeseWordList.matches</c>), not a fixed window of 96.
    /// </summary>
    private List<string> RankDictionaryPrefix(string prefix, int limit)
    {
        int idx = LowerBound(_burmeseDict, prefix);
        // Keep only the best k over the whole prefix range (frequent words can sit far down
        // the sorted list). Early-out when remaining UTF-8 length cannot beat the current worst.
        var best = new List<(int Score, int Index, string Word)>(limit);
        for (int i = idx; i < _burmeseDict.Count; i++)
        {
            var word = _burmeseDict[i];
            if (!word.StartsWith(prefix, StringComparison.Ordinal)) break;
            if (word.Length == prefix.Length) continue;

            // Cheap lower bound: added BMP length cannot beat the current worst even with max freq bonus.
            if (best.Count == limit)
            {
                int worst = best[^1].Score;
                int addedLen = word.Length - prefix.Length;
                if (addedLen - Completions.MaxFrequencyBonus >= worst) continue;
            }

            int score = Completions.BurmeseDictionaryRankScore(word, prefix);
            int slot = best.FindIndex(x => x.Score > score || (x.Score == score && x.Index > i));
            if (slot < 0) slot = best.Count;
            if (slot < limit)
            {
                best.Insert(slot, (score, i, word));
                if (best.Count > limit) best.RemoveAt(best.Count - 1);
            }
        }
        return best.Select(x => x.Word).ToList();
    }

    // ---------------- English

    public List<SuggestionItem> SuggestEnglish(string word, string? previousWord = null, bool canReplace = true, int limit = 5)
    {
        var results = new List<SuggestionItem>();
        if (string.IsNullOrEmpty(word)) return results;
        var lower = word.ToLowerInvariant();
        var seen = new HashSet<string>(StringComparer.Ordinal) { lower };
        var ranking = Learned.GetRanking(WordLanguage.English, previousWord);
        var learnedRows = new List<SuggestionItem>();
        var vocabRows = new List<SuggestionItem>();

        void AddPrefix(List<SuggestionItem> into, string candidate, bool learned)
        {
            if (into.Count >= limit) return;
            var cl = candidate.ToLowerInvariant();
            if (!cl.StartsWith(lower, StringComparison.Ordinal) || !seen.Add(cl)) return;
            var preferred = ranking.PersonalCase.TryGetValue(Completions.Key(candidate), out var p) ? p : candidate;
            var cased = Completions.ApplyCase(word, preferred);
            if (cased.Length <= word.Length) return;
            into.Add(new SuggestionItem(word + cased[word.Length..], cased[word.Length..], learned));
        }

        // 1–2. Learned words (context first), then personal bigrams.
        foreach (var w in ranking.Words) AddPrefix(learnedRows, w, true);
        foreach (var w in Bigrams.Next(previousWord)) AddPrefix(learnedRows, w, true);
        // Offline AI-distilled personal English phrases (Mac 2b).
        if (Personal is { HasProfileData: true } personal)
            foreach (var item in personal.PrefixMatches(word, isBurmese: false, limit: 2))
                if (learnedRows.Count < limit && seen.Add(item.Title.ToLowerInvariant())) learnedRows.Add(item);

        // 3. Typo / contraction / joined-phrase fixes, then spelling-dictionary guesses (replace the typed word).
        SuggestionItem? secondary = null;
        var fixes = new List<SuggestionItem>();
        bool misspelled = false;
        IReadOnlyList<string> guesses = Array.Empty<string>();
        if (canReplace)
        {
            bool known = ranking.Words.Any(w => Completions.Key(w) == Completions.Key(word));
            foreach (var fix in Completions.EnglishCorrections(word, known, out secondary, ranking.PersonalCase))
                if (seen.Add(fix.Title.ToLowerInvariant())) fixes.Add(fix);
            misspelled = !known && Completions.IsCommonEnglishTypo(word);
            if (!known && word.Length >= 3 && Spell is ISpellGuesser spell && word.All(c => Completions.IsAsciiLetter(c) || c == '\''))
            {
                try
                {
                    if (spell.IsMisspelled(word))
                    {
                        misspelled = true;
                        guesses = spell.Guesses(word);
                    }
                }
                catch { guesses = Array.Empty<string>(); }
                foreach (var row in GuessRows(word, guesses, fixes.Count == 0))
                    if (fixes.Count < 3 && seen.Add(row.Title.ToLowerInvariant())) fixes.Add(row);
            }
        }

        // 4. Ranked work / engineering vocabulary, everyday words, and dictionary guesses that extend the prefix.
        foreach (var w in Completions.RankedWorkEnglish(word, Math.Max(limit * 2, 8))) AddPrefix(vocabRows, w, false);
        foreach (var w in Completions.EverydayEnglishWords.Where(w => w.StartsWith(lower, StringComparison.OrdinalIgnoreCase))
                     .OrderBy(w => w.Length))
            AddPrefix(vocabRows, w, false);
        foreach (var g in guesses) AddPrefix(vocabRows, g, false);

        // Tap-to-correct (Mac 0.6.x): a misspelled word that is not the start of a real word puts its fixes
        // first, then the typed spelling in quotes (keep it), then completions. Tab takes the fix.
        bool extendsToWord = learnedRows.Count > 0 || vocabRows.Count > 0;
        if (misspelled && !extendsToWord && fixes.Count > 0 && limit >= 2)
        {
            results.AddRange(fixes.Take(limit - 1));
            results.Add(SuggestionItem.KeepSpelling(word));
            results.AddRange(learnedRows);
            results.AddRange(vocabRows);
        }
        else
        {
            results.AddRange(learnedRows);
            results.AddRange(fixes);
            results.AddRange(vocabRows);
        }
        if (secondary is SuggestionItem s && seen.Add(s.Title.ToLowerInvariant()))
            results.Add(s);
        results = results.Take(limit).ToList();

        // 5. Mac SmartSuggester: exact shortcuts lead; learned keep priority over glossary;
        //    glossary terms that only re-case an already-offered title are skipped.
        if (canReplace && (_shortcuts.Count > 0 || (_engineeringEnabled && _glossary.Count > 0)))
        {
            var shortcuts = TypingOptions.Lookup(word, _shortcuts, exact: true);
            var terms = _engineeringEnabled
                ? TypingOptions.Lookup(word, _glossary, exact: false)
                : new List<string>();
            var offered = new HashSet<string>(results.Select(r => r.Title.ToLowerInvariant()), StringComparer.Ordinal);
            var used = new HashSet<string>(StringComparer.Ordinal);
            var lead = new List<SuggestionItem>();
            var glossary = new List<SuggestionItem>();
            foreach (var value in shortcuts)
            {
                var key = value.ToLowerInvariant();
                if (!used.Add(key)) continue;
                lead.Add(TypingOptions.ExpansionItem(word, value, isShortcut: true));
            }
            foreach (var value in terms)
            {
                var key = value.ToLowerInvariant();
                if (offered.Contains(key) || !used.Add(key)) continue;
                glossary.Add(TypingOptions.ExpansionItem(word, value, isShortcut: false));
            }
            var rest = results.Where(r => !used.Contains(r.Title.ToLowerInvariant())).ToList();
            var learnedSet = new HashSet<string>(ranking.Words.Select(Completions.Key), StringComparer.Ordinal);
            int learnedLeadCount = 0;
            while (learnedLeadCount < rest.Count && learnedSet.Contains(Completions.Key(rest[learnedLeadCount].Title)))
                learnedLeadCount++;
            results = lead
                .Concat(rest.Take(learnedLeadCount))
                .Concat(glossary)
                .Concat(rest.Skip(learnedLeadCount))
                .Take(limit)
                .ToList();
        }

        return results;
    }

    /// <summary>AI Personal Learning profile (offline ✦ rows); null = off.</summary>
    public AIUserLearner? Personal { get; set; }

    /// <summary>System spelling dictionary (Windows Spell Checking API in the server); null = typo list only.</summary>
    public ISpellGuesser? Spell { get; set; }

    /// <summary>
    /// Replace rows from spelling guesses (Mac <c>englishSuggestions</c>): an adjacent-letter swap first, then the rest.
    /// Guesses that only extend the typed prefix are completions, not fixes. A two-word guess is accepted only
    /// when it keeps every typed letter and adds one space (<c>thankyou</c> → <c>thank you</c>).
    /// </summary>
    internal static List<SuggestionItem> GuessRows(string word, IReadOnlyList<string> guesses, bool allowSplit)
    {
        var rows = new List<SuggestionItem>();
        var literal = Completions.Key(word);
        bool allCaps = word.Length > 1 && word == word.ToUpperInvariant();
        string Cased(string g) => allCaps ? g.ToUpperInvariant()
            : char.IsUpper(word[0]) ? char.ToUpperInvariant(g[0]) + g[1..] : g;
        var singles = new List<string>();
        foreach (var g in guesses)
        {
            if (string.IsNullOrWhiteSpace(g)) continue;
            var parts = g.Split(' ');
            if (parts.Length == 2)
            {
                if (allowSplit && parts.All(x => x.Length > 0 && x.All(char.IsLetter))
                    && Completions.Key(string.Concat(parts)) == literal)
                {
                    int boundary = parts[0].Length;
                    rows.Add(SuggestionItem.ReplaceWith(word[..boundary] + " " + word[boundary..], word));
                }
                continue;
            }
            if (parts.Length != 1 || !g.All(c => char.IsLetter(c) || c == '\'' || c == '’')) continue;
            var key = Completions.Key(g);
            if (key == literal || key.StartsWith(literal, StringComparison.Ordinal)) continue;
            singles.Add(g);
        }
        var swap = singles.FirstOrDefault(g => EnglishAutocorrect.IsAdjacentSwap(literal, Completions.Key(g)));
        if (swap is not null) { singles.Remove(swap); singles.Insert(0, swap); }
        foreach (var g in singles) rows.Add(SuggestionItem.ReplaceWith(Cased(g), word));
        return rows;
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
        // Offline AI-distilled personal next-word continuations.
        if (Personal is { HasProfileData: true } personal)
            foreach (var item in personal.NextWordMatches(key, isBurmese, limit))
                if (results.Count < limit && seen.Add(Completions.Key(item.Title))) results.Add(item);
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
