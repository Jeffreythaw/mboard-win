using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;

namespace MBoard.Core;

public sealed class AIConfig
{
    public const string DefaultGeminiModel = "gemini-3.5-flash-lite";

    public bool Enabled { get; set; }
    public string Provider { get; set; } = "gemini"; // "gemini" or "openai-compatible"
    public string Model { get; set; } = DefaultGeminiModel;
    public string ApiKey { get; set; } = "";
    public List<string>? ApiKeys { get; set; } = new() { "", "", "" };
    public string BaseURL { get; set; } = "https://api.openai.com/v1/chat/completions";

    public List<string> ResolveApiKeys() => AIKeyPool.ResolveKeys(ApiKey, ApiKeys);
    public bool HasApiKey => ResolveApiKeys().Count > 0;
}

public static class AIKeyPool
{
    public const string GeminiHeaderName = "x-goog-api-key";

    private static readonly HashSet<string> RetiredGeminiModels = new(StringComparer.OrdinalIgnoreCase)
    {
        "gemini-2.5-flash-lite",
        "gemini-2.0-flash-lite",
        "gemini-2.0-flash",
    };

    public static bool IsRetiredGeminiModel(string? model) =>
        !string.IsNullOrWhiteSpace(model) && RetiredGeminiModels.Contains(model.Trim());

    public static List<string> ResolveKeys(string? apiKey, IEnumerable<string>? apiKeys)
    {
        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        void AddIfValid(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return;
            var t = raw.Trim();
            if (seen.Add(t)) result.Add(t);
        }

        AddIfValid(apiKey);
        if (apiKeys != null)
        {
            foreach (var k in apiKeys) AddIfValid(k);
        }
        return result;
    }

    public static string BuildGeminiGenerateContentUrl(string? model)
    {
        var m = string.IsNullOrWhiteSpace(model) ? AIConfig.DefaultGeminiModel : model.Trim();
        return $"https://generativelanguage.googleapis.com/v1beta/models/{m}:generateContent";
    }

    public static bool ShouldRotateOnResponse(HttpStatusCode statusCode, string? responseBody)
    {
        int code = (int)statusCode;
        if (code == 429 || code == 401 || code == 403) return true;
        if (!string.IsNullOrWhiteSpace(responseBody))
        {
            var lower = responseBody.ToLowerInvariant();
            if (lower.Contains("resource_exhausted") || lower.Contains("quota") || lower.Contains("rate limit"))
                return true;
        }
        return false;
    }
}

public sealed class AIKeyRotator
{
    private readonly object _lock = new();
    private int _activeIndex;

    public int[] OrderedIndices(int count)
    {
        if (count <= 0) return Array.Empty<int>();
        lock (_lock)
        {
            int start = ((_activeIndex % count) + count) % count;
            var order = new int[count];
            for (int i = 0; i < count; i++) order[i] = (start + i) % count;
            return order;
        }
    }

    public void RecordSuccess(int index, int count)
    {
        if (count <= 0) return;
        lock (_lock) { _activeIndex = ((index % count) + count) % count; }
    }

    public void AdvanceAfterFailure(int index, int count)
    {
        if (count <= 0) return;
        lock (_lock) { _activeIndex = (index + 1) % count; }
    }
}

/// <summary>
/// Privacy-guarded AI completion helper for Windows (%APPDATA%\MBoard\ai-config.json).
/// Uses x-goog-api-key header auth and automatic multi-key quota rotation.
/// Never sends strings containing digits, emails, or URLs.
/// </summary>
public sealed class AISuggester
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(3) };
    private static readonly AIKeyRotator KeyRotator = new();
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
            bool dirty = false;
            if (!cfg.Enabled && cfg.HasApiKey)
            {
                cfg.Enabled = true;
                dirty = true;
            }
            if (cfg.Provider.Equals("gemini", StringComparison.OrdinalIgnoreCase) && AIKeyPool.IsRetiredGeminiModel(cfg.Model))
            {
                cfg.Model = AIConfig.DefaultGeminiModel;
                dirty = true;
            }
            if (dirty) SaveConfig(cfg);
            return cfg;
        }
        catch
        {
            return new AIConfig();
        }
    }

    private AIConfig? _cached;
    private DateTime _cachedStamp;

    /// <summary>Config re-read only when ai-config.json changes on disk (cheap enough to call per keystroke).</summary>
    public AIConfig CurrentConfig
    {
        get
        {
            try
            {
                var stamp = File.Exists(ConfigPath) ? File.GetLastWriteTimeUtc(ConfigPath) : DateTime.MinValue;
                if (_cached is null || stamp != _cachedStamp)
                {
                    _cached = LoadConfig();
                    _cachedStamp = File.Exists(ConfigPath) ? File.GetLastWriteTimeUtc(ConfigPath) : DateTime.MinValue;
                }
                return _cached;
            }
            catch
            {
                return _cached ?? new AIConfig();
            }
        }
    }

    public bool IsEnabled
    {
        get
        {
            var cfg = CurrentConfig;
            return cfg.Enabled && cfg.HasApiKey;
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
        var cfg = CurrentConfig;
        var keys = cfg.ResolveApiKeys();
        if (!cfg.Enabled || keys.Count == 0 || !IsSafePrefix(prefix))
            return new List<SuggestionItem>();

        var lang = isBurmese ? "Burmese (Myanmar Unicode)" : "English";
        var ctx = string.IsNullOrWhiteSpace(previousWord) ? "" : $"Preceding word: \"{previousWord}\". ";
        var prompt = $"{ctx}Suggest 3 natural everyday {lang} words or short 2-word phrases that start with the exact prefix \"{prefix}\". Output ONLY a JSON array of strings.";

        try
        {
            string? rawText = null;
            foreach (int idx in KeyRotator.OrderedIndices(keys.Count))
            {
                ct.ThrowIfCancellationRequested();
                string key = keys[idx];
                HttpResponseMessage resp;
                if (cfg.Provider.Equals("openai-compatible", StringComparison.OrdinalIgnoreCase))
                {
                    using var req = new HttpRequestMessage(HttpMethod.Post, cfg.BaseURL);
                    req.Headers.Add("Authorization", $"Bearer {key}");
                    var body = JsonSerializer.Serialize(new
                    {
                        model = cfg.Model,
                        messages = new[] { new { role = "user", content = prompt } },
                        temperature = 0.2,
                        max_tokens = 60
                    });
                    req.Content = new StringContent(body, Encoding.UTF8, "application/json");
                    resp = await Http.SendAsync(req, ct);
                }
                else
                {
                    var url = AIKeyPool.BuildGeminiGenerateContentUrl(cfg.Model);
                    using var req = new HttpRequestMessage(HttpMethod.Post, url);
                    req.Headers.Add(AIKeyPool.GeminiHeaderName, key);
                    var body = JsonSerializer.Serialize(new
                    {
                        contents = new[] { new { parts = new[] { new { text = prompt } } } },
                        generationConfig = new { temperature = 0.2, maxOutputTokens = 60, responseMimeType = "application/json" }
                    });
                    req.Content = new StringContent(body, Encoding.UTF8, "application/json");
                    resp = await Http.SendAsync(req, ct);
                }

                using (resp)
                {
                    var respBody = await resp.Content.ReadAsStringAsync(ct);
                    if (!resp.IsSuccessStatusCode)
                    {
                        if (AIKeyPool.ShouldRotateOnResponse(resp.StatusCode, respBody))
                        {
                            KeyRotator.AdvanceAfterFailure(idx, keys.Count);
                            continue;
                        }
                        return new List<SuggestionItem>();
                    }

                    KeyRotator.RecordSuccess(idx, keys.Count);
                    using var doc = JsonDocument.Parse(respBody);
                    rawText = cfg.Provider.Equals("openai-compatible", StringComparison.OrdinalIgnoreCase)
                        ? doc.RootElement.GetProperty("choices")[0].GetProperty("message").GetProperty("content").GetString()
                        : doc.RootElement.GetProperty("candidates")[0].GetProperty("content").GetProperty("parts")[0].GetProperty("text").GetString();
                    break;
                }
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
