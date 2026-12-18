using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace MBoard.Core;

/// <summary>User toggles from the tray menu (%APPDATA%\MBoard\settings.json).</summary>
public sealed class MBoardSettings
{
    [JsonPropertyName("suggestionsEnabled")] public bool SuggestionsEnabled { get; set; } = true;
    [JsonPropertyName("autoTextReplacement")] public bool AutoTextReplacement { get; set; } = true;
    /// <summary>Fix English spelling when a word is finished (Mac <c>englishAutocorrectEnabled</c>, default on).
    /// Backspace right after restores the typed word.</summary>
    [JsonPropertyName("englishAutocorrect")] public bool EnglishAutocorrect { get; set; } = true;
    /// <summary>AI Personal Learning (Mac <c>aiPersonalLearningEnabled</c>): opt-in, off by default.</summary>
    [JsonPropertyName("aiPersonalLearning")] public bool AIPersonalLearning { get; set; }
    /// <summary>Myanmar spelling correction row (Mac <c>myCorrections</c>, default off).</summary>
    [JsonPropertyName("myanmarCorrections")] public bool MyanmarCorrections { get; set; }
    [JsonPropertyName("learningEnabled")] public bool LearningEnabled { get; set; } = true;
    /// <summary>Engineering / personal dictionary suggestions (Mac <c>engineeringDictionary</c>, default on).</summary>
    [JsonPropertyName("engineeringDictionary")] public bool EngineeringDictionary { get; set; } = true;
    /// <summary>Temporary English word while in Myanmar mode via Alt+Shift+Space (Mac <c>mixedTyping</c>, default on).</summary>
    [JsonPropertyName("mixedTyping")] public bool MixedTyping { get; set; } = true;
    /// <summary>
    /// Suggestion bar layout: <c>Horizontal</c> (default, Mac compact bar) or <c>Vertical</c>.
    /// Multi-line rewrite / grammar / action rows always use vertical regardless of this setting.
    /// </summary>
    [JsonPropertyName("popupLayout")] public string PopupLayout { get; set; } = "Horizontal";
    /// <summary>Stable X + flip-above hysteresis near the caret (Mac <c>popupSmart</c>, default on).</summary>
    [JsonPropertyName("popupSmart")] public bool PopupSmart { get; set; } = true;
    [JsonPropertyName("checkForUpdates")] public bool CheckForUpdates { get; set; } = true;
    /// <summary>
    /// Local Translate target: <c>auto</c> (default), <c>en</c>, or <c>my</c>
    /// (Mac <c>localTranslationTarget</c>).
    /// </summary>
    [JsonPropertyName("localTranslationTarget")] public string LocalTranslationTarget { get; set; } = "auto";
    /// <summary>Non-browser apps the user allowed for AI Rewrite (browsers are asked once per session).</summary>
    [JsonPropertyName("rewriteConfirmedApps")] public List<string> RewriteConfirmedApps { get; set; } = new();
    [JsonPropertyName("skippedUpdateVersion")] public string? SkippedUpdateVersion { get; set; }

    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    public static MBoardSettings Load(string path)
    {
        try
        {
            if (File.Exists(path))
                return JsonSerializer.Deserialize<MBoardSettings>(File.ReadAllText(path), Options) ?? new MBoardSettings();
        }
        catch { }
        return new MBoardSettings();
    }

    public void Save(string path)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            PrivateFiles.Write(path, JsonSerializer.Serialize(this, Options), new UTF8Encoding(false));
        }
        catch { }
    }
}
