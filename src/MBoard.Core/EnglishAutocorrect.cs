namespace MBoard.Core;

/// <summary>
/// The system spelling dictionary, as MBoard uses it (Mac <c>NSSpellChecker</c>; on Windows the
/// built-in Windows Spell Checking API, see MBoard.Server <c>WindowsSpellChecker</c>).
/// Implementations must be thread-safe and fast enough to call on every key.
/// </summary>
public interface ISpellGuesser
{
    /// <summary>True when the dictionary does not know this single English word.</summary>
    bool IsMisspelled(string word);

    /// <summary>The dictionary's confident autocorrection for a misspelled word, or null
    /// (spelled correctly, or no confident guess).</summary>
    string? AutocorrectGuess(string word);

    /// <summary>Spelling guesses for a misspelled word, best first (may contain a two-word split).</summary>
    IReadOnlyList<string> Guesses(string word);
}

/// <summary>
/// Word-level English autocorrect, applied the moment a word is finished (Space, Enter, punctuation)
/// — port of mboard-mac <c>EnglishAutocorrect</c> (0.6.x). Offline: the curated typo list, unambiguous
/// contractions and the system spelling dictionary. Sentence-level fixes are left to Auto Grammar.
/// Conservative on purpose: a wrong silent change is worse than a missed one.
/// </summary>
public static class EnglishAutocorrect
{
    /// <param name="word">The word just typed (letters and apostrophes only).</param>
    /// <param name="isRejected">Words the user reverted with Backspace or kept from the popup. Never corrected again.</param>
    /// <param name="isKnownWord">The user's own learned words: not second-guessed by the spelling dictionary
    /// (the curated typo list still applies).</param>
    /// <param name="spellGuess">The dictionary's autocorrection for a misspelled word, or null.</param>
    public static string? Correction(string word, Func<string, bool>? isRejected, Func<string, bool> isKnownWord,
                                     Func<string, string?>? spellGuess)
    {
        if (word.Length < 1 || !word.All(c => char.IsLetter(c) || c == '\'' || c == '’') || !word.Any(char.IsLetter))
            return null;
        if (isRejected?.Invoke(word.ToLowerInvariant()) == true) return null;
        if (word == "i") return "I";
        if (word.Length < 2) return null;

        // Acronyms (ASAP, HVAC) and inner capitals (iPhone, McDonald) are deliberate.
        var letters = word.Where(char.IsLetter).ToArray();
        if (letters.Length > 1 && letters.All(char.IsUpper)) return null;
        if (word.Skip(1).Any(char.IsUpper)) return null;

        if (Completions.CommonEnglishTypoCorrection(word) is string fixedTypo)
            return MatchCase(fixedTypo, word);
        if (!word.Contains('\'') && !word.Contains('’') && Completions.EnglishContraction(word) is string form)
            return form.StartsWith("I'", StringComparison.Ordinal) ? form : MatchCase(form, word);

        if (isKnownWord(word) || isKnownWord(word.ToLowerInvariant())) return null;
        // Chat shorthand is intentional; Auto Grammar expands it at sentence level.
        if (ChatShorthand.Contains(word.ToLowerInvariant())) return null;
        if (word.Length < 3 || spellGuess?.Invoke(word) is not string guess) return null;
        var g = guess.ToLowerInvariant();
        var w = word.ToLowerInvariant();
        if (g == w || guess.Contains(' ') || !guess.All(c => char.IsLetter(c) || c == '\'' || c == '’')) return null;
        // Short words have many neighbours: allow one edit; longer words two.
        int maxEdits = word.Length <= 4 ? 1 : 2;
        if (EditDistance(w, g) > maxEdits) return null;
        return MatchCase(guess, word);
    }

    public static readonly HashSet<string> ChatShorthand = new(StringComparer.Ordinal)
    {
        "thx", "tks", "pls", "plz", "btw", "lol", "omg", "idk", "imo", "tmr", "tmrw", "tdy",
        "ystd", "asap", "fyi", "brb", "np", "ty", "ok", "okk", "kk", "msg", "pic", "pics",
        "bcz", "bcos", "coz", "cuz", "wanna", "gonna", "gotta", "lemme", "dunno", "yeah", "yep",
        "nope", "hmm", "haha", "hehe", "ppl", "abt", "rgds", "pax", "eta", "etd", "wfh", "ooo",
    };

    /// <summary>"Teh" → "The", "teh" → "the". Guesses that carry their own capitals keep them.</summary>
    public static string MatchCase(string correction, string typed)
    {
        if (typed.Length == 0 || correction.Length == 0 || !char.IsUpper(typed[0])) return correction;
        return char.ToUpperInvariant(correction[0]) + correction[1..];
    }

    /// <summary>Optimal string alignment distance (Levenshtein + adjacent transposition).</summary>
    public static int EditDistance(string a, string b)
    {
        if (a.Length == 0) return b.Length;
        if (b.Length == 0) return a.Length;
        var d = new int[a.Length + 1, b.Length + 1];
        for (int i = 0; i <= a.Length; i++) d[i, 0] = i;
        for (int j = 0; j <= b.Length; j++) d[0, j] = j;
        for (int i = 1; i <= a.Length; i++)
        {
            for (int j = 1; j <= b.Length; j++)
            {
                int cost = a[i - 1] == b[j - 1] ? 0 : 1;
                d[i, j] = Math.Min(Math.Min(d[i - 1, j] + 1, d[i, j - 1] + 1), d[i - 1, j - 1] + cost);
                if (i > 1 && j > 1 && a[i - 1] == b[j - 2] && a[i - 2] == b[j - 1])
                    d[i, j] = Math.Min(d[i, j], d[i - 2, j - 2] + 1);
            }
        }
        return d[a.Length, b.Length];
    }

    /// <summary>"recieve" ↔ "receive": same letters with one adjacent pair swapped.</summary>
    public static bool IsAdjacentSwap(string a, string b)
    {
        if (a.Length != b.Length || a.Length < 2) return false;
        int i = 0;
        while (i < a.Length && a[i] == b[i]) i++;
        if (i >= a.Length - 1) return false;
        return a[i] == b[i + 1] && a[i + 1] == b[i] && a[(i + 2)..] == b[(i + 2)..];
    }

    // ---------------- email / URL / path detection (Mac EnglishTokenContext)

    /// <summary>Characters that start a technical run outright.</summary>
    private const string TechnicalMarks = "@/\\_#~=&%+|<>^$";
    /// <summary>A word may follow these with no space and still be prose (<c>(word</c>, <c>"word</c>, <c>well-known</c>).</summary>
    private const string ProseOpeners = "([{\"'“‘«-–—*";

    /// <summary>
    /// True when the text right before the caret ends inside an email address, URL, file path, @handle
    /// or similar run with no spaces (<c>jeff@gmail.com</c>, <c>example.com/docs</c>, <c>a_b</c>).
    /// Word suggestions, autocorrect and learning stay out of those: the popup used to cover the
    /// browser's own email autofill list, and autocorrect could "fix" <c>gmial</c> inside an address.
    /// </summary>
    public static bool IsTechnicalContext(string? before)
    {
        if (string.IsNullOrEmpty(before)) return false;
        int start = before.Length;
        while (start > 0 && !char.IsWhiteSpace(before[start - 1])) start--;
        var run = before.AsSpan(start);
        if (run.IsEmpty) return false;
        for (int i = 0; i < run.Length; i++)
        {
            char c = run[i];
            if (TechnicalMarks.Contains(c)) return true;
            // A word glued to a non-space mark (`gmail` after `@`, `com` after `.`, `abc` after `123`).
            if (i > 0 && IsWordPart(c) && !IsWordPart(run[i - 1]) && !ProseOpeners.Contains(run[i - 1]))
                return true;
        }
        return false;
    }

    private static bool IsWordPart(char c) => Completions.IsAsciiLetter(c) || c == '\'' || c == '’';
}
