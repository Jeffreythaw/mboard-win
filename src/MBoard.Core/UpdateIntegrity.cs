using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace MBoard.Core;

/// <summary>
/// SHA-256 (+ optional Authenticode) gates for Windows updater packages.
/// Auto-install is refuse-closed: missing/invalid checksum or mismatched digest never proceeds.
/// </summary>
public static class UpdateIntegrity
{
    public const string DefaultRepo = "Jeffreythaw/mboard-win";

    public sealed record ReleaseAssets(
        string Version,
        string TagName,
        string HtmlUrl,
        string? Notes,
        string? InstallerUrl,
        string? Sha256Url)
    {
        public bool CanAutoInstall =>
            !string.IsNullOrWhiteSpace(InstallerUrl) && !string.IsNullOrWhiteSpace(Sha256Url);
    }

    public sealed record AuthenticodePolicy(string? ExpectedPublisherThumbprint = null)
    {
        public bool RequireSignature =>
            !string.IsNullOrWhiteSpace(ExpectedPublisherThumbprint);
    }

    public enum VerifyStatus
    {
        Ok,
        MissingPackage,
        InvalidExpectedSha,
        ShaMismatch,
        SignatureRequired,
        SignatureInvalid,
        SignaturePublisherMismatch,
    }

    public sealed record VerifyResult(VerifyStatus Status, string Message, string? ActualSha256 = null)
    {
        public bool Ok => Status == VerifyStatus.Ok;
    }

    /// <summary>Optional PE Authenticode probe — inject a fake for fixtures.</summary>
    public interface IAuthenticodeVerifier
    {
        /// <summary>Returns null when the file is unsigned.</summary>
        AuthenticodeInfo? Inspect(string filePath);
    }

    public sealed record AuthenticodeInfo(bool SignatureValid, string? PublisherThumbprint, string? PublisherName);

    /// <summary>Default: unsigned / unavailable on non-Windows or when no signature is present.</summary>
    public sealed class NullAuthenticodeVerifier : IAuthenticodeVerifier
    {
        public AuthenticodeInfo? Inspect(string filePath) => null;
    }

    /// <summary>
    /// Windows PE Authenticode via <see cref="System.Security.Cryptography.X509Certificates.X509Certificate"/>.
    /// Returns null when unsigned or when the platform cannot read the signature.
    /// </summary>
    public sealed class WindowsAuthenticodeVerifier : IAuthenticodeVerifier
    {
        public AuthenticodeInfo? Inspect(string filePath)
        {
            if (!OperatingSystem.IsWindows()) return null;
            try
            {
                using var cert = System.Security.Cryptography.X509Certificates.X509Certificate.CreateFromSignedFile(filePath);
                using var cert2 = new System.Security.Cryptography.X509Certificates.X509Certificate2(cert);
                // CreateFromSignedFile succeeding means a signature blob was present; chain trust is not
                // fully validated here. When a publisher thumbprint is configured we still require a match.
                return new AuthenticodeInfo(
                    SignatureValid: true,
                    PublisherThumbprint: cert2.Thumbprint,
                    PublisherName: cert2.GetNameInfo(
                        System.Security.Cryptography.X509Certificates.X509NameType.SimpleName, false));
            }
            catch (System.Security.Cryptography.CryptographicException)
            {
                return null; // unsigned
            }
            catch
            {
                return new AuthenticodeInfo(SignatureValid: false, PublisherThumbprint: null, PublisherName: null);
            }
        }
    }

    public static bool IsAllowedReleaseDownloadUrl(string? url, string repo = DefaultRepo)
    {
        if (string.IsNullOrWhiteSpace(url)) return false;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return false;
        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)) return false;
        if (!string.Equals(uri.Host, "github.com", StringComparison.OrdinalIgnoreCase)) return false;
        var prefix = "/" + repo.Trim().ToLowerInvariant() + "/releases/download/";
        return uri.AbsolutePath.ToLowerInvariant().StartsWith(prefix, StringComparison.Ordinal);
    }

    public static string? ParseExpectedSha256(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var token = text.Trim().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
        if (token is null) return null;
        token = token.ToLowerInvariant();
        if (token.Length != 64) return null;
        for (int i = 0; i < token.Length; i++)
        {
            char c = token[i];
            if (!((c >= '0' && c <= '9') || (c >= 'a' && c <= 'f'))) return null;
        }
        return token;
    }

    public static string Sha256Hex(Stream stream)
    {
        using var sha = SHA256.Create();
        var hash = sha.ComputeHash(stream);
        var sb = new StringBuilder(hash.Length * 2);
        foreach (var b in hash) sb.Append(b.ToString("x2"));
        return sb.ToString();
    }

    public static string Sha256HexOfFile(string path)
    {
        using var fs = File.OpenRead(path);
        return Sha256Hex(fs);
    }

    public static string Sha256HexOfBytes(byte[] data)
    {
        using var ms = new MemoryStream(data, writable: false);
        return Sha256Hex(ms);
    }

    /// <summary>
    /// Fail-closed gate used before launching an installer.
    /// SHA is always required. Authenticode is required only when
    /// <see cref="AuthenticodePolicy.RequireSignature"/> is true (cert configured).
    /// </summary>
    public static VerifyResult VerifyPackage(
        string packagePath,
        string? expectedSha256TextOrHex,
        AuthenticodePolicy? policy = null,
        IAuthenticodeVerifier? authenticode = null)
    {
        policy ??= new AuthenticodePolicy();
        authenticode ??= new NullAuthenticodeVerifier();

        if (string.IsNullOrWhiteSpace(packagePath) || !File.Exists(packagePath))
            return new VerifyResult(VerifyStatus.MissingPackage, "Update package file is missing.");

        var expected = ParseExpectedSha256(expectedSha256TextOrHex);
        if (expected is null)
            return new VerifyResult(VerifyStatus.InvalidExpectedSha, "Published SHA-256 checksum is missing or invalid.");

        string actual;
        try { actual = Sha256HexOfFile(packagePath); }
        catch (Exception ex)
        {
            return new VerifyResult(VerifyStatus.MissingPackage, "Could not read update package: " + ex.Message);
        }

        if (!string.Equals(actual, expected, StringComparison.Ordinal))
        {
            return new VerifyResult(
                VerifyStatus.ShaMismatch,
                $"SHA-256 mismatch! Expected {expected[..12]}… but got {actual[..12]}…. Installation aborted.",
                actual);
        }

        var info = authenticode.Inspect(packagePath);
        if (policy.RequireSignature)
        {
            if (info is null)
                return new VerifyResult(VerifyStatus.SignatureRequired,
                    "Authenticode signature is required but the package is unsigned.", actual);
            if (!info.SignatureValid)
                return new VerifyResult(VerifyStatus.SignatureInvalid,
                    "Authenticode signature is present but invalid. Installation aborted.", actual);
            var want = policy.ExpectedPublisherThumbprint!.Trim();
            var got = info.PublisherThumbprint ?? "";
            if (!string.Equals(want, got, StringComparison.OrdinalIgnoreCase))
            {
                return new VerifyResult(VerifyStatus.SignaturePublisherMismatch,
                    $"Authenticode publisher mismatch (expected {want}, got {(string.IsNullOrEmpty(got) ? "none" : got)}). Installation aborted.",
                    actual);
            }
        }
        else if (info is { SignatureValid: false })
        {
            // Signed but tampered — refuse even when no publisher pin is configured.
            return new VerifyResult(VerifyStatus.SignatureInvalid,
                "Authenticode signature is invalid. Installation aborted.", actual);
        }

        return new VerifyResult(VerifyStatus.Ok, "Package integrity verified.", actual);
    }

    public static ReleaseAssets? ParseGitHubLatestReleaseJson(string json, string repo = DefaultRepo)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (!root.TryGetProperty("tag_name", out var tagEl)) return null;
        var tag = tagEl.GetString() ?? "";
        if (string.IsNullOrWhiteSpace(tag)) return null;

        var version = tag.Trim().TrimStart('v', 'V');
        int dash = version.IndexOfAny(new[] { '-', '+' });
        if (dash >= 0) version = version[..dash];

        var html = root.TryGetProperty("html_url", out var htmlEl) ? htmlEl.GetString() : null;
        if (string.IsNullOrWhiteSpace(html) || !html.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            html = $"https://github.com/{repo}/releases";

        var notes = root.TryGetProperty("body", out var bodyEl) ? bodyEl.GetString() : null;

        string? installerUrl = null;
        string? shaUrl = null;
        if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
        {
            foreach (var asset in assets.EnumerateArray())
            {
                var name = asset.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
                var dl = asset.TryGetProperty("browser_download_url", out var u) ? u.GetString() : null;
                if (!IsAllowedReleaseDownloadUrl(dl, repo)) continue;
                var lower = name.ToLowerInvariant();

                if (IsInstallerAssetName(lower) && installerUrl is null)
                    installerUrl = dl;
                else if ((lower.EndsWith(".sha256", StringComparison.Ordinal) || lower.EndsWith(".sha256.txt", StringComparison.Ordinal))
                         && shaUrl is null
                         && LooksLikeInstallerChecksum(lower))
                    shaUrl = dl;
            }

            // Prefer installer .exe.sha256 over zip.sha256 when both exist.
            if (shaUrl is null)
            {
                foreach (var asset in assets.EnumerateArray())
                {
                    var name = asset.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
                    var dl = asset.TryGetProperty("browser_download_url", out var u) ? u.GetString() : null;
                    if (!IsAllowedReleaseDownloadUrl(dl, repo)) continue;
                    var lower = name.ToLowerInvariant();
                    if (lower.EndsWith(".sha256", StringComparison.Ordinal) || lower.EndsWith(".sha256.txt", StringComparison.Ordinal))
                    {
                        shaUrl = dl;
                        break;
                    }
                }
            }
        }

        // Pair installer with matching .sha256 when possible
        if (installerUrl is not null && shaUrl is not null)
        {
            // already ok
        }
        else if (installerUrl is not null)
        {
            // leave sha null → CanAutoInstall false
        }

        return new ReleaseAssets(version, tag, html!, notes, installerUrl, shaUrl);
    }

    private static bool IsInstallerAssetName(string lowerName) =>
        lowerName.EndsWith(".exe", StringComparison.Ordinal)
        && (lowerName.Contains("setup", StringComparison.Ordinal)
            || lowerName.Contains("installer", StringComparison.Ordinal)
            || Regex.IsMatch(lowerName, @"mboard.*\.exe$"));

    private static bool LooksLikeInstallerChecksum(string lowerName) =>
        lowerName.Contains("setup", StringComparison.Ordinal)
        || lowerName.Contains("installer", StringComparison.Ordinal)
        || (lowerName.Contains("mboard", StringComparison.Ordinal) && lowerName.Contains(".exe.", StringComparison.Ordinal));
}
