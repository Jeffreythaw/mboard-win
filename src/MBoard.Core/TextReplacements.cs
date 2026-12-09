using System.Text;

namespace MBoard.Core;

/// <summary>
/// User text replacements (the Windows stand-in for macOS System Settings → Text Replacements),
/// loaded from %APPDATA%\MBoard\text-replacements.txt — one "shortcut&lt;TAB&gt;replacement" per line.
/// Matching follows mboard-mac TextReplacements: case-insensitive, whole token before the caret,
/// exact-case entries first, at most two choices.
/// </summary>
public sealed class TextReplacements
{
    public readonly record struct Entry(string Input, string Replacement);

    private readonly Dictionary<string, List<Entry>> _entries = new(StringComparer.Ordinal);
    private int[] _lengths = Array.Empty<int>();

    public int Count => _entries.Values.Sum(v => v.Count);

    public TextReplacements(IEnumerable<Entry>? supplied = null)
    {
        var sizes = new HashSet<int>();
        foreach (var entry in (supplied ?? Enumerable.Empty<Entry>()).Distinct())
        {
            if (entry.Input.Length == 0 || entry.Input.Length > 64 || entry.Input.Any(char.IsWhiteSpace)
                || entry.Replacement.Length == 0 || entry.Replacement.Length > 4096 || entry.Input == entry.Replacement)
                continue;
            var key = entry.Input.ToLowerInvariant();
            if (!_entries.TryGetValue(key, out var list)) _entries[key] = list = new List<Entry>();
            list.Add(entry);
            sizes.Add(entry.Input.Length);
        }
        _lengths = sizes.OrderByDescending(x => x).ToArray();
        foreach (var list in _entries.Values)
            list.Sort((a, b) => a.Input == b.Input
                ? string.CompareOrdinal(a.Replacement, b.Replacement)
                : string.CompareOrdinal(a.Input, b.Input));
    }

    private const string OpenBoundary = "([{“‘\"'";

    /// <param name="before">Text immediately before the caret.</param>
    public List<(string Input, string Replacement)> Matches(string before)
    {
        var result = new List<(string, string)>();
        if (string.IsNullOrEmpty(before)) return result;
        var window = before.Length > 65 ? before[^65..] : before;
        foreach (int length in _lengths)
        {
            if (window.Length < length) continue;
            var input = window[^length..];
            var prefix = window[..^length];
            if (prefix.Length > 0 && !char.IsWhiteSpace(prefix[^1]) && !OpenBoundary.Contains(prefix[^1])) continue;
            if (!_entries.TryGetValue(input.ToLowerInvariant(), out var options)) continue;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var e in options.OrderBy(e => e.Input == input ? 0 : 1))
            {
                if (e.Replacement == input || !seen.Add(e.Replacement)) continue;
                result.Add((input, e.Replacement));
                if (result.Count == 2) break;
            }
            return result;
        }
        return result;
    }

    public const string FileHeader =
        "# MBoard text replacements — one per line: shortcut<TAB>replacement\n" +
        "# Type the shortcut then Space to expand it (Backspace right after undoes it),\n" +
        "# or pick it from the suggestion popup with Tab. Lines starting with # are ignored.\n" +
        "omw\tOn my way!\n";

    public static TextReplacements Load(string path)
    {
        var entries = new List<Entry>();
        try
        {
            if (!File.Exists(path))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, FileHeader, new UTF8Encoding(false));
            }
            foreach (var raw in File.ReadAllLines(path, Encoding.UTF8))
            {
                if (raw.Length == 0 || raw.StartsWith('#')) continue;
                int tab = raw.IndexOf('\t');
                if (tab <= 0) continue;
                var input = raw[..tab].Trim();
                var replacement = raw[(tab + 1)..].Replace("\\n", "\n");
                if (input.Length > 0 && replacement.Length > 0) entries.Add(new Entry(input, replacement));
            }
        }
        catch { }
        return new TextReplacements(entries);
    }
}
