using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;

namespace PCCompanion;

// Checks GitHub Releases for a newer version, downloads the installer asset, and runs it
// silently. The Inno Setup installer is per-user (no UAC), updates
// in place, and relaunches it — so "update now" is a single click with no admin prompt.
//
// Backend = the project's public GitHub releases:
//   https://api.github.com/repos/Ski-24/PC-Companion/releases/latest
static class UpdateService
{
    private const string Owner = "Ski-24";
    private const string Repo  = "PC-Companion";
    public const string ProjectUrl = "https://github.com/" + Owner + "/" + Repo;
    private const string LatestReleaseApi =
        "https://api.github.com/repos/" + Owner + "/" + Repo + "/releases/latest";

    // Human-facing releases page for a given tag (used by the in-app "What's new" popup).
    public static string ReleasePageUrl(string tag) =>
        $"{ProjectUrl}/releases/tag/{tag}";

    public enum Status { UpToDate, UpdateAvailable, Failed }

    public sealed record UpdateInfo(Version Version, string Tag, string DownloadUrl, long Size, string AssetName, string Notes, string Sha256);

    public sealed record CheckResult(Status Status, UpdateInfo? Info, string? Error);

    // GitHub requires a User-Agent. One shared client, configured once.
    private static readonly HttpClient Http = CreateClient();
    private static int _installing;
    internal static bool IsInstalling => Volatile.Read(ref _installing) != 0;

    private static HttpClient CreateClient()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromSeconds(100) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd("PCCompanion-Updater");
        c.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return c;
    }

    // The running app's version, normalized to Major.Minor.Build (the GitHub tags use
    // three parts, e.g. v1.0.1). Falls back to 0.0.0 if somehow unreadable.
    public static Version CurrentVersion
    {
        get
        {
            var v = Assembly.GetExecutingAssembly().GetName().Version;
            return v is null ? new Version(0, 0, 0) : Normalize(v);
        }
    }

    private static Version Normalize(Version v) =>
        new(v.Major, v.Minor, v.Build < 0 ? 0 : v.Build);

    // Queries the latest release and decides whether it's newer than what's running.
    public static async Task<CheckResult> CheckAsync()
    {
        try
        {
            using var resp = await Http.GetAsync(LatestReleaseApi);
            if (!resp.IsSuccessStatusCode)
                return new CheckResult(Status.Failed, null, $"GitHub returned {(int)resp.StatusCode}");

            await using var stream = await resp.Content.ReadAsStreamAsync();
            using var doc = await JsonDocument.ParseAsync(stream);
            return ParseRelease(doc.RootElement, CurrentVersion);
        }
        catch (Exception ex)
        {
            Logger.Log($"UpdateService.CheckAsync: {ex.Message}");
            return new CheckResult(Status.Failed, null, ex.Message);
        }
    }

    // Resolve only the canonical installer for a stable release. Never use an
    // arbitrary asset name as a local path or run a helper uploaded alongside it.
    internal static CheckResult ParseRelease(JsonElement root, Version current)
    {
        string tag = root.TryGetProperty("tag_name", out var t) ? t.GetString() ?? "" : "";
        var number = tag.StartsWith('v') ? tag[1..] : tag;
        if (!Version.TryParse(number, out var remote) || remote.Build < 0 ||
            remote.Revision >= 0 || number != remote.ToString())
            return new(Status.Failed, null, "Unrecognized release version.");
        if (remote <= current) return new(Status.UpToDate, null, null);

        string name = $"PCCompanion-Setup-{remote}.exe";
        string url = $"{ProjectUrl}/releases/download/{tag}/{name}";
        if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
        {
            foreach (var a in assets.EnumerateArray())
            {
                if (!a.TryGetProperty("name", out var n) || n.GetString() != name ||
                    !a.TryGetProperty("browser_download_url", out var u) || u.GetString() != url ||
                    !a.TryGetProperty("size", out var s) || !s.TryGetInt64(out long size) || size <= 0 ||
                    !a.TryGetProperty("digest", out var d) || d.GetString() is not { } digest ||
                    digest.Length != 71 || !digest.StartsWith("sha256:", StringComparison.Ordinal) ||
                    !digest[7..].All(char.IsAsciiHexDigit)) continue;

                string notes = root.TryGetProperty("body", out var b) ? b.GetString() ?? "" : "";
                return new(Status.UpdateAvailable, new UpdateInfo(remote, tag, url, size, name, notes, digest[7..]), null);
            }
        }
        return new(Status.Failed, null, "The release has no matching installer with a SHA-256 checksum.");
    }

    internal static async Task CopyVerifiedAsync(Stream source, Stream dest, UpdateInfo info,
        IProgress<double>? progress, CancellationToken ct)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[81920];
        long read = 0;
        int n;
        int lastPercent = -1;
        while ((n = await source.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
        {
            read += n;
            if (read > info.Size) throw new InvalidDataException("Installer exceeds the published size.");
            hash.AppendData(buffer, 0, n);
            await dest.WriteAsync(buffer.AsMemory(0, n), ct).ConfigureAwait(false);
            var fraction = (double)read / info.Size;
            if ((int)(fraction * 100) != lastPercent)
            {
                lastPercent = (int)(fraction * 100);
                progress?.Report(fraction);
            }
        }
        if (read != info.Size || !Convert.ToHexString(hash.GetHashAndReset()).Equals(info.Sha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Installer is incomplete or its checksum does not match GitHub.");
    }

    private static async Task<string> DownloadAsync(UpdateInfo info, IProgress<double>? progress)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(10));
        var ct = timeout.Token;
        using var resp = await Http.GetAsync(info.DownloadUrl, HttpCompletionOption.ResponseHeadersRead, ct);
        resp.EnsureSuccessStatusCode();
        if (resp.Content.Headers.ContentLength is long length && length != info.Size)
            throw new InvalidDataException("Installer size does not match GitHub.");

        await using var src = await resp.Content.ReadAsStreamAsync(ct);
        string dir = Directory.CreateTempSubdirectory("PCCompanion-").FullName;
        string path = Path.Combine(dir, info.AssetName);
        try
        {
            await using var dst = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                bufferSize: 81920, useAsync: true);
            await CopyVerifiedAsync(src, dst, info, progress, ct);
            return path;
        }
        catch
        {
            try { File.Delete(path); Directory.Delete(dir); }
            catch (Exception ex) { Logger.Log($"Update cleanup: {ex.Message}"); }
            throw;
        }
    }

    // Runs the downloaded installer silently. The installer closes the running app, updates
    // the files in place, and relaunches it (--startup) — see the WizardSilent [Run] entry
    // in PCCompanion.iss. We exit right after launching so our EXE isn't locked.
    private static void LaunchInstallerAndExit(string installerPath)
    {
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
        {
            FileName        = installerPath,
            Arguments       = "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART",
            UseShellExecute = true,
        });
        Logger.Log("UpdateService: launched silent installer; exiting for update.");
        System.Windows.Application.Current.Shutdown();
    }

    // One-stop interactive flow shared by the tray balloon and the About window: confirm,
    // download (reporting status text), then launch the installer. `setStatus` is optional
    // UI feedback (button/tray text). Returns false if the user declined or it failed.
    public static async Task<bool> ConfirmDownloadInstallAsync(UpdateInfo info, Window? owner, Action<string>? setStatus)
    {
        string msg =
            $"An update is available.\n\n" +
            $"Installed:  v{CurrentVersion}\n" +
            $"Latest:      {info.Tag}\n\n" +
            "Download and install it now? PC Companion will close briefly and reopen automatically.";

        var ans = owner is null
            ? MessageBox.Show(msg, "PC Companion Update", MessageBoxButton.YesNo, MessageBoxImage.Information)
            : MessageBox.Show(owner, msg, "PC Companion Update", MessageBoxButton.YesNo, MessageBoxImage.Information);
        if (ans != MessageBoxResult.Yes) return false;

        return await DownloadInstallAsync(info, owner, setStatus);
    }

    // Download + install without the confirm prompt — used when the caller already got the
    // user's go-ahead (e.g. the in-app "What's new" popup's Update button). On success the
    // installer relaunches the app and this process exits; on failure it shows an error and
    // returns false. `setStatus` receives progress/status text for the calling UI.
    public static async Task<bool> DownloadInstallAsync(UpdateInfo info, Window? owner, Action<string>? setStatus)
    {
        if (Interlocked.Exchange(ref _installing, 1) != 0)
        {
            setStatus?.Invoke("Update already in progress");
            return false;
        }
        bool downloading = true;
        try
        {
            setStatus?.Invoke("Downloading… 0%");
            var progress = new Progress<double>(p => { if (downloading) setStatus?.Invoke($"Downloading… {p:P0}"); });
            string path = await DownloadAsync(info, progress);
            downloading = false;
            setStatus?.Invoke("Installing…");
            LaunchInstallerAndExit(path);
            return true;
        }
        catch (Exception ex)
        {
            downloading = false;
            Logger.Log($"UpdateService.DownloadInstall: {ex.Message}");
            setStatus?.Invoke("Update failed");
            string err = "Could not download or start the update:\n\n" + ex.Message +
                         "\n\nYou can download it manually from the GitHub releases page.";
            if (owner is null) MessageBox.Show(err, "PC Companion Update", MessageBoxButton.OK, MessageBoxImage.Error);
            else               MessageBox.Show(owner, err, "PC Companion Update", MessageBoxButton.OK, MessageBoxImage.Error);
            return false;
        }
        finally { Interlocked.Exchange(ref _installing, 0); }
    }
}
