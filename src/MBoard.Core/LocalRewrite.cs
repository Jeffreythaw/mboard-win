using System.Net.Http;
using System.Text;
using System.Text.Json;

namespace MBoard.Core;

public enum LocalRewriteEngine
{
    Qwen,
    Ollama,
}

public static class LocalRewriteEngines
{
    public static string Label(this LocalRewriteEngine engine) => engine switch
    {
        LocalRewriteEngine.Qwen => "Qwen 4B",
        LocalRewriteEngine.Ollama => "Ollama",
        _ => throw new ArgumentOutOfRangeException(nameof(engine), engine, null),
    };

    public static string ShortLabel(this LocalRewriteEngine engine) => engine switch
    {
        LocalRewriteEngine.Qwen => "Qwen",
        LocalRewriteEngine.Ollama => "Ollama",
        _ => throw new ArgumentOutOfRangeException(nameof(engine), engine, null),
    };
}

/// <summary>
/// Offline engines for AI Writing (Mac <c>LocalRewrite</c>): bundled llama.cpp helper +
/// downloaded Qwen 4B GGUF (~2.5 GB, SHA-checked) → Ollama on 127.0.0.1 → setup UI.
/// Never uses cloud AI.
/// </summary>
public static class LocalRewrite
{
    public const string ModelName = "Qwen3-4B-Instruct-2507-Q4_K_M.gguf";
    public const string ForcedEngineKey = "localRewriteEngine";
    public const string HelperNameWin = "mboard-local-rewriter.exe";
    public const string HelperNameUnix = "mboard-local-rewriter";
    public const long ModelSize = 2_497_281_120L;
    public const string ModelSha256 = "3605803b982cb64aead44f6c1b2ae36e3acdb41d8e46c8a94c6533bc4c67e597";
    public const string ModelRevision = "a06e946bb6b655725eafa393f4a9745d460374c9";
    public const string SetupMessage = "Set up AI Writing in MBoard → Local Models. No cloud request was made.";
    public const string VerifyFailedMessage = "Model file verification failed";
    public const string HelperMissingMessage = "The offline rewrite engine isn’t included in this MBoard build.";
    public const string DiskSpaceMessage = "Free at least 3.5 GB of disk space, then try again.";
    public const string TimeoutMessage = "Local rewrite took too long. Try a shorter selection.";
    public const string EngineFailedMessage = "The offline rewrite engine stopped unexpectedly. No cloud request was made.";
    public const string IncompleteMessage = "The local model returned an incomplete draft. Try a shorter selection.";
    public const string ControlTextMessage = "The selection contains model control text. Nothing was replaced.";
    public const string OllamaModel = "qwen3:4b-instruct-2507-q4_K_M";

    private const string ModelBaseUrl =
        "https://huggingface.co/unsloth/Qwen3-4B-Instruct-2507-GGUF/resolve/" + ModelRevision + "/";

    /// <summary>Last result of a background Ollama probe (menu / panel label).</summary>
    public static bool OllamaSeen { get; set; }

    /// <summary>Fraction 0…1 while a download is running.</summary>
    public static double? DownloadProgress { get; set; }

    public static Func<string>? RootOverride { get; set; }
    public static Func<string>? HelperPathOverride { get; set; }
    public static Func<bool>? ModelReadyOverride { get; set; }
    public static Func<bool>? QwenReadyOverride { get; set; }
    /// <summary>Test seam: (system, user, key, temperature, ct) → JSON field value.</summary>
    public static Func<string, string, string, double, CancellationToken, Task<string>>? RunQwenOverride { get; set; }
    /// <summary>Test seam: replace Ollama HTTP (null = not reachable).</summary>
    public static Func<string, string, string, double, CancellationToken, Task<string?>>? RunOllamaOverride { get; set; }
    public static Func<CancellationToken, Task<bool>>? OllamaReachableOverride { get; set; }
    public static Func<HttpMessageHandler>? HttpHandlerFactory { get; set; }
    /// <summary>Forced engine for tests / settings: "qwen" or "ollama".</summary>
    public static Func<string?>? ForcedEngineOverride { get; set; }

    public static string Root =>
        RootOverride?.Invoke()
        ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MBoard", "LocalModels");

    public static string ModelDir => Path.Combine(Root, "qwen3-4b-instruct-2507-q4km");
    public static string ModelFile => Path.Combine(ModelDir, ModelName);

    public static string HelperPath
    {
        get
        {
            if (HelperPathOverride is not null) return HelperPathOverride();
            var name = OperatingSystem.IsWindows() ? HelperNameWin : HelperNameUnix;
            var bundled = Path.Combine(AppContext.BaseDirectory, "Helpers", name);
            if (File.Exists(bundled)) return bundled;
            return Path.Combine(Root, name);
        }
    }

    public static bool HelperExists => File.Exists(HelperPath);

    /// <summary>Windows x64/ARM64 can run the CPU llama.cpp helper; same as Mac Apple silicon intent.</summary>
    public static bool QwenSupported => true;

    public static bool ModelReady
    {
        get
        {
            if (ModelReadyOverride is not null) return ModelReadyOverride();
            try
            {
                if (!File.Exists(Path.Combine(ModelDir, ".verified-v1"))) return false;
                var info = new FileInfo(ModelFile);
                return info.Exists && info.Length == ModelSize;
            }
            catch { return false; }
        }
    }

    public static bool QwenReady
    {
        get
        {
            if (QwenReadyOverride is not null) return QwenReadyOverride();
            return QwenSupported && HelperExists && ModelReady;
        }
    }

    public static LocalRewriteEngine? ActiveEngine
    {
        get
        {
            var forced = ParseForced(ForcedEngineOverride?.Invoke());
            if (forced is not null) return forced;
            if (QwenReady) return LocalRewriteEngine.Qwen;
            return OllamaSeen ? LocalRewriteEngine.Ollama : null;
        }
    }

    public static LocalRewriteEngine? ParseForced(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        "qwen" => LocalRewriteEngine.Qwen,
        "ollama" => LocalRewriteEngine.Ollama,
        _ => null,
    };

    public static bool IsAllowedModelUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return false;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return false;
        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)) return false;
        if (!string.Equals(uri.Host, "huggingface.co", StringComparison.OrdinalIgnoreCase)) return false;
        return uri.AbsolutePath.StartsWith(
            "/unsloth/Qwen3-4B-Instruct-2507-GGUF/resolve/" + ModelRevision + "/",
            StringComparison.Ordinal);
    }

    public static async Task<bool> OllamaReachableAsync(CancellationToken ct = default)
    {
        if (OllamaReachableOverride is not null) return await OllamaReachableOverride(ct).ConfigureAwait(false);
        try
        {
            using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(2) };
            using var resp = await client.GetAsync("http://127.0.0.1:11434/api/tags", ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return false;
            var body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            return body.Contains(OllamaModel, StringComparison.Ordinal);
        }
        catch { return false; }
    }

    public static async Task<string> QwenAsync(
        string system, string user, string key, double temperature, CancellationToken ct = default)
    {
        if (RunQwenOverride is not null)
            return await RunQwenOverride(system, user, key, temperature, ct).ConfigureAwait(false);

        if (!QwenReady) throw new LocalRewriteException(SetupMessage);
        if (user.Contains("<|im_start|>", StringComparison.Ordinal)
            || user.Contains("<|im_end|>", StringComparison.Ordinal)
            || user.Contains("<|endoftext|>", StringComparison.Ordinal))
            throw new LocalRewriteException(ControlTextMessage);

        var prompt = "<|im_start|>system\n" + system + "<|im_end|>\n<|im_start|>user\n" + user
            + "<|im_end|>\n<|im_start|>assistant\n";
        var schema = "{\"type\":\"object\",\"properties\":{\"" + key
            + "\":{\"type\":\"string\"}},\"required\":[\"" + key + "\"],\"additionalProperties\":false}";

        var psi = new System.Diagnostics.ProcessStartInfo
        {
            FileName = HelperPath,
            ArgumentList =
            {
                "-m", ModelFile,
                "-f", "-",
                "-no-cnv",
                "--no-display-prompt",
                "--simple-io",
                "--no-warmup",
                "--offline",
                "-ngl", "0",
                "-c", "4096",
                "-n", "700",
                "--temp", temperature.ToString(System.Globalization.CultureInfo.InvariantCulture),
                "--seed", "7",
                "--json-schema", schema,
            },
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = new UTF8Encoding(false),
        };
        // No inherited LLAMA_ARG_* / proxy variables.
        psi.Environment.Clear();
        psi.Environment["TMP"] = Path.GetTempPath();
        psi.Environment["TEMP"] = Path.GetTempPath();
        psi.Environment["SystemRoot"] = Environment.GetFolderPath(Environment.SpecialFolder.Windows);

        using var p = System.Diagnostics.Process.Start(psi)
            ?? throw new LocalRewriteException(EngineFailedMessage);
        await using (var stdin = p.StandardInput)
        {
            await stdin.WriteAsync(prompt.AsMemory(), ct).ConfigureAwait(false);
            await stdin.FlushAsync(ct).ConfigureAwait(false);
        }

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(120));
        string stdout;
        try
        {
            var stdoutTask = p.StandardOutput.ReadToEndAsync(timeoutCts.Token);
            _ = p.StandardError.ReadToEndAsync(timeoutCts.Token);
            await p.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
            stdout = await stdoutTask.ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            try { p.Kill(entireProcessTree: true); } catch { }
            throw new LocalRewriteException(TimeoutMessage);
        }

        if (p.ExitCode != 0) throw new LocalRewriteException(EngineFailedMessage);
        return ExtractJsonField(stdout, key);
    }

    public static async Task<string?> OllamaAsync(
        string system, string user, string key, double temperature, CancellationToken ct = default)
    {
        if (RunOllamaOverride is not null)
            return await RunOllamaOverride(system, user, key, temperature, ct).ConfigureAwait(false);

        var payload = new Dictionary<string, object?>
        {
            ["model"] = OllamaModel,
            ["stream"] = false,
            ["keep_alive"] = "2m",
            ["options"] = new Dictionary<string, object?>
            {
                ["temperature"] = temperature,
                ["num_ctx"] = 4096,
                ["num_predict"] = 700,
            },
            ["format"] = new Dictionary<string, object?>
            {
                ["type"] = "object",
                ["required"] = new[] { key },
                ["properties"] = new Dictionary<string, object?>
                {
                    [key] = new Dictionary<string, object?> { ["type"] = "string" },
                },
            },
            ["messages"] = new object[]
            {
                new Dictionary<string, string> { ["role"] = "system", ["content"] = system },
                new Dictionary<string, string> { ["role"] = "user", ["content"] = user },
            },
        };

        try
        {
            using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
            using var content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");
            using var resp = await client.PostAsync("http://127.0.0.1:11434/api/chat", content, ct)
                .ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return null;
            var body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("done_reason", out var done)
                && done.GetString() == "length")
                throw new LocalRewriteException(IncompleteMessage);
            if (!doc.RootElement.TryGetProperty("message", out var msg)
                || !msg.TryGetProperty("content", out var contentEl))
                throw new LocalRewriteException(IncompleteMessage);
            return ExtractJsonField(contentEl.GetString() ?? "", key);
        }
        catch (HttpRequestException) { return null; }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new LocalRewriteException("Ollama didn’t answer in time. Try a shorter selection. No cloud request was made.");
        }
    }

    public static async Task DownloadAsync(CancellationToken ct = default, IProgress<string>? progress = null)
    {
        if (!HelperExists) throw new LocalRewriteException(HelperMissingMessage);

        Directory.CreateDirectory(Root);
        try { PrivateFiles.RestrictPath(Root, isDirectory: true); } catch { }

        try
        {
            var drive = new DriveInfo(Path.GetPathRoot(Root) ?? Root);
            if (drive.IsReady && drive.AvailableFreeSpace < ModelSize + 1_000_000_000L)
                throw new LocalRewriteException(DiskSpaceMessage);
        }
        catch (LocalRewriteException) { throw; }
        catch { /* capacity probe best-effort */ }

        DownloadProgress = 0;
        var stage = Path.Combine(Root, ".download-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stage);
        try
        {
            using var handler = HttpHandlerFactory?.Invoke() ?? new HttpClientHandler();
            using var client = new HttpClient(handler, disposeHandler: HttpHandlerFactory is null)
            {
                Timeout = TimeSpan.FromHours(4),
            };
            client.DefaultRequestHeaders.UserAgent.ParseAdd("MBoard-Windows-LocalRewrite/0.6");

            var url = ModelBaseUrl + ModelName;
            if (!IsAllowedModelUrl(url)) throw new LocalRewriteException("Invalid model URL");

            progress?.Report("Downloading Qwen 4B (2.5 GB)…");
            var dest = Path.Combine(stage, ModelName);
            try
            {
                await LocalTranslation.DownloadAndVerifyAsync(client, url, dest, ModelSize, ModelSha256, ct)
                    .ConfigureAwait(false);
            }
            catch (LocalTranslationException)
            {
                throw new LocalRewriteException(VerifyFailedMessage);
            }
            DownloadProgress = 1;

            await File.WriteAllBytesAsync(Path.Combine(stage, ".verified-v1"), Array.Empty<byte>(), ct)
                .ConfigureAwait(false);

            if (Directory.Exists(ModelDir))
            {
                var bak = ModelDir + ".old-" + Guid.NewGuid().ToString("N");
                Directory.Move(ModelDir, bak);
                try { Directory.Delete(bak, true); } catch { }
            }
            Directory.Move(stage, ModelDir);
            stage = "";
            try { PrivateFiles.RestrictPath(ModelDir, isDirectory: true); } catch { }
            progress?.Report("Qwen 4B ready offline");
        }
        finally
        {
            DownloadProgress = null;
            if (stage.Length > 0 && Directory.Exists(stage))
            {
                try { Directory.Delete(stage, true); } catch { }
            }
        }
    }

    public static void RemoveDownload()
    {
        if (Directory.Exists(ModelDir))
            Directory.Delete(ModelDir, recursive: true);
    }

    public static string ExtractJsonField(string text, string key)
    {
        var start = text.IndexOf('{');
        var end = text.LastIndexOf('}');
        if (start < 0 || end <= start)
            throw new LocalRewriteException(IncompleteMessage);
        try
        {
            using var doc = JsonDocument.Parse(text[start..(end + 1)]);
            if (doc.RootElement.TryGetProperty(key, out var el) && el.ValueKind == JsonValueKind.String)
                return el.GetString() ?? "";
        }
        catch (JsonException)
        {
            throw new LocalRewriteException(IncompleteMessage);
        }
        throw new LocalRewriteException(IncompleteMessage);
    }

    public const string LicenseNotice =
        "AI Writing runs on this PC. MBoard runs llama.cpp v1.1.1 (MIT, © The ggml authors; includes nlohmann/json, MIT) "
        + "with Qwen3-4B-Instruct-2507 Q4_K_M (Apache 2.0, © Alibaba Cloud; GGUF by Unsloth, "
        + "revision a06e946). Ollama is used only if you already run it.\n\n"
        + "English ↔ Myanmar translation uses MyanmarTranslator-210M-Pro (Apache 2.0), "
        + "SentencePiece v0.2.1 (Apache 2.0) and code from the original MBoard core (MIT).";
}

public sealed class LocalRewriteException : Exception
{
    public LocalRewriteException(string message) : base(message) { }
}
