using System.Text;

namespace MBoard.Core;

/// <summary>
/// Myanmar Unicode syllable composition engine for Pyidaungsu MM on Windows.
/// Faithful C# port of mboard-mac <c>MBoard/Core/BurmeseComposition.swift</c> so both platforms
/// produce identical text: preposed ေ reordering, kinzi (င်္), virama stacking (္), conflicting-mark
/// replacement (e.g. ိ → ီ), canonical medial/vowel/tone ordering, ဈ / ဩ / ဪ shortcuts,
/// and automatic tall-aa (ါ) vs round-aa (ာ) selection on the desktop 'm' key.
/// Based on MBoard Core by Ei Maung (https://github.com/eimg/mboard).
/// Only the current segment belongs to the keyboard; the caller flushes at syllable boundaries.
/// </summary>
public sealed class BurmeseComposition
{
    private const char Virama = '္';   // ္
    private const char Asat = '်';     // ်
    private const char ESign = 'ေ';    // ေ
    private const char Zwnj = '‌';
    private const string UnboundE = "‌ေ";

    // Only the marks in the current editable run can replace one another.
    private const string EditableMarks = "ျြွှိီုူဲံ့ေ်";

    private static readonly HashSet<char> TallAaBases = new() { 'ခ', 'ဂ', 'င', 'ဒ', 'ပ', 'ဝ' };

    private string _text = string.Empty;

    public bool IsEmpty => _text.Length == 0;

    /// <summary>Raw text including the internal ZWNJ placeholder used for an unbound preposed ေ.</summary>
    public string Text => _text;

    /// <summary>Text to show / commit (ZWNJ placeholder removed).</summary>
    public string FinalizedText => _text.Replace(Zwnj.ToString(), string.Empty);

    public bool IsSingleBase => _text.Length == 1 && IsBase(_text[0]);

    public void Clear() => _text = string.Empty;

    public static bool CanCompose(string key)
    {
        if (string.IsNullOrEmpty(key)) return false;
        char c = key[0];
        return (c >= 'က' && c <= 'ဿ') || (c >= 'ၐ' && c <= 'ၙ');
    }

    public bool StartsNewSegment(string key)
    {
        if (_text.Length == 0 || string.IsNullOrEmpty(key)) return false;
        if (key == ESign.ToString()) return _text[^1] != Virama;
        if (!IsBase(key[0])) return false;
        return _text != UnboundE && _text[^1] != Virama && !_text.EndsWith("္ေ", StringComparison.Ordinal);
    }

    public void Append(string key)
    {
        if (string.IsNullOrEmpty(key)) return;

        if (key == ESign.ToString())
        {
            if (_text.EndsWith("င်္", StringComparison.Ordinal))
            {
                _text += ESign;
            }
            else if (_text.Length >= 2 && _text[^1] == Virama && IsBase(_text[^2]))
            {
                char b = _text[^2];
                ReplaceSuffix(2, $"{Zwnj}{ESign}{b}{Virama}");
            }
            else
            {
                _text += UnboundE;
            }
            return;
        }

        if (key.Length > 1 && _text == UnboundE && IsBase(key[0]))
        {
            _text = key + ESign;
            return;
        }

        // A multi-char shortcut at a pending stack is a literal key. Only tapping one base
        // completes the prebase stack transformation.
        if (key.Length > 1 && PendingStackBase() is not null)
        {
            _text += key;
            return;
        }

        foreach (char c in key)
            AppendScalar(c);
    }

    private void AppendScalar(char scalar)
    {
        bool isBase = IsBase(scalar);

        if (isBase && _text == UnboundE)
        {
            _text = (scalar == 'ဥ' ? "ဉ" : scalar.ToString()) + ESign;
            return;
        }
        if (isBase && _text.EndsWith("္ေ", StringComparison.Ordinal))
        {
            ReplaceSuffix(1, $"{scalar}{ESign}");
            return;
        }
        if (scalar == Virama && _text.Length >= 2 && _text[^1] == ESign && IsBase(_text[^2]))
        {
            char b = _text[^2];
            ReplaceSuffix(2, $"{Zwnj}{ESign}{b}{Virama}");
            return;
        }
        if (isBase && PendingStackBase() is char pending)
        {
            ReplaceSuffix(4, $"{pending}{Virama}{scalar}{ESign}");
            return;
        }
        if (_text == "ဥ")
        {
            if (scalar is 'ိ' or 'ီ') { _text = "ဦ"; return; }
            if ("ျြွှဲါာ္်".Contains(scalar)) _text = "ဉ";
        }

        // An unbound sequence has no syllable to reorder.
        if (_text.Length == 0 || !IsBase(_text[0]))
        {
            _text += scalar;
            return;
        }

        bool medial = scalar >= 'ျ' && scalar <= 'ှ';
        bool closed = _text.Contains('ါ') || _text.Contains('ာ')
            || _text.Contains("့်", StringComparison.Ordinal) || _text.Contains("့့", StringComparison.Ordinal);
        bool endsSpelling = _text.EndsWith("့်", StringComparison.Ordinal) || _text.EndsWith("့့", StringComparison.Ordinal);

        if ((closed && !medial) || endsSpelling)
        {
            _text += scalar;
        }
        else
        {
            var sb = new StringBuilder(_text);
            string? conflicts = ReplacedMarks(scalar);
            if (conflicts is not null)
            {
                int index = sb.Length;
                while (index > 0)
                {
                    int prev = index - 1;
                    char mark = sb[prev];
                    if (!EditableMarks.Contains(mark)) break;
                    if (conflicts.Contains(mark)) sb.Remove(prev, 1);
                    index = prev;
                }
            }
            int position = sb.Length;
            while (position > 0 && MovesBefore(scalar, sb[position - 1]))
                position--;
            sb.Insert(position, scalar);
            _text = sb.ToString();
        }

        // These key sequences denote individual Myanmar letters in MyanSan.
        if (scalar is 'ျ' or 'ြ')
        {
            char b = scalar == 'ျ' ? 'စ' : 'သ';
            int index = _text.LastIndexOf(scalar);
            if (index > 0 && _text[index - 1] == b)
            {
                char letter = scalar == 'ျ' ? 'ဈ' : 'ဩ';
                _text = _text[..(index - 1)] + letter + _text[(index + 1)..];
            }
        }
        else if (scalar == Asat && _text.EndsWith("ဩော်", StringComparison.Ordinal))
        {
            ReplaceSuffix(4, "ဪ");
        }
    }

    /// <summary>
    /// A trailing sign outside the editable run seals the characters before it.
    /// The virama and prebase vowel can still participate in stacking.
    /// </summary>
    public bool CanStillChangeTail
    {
        get
        {
            if (_text.Length == 0) return false;
            char first = _text[0], last = _text[^1];
            if (!IsBase(first) && last != ESign && last != Virama && !IsBase(last)) return false;
            if (IsBase(last) || last == Virama || PendingStackBase() is not null) return true;
            return EditableMarks.Contains(last) || last == 'ါ' || last == 'ာ';
        }
    }

    public void AppendDesktopM()
    {
        // ဒ္ဒ / ဒ္ဓ (+ optional ေ) take tall ါ (Pyidaungsu MM R41–R42)
        string check = _text.EndsWith(ESign) ? _text[..^1] : _text;
        if (check.Length >= 3 && check[^3] == 'ဒ' && check[^2] == Virama && (check[^1] == 'ဒ' || check[^1] == 'ဓ'))
        {
            Append("ါ");
            return;
        }
        if (check.Length > 0 && TallAaBases.Contains(check[^1]))
        {
            int n = check.Length;
            char? prev = n >= 2 ? check[n - 2] : null;
            char? prevPrev = n >= 3 ? check[n - 3] : null;
            // Subscripted under virama (e.g. က္ခာ) uses round ာ, whereas kinzi (င်္ဂါ) uses tall ါ
            bool isSubscripted = prev == Virama && prevPrev != Asat;
            if (!isSubscripted)
            {
                Append("ါ");
                return;
            }
        }
        Append("ာ");
    }

    public void Backspace()
    {
        if (_text.Length == 0) return;
        if (_text == UnboundE || _text == "၎င်း")
        {
            _text = string.Empty;
            return;
        }
        _text = _text[..^1];
        if (_text == Zwnj.ToString()) _text = string.Empty;
    }

    private char? PendingStackBase()
    {
        if (_text.Length < 4) return null;
        if (_text[^4] == Zwnj && _text[^3] == ESign && IsBase(_text[^2]) && _text[^1] == Virama)
            return _text[^2];
        return null;
    }

    private void ReplaceSuffix(int count, string replacement) => _text = _text[..^count] + replacement;

    private static bool IsBase(char c) => (c >= 'က' && c <= 'ဪ') || c == 'ဿ';

    private static string? ReplacedMarks(char incoming) => incoming switch
    {
        'ျ' or 'ြ' or 'ွ' or 'ှ' => incoming.ToString(),
        'ိ' or 'ီ' => "ိီဲ်",
        'ု' or 'ူ' => "ုူ",
        'ဲ' or '်' => "ိီဲံ်",
        'ံ' => "ဲံ်",
        _ => null
    };

    private static bool MovesBefore(char incoming, char previous) => incoming switch
    {
        'ျ' => "ြွှေိီုူဲံ့ါာ".Contains(previous),
        'ြ' => "ွှေိီုူဲံ့ါာ".Contains(previous),
        'ွ' => "ှေိီုူဲံ့ါာ".Contains(previous),
        'ှ' => "ေိီုူဲံ့ါာ်".Contains(previous),
        'ိ' or 'ီ' => "ုူံ့".Contains(previous),
        'ု' or 'ူ' => "ဲံ့".Contains(previous),
        'ဲ' or 'ံ' => previous == '့',
        '့' => previous == '်',
        '်' => "ျြွေုူ".Contains(previous),
        _ => false
    };
}
