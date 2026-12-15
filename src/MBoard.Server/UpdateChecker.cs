using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Reflection;
using MBoard.Core;

namespace MBoard.Server;

/// <summary>
/// Checks GitHub Releases for a newer MBoard installer and installs only after SHA-256
/// (and Authenticode when a publisher thumbprint is configured) verification.
/// Only the public "latest release" endpoint and its HTTPS release assets are read;
/// nothing about the user is sent.
/// </summary>
public static class UpdateChecker
{
    public const string Repo = UpdateIntegrity.DefaultRepo;
    public const string ReleasesPage = "https://github.com/" + Repo + "/releases";

    /// <summary>
    /// Optional Authenticode publisher pin (SHA-1 thumbprint hex). When empty, SHA-only is used
    /// (first step until a code-signing cert is available). Set via env <c>MBOARD_UPDATE_PUBLISHER_THUMBPRINT</c>
    /// or assign before checking.
    /// </summary>
    public static string? ExpectedPublisherThumbprint { get; set; } =
        Environment.GetEnvironmentVariable("MBOARD_UPDATE_PUBLISHER_THUMBPRINT");

    public sealed record Result(
        bool UpdateAvailable,
        string? LatestVersion,
        string Url,
        string? Error,
        bool CanAutoInstall = false,
        string? InstallerUrl = null,
        string? Sha256Url = null,
        string? Notes = null);

    public sealed record InstallResult(bool Ok, string Message, string? VerifiedPath = null);

    private static readonly HttpClient Http = CreateClient();

    private static HttpClient CreateClient()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd("MBoard-Windows-UpdateChecker");
        c.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return c;
    }

    public static Version CurrentVersion =>
        Assembly.GetEntryAssembly()?.GetName().Version ?? new Version(0, 0, 0);

    public static string CurrentVersionText
    {
        get { var v = CurrentVersion; return $"{v.Major}.{v.Minor}.{Math.Max(0, v.Build)}"; }
    }

    public static async Task<Result> CheckAsync(CancellationToken ct = default)
    {
        try
        {
            using var resp = await Http.GetAsync($"https://api.github.com/repos/{Repo}/releases/latest", ct);
            if ((int)resp.StatusCode == 404) return new Result(false, null, ReleasesPage, null);
            if (!resp.IsSuccessStatusCode) return new Result(false, null, ReleasesPage, $"HTTP {(int)resp.StatusCode}");
            var json = await resp.Content.ReadAsStringAsync(ct);
            var assets = UpdateIntegrity.ParseGitHubLatestReleaseJson(json, Repo);
            if (assets is null) return new Result(false, null, ReleasesPage, "Unexpected release JSON");

            if (!TryParse(assets.TagName, out var latest))
                return new Result(false, assets.TagName, assets.HtmlUrl, null, assets.CanAutoInstall, assets.InstallerUrl, assets.Sha256Url, assets.Notes);

            var cur = CurrentVersion;
            var available = latest > new Version(cur.Major, cur.Minor, Math.Max(0, cur.Build));
            return new Result(
                available,
                latest.ToString(3),
                assets.HtmlUrl,
                null,
                assets.CanAutoInstall,
                assets.InstallerUrl,
                assets.Sha256Url,
                assets.Notes);
        }
        catch (Exception ex)
        {
            return new Result(false, null, ReleasesPage, ex.Message);
        }
    }

    /// <summary>
    /// Download installer + checksum over HTTPS, verify SHA (and Authenticode when configured),
    /// then launch the verified installer. Never launches on SHA failure.
    /// </summary>
    public static async Task<InstallResult> DownloadVerifyAndLaunchAsync(
        Result release,
        CancellationToken ct = default,
        UpdateIntegrity.IAuthenticodeVerifier? authenticode = null)
    {
        if (!release.CanAutoInstall
            || string.IsNullOrWhiteSpace(release.InstallerUrl)
            || string.IsNullOrWhiteSpace(release.Sha256Url))
        {
            return new InstallResult(false,
                "This release has no verified SHA-256 checksum asset, so automatic installation is disabled.");
        }

        if (!UpdateIntegrity.IsAllowedReleaseDownloadUrl(release.InstallerUrl, Repo)
            || !UpdateIntegrity.IsAllowedReleaseDownloadUrl(release.Sha256Url, Repo))
        {
            return new InstallResult(false,
                $"Blocked download: URL is not an HTTPS release asset from {Repo}.");
        }

        string workDir = Path.Combine(Path.GetTempPath(), "mboard-update-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(workDir);
        try
        {
            var shaText = await Http.GetStringAsync(release.Sha256Url, ct);
            var expected = UpdateIntegrity.ParseExpectedSha256(shaText);
            if (expected is null)
            {
                return new InstallResult(false, "Published SHA-256 checksum file is invalid.");
            }

            var localName = GuessFileName(release.InstallerUrl) ?? "MBoard-Setup.exe";
            var localPath = Path.Combine(workDir, localName);

            await using (var remote = await Http.GetStreamAsync(release.InstallerUrl, ct))
            await using (var local = File.Create(localPath))
            {
                await remote.CopyToAsync(local, ct);
            }

            var policy = new UpdateIntegrity.AuthenticodePolicy(ExpectedPublisherThumbprint);
            var verifier = authenticode
                ?? (OperatingSystem.IsWindows()
                    ? (UpdateIntegrity.IAuthenticodeVerifier)new UpdateIntegrity.WindowsAuthenticodeVerifier()
                    : new UpdateIntegrity.NullAuthenticodeVerifier());

            var verify = UpdateIntegrity.VerifyPackage(localPath, shaText, policy, verifier);
            if (!verify.Ok)
            {
                try { File.Delete(localPath); } catch { /* ignore */ }
                return new InstallResult(false, verify.Message);
            }

            var psi = new ProcessStartInfo
            {
                FileName = localPath,
                UseShellExecute = true,
            };
            Process.Start(psi);
            return new InstallResult(true,
                $"Verified SHA-256{(policy.RequireSignature ? " + Authenticode" : "")}. Installer launched.",
                localPath);
        }
        catch (Exception ex)
        {
            return new InstallResult(false, ex.Message);
        }
        finally
        {
            // Leave the verified installer for the user to finish; clean empty leftovers later.
            // Do not delete localPath here — the installer process may still be starting.
        }
    }

    private static string? GuessFileName(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return null;
        var name = Path.GetFileName(uri.LocalPath);
        return string.IsNullOrWhiteSpace(name) ? null : name;
    }

    public static bool TryParse(string tag, out Version version)
    {
        var t = tag.Trim().TrimStart('v', 'V');
        int dash = t.IndexOfAny(new[] { '-', '+' });
        if (dash >= 0) t = t[..dash];
        if (Version.TryParse(t, out var v))
        {
            version = new Version(v.Major, v.Minor, Math.Max(0, v.Build));
            return true;
        }
        version = new Version(0, 0, 0);
        return false;
    }
}
