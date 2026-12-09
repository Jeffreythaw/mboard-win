using System.Text;

namespace MBoard.Core;

public readonly record struct SuggestionItem(string Title, string Suffix, bool Learned = false, bool IsAI = false);

/// <summary>
/// Offline Burmese + English suggestion engine backed by BurmeseWords.txt (41k entries),
/// conversational allowlist, work/engineering English vocabulary, and per-user learned bigrams.
/// </summary>
public sealed class SuggestionEngine
{
    private readonly List<string> _burmeseDict = new();
    private readonly Dictionary<string, Dictionary<string, int>> _bigrams = new(StringComparer.OrdinalIgnoreCase);

    private static readonly string[] ConversationalBurmese =
    {
        "မင်္ဂလာပါ", "မင်္ဂလာ", "မြန်မာ", "မြန်မာစာ", "မနက်ဖြန်", "မသိသေးဘူး", "မရသေးဘူး", "မဟုတ်ဘူး",
        "ကျေးဇူးတင်ပါတယ်", "ကျေးဇူးပါ", "ကျွန်တော်", "ကျွန်မ", "ကျောင်း", "ကောင်းပါတယ်", "ကောင်းတယ်",
        "ခဏစောင့်ပါ", "ခဏလေး", "ခင်ဗျာ", "စစ်ဆေးပေးပါ", "စစ်ကြည့်ပေးပါ", "စားပြီးပြီလား",
        "တောင်းပန်ပါတယ်", "တစ်ချက်ကြည့်ပေးပါ", "ဒီနေ့", "ဒါပေမဲ့", "နေကောင်းလား", "နေကောင်းပါတယ်",
        "နားလည်ပါတယ်", "ပို့ပေးပါ", "ပို့ထားပါတယ်", "ပြီးပြီ", "ပြင်ပေးပါ", "ပြန်ပို့ပေးပါ", "ပြဿနာ",
        "ဖိုင်ပို့ပေးပါ", "ဘယ်မှာလဲ", "ဘယ်လိုလဲ", "ရပါတယ်", "လုပ်ပေးပါ", "လက်ခံရရှိပါတယ်",
        "သိပါပြီ", "သဘောတူပါတယ်", "ဟုတ်ကဲ့", "ဟုတ်ပါတယ်", "ဟုတ်တယ်",
        "အဆင်ပြေပါတယ်", "အဆင်ပြေလား", "အဆင်ပြေတယ်", "အကြောင်းပြန်ပေးပါ", "အတည်ပြုပေးပါ"
    };

    private static readonly string[] WorkEnglishVocab =
    {
        "quotation", "variation", "schedule", "submission", "maintenance",
        "engineering", "tender", "chiller", "ducting", "ductwork", "compliance",
        "approval", "regards", "attached", "attachment", "clarification",
        "inspection", "commissioning", "specification", "drawing", "drawings",
        "confirmation", "invoice", "purchase", "delivery", "singapore",
        "tomorrow", "morning", "afternoon", "meeting", "received",
        "acknowledgement", "contractor", "subcontractor", "consultant",
        "installation", "rectification", "handover", "warranty", "proposal"
    };

    private static readonly Dictionary<string, string[]> BurmeseNextWords = new()
    {
        ["မင်္ဂလာ"] = new[] { "ပါ", "နံနက်ခင်းပါ", "ညချမ်းပါ" },
        ["ကျေးဇူး"] = new[] { "တင်ပါတယ်", "အများကြီးတင်ပါတယ်", "ပါပဲ" },
        ["အဆင်"] = new[] { "ပြေပါတယ်", "ပြေလား", "ပြေတယ်" },
        ["နေ"] = new[] { "ကောင်းလား", "ကောင်းပါတယ်" },
        ["စစ်ဆေး"] = new[] { "ပေးပါ", "ပြီးပါပြီ" },
        ["အတည်ပြု"] = new[] { "ပေးပါ", "ပါတယ်" }
    };

    private static readonly Dictionary<string, string[]> EnglishNextWords = new(StringComparer.OrdinalIgnoreCase)
    {
        ["thank"] = new[] { "you", "you very much", "you for" },
        ["please"] = new[] { "let me know", "find attached", "check", "advise", "confirm" },
        ["best"] = new[] { "regards", "wishes" },
        ["kind"] = new[] { "regards", "reminder" },
        ["looking"] = new[] { "forward to", "into" },
        ["as"] = new[] { "discussed", "per", "requested" }
    };

    public void LoadBurmeseDictionary(string filePath)
    {
        _burmeseDict.Clear();
        if (!File.Exists(filePath)) return;
        foreach (var line in File.ReadLines(filePath, Encoding.UTF8))
        {
            var trimmed = line.Trim();
            if (trimmed.Length > 0)
                _burmeseDict.Add(trimmed);
        }
        // Prefix lookup uses a binary search, so the list must be in ordinal order.
        _burmeseDict.Sort(StringComparer.Ordinal);
    }

    private readonly Dictionary<string, int> _learnedEnglish = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Remember an English word the user typed (3+ letters) so it is suggested later.</summary>
    public void LearnEnglishWord(string word)
    {
        if (string.IsNullOrWhiteSpace(word)) return;
        var w = word.Trim();
        if (w.Length < 3 || !w.All(c => char.IsLetter(c) || c == '\'')) return;
        var key = w.ToLowerInvariant();
        _learnedEnglish[key] = _learnedEnglish.TryGetValue(key, out var c) ? Math.Min(99, c + 1) : 1;
    }

    public IReadOnlyDictionary<string, int> LearnedEnglish => _learnedEnglish;

    public void LoadLearnedEnglish(IEnumerable<KeyValuePair<string, int>> entries)
    {
        foreach (var kv in entries)
            if (!string.IsNullOrWhiteSpace(kv.Key)) _learnedEnglish[kv.Key.ToLowerInvariant()] = kv.Value;
    }

    public void RecordBigram(string? previous, string current)
    {
        if (string.IsNullOrWhiteSpace(previous) || string.IsNullOrWhiteSpace(current)) return;
        var key = previous.Trim().ToLowerInvariant();
        if (!_bigrams.TryGetValue(key, out var map))
        {
            map = new Dictionary<string, int>();
            _bigrams[key] = map;
        }
        map[current] = map.TryGetValue(current, out var c) ? Math.Min(48, c + 1) : 1;
    }

    public List<SuggestionItem> SuggestBurmese(string prefix, string? previousWord = null, int limit = 5)
    {
        var results = new List<SuggestionItem>();
        if (string.IsNullOrEmpty(prefix)) return results;
        var seen = new HashSet<string>(StringComparer.Ordinal) { prefix };

        void TryAdd(string word, bool learned = false)
        {
            if (results.Count >= limit) return;
            if (!word.StartsWith(prefix, StringComparison.Ordinal) || word == prefix) return;
            if (!seen.Add(word)) return;
            results.Add(new SuggestionItem(word, word[prefix.Length..], learned));
        }

        if (!string.IsNullOrEmpty(previousWord) && _bigrams.TryGetValue(previousWord.ToLowerInvariant(), out var nextMap))
        {
            foreach (var kv in nextMap.OrderByDescending(x => x.Value))
                TryAdd(kv.Key, learned: true);
        }

        foreach (var w in ConversationalBurmese)
            TryAdd(w);

        if (results.Count < limit && _burmeseDict.Count > 0)
        {
            int idx = LowerBound(_burmeseDict, prefix);
            var candidates = new List<string>();
            for (int i = idx; i < _burmeseDict.Count && candidates.Count < 64; i++)
            {
                if (!_burmeseDict[i].StartsWith(prefix, StringComparison.Ordinal)) break;
                if (_burmeseDict[i] != prefix) candidates.Add(_burmeseDict[i]);
            }
            foreach (var w in candidates.OrderBy(w => BurmeseRankScore(w, prefix.Length)))
                TryAdd(w);
        }
        return results;
    }

    public List<SuggestionItem> SuggestEnglish(string prefix, string? previousWord = null, int limit = 5)
    {
        var results = new List<SuggestionItem>();
        if (string.IsNullOrEmpty(prefix)) return results;
        var lower = prefix.ToLowerInvariant();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { lower };

        void TryAdd(string word, bool learned = false)
        {
            if (results.Count >= limit) return;
            if (!word.StartsWith(lower, StringComparison.OrdinalIgnoreCase) || word.Equals(lower, StringComparison.OrdinalIgnoreCase)) return;
            if (!seen.Add(word)) return;
            string cased = ApplyCase(prefix, word);
            results.Add(new SuggestionItem(cased, cased[prefix.Length..], learned));
        }

        if (!string.IsNullOrEmpty(previousWord) && _bigrams.TryGetValue(previousWord.ToLowerInvariant(), out var nextMap))
        {
            foreach (var kv in nextMap.OrderByDescending(x => x.Value))
                TryAdd(kv.Key, learned: true);
        }

        foreach (var kv in _learnedEnglish.Where(x => x.Value >= 2).OrderByDescending(x => x.Value).ThenBy(x => x.Key.Length))
            TryAdd(kv.Key, learned: true);

        foreach (var w in WorkEnglishVocab.OrderBy(w => w.Length))
            TryAdd(w);

        foreach (var kv in _learnedEnglish.Where(x => x.Value < 2).OrderBy(x => x.Key.Length))
            TryAdd(kv.Key, learned: true);

        return results;
    }

    public List<SuggestionItem> SuggestNextWord(string previousWord, bool isBurmese, int limit = 5)
    {
        var results = new List<SuggestionItem>();
        var key = previousWord.Trim();
        if (string.IsNullOrEmpty(key)) return results;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (_bigrams.TryGetValue(key.ToLowerInvariant(), out var map))
        {
            foreach (var kv in map.OrderByDescending(x => x.Value))
            {
                if (results.Count >= limit) break;
                if (seen.Add(kv.Key))
                    results.Add(new SuggestionItem(kv.Key, kv.Key, Learned: true));
            }
        }

        var builtin = isBurmese ? BurmeseNextWords : EnglishNextWords;
        if (builtin.TryGetValue(key, out var list))
        {
            foreach (var w in list)
            {
                if (results.Count >= limit) break;
                if (seen.Add(w))
                    results.Add(new SuggestionItem(w, w));
            }
        }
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

    private static int BurmeseRankScore(string word, int prefixLen)
    {
        int penalty = Math.Max(1, word.Length - prefixLen);
        if (word.Length > 6 && (word.EndsWith("သည်", StringComparison.Ordinal) || word.EndsWith("သော", StringComparison.Ordinal) || word.EndsWith("ခြင်း", StringComparison.Ordinal)))
            penalty += 12;
        if (word.Length > 14)
            penalty += (word.Length - 14) * 2;
        return penalty;
    }

    private static string ApplyCase(string typed, string target)
    {
        if (typed.Length > 1 && typed == typed.ToUpperInvariant())
            return target.ToUpperInvariant();
        if (char.IsUpper(typed[0]))
            return char.ToUpperInvariant(target[0]) + target[1..];
        return target;
    }
}
