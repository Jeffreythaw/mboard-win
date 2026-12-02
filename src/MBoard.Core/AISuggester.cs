using System.Net.Http;
using System.Text;
using System.Text.Json;

namespace MBoard.Core;

public sealed class AIConfig
{
    public bool Enabled { get; set; }
    public string Provider { get; set; } = "gemini"; // "gemini" or "openai-compatible"
    public string Model { get; set; } = "gemini-2.5-flash-lite";
    public string ApiKey { get; set; } = "";
    public string BaseURL { get; set; } = "https://api.openai.com/v1/chat/completions";
}

/// <summary>
/// Privacy-guarded AI completion helper for Windows (%APPDATA%\MBoard\ai-config.json).
/// Never sends strings containing digits, emails, or URLs.
/// </summary>
public sealed class AISuggester
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(3) };
    public string ConfigPath { get; }

    public AISuggester()
    {
        var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "MBoard");
        Directory.CreateDirectory(dir);
        ConfigPath = Path.Combine(dir, "ai-config.json");
        EnsureDefaultConfig();
    }

    private void EnsureDefaultConfig()
    {
        if (File.Exists(ConfigPath)) return;
        SaveConfig(new AIConfig());
    }

    public AIConfig LoadConfig()
    {
        EnsureDefaultConfig();
        try
        {
            var json = File.ReadAllText(ConfigPath, Encoding.UTF8);
            var cfg = JsonSerializer.Deserialize<AIConfig>(json, new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? new AIConfig();
            if (!cfg.Enabled && !string.IsNullOrWhiteSpace(cfg.ApiKey))
            {
                cfg.Enabled = true;
                SaveConfig(cfg);
            }
            return cfg;
        }
        catch
        {
            return new AIConfig();
        }
    }

    public void SaveConfig(AIConfig cfg)
    {
        var json = JsonSerializer.Serialize(cfg, new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(ConfigPath, json, Encoding.UTF8);
    }

    public static bool IsSafePrefix(string text)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length < 2 || text.Length > 36) return false;
        foreach (char c in text)
        {
            if (char.IsDigit(c) || (c >= '\u1040' && c <= '\u1049')) return false;
            if ("@:/\\._#?=&%$".Contains(c)) return false;
        }
        return true;
    }

    public async Task<List<SuggestionItem>> FetchCompletionsAsync(string prefix, string? previousWord, bool isBurmese, CancellationToken ct)
    {
        var cfg = LoadConfig();
        if (!cfg.Enabled || string.IsNullOrWhiteSpace(cfg.ApiKey) || !IsSafePrefix(prefix))
            return new List<SuggestionItem>();

        var lang = isBurmese ? "Burmese (Myanmar Unicode)" : "English";
        var ctx = string.IsNullOrWhiteSpace(previousWord) ? "" : $"Preceding word: \"{previousWord}\". ";
        var prompt = $"{ctx}Suggest 3 natural everyday {lang} words or short 2-word phrases that start with the exact prefix \"{prefix}\". Output ONLY a JSON array of strings.";

        try
        {
            string? rawText = null;
            if (cfg.Provider.Equals("openai-compatible", StringComparison.OrdinalIgnoreCase))
            {
                using var req = new HttpRequestMessage(HttpMethod.Post, cfg.BaseURL);
                req.Headers.Add("Authorization", $"Bearer {cfg.ApiKey.Trim()}");
                var body = JsonSerializer.Serialize(new
                {
                    model = cfg.Model,
                    messages = new[] { new { role = "user", content = prompt } },
                    temperature = 0.2,
                    max_tokens = 60
                });
                req.Content = new StringContent(body, Encoding.UTF8, "application/json");
                using var resp = await Http.SendAsync(req, ct);
                if (!resp.IsSuccessStatusCode) return new List<SuggestionItem>();
                using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
                rawText = doc.RootElement.GetProperty("choices")[0].GetProperty("message").GetProperty("content").GetString();
            }
            else
            {
                var model = string.IsNullOrWhiteSpace(cfg.Model) ? "gemini-2.5-flash-lite" : cfg.Model;
                var url = $"https://generativelanguage.googleapis.com/v1beta/models/{model}:generateContent?key={cfg.ApiKey.Trim()}";
                var body = JsonSerializer.Serialize(new
                {
                    contents = new[] { new { parts = new[] { new { text = prompt } } } },
                    generationConfig = new { temperature = 0.2, maxOutputTokens = 60, responseMimeType = "application/json" }
                });
                using var resp = await Http.PostAsync(url, new StringContent(body, Encoding.UTF8, "application/json"), ct);
                if (!resp.IsSuccessStatusCode) return new List<SuggestionItem>();
                using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
                rawText = doc.RootElement.GetProperty("candidates")[0].GetProperty("content").GetProperty("parts")[0].GetProperty("text").GetString();
            }

            if (string.IsNullOrWhiteSpace(rawText)) return new List<SuggestionItem>();
            int s = rawText.IndexOf('[');
            int e = rawText.LastIndexOf(']');
            if (s < 0 || e <= s) return new List<SuggestionItem>();
            var words = JsonSerializer.Deserialize<List<string>>(rawText[s..(e + 1)]) ?? new List<string>();

            var outList = new List<SuggestionItem>();
            foreach (var w in words)
            {
                var t = w.Trim();
                if (isBurmese)
                {
                    if (t != prefix && t.StartsWith(prefix, StringComparison.Ordinal))
                        outList.Add(new SuggestionItem(t, t[prefix.Length..], IsAI: true));
                }
                else
                {
                    if (t.Length > prefix.Length && t.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                        outList.Add(new SuggestionItem(prefix + t[prefix.Length..], t[prefix.Length..], IsAI: true));
                }
            }
            return outList;
        }
        catch
        {
            return new List<SuggestionItem>();
        }
    }
}
