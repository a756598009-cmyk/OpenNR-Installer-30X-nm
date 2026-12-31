// Checks the latest GitHub release metadata through four sources. The user downloads the installer from the fixed Quark link.

using System.Diagnostics;
using System.Text.Json;
using AmdNr.Core;

namespace AmdNr.App;

public sealed record AppRelease(string Version, string Notes, string Url)
{
    public string ActionKey => "Str.UpdateNow";
}

public enum UpdateState
{
    Checking,
    UpToDate,
    Available,
    Failed,
}

public sealed record UpdateCheck(UpdateState State, AppRelease? Release = null, DateTimeOffset? When = null);

public static class AppUpdate
{
    public const string DownloadUrl = "https://pan.quark.cn/s/96256170ed6d?pwd=PTcf";

    // Mainland-China access: three public GitHub API proxies, then the official GitHub API.
    // A source is accepted only when it returns valid release JSON for this exact repository.
    private static readonly string[] ReleaseSourceNames =
    [
        "GH-Proxy",
        "GHFast",
        "GHProxy.net",
        "GitHub API",
    ];

    public static IReadOnlyList<string> GetReleaseSourceNames() => ReleaseSourceNames;

    /// <summary>Reads the latest non-draft, non-prerelease GitHub release. A matching version returns
    /// UpToDate without displaying release notes; a newer version carries its release body.</summary>
    public static async Task<UpdateCheck> CheckAsync(HttpClient http, RepoRef repo, string currentVersion,
        CancellationToken cancel = default)
    {
        if (string.IsNullOrWhiteSpace(repo.Owner) || string.IsNullOrWhiteSpace(repo.Repo))
            return new UpdateCheck(UpdateState.Failed);

        try
        {
            var release = await FetchLatestReleaseAsync(http, repo, currentVersion, cancel);
            if (release is null) return new UpdateCheck(UpdateState.Failed);

            var latest = Normalise(release.Value.GetProperty("tag_name").GetString() ?? "");
            if (latest.Length == 0) return new UpdateCheck(UpdateState.Failed);

            if (!Version.TryParse(latest, out var theirs) ||
                !Version.TryParse(Normalise(currentVersion), out var mine))
                return new UpdateCheck(UpdateState.Failed);

            var different = theirs != mine;
            return different
                ? new UpdateCheck(UpdateState.Available, Build(release.Value, latest, repo), DateTimeOffset.Now)
                : new UpdateCheck(UpdateState.UpToDate, When: DateTimeOffset.Now);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException
                                      or InvalidOperationException or IOException)
        {
            return new UpdateCheck(UpdateState.Failed);
        }
    }

    private static async Task<JsonElement?> FetchLatestReleaseAsync(HttpClient http, RepoRef repo,
        string currentVersion, CancellationToken cancel)
    {
        var path = $"/repos/{Uri.EscapeDataString(repo.Owner)}/{Uri.EscapeDataString(repo.Repo)}/releases/latest";
        var urls = new[]
        {
            $"https://gh-proxy.com/https://api.github.com{path}",
            $"https://ghfast.top/https://api.github.com{path}",
            $"https://ghproxy.net/https://api.github.com{path}",
            $"https://api.github.com{path}",
        };

        for (var i = 0; i < urls.Length; i++)
        {
            cancel.ThrowIfCancellationRequested();
            try
            {
                // Bound each source independently so a dead mirror cannot hold up the remaining ones.
                using var attempt = CancellationTokenSource.CreateLinkedTokenSource(cancel);
                attempt.CancelAfter(TimeSpan.FromSeconds(8));
                using var request = new HttpRequestMessage(HttpMethod.Get, urls[i]);
                request.Headers.Accept.ParseAdd("application/vnd.github+json");
                request.Headers.UserAgent.ParseAdd($"OpenNR-Installer/{currentVersion}");
                request.Headers.CacheControl = new System.Net.Http.Headers.CacheControlHeaderValue { NoCache = true };

                using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, attempt.Token);
                if (!response.IsSuccessStatusCode) continue; // 404, 403, 429, 5xx: try the next source.

                var json = await response.Content.ReadAsStringAsync(attempt.Token);
                using var document = JsonDocument.Parse(json);
                var root = document.RootElement;
                if (!IsExpectedRelease(root, repo)) continue; // HTML, stale error pages, or another repo are rejected.
                return root.Clone();
            }
            catch (OperationCanceledException) when (!cancel.IsCancellationRequested)
            {
                // This source timed out. Try the next one.
            }
            catch (Exception e) when (e is HttpRequestException or JsonException or IOException
                                          or InvalidOperationException or UriFormatException)
            {
                // This source is unavailable or did not return valid GitHub release metadata.
            }
        }
        return null;
    }

    private static bool IsExpectedRelease(JsonElement root, RepoRef repo)
    {
        if (root.ValueKind != JsonValueKind.Object ||
            !root.TryGetProperty("tag_name", out var tag) || tag.ValueKind != JsonValueKind.String ||
            !root.TryGetProperty("html_url", out var link) || link.ValueKind != JsonValueKind.String)
            return false;

        if (root.TryGetProperty("draft", out var draft) && draft.ValueKind == JsonValueKind.True) return false;
        if (root.TryGetProperty("prerelease", out var pre) && pre.ValueKind == JsonValueKind.True) return false;

        var version = Normalise(tag.GetString() ?? "");
        if (!Version.TryParse(version, out _)) return false;

        if (!Uri.TryCreate(link.GetString(), UriKind.Absolute, out var releaseUri) ||
            releaseUri.Scheme != Uri.UriSchemeHttps ||
            !string.Equals(releaseUri.Host, "github.com", StringComparison.OrdinalIgnoreCase))
            return false;

        var expectedPrefix = $"/{repo.Owner}/{repo.Repo}/releases/tag/";
        return releaseUri.AbsolutePath.StartsWith(expectedPrefix, StringComparison.OrdinalIgnoreCase);
    }

    private static string Normalise(string tag)
    {
        var t = tag.Trim();
        if (t.StartsWith('v') || t.StartsWith('V')) t = t[1..];
        var plus = t.IndexOf('+');
        return plus >= 0 ? t[..plus] : t;
    }

    private static AppRelease Build(JsonElement root, string version, RepoRef repo)
    {
        var notes = root.TryGetProperty("body", out var body) ? body.GetString() ?? "" : "";
        var releaseUrl = root.TryGetProperty("html_url", out var link)
            ? link.GetString() ?? $"https://github.com/{repo.Owner}/{repo.Repo}/releases"
            : $"https://github.com/{repo.Owner}/{repo.Repo}/releases";
        return new AppRelease(version, notes, releaseUrl);
    }

    public static void OpenDownload() => OpenInBrowser(DownloadUrl);

    public static void OpenInBrowser(string url)
    {
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or FileNotFoundException
                                      or InvalidOperationException)
        {
            // No browser association: do not interrupt the installer.
        }
    }

    public static void OpenFolder(string path, bool create = true)
    {
        try
        {
            if (create) Directory.CreateDirectory(path);
            else if (!Directory.Exists(path)) return;
            Process.Start(OperatingSystem.IsWindows()
                ? new ProcessStartInfo(path) { UseShellExecute = true }
                : new ProcessStartInfo("xdg-open", [path]))?.Dispose();
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or IOException
                                      or UnauthorizedAccessException or InvalidOperationException)
        {
        }
    }

    public static void RevealFile(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            try { Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true })?.Dispose(); }
            catch (Exception e) when (e is System.ComponentModel.Win32Exception or FileNotFoundException) { }
            return;
        }
        var folder = Path.GetDirectoryName(path) ?? path;
        _ = Task.Run(() =>
        {
            try
            {
                using var dbus = Process.Start(new ProcessStartInfo("dbus-send",
                [
                    "--session", "--print-reply", "--dest=org.freedesktop.FileManager1", "/org/freedesktop/FileManager1",
                    "org.freedesktop.FileManager1.ShowItems", "array:string:" + new Uri(path).AbsoluteUri, "string:",
                ]) { RedirectStandardOutput = true, RedirectStandardError = true });
                if (dbus is not null && dbus.WaitForExit(5000) && dbus.ExitCode == 0) return;
            }
            catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { }
            OpenFolder(folder, create: false);
        });
    }
}
