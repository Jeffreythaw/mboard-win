using System.Text;

namespace MBoard.Core;

/// <summary>
/// Myanmar Unicode syllable composition engine for Pyidaungsu MM on Windows.
/// Handles preposed ေ reordering, kinzi (င်္), virama stacking (္), canonical medial/vowel/tone ordering,
/// and automatic tall-aa (ါ) vs round-aa (ာ) selection on the desktop 'm' key.
/// Based on MBoard Core by Ei Maung (https://github.com/eimg/mboard).
/// </summary>
public sealed class BurmeseComposition
{
    private const char Virama = '\u1039';   // ္
    private const char Asat = '\u103A';     // ်
    private const char ESign = '\u1031';    // ေ
    private const char TallAa = '\u102B';   // ါ
    private const char RoundAa = '\u102C';  // ာ
    private const char Zwnj = '\u200C';

    // Consonants that take tall-aa (ါ) when un-medialized (standard Myanmar Unicode rule)
    private static readonly HashSet<char> TallAaConsonants = new()
    {
        'ခ', 'ဂ', 'င', 'ဒ', 'ပ', 'ဝ'
    };

    private string _raw = string.Empty;

    public bool IsEmpty => string.IsNullOrEmpty(_raw);
    public string Text => _raw;
    public string FinalizedText => _raw.Replace(Zwnj.ToString(), string.Empty);

    public void Clear() => _raw = string.Empty;

    public bool StartsNewSegment(string key)
    {
        if (string.IsNullOrEmpty(_raw) || string.IsNullOrEmpty(key))
            return false;

        char first = key[0];
        if (first == ESign)
            return _raw[^1] != Virama;

        if (!IsBase(first))
            return false;

        // If waiting for a consonant after preposed ေ, virama ္, or kinzi+ေ, stay in same segment
        if (_raw == $"{Zwnj}{ESign}" || _raw == ESign.ToString())
            return false;
        if (_raw[^1] == Virama)
            return false;
        if (_raw.EndsWith($"{Virama}{ESign}", StringComparison.Ordinal))
            return false;
        if (HasPendingStackBase(_raw))
            return false;

        return true;
    }

    public void Append(string piece)
    {
        if (string.IsNullOrEmpty(piece)) return;

        // Handle virama: if preceded by base + ေ (e.g. လိမေ + ္ or ဣနေ + ္), defer ေ until stacked consonant arrives
        if (piece == Virama.ToString())
        {
            if (_raw.Length >= 2 && _raw[^1] == ESign && IsBase(_raw[^2]))
            {
                char baseChar = _raw[^2];
                _raw = _raw[..^2] + $"{Zwnj}{ESign}{baseChar}{Virama}";
                return;
            }
            _raw += Virama;
            return;
        }

        // Preposed ေ before consonant
        if (piece == ESign.ToString())
        {
            if (string.IsNullOrEmpty(_raw))
            {
                _raw = $"{Zwnj}{ESign}";
                return;
            }
            // Virama followed by ေ (e.g. သင်္ဘော or လိမ္မော် typed with ေ before stacked consonant)
            if (_raw[^1] == Virama)
            {
                _raw += ESign;
                return;
            }
            // Already has base consonant: insert ေ in canonical position
            _raw = NormalizeSyllable(_raw + ESign);
            return;
        }

        // Base consonant arriving after preposed ေ, kinzi+ေ, or pending pre-stack (\u200C + ေ + base + ္)
        if (IsBase(piece[0]))
        {
            if (_raw == $"{Zwnj}{ESign}" || _raw == ESign.ToString())
            {
                _raw = piece + ESign;
                return;
            }
            if (_raw.EndsWith($"{Virama}{ESign}", StringComparison.Ordinal))
            {
                // Move ေ after the stacked consonant: e.g. င်္ေ + ဘ -> င်္ဘေ
                _raw = _raw[..^1] + piece + ESign;
                return;
            }
            if (HasPendingStackBase(_raw))
            {
                char baseChar = _raw[^2];
                _raw = _raw[..^4] + $"{baseChar}{Virama}{piece}{ESign}";
                return;
            }
            _raw += piece;
            return;
        }

        // Medial / vowel / tone / asat: append and normalize canonical Myanmar Unicode order
        _raw = NormalizeSyllable(_raw + piece);
    }

    public void AppendDesktopM()
    {
        // Choose tall-aa (ါ) if the effective consonant is in TallAaConsonants and has no blocking medial (ျ/ြ/ွ/ှ)
        char aa = ShouldUseTallAa(_raw) ? TallAa : RoundAa;
        Append(aa.ToString());
    }

    public void Backspace()
    {
        if (string.IsNullOrEmpty(_raw)) return;
        _raw = _raw[..^1];
        if (_raw == Zwnj.ToString())
            _raw = string.Empty;
    }

    private static bool IsBase(char c) => (c >= '\u1000' && c <= '\u102A') || c == '\u103F';

    private static bool HasPendingStackBase(string s) =>
        s.Length >= 4 && s[^4] == Zwnj && s[^3] == ESign && IsBase(s[^2]) && s[^1] == Virama;

    private static bool ShouldUseTallAa(string syllable)
    {
        // Strip optional trailing ေ for stack check
        string check = syllable.EndsWith(ESign) ? syllable[..^1] : syllable;

        // ဒ္ဒ / ဒ္ဓ (+ optional ေ) take tall ါ (Pyidaungsu MM R41–R42)
        if (check.Length >= 3 && check[^3] == 'ဒ' && check[^2] == Virama && (check[^1] == 'ဒ' || check[^1] == 'ဓ'))
            return true;

        // Find the last base consonant (after any virama/kinzi) and check if blocking medials exist after it
        int lastBaseIdx = -1;
        for (int i = 0; i < syllable.Length; i++)
        {
            if (IsBase(syllable[i]))
            {
                // Skip င if it is part of kinzi င်္
                if (syllable[i] == 'င' && i + 2 < syllable.Length && syllable[i + 1] == Asat && syllable[i + 2] == Virama)
                {
                    i += 2;
                    continue;
                }
                lastBaseIdx = i;
            }
        }
        if (lastBaseIdx < 0) return false;
        char baseChar = syllable[lastBaseIdx];
        if (!TallAaConsonants.Contains(baseChar)) return false;

        // Subscripted under virama (e.g. က္ခာ) uses round ာ, whereas kinzi (င်္ဂါ) uses tall ါ
        bool isSubscripted = lastBaseIdx >= 1 && syllable[lastBaseIdx - 1] == Virama
            && !(lastBaseIdx >= 2 && syllable[lastBaseIdx - 2] == Asat);
        if (isSubscripted) return false;

        // If ျ (103B), ြ (103C), ွ (103D), or ှ (103E) is present after the base consonant, use round ာ
        for (int i = lastBaseIdx + 1; i < syllable.Length; i++)
        {
            char c = syllable[i];
            if (c is '\u103B' or '\u103C' or '\u103D' or '\u103E')
                return false;
        }
        return true;
    }

    /// <summary>
    /// Canonical Myanmar Unicode ordering for trailing marks after the last base consonant:
    /// Medials (ျ 103B, ြ 103C, ွ 103D, ှ 103E) -> ေ (1031) -> ိ/ီ (102D/102E) -> ု/ူ (102F/1030)
    /// -> ါ/ာ (102B/102C) -> ဲ (1032) -> ံ (1036) -> ် (103A) -> ့ (1037) -> း (1038)
    /// </summary>
    private static string NormalizeSyllable(string s)
    {
        // Find start of trailing combining marks after the last base consonant
        int split = s.Length;
        for (int i = s.Length - 1; i >= 0; i--)
        {
            if (IsBase(s[i]) || s[i] == Virama || s[i] == Zwnj)
            {
                split = i + 1;
                break;
            }
        }
        if (split >= s.Length - 1) return s;

        string head = s[..split];
        char[] tail = s[split..].ToCharArray();

        // Stable sort by Myanmar Unicode canonical rank
        var indexed = tail.Select((ch, idx) => (ch, idx, rank: MarkRank(ch))).ToList();
        indexed.Sort((a, b) => a.rank != b.rank ? a.rank.CompareTo(b.rank) : a.idx.CompareTo(b.idx));

        var sb = new StringBuilder(head.Length + tail.Length);
        sb.Append(head);
        foreach (var item in indexed)
            sb.Append(item.ch);
        return sb.ToString();
    }

    private static int MarkRank(char c) => c switch
    {
        '\u103B' => 10, // ျ
        '\u103C' => 11, // ြ
        '\u103D' => 12, // ွ
        '\u103E' => 13, // ှ
        '\u1031' => 20, // ေ
        '\u102D' => 30, // ိ
        '\u102E' => 31, // ီ
        '\u102F' => 32, // ု
        '\u1030' => 33, // ူ
        '\u102B' => 40, // ါ
        '\u102C' => 41, // ာ
        '\u1032' => 50, // ဲ
        '\u1036' => 60, // ံ
        '\u103A' => 70, // ် (asat)
        '\u1037' => 80, // ့ (dot below)
        '\u1038' => 90, // း (visarga)
        _ => 100
    };
}
