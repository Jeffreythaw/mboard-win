using System.Net.Http;
using System.Security.Cryptography;
using System.Text;

namespace MBoard.Core;

/// <summary>
/// Offline English ↔ Myanmar translate (Mac <c>LocalTranslation</c>).
/// Bundled <c>mboard-local-translator.exe</c> + on-demand SHA-checked MyanmarTranslator-210M-Pro
/// under <c>%LOCALAPPDATA%\MBoard\LocalModels\</c>. Never uses cloud AI.
/// </summary>
public static class LocalTranslation
{
    public const string TargetKey = "localTranslationTarget";
    public const string ChangedFactMessage = "A number, reference, or weekday changed. Translation not inserted.";
    public const string NotReadyMessage = "Download Myanmar Translator from MBoard → Local Models first";
    public const string HelperMissingMessage = "The local translation engine isn’t installed on this PC.";
    public const string VerifyFailedMessage = "Model file verification failed";
    public const string TranslateFailedMessage = "Local translation failed. No cloud service was used.";
    public const string TooLongMessage = "Select a shorter paragraph or add line breaks";

    private const string ModelCommit = "a54829110fb5e663fadd427c13270fde8636060c";
    private const string ModelBaseUrl =
        "https://huggingface.co/freococo/MyanmarTranslator-210M-Pro/resolve/" + ModelCommit + "/";

    private static readonly (string Name, long Size, string Sha256)[] ModelFiles =
    {
        ("model.safetensors", 421812880L, "b5792cccff854efe02b92ee77817de84786ddcadb022a26bdfe9ee6c594a2349"),
        ("tokenizer.model", 2210735L, "abb0486c9edaaf32ee5b10074db0077263407d1fe4006c74ad2c6261285b6403"),
    };

    /// <summary>Test seam: override LocalModels root (defaults to %LOCALAPPDATA%\MBoard\LocalModels).</summary>
    public static Func<string>? RootOverride { get; set; }

    /// <summary>Test seam: override helper executable path.</summary>
    public static Func<string>? HelperPathOverride { get; set; }

    /// <summary>Test seam: replace process spawn (packDir, target, stdin) → (exitCode, stdout).</summary>
    public static Func<string, string, string, CancellationToken, Task<(int ExitCode, string StdOut)>>? RunHelperOverride { get; set; }

    /// <summary>Test seam: custom HttpMessageHandler for download fixtures.</summary>
    public static Func<HttpMessageHandler>? HttpHandlerFactory { get; set; }

    /// <summary>Test seam: override Ready without shipping the 424 MB model.</summary>
    public static Func<bool>? ReadyOverride { get; set; }

    public static string Root =>
        RootOverride?.Invoke()
        ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MBoard", "LocalModels");

    public static string Pack => Path.Combine(Root, "myanmar-translator-210m-pro");

    /// <summary>Bundled Helpers\ first, then a hand-built copy under LocalModels.</summary>
    public static string HelperPath
    {
        get
        {
            if (HelperPathOverride is not null) return HelperPathOverride();
            var bundled = Path.Combine(AppContext.BaseDirectory, "Helpers",
                OperatingSystem.IsWindows() ? "mboard-local-translator.exe" : "mboard-local-translator");
            if (File.Exists(bundled)) return bundled;
            return Path.Combine(Root,
                OperatingSystem.IsWindows() ? "mboard-local-translator.exe" : "mboard-local-translator");
        }
    }

    public static bool HelperExists => File.Exists(HelperPath);

    public static bool Ready
    {
        get
        {
            if (ReadyOverride is not null) return ReadyOverride();
            if (!HelperExists) return false;
            if (!File.Exists(Path.Combine(Pack, ".verified-v1"))) return false;
            foreach (var (name, size, _) in ModelFiles)
            {
                var path = Path.Combine(Pack, name);
                try
                {
                    if (!File.Exists(path) || new FileInfo(path).Length != size) return false;
                }
                catch { return false; }
            }
            return true;
        }
    }

    /// <summary>
    /// Resolve target language: settings <c>en</c>/<c>my</c>, else auto from Myanmar letters in text.
    /// </summary>
    public static string TargetFor(string text, string? configured = null)
    {
        if (configured is "en" or "my") return configured;
        foreach (var c in text)
        {
            if (c is >= '\u1000' and <= '\u102A') return "en";
        }
        return "my";
    }

    public static async Task<string> TranslateAsync(string text, string target, CancellationToken ct = default)
    {
        if (target is not ("en" or "my"))
            throw new LocalTranslationException("Target must be en or my");
        if (!Ready) throw new LocalTranslationException(NotReadyMessage);

        var (exit, stdout) = RunHelperOverride is not null
            ? await RunHelperOverride(Pack, target, text, ct).ConfigureAwait(false)
            : await RunHelperProcessAsync(Pack, target, text, ct).ConfigureAwait(false);

        if (exit == 4) throw new LocalTranslationException(TooLongMessage);
        if (exit != 0 || string.IsNullOrEmpty(stdout))
            throw new LocalTranslationException(TranslateFailedMessage);

        var result = stdout;
        if (!Enumerable.SequenceEqual(LocalEditCheck.ProtectedFacts(text), LocalEditCheck.ProtectedFacts(result))
            || !Enumerable.SequenceEqual(LocalEditCheck.Weekdays(text), LocalEditCheck.Weekdays(result)))
            throw new LocalTranslationException(ChangedFactMessage);

        return result;
    }

    public static async Task DownloadAsync(CancellationToken ct = default, IProgress<string>? progress = null)
    {
        if (!HelperExists) throw new LocalTranslationException(HelperMissingMessage);

        Directory.CreateDirectory(Root);
        try { PrivateFiles.RestrictPath(Root, isDirectory: true); } catch { }

        var stage = Path.Combine(Root, ".download-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stage);
        try
        {
            using var handler = HttpHandlerFactory?.Invoke() ?? new HttpClientHandler();
            using var client = new HttpClient(handler, disposeHandler: HttpHandlerFactory is null)
            {
                Timeout = TimeSpan.FromMinutes(10),
            };
            client.DefaultRequestHeaders.UserAgent.ParseAdd("MBoard-Windows-LocalTranslate/0.6");

            foreach (var (name, size, sha) in ModelFiles)
            {
                ct.ThrowIfCancellationRequested();
                progress?.Report($"Downloading {name}…");
                var url = ModelBaseUrl + name;
                if (!IsAllowedModelUrl(url))
                    throw new LocalTranslationException("Invalid model URL");

                var dest = Path.Combine(stage, name);
                await DownloadAndVerifyAsync(client, url, dest, size, sha, ct).ConfigureAwait(false);
            }

            await File.WriteAllBytesAsync(Path.Combine(stage, ".verified-v1"), Array.Empty<byte>(), ct)
                .ConfigureAwait(false);

            if (Directory.Exists(Pack))
            {
                var bak = Pack + ".old-" + Guid.NewGuid().ToString("N");
                Directory.Move(Pack, bak);
                try { Directory.Delete(bak, true); } catch { }
            }
            Directory.Move(stage, Pack);
            stage = ""; // moved; skip cleanup delete
            try { PrivateFiles.RestrictPath(Pack, isDirectory: true); } catch { }
            progress?.Report("Myanmar Translator ready offline");
        }
        finally
        {
            if (stage.Length > 0 && Directory.Exists(stage))
            {
                try { Directory.Delete(stage, true); } catch { }
            }
        }
    }

    public static void RemoveDownload()
    {
        if (Directory.Exists(Pack))
            Directory.Delete(Pack, recursive: true);
    }

    public static bool IsAllowedModelUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return false;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return false;
        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)) return false;
        if (!string.Equals(uri.Host, "huggingface.co", StringComparison.OrdinalIgnoreCase)) return false;
        return uri.AbsolutePath.StartsWith(
            "/freococo/MyanmarTranslator-210M-Pro/resolve/" + ModelCommit + "/",
            StringComparison.Ordinal);
    }

    /// <summary>Fail-closed: size + SHA-256 must match pinned values.</summary>
    public static async Task DownloadAndVerifyAsync(
        HttpClient client, string url, string destPath, long expectedSize, string expectedSha, CancellationToken ct)
    {
        using var response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct)
            .ConfigureAwait(false);
        if ((int)response.StatusCode != 200)
            throw new LocalTranslationException(VerifyFailedMessage);

        var tmp = destPath + ".partial";
        try
        {
            await using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20, true))
            {
                await response.Content.CopyToAsync(fs, ct).ConfigureAwait(false);
            }

            var info = new FileInfo(tmp);
            if (info.Length != expectedSize)
                throw new LocalTranslationException(VerifyFailedMessage);

            var actual = await Sha256HexOfFileAsync(tmp, ct).ConfigureAwait(false);
            if (!string.Equals(actual, expectedSha, StringComparison.OrdinalIgnoreCase))
                throw new LocalTranslationException(VerifyFailedMessage);

            File.Move(tmp, destPath, overwrite: true);
        }
        finally
        {
            if (File.Exists(tmp))
            {
                try { File.Delete(tmp); } catch { }
            }
        }
    }

    /// <summary>Verify an already-downloaded file against pinned size + SHA (fail closed).</summary>
    public static async Task<bool> VerifyFileAsync(string path, long expectedSize, string expectedSha, CancellationToken ct = default)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.Length != expectedSize) return false;
            var actual = await Sha256HexOfFileAsync(path, ct).ConfigureAwait(false);
            return string.Equals(actual, expectedSha, StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }

    public static IReadOnlyList<(string Name, long Size, string Sha256)> PinnedFiles => ModelFiles;

    public static async Task<string> Sha256HexOfFileAsync(string path, CancellationToken ct = default)
    {
        await using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, true);
        using var sha = SHA256.Create();
        var hash = await sha.ComputeHashAsync(fs, ct).ConfigureAwait(false);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    public static string Sha256HexOfBytes(byte[] data)
    {
        var hash = SHA256.HashData(data);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    private static async Task<(int ExitCode, string StdOut)> RunHelperProcessAsync(
        string packDir, string target, string text, CancellationToken ct)
    {
        var psi = new System.Diagnostics.ProcessStartInfo
        {
            FileName = HelperPath,
            Arguments = $"\"{packDir}\" {target}",
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = new UTF8Encoding(false),
        };
        using var p = System.Diagnostics.Process.Start(psi)
            ?? throw new LocalTranslationException(TranslateFailedMessage);
        await p.StandardInput.WriteAsync(text.AsMemory(), ct).ConfigureAwait(false);
        await p.StandardInput.FlushAsync(ct).ConfigureAwait(false);
        p.StandardInput.Close();
        var stdoutTask = p.StandardOutput.ReadToEndAsync(ct);
        var stderrTask = p.StandardError.ReadToEndAsync(ct);
        await Task.WhenAll(stdoutTask, stderrTask).ConfigureAwait(false);
        await p.WaitForExitAsync(ct).ConfigureAwait(false);
        return (p.ExitCode, stdoutTask.Result);
    }
}

public sealed class LocalTranslationException : Exception
{
    public LocalTranslationException(string message) : base(message) { }
}
