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
/// API keys live in Windows Credential Manager (or a private fallback store); the JSON file
/// keeps only non-secret provider settings. Uses x-goog-api-key header auth and multi-key rotation.
/// Never sends strings containing digits, emails, or URLs.
/// </summary>
public sealed class AISuggester
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(3) };
    private static readonly AIKeyRotator KeyRotator = new();
    public string ConfigPath { get; }
    public IApiKeyStore KeyStore { get; }
    public string DataDirectory { get; }

    public AISuggester(string? dataDirectory = null, IApiKeyStore? keyStore = null)
    {
        DataDirectory = dataDirectory ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "MBoard");
        Directory.CreateDirectory(DataDirectory);
        PrivateFiles.RestrictPath(DataDirectory, isDirectory: true);
        ConfigPath = Path.Combine(DataDirectory, "ai-config.json");
        KeyStore = keyStore ?? ApiKeyStore.CreateDefault(DataDirectory);
        EnsureDefaultConfig();
        // Migrate any leftover plaintext keys on first construct.
        _ = LoadConfig();
    }

    private void EnsureDefaultConfig()
    {
        if (File.Exists(ConfigPath)) return;
        WriteConfigFile(StripKeys(new AIConfig()));
    }

    public AIConfig LoadConfig()
    {
        EnsureDefaultConfig();
        try
        {
            var json = File.ReadAllText(ConfigPath, Encoding.UTF8);
            var cfg = JsonSerializer.Deserialize<AIConfig>(json, new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? new AIConfig();
            bool dirty = MigratePlaintextKeys(cfg);
            if (cfg.Provider.Equals("gemini", StringComparison.OrdinalIgnoreCase) && AIKeyPool.IsRetiredGeminiModel(cfg.Model))
            {
                cfg.Model = AIConfig.DefaultGeminiModel;
                dirty = true;
            }
            ApplyStoreKeys(cfg);
            if (!cfg.Enabled && cfg.HasApiKey)
            {
                cfg.Enabled = true;
                dirty = true;
            }
            if (dirty) WriteConfigFile(StripKeys(cfg));
            return cfg;
        }
        catch
        {
            var empty = new AIConfig();
            ApplyStoreKeys(empty);
            return empty;
        }
    }

    /// <summary>Move keys from ai-config.json into <see cref="KeyStore"/> and clear them from the file model.</summary>
    private bool MigratePlaintextKeys(AIConfig cfg)
    {
        var fileKeys = AIKeyPool.ResolveKeys(cfg.ApiKey, cfg.ApiKeys);
        if (fileKeys.Count == 0) return false;
        var merged = new List<string>(KeyStore.ReadKeys());
        foreach (var k in fileKeys)
            if (!merged.Contains(k, StringComparer.Ordinal)) merged.Add(k);
        KeyStore.WriteKeys(merged);
        cfg.ApiKey = "";
        cfg.ApiKeys = new() { "", "", "" };
        return true;
    }

    private void ApplyStoreKeys(AIConfig cfg)
    {
        var keys = KeyStore.ReadKeys();
        cfg.ApiKey = keys.Count > 0 ? keys[0] : "";
        cfg.ApiKeys = keys.Count > 0 ? keys.ToList() : new() { "", "", "" };
    }

    private static AIConfig StripKeys(AIConfig cfg) => new()
    {
        Enabled = cfg.Enabled,
        Provider = cfg.Provider,
        Model = cfg.Model,
        BaseURL = cfg.BaseURL,
        ApiKey = "",
        ApiKeys = new() { "", "", "" },
    };

    private void WriteConfigFile(AIConfig cfgWithoutKeys)
    {
        var json = JsonSerializer.Serialize(cfgWithoutKeys, new JsonSerializerOptions { WriteIndented = true });
        PrivateFiles.Write(ConfigPath, json);
        _cached = null;
    }

    private AIConfig? _cached;
    private DateTime _cachedStamp;
    private string _cachedKeyFingerprint = "";

    /// <summary>Config re-read when ai-config.json or the key store changes.</summary>
    public AIConfig CurrentConfig
    {
        get
        {
            try
            {
                var stamp = File.Exists(ConfigPath) ? File.GetLastWriteTimeUtc(ConfigPath) : DateTime.MinValue;
                var fp = KeyFingerprint(KeyStore.ReadKeys());
                if (_cached is null || stamp != _cachedStamp || fp != _cachedKeyFingerprint)
                {
                    _cached = LoadConfig();
                    _cachedStamp = File.Exists(ConfigPath) ? File.GetLastWriteTimeUtc(ConfigPath) : DateTime.MinValue;
                    _cachedKeyFingerprint = KeyFingerprint(_cached.ResolveApiKeys());
                }
                return _cached;
            }
            catch
            {
                return _cached ?? new AIConfig();
            }
        }
    }

    private static string KeyFingerprint(IReadOnlyList<string> keys) =>
        string.Join('\u001f', keys);

    public bool IsEnabled
    {
        get
        {
            var cfg = CurrentConfig;
            return cfg.Enabled && cfg.HasApiKey;
        }
    }

    /// <summary>Persists non-secret settings to ai-config.json and API keys to <see cref="KeyStore"/>.</summary>
    public void SaveConfig(AIConfig cfg)
    {
        var keys = cfg.ResolveApiKeys();
        if (keys.Count == 0) KeyStore.Clear();
        else KeyStore.WriteKeys(keys);
        WriteConfigFile(StripKeys(cfg));
    }

    /// <summary>True when <see cref="ConfigPath"/> still contains a non-empty apiKey / apiKeys entry (pre-migration).</summary>
    public bool ConfigFileContainsPlaintextKeys()
    {
        try
        {
            if (!File.Exists(ConfigPath)) return false;
            var json = File.ReadAllText(ConfigPath, Encoding.UTF8);
            var cfg = JsonSerializer.Deserialize<AIConfig>(json, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
            return cfg is not null && AIKeyPool.ResolveKeys(cfg.ApiKey, cfg.ApiKeys).Count > 0;
        }
        catch { return false; }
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

    public enum AIFailure { None, MissingKey, KeyRejected, Quota, Network, BadResponse, Cancelled }

    public static string FailureMessage(AIFailure f) => f switch
    {
        AIFailure.MissingKey => "AI key missing — tray menu → Configure AI Key…",
        AIFailure.KeyRejected => "AI key rejected — tray menu → Configure AI Key…",
        AIFailure.Quota => "AI quota reached — try again later",
        AIFailure.Network => "AI unreachable — check the network",
        AIFailure.BadResponse => "AI reply unusable — try again",
        _ => "AI request failed",
    };

    /// <summary>One request with multi-key rotation. Returns the model's raw text (JSON mode).</summary>
    public async Task<(string? Text, AIFailure Failure)> GenerateAsync(string prompt, int maxTokens, double timeoutSeconds,
                                                                       double temperature, CancellationToken ct)
    {
        var cfg = CurrentConfig;
        var keys = cfg.ResolveApiKeys();
        if (!cfg.Enabled || keys.Count == 0) return (null, AIFailure.MissingKey);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(timeoutSeconds, 1, 60)));
        var last = AIFailure.Network;
        try
        {
            foreach (int idx in KeyRotator.OrderedIndices(keys.Count))
            {
                timeout.Token.ThrowIfCancellationRequested();
                using var req = BuildRequest(cfg, keys[idx], prompt, maxTokens, temperature);
                using var resp = await LongHttp.SendAsync(req, timeout.Token);
                var body = await resp.Content.ReadAsStringAsync(timeout.Token);
                if (!resp.IsSuccessStatusCode)
                {
                    int code = (int)resp.StatusCode;
                    last = code is 401 or 403 ? AIFailure.KeyRejected : code == 429 ? AIFailure.Quota : AIFailure.Network;
                    if (AIKeyPool.ShouldRotateOnResponse(resp.StatusCode, body))
                    {
                        KeyRotator.AdvanceAfterFailure(idx, keys.Count);
                        continue;
                    }
                    return (null, last);
                }
                KeyRotator.RecordSuccess(idx, keys.Count);
                var text = ExtractText(cfg, body);
                return string.IsNullOrWhiteSpace(text) ? (null, AIFailure.BadResponse) : (text, AIFailure.None);
            }
            return (null, last);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { return (null, AIFailure.Cancelled); }
        catch (OperationCanceledException) { return (null, AIFailure.Network); }
        catch (HttpRequestException) { return (null, AIFailure.Network); }
        catch (Exception) { return (null, AIFailure.BadResponse); }
    }

    private static readonly HttpClient LongHttp = new() { Timeout = TimeSpan.FromSeconds(60) };

    private static bool IsOpenAI(AIConfig cfg) => cfg.Provider.Equals("openai-compatible", StringComparison.OrdinalIgnoreCase);

    private static HttpRequestMessage BuildRequest(AIConfig cfg, string key, string prompt, int maxTokens, double temperature)
    {
        if (IsOpenAI(cfg))
        {
            var req = new HttpRequestMessage(HttpMethod.Post, cfg.BaseURL);
            req.Headers.Add("Authorization", $"Bearer {key}");
            var body = JsonSerializer.Serialize(new
            {
                model = cfg.Model,
                messages = new[] { new { role = "user", content = prompt } },
                temperature,
                max_tokens = maxTokens,
            });
            req.Content = new StringContent(body, Encoding.UTF8, "application/json");
            return req;
        }
        var gemini = new HttpRequestMessage(HttpMethod.Post, AIKeyPool.BuildGeminiGenerateContentUrl(cfg.Model));
        gemini.Headers.Add(AIKeyPool.GeminiHeaderName, key);
        var gbody = JsonSerializer.Serialize(new
        {
            contents = new[] { new { parts = new[] { new { text = prompt } } } },
            generationConfig = new { temperature, maxOutputTokens = maxTokens, responseMimeType = "application/json" }
        });
        gemini.Content = new StringContent(gbody, Encoding.UTF8, "application/json");
        return gemini;
    }

    private static string? ExtractText(AIConfig cfg, string body)
    {
        using var doc = JsonDocument.Parse(body);
        if (IsOpenAI(cfg))
            return doc.RootElement.GetProperty("choices")[0].GetProperty("message").GetProperty("content").GetString();
        var parts = doc.RootElement.GetProperty("candidates")[0].GetProperty("content").GetProperty("parts");
        var sb = new StringBuilder();
        foreach (var part in parts.EnumerateArray())
            if (part.TryGetProperty("text", out var t)) sb.Append(t.GetString());
        return sb.ToString();
    }

    public async Task<List<SuggestionItem>> FetchCompletionsAsync(string prefix, string? previousWord, bool isBurmese, CancellationToken ct,
                                                                   string? styleContext = null)
    {
        var cfg = CurrentConfig;
        var keys = cfg.ResolveApiKeys();
        if (!cfg.Enabled || keys.Count == 0 || !IsSafePrefix(prefix))
            return new List<SuggestionItem>();

        var lang = isBurmese ? "Burmese (Myanmar Unicode)" : "English";
        var ctx = string.IsNullOrWhiteSpace(previousWord) ? "" : $"Preceding word: \"{previousWord}\". ";
        // AI Personal Learning: privacy-filtered style hint + frequent words (Mac userStyleContext).
        if (!string.IsNullOrWhiteSpace(styleContext)) ctx = styleContext.Trim() + " " + ctx;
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
