using System.Text;

namespace MBoard.Core;

/// <summary>
/// User text shortcuts + engineering glossary (port of mboard-mac <c>TypingOptions</c>).
/// Shortcuts are exact-trigger suggestion rows (never auto-expanded). Glossary terms match
/// by exact trigger or by expansion prefix. Files live under %APPDATA%\MBoard\.
/// </summary>
public static class TypingOptions
{
    /// <summary>Default engineering glossary (Mac <c>TypingOptions.engineering</c>).</summary>
    public const string DefaultEngineering =
        """
        acm=ACMV
        chw=CHWP
        chw=CHWS
        chw=CHWR
        ah=AHU
        ah=AHU Schedule
        fc=FCU
        vr=VRF
        vr=VRV
        bm=BMS
        hv=HVAC
        quo=Quotation
        quo=Quotation Reference
        tes=Testing & Commissioning
        met=Method Statement
        chi=Chiller Plant
        ser=Service Report
        """;

    public const string DictionaryFileHeader =
        "# MBoard engineering / personal dictionary — one per line: trigger=expansion\n" +
        "# Shown as suggestions (prefix match on trigger or expansion). Lines starting with # are ignored.\n";

    public const string ShortcutsFileHeader =
        "# MBoard text shortcuts — one per line: trigger=expansion\n" +
        "# Shown as a suggestion after two letters when the trigger matches exactly; never auto-expanded.\n" +
        "# (Auto Space expansion uses text-replacements.txt instead.) Lines starting with # are ignored.\n";

    public static List<(string Trigger, string Value)> Entries(string raw)
    {
        var result = new List<(string, string)>();
        foreach (var line in raw.Split('\n'))
        {
            var trimmed = line.Trim();
            if (trimmed.Length == 0 || trimmed.StartsWith('#')) continue;
            int eq = trimmed.IndexOf('=');
            if (eq <= 0 || eq >= trimmed.Length - 1) continue;
            var trigger = trimmed[..eq].Trim().ToLowerInvariant();
            var value = trimmed[(eq + 1)..].Trim();
            if (trigger.Length == 0 || value.Length == 0) continue;
            // Mac: "x=a=b" keeps value "a=b" via maxSplits: 1.
            result.Add((trigger, value));
        }
        return result;
    }

    /// <summary>
    /// Mac <c>TypingOptions.lookup</c>: exact trigger match, or (when <paramref name="exact"/> is false)
    /// expansion prefix match. Skips when the typed string equals the expansion.
    /// </summary>
    public static List<string> Lookup(string typed, IEnumerable<(string Trigger, string Value)> entries, bool exact)
    {
        var key = typed.ToLowerInvariant();
        if (key.Length == 0) return new List<string>();
        var result = new List<string>();
        foreach (var (trigger, value) in entries)
        {
            if (typed == value) continue;
            if (trigger == key || (!exact && value.StartsWith(key, StringComparison.OrdinalIgnoreCase)))
                result.Add(value);
        }
        return result;
    }

    public static List<(string Trigger, string Value)> LoadEntries(string path, string? seedBody = null, string? header = null)
    {
        try
        {
            if (!File.Exists(path))
            {
                var dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                var body = (header ?? "") + (seedBody ?? "");
                File.WriteAllText(path, body.Replace("\r\n", "\n"), new UTF8Encoding(false));
            }
            return Entries(File.ReadAllText(path, Encoding.UTF8));
        }
        catch
        {
            return seedBody is null ? new List<(string, string)>() : Entries(seedBody);
        }
    }

    /// <summary>
    /// Build a candidate row for a shortcut/glossary expansion (Mac empty-suffix Completions).
    /// Append when the expansion continues the typed prefix; otherwise replace the typed token.
    /// </summary>
    public static SuggestionItem ExpansionItem(string typed, string value, bool isShortcut)
    {
        if (value.StartsWith(typed, StringComparison.Ordinal) && value.Length > typed.Length)
        {
            return new SuggestionItem(value, value[typed.Length..]) { IsShortcut = isShortcut };
        }
        return SuggestionItem.ReplaceWith(value, typed) with { IsShortcut = isShortcut };
    }
}
