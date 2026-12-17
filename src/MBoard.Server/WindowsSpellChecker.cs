using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using MBoard.Core;

namespace MBoard.Server;

/// <summary>
/// English spelling dictionary from the Windows Spell Checking API (Windows 8+, the same one Edge and
/// the system text boxes use). Plays the part NSSpellChecker plays in mboard-mac: is a finished word
/// misspelled, the confident autocorrection (CORRECTIVE_ACTION_REPLACE, from Windows' autocorrect list),
/// and spelling guesses for the suggestion bar. Offline; nothing leaves the PC.
/// </summary>
internal sealed class WindowsSpellChecker : ISpellGuesser
{
    private readonly ISpellChecker _checker;
    private readonly object _gate = new();
    private readonly Dictionary<string, Entry> _cache = new(StringComparer.Ordinal);
    private readonly Queue<string> _order = new();
    private const int CacheSize = 512;

    private sealed record Entry(bool Misspelled, string? Replacement, IReadOnlyList<string>? Guesses);

    private WindowsSpellChecker(ISpellChecker checker) => _checker = checker;

    /// <summary>Null when this Windows has no English spelling dictionary (or no Spell Checking API).</summary>
    public static ISpellGuesser? TryCreate(Action<string>? log)
    {
        try
        {
            // Create on a thread-pool (MTA) thread: the engine calls it from the pipe's worker threads.
            return Task.Run(() =>
            {
                var factory = (ISpellCheckerFactory)new SpellCheckerFactoryClass();
                foreach (var tag in new[] { "en-US", "en-GB", "en-AU", "en-CA", "en-IN", "en-SG" })
                {
                    if (factory.IsSupported(tag, out int ok) == 0 && ok != 0
                        && factory.CreateSpellChecker(tag, out var checker) == 0 && checker is not null)
                    {
                        log?.Invoke($"spell checker: {tag}");
                        return (ISpellGuesser)new WindowsSpellChecker(checker);
                    }
                }
                log?.Invoke("spell checker: no English dictionary installed");
                return null;
            }).GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            log?.Invoke($"spell checker unavailable: {ex.Message}");
            return null;
        }
    }

    public bool IsMisspelled(string word) => Lookup(word, withGuesses: false).Misspelled;

    public string? AutocorrectGuess(string word)
    {
        var e = Lookup(word, withGuesses: false);
        if (!e.Misspelled) return null;
        if (e.Replacement is { Length: > 0 } r) return r;
        // No autocorrect-list entry: use the top suggestion only when it is clearly the best one, like
        // NSSpellChecker.correction. Capitalised words may be names the dictionary lacks (Yangon): leave them.
        // EnglishAutocorrect then still accepts it only within 1–2 edits.
        if (char.IsUpper(word[0])) return null;
        var guesses = Lookup(word, withGuesses: true).Guesses;
        if (guesses is not { Count: > 0 }) return null;
        var w = word.ToLowerInvariant();
        int best = EnglishAutocorrect.EditDistance(w, guesses[0].ToLowerInvariant());
        if (guesses.Skip(1).Any(g => EnglishAutocorrect.EditDistance(w, g.ToLowerInvariant()) <= best)) return null;
        return guesses[0];
    }

    public IReadOnlyList<string> Guesses(string word)
    {
        var e = Lookup(word, withGuesses: true);
        return e.Misspelled ? e.Guesses ?? Array.Empty<string>() : Array.Empty<string>();
    }

    private Entry Lookup(string word, bool withGuesses)
    {
        if (string.IsNullOrWhiteSpace(word) || word.Length > 48) return new Entry(false, null, null);
        lock (_gate)
        {
            if (_cache.TryGetValue(word, out var hit) && (!withGuesses || hit.Guesses is not null)) return hit;
            Entry entry;
            try
            {
                entry = Check(word, withGuesses);
            }
            catch
            {
                entry = new Entry(false, null, Array.Empty<string>());
            }
            if (!_cache.ContainsKey(word)) _order.Enqueue(word);
            _cache[word] = entry;
            while (_order.Count > CacheSize) _cache.Remove(_order.Dequeue());
            return entry;
        }
    }

    private Entry Check(string word, bool withGuesses)
    {
        bool misspelled = false;
        string? replacement = null;
        if (_checker.Check(word, out var errors) == 0 && errors is not null)
        {
            try
            {
                while (errors.Next(out var error) == 0 && error is not null)
                {
                    try
                    {
                        error.get_StartIndex(out uint start);
                        error.get_Length(out uint length);
                        if (start != 0 || length != (uint)word.Length) continue; // not the whole word
                        misspelled = true;
                        error.get_CorrectiveAction(out int action);
                        if (action == CorrectiveActionReplace && error.get_Replacement(out var rep) == 0 && rep != IntPtr.Zero)
                        {
                            replacement = Marshal.PtrToStringUni(rep);
                            Marshal.FreeCoTaskMem(rep);
                        }
                    }
                    finally { Marshal.ReleaseComObject(error); }
                }
            }
            finally { Marshal.ReleaseComObject(errors); }
        }
        IReadOnlyList<string>? guesses = null;
        if (withGuesses)
        {
            var list = new List<string>();
            if (misspelled && _checker.Suggest(word, out var suggestions) == 0 && suggestions is not null)
            {
                try
                {
                    var one = new string[1];
                    while (list.Count < 6 && suggestions.Next(1, one, IntPtr.Zero) == 0)
                        if (!string.IsNullOrEmpty(one[0])) list.Add(one[0]);
                }
                finally { Marshal.ReleaseComObject(suggestions); }
            }
            guesses = list;
        }
        return new Entry(misspelled, replacement, guesses);
    }

    private const int CorrectiveActionReplace = 2; // CORRECTIVE_ACTION_REPLACE

    // ---------------- COM interop (spellcheck.h). Methods are declared in vtable order.

    [ComImport, Guid("7AB36653-1796-484B-BDFA-E74F1DB7C1DC")]
    private class SpellCheckerFactoryClass { }

    [ComImport, Guid("8E018A9D-2415-4677-BF08-794EA61F94BB"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ISpellCheckerFactory
    {
        [PreserveSig] int get_SupportedLanguages(out IEnumString value);
        [PreserveSig] int IsSupported([MarshalAs(UnmanagedType.LPWStr)] string languageTag, out int value);
        [PreserveSig] int CreateSpellChecker([MarshalAs(UnmanagedType.LPWStr)] string languageTag, out ISpellChecker value);
    }

    [ComImport, Guid("B6FD0B71-E2BC-4653-8D05-F197E412770B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ISpellChecker
    {
        [PreserveSig] int get_LanguageTag(out IntPtr value);
        [PreserveSig] int Check([MarshalAs(UnmanagedType.LPWStr)] string text, out IEnumSpellingError value);
        [PreserveSig] int Suggest([MarshalAs(UnmanagedType.LPWStr)] string word, out IEnumString value);
        // Add, Ignore, AutoCorrect, GetOptionValue, … follow; not used.
    }

    [ComImport, Guid("803E3BD4-2828-4410-8290-418D1D73C762"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IEnumSpellingError
    {
        /// <summary>S_OK with an error, S_FALSE at the end.</summary>
        [PreserveSig] int Next(out ISpellingError value);
    }

    [ComImport, Guid("B7C82D61-FBE8-4B47-9B27-6C0D2E0DE0A3"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ISpellingError
    {
        [PreserveSig] int get_StartIndex(out uint value);
        [PreserveSig] int get_Length(out uint value);
        [PreserveSig] int get_CorrectiveAction(out int value);
        [PreserveSig] int get_Replacement(out IntPtr value);
    }
}
