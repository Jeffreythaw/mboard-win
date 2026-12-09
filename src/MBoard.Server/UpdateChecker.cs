using System.Net.Http;
using System.Reflection;
using System.Text.Json;

namespace MBoard.Server;

/// <summary>
/// Checks GitHub Releases for a newer MBoard installer (Windows edition of mboard-mac UpdateChecker).
/// Only the public "latest release" endpoint is read; nothing about the user is sent.
/// </summary>
public static class UpdateChecker
{
    public const string Repo = "Jeffreythaw/mboard-win";
    public const string ReleasesPage = "https://github.com/" + Repo + "/releases";

    public sealed record Result(bool UpdateAvailable, string? LatestVersion, string Url, string? Error);

    private static readonly HttpClient Http = CreateClient();

    private static HttpClient CreateClient()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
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
            if ((int)resp.StatusCode == 404) return new Result(false, null, ReleasesPage, null); // no release yet
            if (!resp.IsSuccessStatusCode) return new Result(false, null, ReleasesPage, $"HTTP {(int)resp.StatusCode}");
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
            var tag = doc.RootElement.GetProperty("tag_name").GetString() ?? "";
            var url = doc.RootElement.TryGetProperty("html_url", out var u) ? u.GetString() ?? ReleasesPage : ReleasesPage;
            if (!TryParse(tag, out var latest)) return new Result(false, tag, url, null);
            var cur = CurrentVersion;
            return new Result(latest > new Version(cur.Major, cur.Minor, Math.Max(0, cur.Build)), latest.ToString(3), url, null);
        }
        catch (Exception ex)
        {
            return new Result(false, null, ReleasesPage, ex.Message);
        }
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
