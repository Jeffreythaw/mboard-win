using System.Text.Json;
using System.Text.Json.Serialization;

namespace MBoard.Core;

public enum WordLanguage { Burmese, English }

/// <summary>
/// Personal word history (port of mboard-mac LearnedWords): picks and typed words with a 30-day half-life,
/// typed-word thresholds, preceding-word context and personal capitalisation. At most 256 words.
/// Not thread-safe: <see cref="KeyboardEngine"/> calls it under its lock.
/// </summary>
public sealed class LearnedWords
{
    public sealed class Choice
    {
        [JsonPropertyName("word")] public string Word { get; set; } = "";
        [JsonPropertyName("language")] public string Language { get; set; } = "";
        [JsonPropertyName("weight")] public double Weight { get; set; }
        [JsonPropertyName("lastPicked")] public DateTime LastPicked { get; set; }
        [JsonPropertyName("typedCount")] public int? TypedCount { get; set; }
        [JsonPropertyName("picked")] public bool? Picked { get; set; }
        [JsonPropertyName("personalCase")] public string? PersonalCase { get; set; }
        [JsonPropertyName("predecessors")] public Dictionary<string, double>? Predecessors { get; set; }

        public double Score(DateTime time)
        {
            double days = Math.Max(0, (time - LastPicked).TotalDays);
            return Weight * Math.Pow(0.5, days / 30);
        }
    }

    public sealed class Ranking
    {
        public List<string> Words { get; } = new();
        public Dictionary<string, string> PersonalCase { get; } = new(StringComparer.Ordinal);
    }

    public const int MaxWords = 256;

    [JsonPropertyName("choices")]
    public List<Choice> Choices { get; set; } = new();

    public static string LanguageKey(WordLanguage l) => l == WordLanguage.Burmese ? "burmese" : "english";

    /// <summary>Typed-only words must reach this many uses before they are suggested.</summary>
    public static int RequiredTypedUses(string word, WordLanguage language) =>
        language == WordLanguage.Burmese ? 2 : Completions.IsPreferredEnglish(word) ? 2 : 3;

    public Ranking GetRanking(WordLanguage language, string? previous = null, DateTime? at = null)
    {
        var time = at ?? DateTime.UtcNow;
        var lang = LanguageKey(language);
        var context = previous is null ? null : Completions.Key(previous);
        var scored = new List<(Choice Choice, double Context, double Score)>();
        foreach (var choice in Choices)
        {
            if (choice.Language != lang) continue;
            double weight = choice.Score(time);
            if (weight < 0.25) continue;
            int required = RequiredTypedUses(choice.Word, language);
            if (choice.Picked == false && (choice.TypedCount ?? 0) < required) continue;
            double association = context is not null && choice.Predecessors is not null
                && choice.Predecessors.TryGetValue(context, out var a) ? a : 0;
            double local = choice.Weight > 0 ? association * weight / choice.Weight : 0;
            scored.Add((choice, local >= 0.45 ? local : 0, weight));
        }
        var result = new Ranking();
        foreach (var s in scored.OrderByDescending(x => x.Context).ThenByDescending(x => x.Score).ThenByDescending(x => x.Choice.LastPicked))
        {
            result.Words.Add(s.Choice.Word);
            if (s.Choice.PersonalCase is string spelling) result.PersonalCase[Completions.Key(s.Choice.Word)] = spelling;
        }
        return result;
    }

    public bool Contains(string word, WordLanguage language)
    {
        var key = Completions.Key(word);
        var lang = LanguageKey(language);
        return Choices.Any(c => c.Language == lang && Completions.Key(c.Word) == key);
    }

    public void Record(string word, WordLanguage language, string? previous = null, bool typed = false,
                       bool intentionalCase = false, DateTime? at = null)
    {
        if (string.IsNullOrWhiteSpace(word)) return;
        var time = at ?? DateTime.UtcNow;
        var key = Completions.Key(word);
        // Repeated slips must not train away their correction (an explicitly capitalised name still can).
        if (typed && language == WordLanguage.English && Completions.IsCommonEnglishTypo(word)
            && !(intentionalCase && word != word.ToLowerInvariant())) return;
        var lang = LanguageKey(language);
        int index = Choices.FindIndex(c => c.Language == lang && Completions.Key(c.Word) == key);
        Choice? old = null;
        if (index >= 0)
        {
            old = Choices[index];
            Choices.RemoveAt(index);
        }
        double prior = old?.Score(time) ?? 0;
        double increment = typed ? 0.3 : 1.0;
        var contexts = old?.Predecessors?.ToDictionary(kv => kv.Key, kv => kv.Value * prior / (old.Weight == 0 ? 1 : old.Weight))
                       ?? new Dictionary<string, double>();
        if (!string.IsNullOrWhiteSpace(previous))
        {
            var predecessor = Completions.Key(previous);
            contexts[predecessor] = (contexts.TryGetValue(predecessor, out var v) ? v : 0) + increment;
            if (contexts.Count > 6)
            {
                var weakest = contexts.MinBy(kv => kv.Value).Key;
                contexts.Remove(weakest);
            }
        }
        if (Choices.Count >= MaxWords)
        {
            int weakest = 0;
            for (int i = 1; i < Choices.Count; i++)
                if (Choices[i].Score(time) < Choices[weakest].Score(time)) weakest = i;
            Choices.RemoveAt(weakest);
        }
        bool hasPick = !typed || (old is not null && (old.Picked ?? true));
        Choices.Add(new Choice
        {
            Word = word,
            Language = lang,
            Weight = prior + increment,
            LastPicked = time,
            TypedCount = Math.Min(255, (old?.TypedCount ?? 0) + (typed ? 1 : 0)),
            Picked = hasPick,
            PersonalCase = intentionalCase ? word : old?.PersonalCase,
            Predecessors = contexts.Count == 0 ? null : contexts,
        });
    }

    public void Forget(string word, WordLanguage language)
    {
        var key = Completions.Key(word);
        var lang = LanguageKey(language);
        Choices.RemoveAll(c => c.Language == lang && Completions.Key(c.Word) == key);
        foreach (var c in Choices.Where(c => c.Language == lang))
            c.Predecessors?.Remove(key);
    }

    public void Clear() => Choices.Clear();

    // ---------------- persistence (%APPDATA%\MBoard\learned-words.json)

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = false };

    public static LearnedWords Load(string path)
    {
        try
        {
            if (File.Exists(path))
                return JsonSerializer.Deserialize<LearnedWords>(File.ReadAllText(path), JsonOptions) ?? new LearnedWords();
        }
        catch { }
        return new LearnedWords();
    }

    public string Serialize() => JsonSerializer.Serialize(this, JsonOptions);
}

/// <summary>
/// Personal next-word bigrams with the mboard-mac caps: ≤48 per pair, ≤24 next words per word,
/// ≤512 previous words, halve a bucket when its total reaches 64.
/// </summary>
public sealed class BigramStore
{
    public const int MaxCountPerPair = 48;
    public const int MaxNextWordsPerPrevious = 24;
    public const int MaxPreviousKeys = 512;
    public const int DecayTriggerTotal = 64;

    public Dictionary<string, Dictionary<string, int>> Map { get; private set; } = new(StringComparer.Ordinal);

    public void Record(string? previous, string current)
    {
        var prev = previous?.Trim();
        if (string.IsNullOrEmpty(prev) || string.IsNullOrEmpty(current) || prev.Length > 48 || current.Length > 48) return;
        var key = Completions.Key(prev);
        if (!Map.TryGetValue(key, out var bucket)) bucket = new Dictionary<string, int>(StringComparer.Ordinal);
        SoftDecayIfNeeded(bucket);
        bucket[current] = Math.Min(MaxCountPerPair, (bucket.TryGetValue(current, out var c) ? c : 0) + 1);
        PruneNextWords(bucket);
        Map[key] = bucket;
        PrunePreviousKeys(key);
    }

    public IEnumerable<string> Next(string? previous)
    {
        if (string.IsNullOrWhiteSpace(previous)) return Enumerable.Empty<string>();
        return Map.TryGetValue(Completions.Key(previous.Trim()), out var bucket)
            ? bucket.OrderByDescending(kv => kv.Value).Select(kv => kv.Key).ToList()
            : Enumerable.Empty<string>();
    }

    public static void SoftDecayIfNeeded(Dictionary<string, int> bucket)
    {
        if (bucket.Values.Sum() < DecayTriggerTotal) return;
        foreach (var word in bucket.Keys.ToList())
        {
            int halved = (bucket[word] + 1) / 2;
            if (halved > 0) bucket[word] = halved; else bucket.Remove(word);
        }
    }

    private static void PruneNextWords(Dictionary<string, int> bucket)
    {
        while (bucket.Count > MaxNextWordsPerPrevious)
            bucket.Remove(bucket.MinBy(kv => kv.Value).Key);
    }

    private void PrunePreviousKeys(string? protecting)
    {
        while (Map.Count > MaxPreviousKeys)
        {
            var weakest = Map.Where(kv => kv.Key != protecting).MinBy(kv => kv.Value.Values.Sum()).Key;
            if (weakest is null) break;
            Map.Remove(weakest);
        }
    }

    public void Clear() => Map.Clear();

    public static BigramStore Load(string path)
    {
        var store = new BigramStore();
        try
        {
            if (!File.Exists(path)) return store;
            var raw = JsonSerializer.Deserialize<Dictionary<string, Dictionary<string, int>>>(File.ReadAllText(path));
            if (raw is null) return store;
            foreach (var (prev, next) in raw)
            {
                var bucket = new Dictionary<string, int>(StringComparer.Ordinal);
                foreach (var (w, c) in next) bucket[w] = Math.Min(MaxCountPerPair, Math.Max(0, c));
                PruneNextWords(bucket);
                if (bucket.Count > 0) store.Map[prev] = bucket;
            }
            store.PrunePreviousKeys(null);
        }
        catch { }
        return store;
    }

    public string Serialize() => JsonSerializer.Serialize(Map);
}
