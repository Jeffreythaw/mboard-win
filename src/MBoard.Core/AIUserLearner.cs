using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace MBoard.Core;

/// <summary>AI-distilled personal profile (mboard-mac <c>AIUserProfile</c>, same JSON keys).</summary>
public sealed class AIUserProfile
{
    [JsonPropertyName("burmesePhrases")] public List<string> BurmesePhrases { get; set; } = new();
    [JsonPropertyName("englishPhrases")] public List<string> EnglishPhrases { get; set; } = new();
    [JsonPropertyName("burmeseNextWords")] public Dictionary<string, List<string>> BurmeseNextWords { get; set; } = new();
    [JsonPropertyName("englishNextWords")] public Dictionary<string, List<string>> EnglishNextWords { get; set; } = new();
    [JsonPropertyName("styleHintBurmese")] public string StyleHintBurmese { get; set; } = "";
    [JsonPropertyName("styleHintEnglish")] public string StyleHintEnglish { get; set; } = "";
    [JsonPropertyName("lastDistilledAt")] public DateTime? LastDistilledAt { get; set; }
    [JsonPropertyName("commitsSinceLastDistill")] public int CommitsSinceLastDistill { get; set; }
}

/// <summary>
/// AI Personal Learning (opt-in, off by default) — port of mboard-mac <c>AIUserLearner</c>.
/// About once a day, after 20 new words, the user's privacy-filtered frequent words and word pairs are sent
/// to the configured cloud AI (Gemini / OpenAI-compatible key from Configure AI Key…), which returns a short
/// style hint, personal phrases and next-word continuations. These are stored in
/// <c>%APPDATA%\MBoard\ai-learned-phrases.json</c> (owner-only) and then used offline in the suggestion bar
/// (✦ rows) with no further requests. The style hint is added to AI completion prompts.
/// Nothing is sent while the toggle is off; digits, emails, URLs, paths and quotes never leave the PC.
/// </summary>
public sealed class AIUserLearner
{
    public static readonly TimeSpan MinDistillInterval = TimeSpan.FromHours(24);
    public static readonly TimeSpan FailedDistillBackoff = TimeSpan.FromHours(1);
    public const int MinCommitsBeforeDistill = 20;
    public const int MaxPhrasesPerLanguage = 80;
    public const int MaxNextWordKeysPerLanguage = 60;
    public const int MaxNextWordsPerKey = 5;

    public delegate Task<(string? Text, AISuggester.AIFailure Failure)> Generator(
        string prompt, int maxTokens, double timeoutSeconds, CancellationToken ct);

    private readonly object _gate = new();
    private readonly string? _profilePath;
    private AIUserProfile _profile = new();
    private CancellationTokenSource? _active;

    public bool IsEnabled { get; private set; }
    public bool IsDistilling { get; private set; }
    public event Action? StateChanged;

    /// <param name="dataDirectory">null = in memory only (tests).</param>
    public AIUserLearner(string? dataDirectory, bool enabled)
    {
        IsEnabled = enabled;
        if (dataDirectory is not null)
        {
            _profilePath = Path.Combine(dataDirectory, "ai-learned-phrases.json");
            Load();
        }
    }

    public AIUserProfile Profile { get { lock (_gate) return _profile; } }

    public bool HasProfileData
    {
        get
        {
            lock (_gate)
                return _profile.BurmesePhrases.Count > 0 || _profile.EnglishPhrases.Count > 0
                    || _profile.BurmeseNextWords.Count > 0 || _profile.EnglishNextWords.Count > 0;
        }
    }

    public void SetEnabled(bool value)
    {
        lock (_gate)
        {
            IsEnabled = value;
            if (!value)
            {
                _active?.Cancel();
                _active = null;
                IsDistilling = false;
            }
        }
        StateChanged?.Invoke();
    }

    // ---------------- privacy guard

    /// <summary>Rejects digits (ASCII + Myanmar), emails, URLs, paths, quotes and long strings before any
    /// personal vocabulary is sent to an AI endpoint.</summary>
    public static bool IsSafeForAI(string text)
    {
        var trimmed = text.Trim();
        int count = trimmed.EnumerateRunes().Count();
        if (count < 2 || count > 36) return false;
        foreach (var c in trimmed)
        {
            if (c is >= '0' and <= '9' || c is >= '\u1040' and <= '\u1049') return false;
            if ("@:/\\._#?=&%$\"'`".Contains(c) || c is '\n' or '\r') return false;
        }
        return true;
    }

    private static readonly string[] BannedHintParts =
    {
        "ignore previous", "ignore all", "disregard", "system:", "assistant:",
        "you are now", "new instructions", "<|", "```", "jailbreak",
    };

    /// <summary>Strips / rejects style-hint text that looks like prompt injection before it enters live prompts.</summary>
    public static string SanitizeStyleHint(string? text)
    {
        var s = (text ?? "").Trim();
        if (s.Length == 0) return "";
        s = Regex.Replace(s, @"[\r\n\t]+", " ");
        s = Regex.Replace(s, @"\s{2,}", " ");
        s = Regex.Replace(s, "[\"'`]+", "");
        var lower = s.ToLowerInvariant();
        if (BannedHintParts.Any(lower.Contains)) return "";
        var sb = new StringBuilder();
        foreach (var c in s)
            if (char.IsLetter(c) || c == ' ' || "-/,.&()".Contains(c) || IsMyanmarMark(c)) sb.Append(c);
        var cleaned = sb.ToString().Trim();
        if (cleaned.EnumerateRunes().Count() < 2) return "";
        return cleaned.Length > 80 ? cleaned[..80] : cleaned;
    }

    // Myanmar vowel signs / medials / virama are combining marks, not letters, in .NET.
    private static bool IsMyanmarMark(char c) => c is >= '\u102B' and <= '\u103E' or >= '\u1056' and <= '\u1059';

    // ---------------- live AI style context

    /// <summary>Compact, privacy-filtered style + top-vocabulary hint for live AI prompts; null when off or empty.</summary>
    public string? StyleContext(bool isBurmese, IEnumerable<string> topLearned)
    {
        if (!IsEnabled) return null;
        var safeWords = topLearned.Where(IsSafeForAI).Take(15).ToList();
        string hint;
        lock (_gate) hint = SanitizeStyleHint(isBurmese ? _profile.StyleHintBurmese : _profile.StyleHintEnglish);
        var parts = new List<string>();
        if (hint.Length > 0) parts.Add($"User writing style: {hint}.");
        if (safeWords.Count > 0) parts.Add($"User's frequent words: {string.Join(", ", safeWords)}.");
        return parts.Count == 0 ? null : string.Join(" ", parts);
    }

    // ---------------- offline lookup (0 ms)

    public List<SuggestionItem> PrefixMatches(string prefix, bool isBurmese, int limit = 3)
    {
        var output = new List<SuggestionItem>();
        if (!IsEnabled || prefix.Length == 0) return output;
        List<string> list;
        lock (_gate) list = (isBurmese ? _profile.BurmesePhrases : _profile.EnglishPhrases).ToList();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        if (isBurmese)
        {
            foreach (var phrase in list)
            {
                if (output.Count >= limit) break;
                if (phrase == prefix || !phrase.StartsWith(prefix, StringComparison.Ordinal) || !seen.Add(phrase)) continue;
                var suffix = phrase[prefix.Length..];
                if (suffix.Length == 0) continue;
                output.Add(new SuggestionItem(phrase, suffix, IsAI: true));
            }
        }
        else
        {
            var lower = prefix.ToLowerInvariant();
            bool allCaps = prefix.Length > 1 && prefix == prefix.ToUpperInvariant();
            foreach (var phrase in list)
            {
                if (output.Count >= limit) break;
                var pl = phrase.ToLowerInvariant();
                if (pl.Length <= lower.Length || !pl.StartsWith(lower, StringComparison.Ordinal) || !seen.Add(pl)) continue;
                var tail = phrase[prefix.Length..];
                if (allCaps) tail = tail.ToUpperInvariant();
                output.Add(new SuggestionItem(prefix + tail, tail, IsAI: true));
            }
        }
        return output;
    }

    public List<SuggestionItem> NextWordMatches(string previousWord, bool isBurmese, int limit = 3)
    {
        var output = new List<SuggestionItem>();
        if (!IsEnabled) return output;
        var key = Completions.Key(previousWord.Trim());
        if (key.Length == 0) return output;
        List<string>? nexts;
        lock (_gate)
        {
            var map = isBurmese ? _profile.BurmeseNextWords : _profile.EnglishNextWords;
            nexts = map.TryGetValue(key, out var l) ? l.ToList() : null;
        }
        if (nexts is null) return output;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var w in nexts)
        {
            if (output.Count >= limit) break;
            if (w.Length == 0 || !IsSafeForAI(w) || !seen.Add(Completions.Key(w))) continue;
            output.Add(new SuggestionItem(w, w, IsAI: true));
        }
        return output;
    }

    // ---------------- activity tracking + periodic distillation

    /// <summary>Counts a committed word; true when an automatic distillation is due now (20 words, once a day).</summary>
    public bool NoteCommittedWord(bool aiReady, DateTime? now = null)
    {
        lock (_gate)
        {
            if (!IsEnabled || !aiReady) return false;
            _profile.CommitsSinceLastDistill++;
            if (_profile.CommitsSinceLastDistill % 5 == 0) SaveLocked();
            return WouldAutoDistillLocked(now ?? DateTime.UtcNow);
        }
    }

    public bool WouldAutoDistillNow(DateTime? now = null)
    {
        lock (_gate) return IsEnabled && WouldAutoDistillLocked(now ?? DateTime.UtcNow);
    }

    private bool WouldAutoDistillLocked(DateTime now)
    {
        if (IsDistilling || _profile.CommitsSinceLastDistill < MinCommitsBeforeDistill) return false;
        return _profile.LastDistilledAt is not DateTime last || now - last >= MinDistillInterval;
    }

    public enum DistillOutcome { Updated, Off, NoKey, NotEnoughData, Busy, RequestFailed, BadResponse, Cancelled }

    /// <summary>User-facing title + message for a manual Refresh (Mac alerts).</summary>
    public (string Title, string Message) Describe(DistillOutcome outcome)
    {
        switch (outcome)
        {
            case DistillOutcome.Updated:
                AIUserProfile p;
                lock (_gate) p = _profile;
                int phrases = p.BurmesePhrases.Count + p.EnglishPhrases.Count;
                int nexts = p.BurmeseNextWords.Count + p.EnglishNextWords.Count;
                return ("AI Personal Profile Updated",
                    $"Learned {phrases} personalized phrases and {nexts} next-word triggers for offline suggestions.");
            case DistillOutcome.Off:
                return ("AI Personal Learning Off",
                    "Turn on AI Personal Learning (opt-in) first. Refresh only runs while that toggle is enabled.");
            case DistillOutcome.NoKey:
                return ("AI Key Required", "Enable AI Smart Suggestions and configure your API key first (Configure AI Key…).");
            case DistillOutcome.NotEnoughData:
                return ("Not Enough Typing Data Yet",
                    "Type a few more Burmese or English words first so MBoard can learn your personal style.");
            case DistillOutcome.Busy:
                return ("Learning Your Style…", "A refresh is already running.");
            case DistillOutcome.BadResponse:
                return ("AI Learning Failed", "Received an unexpected format from the AI provider.");
            case DistillOutcome.Cancelled:
                return ("AI Learning Stopped", "AI Personal Learning was turned off.");
            default:
                return ("AI Learning Failed", "Could not reach the AI provider. Check your API key or network connection.");
        }
    }

    /// <summary>
    /// Sends the privacy-filtered vocabulary to the AI and merges the answer into the profile.
    /// Callers pass their ranked learned words (most used first) and personal bigrams.
    /// </summary>
    public async Task<DistillOutcome> DistillAsync(
        IEnumerable<string> learnedBurmese, IEnumerable<string> learnedEnglish,
        IReadOnlyDictionary<string, Dictionary<string, int>> bigrams,
        bool aiReady, Generator generate, CancellationToken outer = default)
    {
        CancellationTokenSource cts;
        string prompt;
        lock (_gate)
        {
            if (IsDistilling) return DistillOutcome.Busy;
            // Opt-in gate: a manual Refresh must not upload when Personal Learning is off.
            if (!IsEnabled) return DistillOutcome.Off;
            if (!aiReady) return DistillOutcome.NoKey;
            var safeMM = learnedBurmese.Where(IsSafeForAI).Take(25).ToList();
            var safeEN = learnedEnglish.Where(IsSafeForAI).Take(25).ToList();
            if (safeMM.Count == 0 && safeEN.Count == 0) return DistillOutcome.NotEnoughData;
            var safePairs = bigrams
                .OrderByDescending(kv => kv.Value.Values.Sum())
                .Take(20)
                .Select(kv =>
                {
                    if (!IsSafeForAI(kv.Key) || kv.Value.Count == 0) return null;
                    var best = kv.Value.OrderByDescending(x => x.Value).First().Key;
                    return IsSafeForAI(best) ? $"{kv.Key} -> {best}" : null;
                })
                .Where(x => x is not null)
                .ToList();
            prompt = BuildDistillationPrompt(safeMM, safeEN, safePairs!);
            IsDistilling = true;
            _active?.Cancel();
            cts = CancellationTokenSource.CreateLinkedTokenSource(outer);
            _active = cts;
        }
        StateChanged?.Invoke();
        try
        {
            var (raw, _) = await generate(prompt, 600, 12.0, cts.Token).ConfigureAwait(false);
            lock (_gate)
            {
                if (cts.IsCancellationRequested || !IsEnabled) return DistillOutcome.Cancelled;
                if (string.IsNullOrWhiteSpace(raw))
                {
                    RecordFailureLocked();
                    return DistillOutcome.RequestFailed;
                }
                if (ParseDistilledResponse(raw) is not DistilledPayload payload)
                {
                    RecordFailureLocked();
                    return DistillOutcome.BadResponse;
                }
                MergeDistilledLocked(payload, DateTime.UtcNow);
                SaveLocked();
                return DistillOutcome.Updated;
            }
        }
        catch (OperationCanceledException)
        {
            return DistillOutcome.Cancelled;
        }
        catch
        {
            lock (_gate) RecordFailureLocked();
            return DistillOutcome.RequestFailed;
        }
        finally
        {
            lock (_gate)
            {
                IsDistilling = false;
                if (ReferenceEquals(_active, cts)) _active = null;
            }
            cts.Dispose();
            StateChanged?.Invoke();
        }
    }

    public void Clear()
    {
        lock (_gate)
        {
            _active?.Cancel();
            _active = null;
            IsDistilling = false;
            _profile = new AIUserProfile();
            if (_profilePath is not null)
            {
                try { File.Delete(_profilePath); } catch { }
            }
        }
        StateChanged?.Invoke();
    }

    // ---------------- prompt + parsing

    public sealed class DistilledPayload
    {
        [JsonPropertyName("styleHintBurmese")] public string? StyleHintBurmese { get; set; }
        [JsonPropertyName("styleHintEnglish")] public string? StyleHintEnglish { get; set; }
        [JsonPropertyName("burmesePhrases")] public List<string>? BurmesePhrases { get; set; }
        [JsonPropertyName("englishPhrases")] public List<string>? EnglishPhrases { get; set; }
        [JsonPropertyName("burmeseNextWords")] public Dictionary<string, List<string>>? BurmeseNextWords { get; set; }
        [JsonPropertyName("englishNextWords")] public Dictionary<string, List<string>>? EnglishNextWords { get; set; }
    }

    public static string BuildDistillationPrompt(IList<string> burmeseWords, IList<string> englishWords, IList<string> topPairs) =>
        $$"""
        You are personalizing an offline Windows Burmese (Myanmar Unicode) & English keyboard for a specific user based on their privacy-filtered frequent words.
        Frequent Burmese words: {{string.Join(", ", burmeseWords)}}
        Frequent English words: {{string.Join(", ", englishWords)}}
        Frequent word pairs: {{string.Join("; ", topPairs)}}

        Return ONLY a valid JSON object with these keys:
        - "styleHintBurmese": short <=8-word description of their Burmese tone/domain
        - "styleHintEnglish": short <=8-word description of their English tone/domain
        - "burmesePhrases": array of up to 15 natural Burmese words or short phrases tailored to this user
        - "englishPhrases": array of up to 15 natural English words or short phrases tailored to this user
        - "burmeseNextWords": object mapping up to 10 Burmese trigger words to arrays of 2-3 natural follow-up words
        - "englishNextWords": object mapping up to 10 lowercase English trigger words to arrays of 2-3 natural follow-up words
        Output JSON only, no markdown fences or explanation.
        """;

    public static DistilledPayload? ParseDistilledResponse(string raw)
    {
        var trimmed = raw.Trim();
        static DistilledPayload? Try(string s)
        {
            try { return JsonSerializer.Deserialize<DistilledPayload>(s); }
            catch { return null; }
        }
        if (Try(trimmed) is DistilledPayload direct) return direct;
        int start = trimmed.IndexOf('{'), end = trimmed.LastIndexOf('}');
        return start >= 0 && end > start ? Try(trimmed[start..(end + 1)]) : null;
    }

    private void MergeDistilledLocked(DistilledPayload payload, DateTime now)
    {
        var hintMM = SanitizeStyleHint(payload.StyleHintBurmese);
        if (hintMM.Length > 0) _profile.StyleHintBurmese = hintMM;
        var hintEN = SanitizeStyleHint(payload.StyleHintEnglish);
        if (hintEN.Length > 0) _profile.StyleHintEnglish = hintEN;
        if (payload.BurmesePhrases is { } mm)
            _profile.BurmesePhrases = MergeUnique(_profile.BurmesePhrases, mm.Where(IsSafeForAI), MaxPhrasesPerLanguage);
        if (payload.EnglishPhrases is { } en)
            _profile.EnglishPhrases = MergeUnique(_profile.EnglishPhrases, en.Where(IsSafeForAI), MaxPhrasesPerLanguage);
        if (payload.BurmeseNextWords is { } mmNext)
            _profile.BurmeseNextWords = MergeNextMap(_profile.BurmeseNextWords, mmNext);
        if (payload.EnglishNextWords is { } enNext)
            _profile.EnglishNextWords = MergeNextMap(_profile.EnglishNextWords, enNext);
        _profile.LastDistilledAt = now;
        _profile.CommitsSinceLastDistill = 0;
    }

    /// <summary>After a failed request, wait an hour before the next automatic try (and reset the word counter),
    /// so the provider is not hit again on every word.</summary>
    private void RecordFailureLocked()
    {
        _profile.LastDistilledAt = DateTime.UtcNow - (MinDistillInterval - FailedDistillBackoff);
        _profile.CommitsSinceLastDistill = 0;
        SaveLocked();
    }

    /// <summary>Test seam: same as a failed request.</summary>
    public void RecordFailureForTesting() { lock (_gate) RecordFailureLocked(); }

    /// <summary>Test seam: swap the profile without disk.</summary>
    public void ReplaceProfileForTesting(AIUserProfile profile) { lock (_gate) _profile = profile; }

    public static List<string> MergeUnique(IEnumerable<string> existing, IEnumerable<string> incoming, int limit)
    {
        var output = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        // Newer AI-distilled phrases take priority over older ones.
        foreach (var item in incoming.Concat(existing))
        {
            if (output.Count >= limit) break;
            var t = item.Trim();
            if (t.Length == 0 || !seen.Add(Completions.Key(t))) continue;
            output.Add(t);
        }
        return output;
    }

    public static Dictionary<string, List<string>> MergeNextMap(
        IReadOnlyDictionary<string, List<string>> existing, IReadOnlyDictionary<string, List<string>> incoming)
    {
        var merged = existing.ToDictionary(kv => kv.Key, kv => kv.Value.ToList(), StringComparer.Ordinal);
        var order = existing.Keys.ToList();
        var incomingKeys = new List<string>();
        foreach (var (rawKey, rawValues) in incoming)
        {
            var k = Completions.Key(rawKey.Trim());
            if (!IsSafeForAI(rawKey) || k.Length == 0) continue;
            var clean = rawValues.Select(v => v.Trim()).Where(IsSafeForAI).ToList();
            if (clean.Count == 0) continue;
            merged[k] = MergeUnique(merged.TryGetValue(k, out var old) ? old : new List<string>(), clean, MaxNextWordsPerKey);
            incomingKeys.Add(k);
            if (!order.Contains(k)) order.Add(k);
        }
        if (merged.Count > MaxNextWordKeysPerLanguage)
        {
            // Prefer newer incoming keys, then existing order.
            var keep = new HashSet<string>(StringComparer.Ordinal);
            foreach (var k in incomingKeys.Concat(order))
            {
                if (keep.Count >= MaxNextWordKeysPerLanguage) break;
                if (merged.ContainsKey(k)) keep.Add(k);
            }
            merged = merged.Where(kv => keep.Contains(kv.Key)).ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal);
        }
        return merged;
    }

    // ---------------- persistence (owner-only file)

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private void Load()
    {
        if (_profilePath is null || !File.Exists(_profilePath)) return;
        try
        {
            var decoded = JsonSerializer.Deserialize<AIUserProfile>(File.ReadAllText(_profilePath), JsonOptions);
            if (decoded is null) return;
            // Re-sanitize on load so an edited or older profile cannot inject into live prompts.
            decoded.StyleHintBurmese = SanitizeStyleHint(decoded.StyleHintBurmese);
            decoded.StyleHintEnglish = SanitizeStyleHint(decoded.StyleHintEnglish);
            decoded.BurmesePhrases = (decoded.BurmesePhrases ?? new()).Where(IsSafeForAI).ToList();
            decoded.EnglishPhrases = (decoded.EnglishPhrases ?? new()).Where(IsSafeForAI).ToList();
            decoded.BurmeseNextWords = MergeNextMap(new Dictionary<string, List<string>>(), decoded.BurmeseNextWords ?? new());
            decoded.EnglishNextWords = MergeNextMap(new Dictionary<string, List<string>>(), decoded.EnglishNextWords ?? new());
            _profile = decoded;
        }
        catch { }
    }

    private void SaveLocked()
    {
        if (_profilePath is null) return;
        try { PrivateFiles.Write(_profilePath, JsonSerializer.Serialize(_profile, JsonOptions), new UTF8Encoding(false)); }
        catch { }
    }
}
