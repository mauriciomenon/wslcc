using System.Diagnostics;
using System.Reflection;
using System.Text.Json;

namespace WSLCC.Core.Services;

public sealed record UpdateInfo(
    string CurrentVersion,
    string? LatestVersion,
    string? ReleaseUrl,
    string? DownloadUrl,
    string? Error,
    bool HasUpdate,
    string? Notice = null);

public interface IWslcUpdateService
{
    Task<UpdateInfo> CheckAsync(CancellationToken ct = default);

    Task<UpdateInfo> DownloadAndInstallAsync(string? downloadUrl = null, IProgress<double>? progress = null, CancellationToken ct = default);
}

public sealed class WslcUpdateService : IWslcUpdateService
{
    private const string ReleasesApi = "https://api.github.com/repos/iwvw/wslcc/releases/latest";

    public static string InstallerAssetName { get; set; } = "WSLCC-Setup.exe";

    /// <summary>
    /// Off in this fork: <see cref="ReleasesApi"/> has the releases of the original project, and its installer
    /// replaces an installed copy of the fork. Turn it on together with an address that has the releases of the fork.
    /// </summary>
    public static bool Enabled { get; set; }

    public static UpdateInfo? LastResult { get; private set; }

    // No request and no download: the pages show the version and this notice.
    private static UpdateInfo Disabled()
        => LastResult = new UpdateInfo(GetCurrentVersion(), null, null, null, null, false, CoreText.Get("Update.Disabled"));

    public async Task<UpdateInfo> CheckAsync(CancellationToken ct = default)
    {
        if (!Enabled) return Disabled();
        var current = GetCurrentVersion();
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(12) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("WSLCC/" + current);
            var json = await http.GetStringAsync(ReleasesApi, ct);
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            var tag = root.TryGetProperty("tag_name", out var t) ? t.GetString() : null;
            var url = root.TryGetProperty("html_url", out var u) ? u.GetString() : null;
            var latest = tag?.TrimStart('v');

            var downloadUrl = default(string);
            var assetName = InstallerAssetName;
            if (root.TryGetProperty("assets", out var assets))
            {
                foreach (var asset in assets.EnumerateArray())
                {
                    if (!asset.TryGetProperty("name", out var name)) continue;
                    if (!string.Equals(name.GetString(), assetName, StringComparison.OrdinalIgnoreCase)) continue;
                    if (asset.TryGetProperty("browser_download_url", out var bdu))
                        downloadUrl = bdu.GetString();
                    break;
                }
            }

            var hasUpdate = false;
            if (!string.IsNullOrEmpty(latest)
                && Version.TryParse(latest, out var latestV)
                && Version.TryParse(current, out var currentV))
                hasUpdate = latestV > currentV;

            var result = new UpdateInfo(current, latest, url, downloadUrl, null, hasUpdate);
            LastResult = result;
            return result;
        }
        catch (Exception ex)
        {
            var result = new UpdateInfo(current, null, null, null, ex.Message, false);
            LastResult = result;
            return result;
        }
    }

    public async Task<UpdateInfo> DownloadAndInstallAsync(string? downloadUrl = null, IProgress<double>? progress = null, CancellationToken ct = default)
    {
        if (!Enabled) return Disabled();
        var info = LastResult ?? await CheckAsync(ct);
        if (info.Error is not null)
            return info with { Error = CoreText.Get("Update.CheckFailed", info.Error) };

        if (string.IsNullOrEmpty(info.DownloadUrl) && string.IsNullOrEmpty(downloadUrl))
            return info with { Error = CoreText.Get("Update.NoInstaller", InstallerAssetName) };

        var url = !string.IsNullOrEmpty(downloadUrl) ? downloadUrl : info.DownloadUrl;
        var dest = Path.Combine(
            Path.GetTempPath(),
            $"WSLCC-Setup-{info.LatestVersion ?? "latest"}.exe");

        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("WSLCC/" + info.CurrentVersion);
            using var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
            response.EnsureSuccessStatusCode();
            var total = response.Content.Headers.ContentLength ?? -1;
            await using var source = await response.Content.ReadAsStreamAsync(ct);
            // Closed before the start below: Windows does not run a file that is still open for writing.
            await using (var target = File.Create(dest))
            {
                var buffer = new byte[81920];
                long readTotal = 0;
                int read;
                while ((read = await source.ReadAsync(buffer, ct)) > 0)
                {
                    await target.WriteAsync(buffer.AsMemory(0, read), ct);
                    readTotal += read;
                    if (total > 0)
                        progress?.Report((double)readTotal / total);
                }
            }

            var psi = new ProcessStartInfo
            {
                FileName = dest,
                Arguments = "/SILENT /SP- /NORESTART",
                UseShellExecute = true,
                WorkingDirectory = Path.GetTempPath(),
            };
            Process.Start(psi);

            return info with { Error = null };
        }
        catch (Exception ex)
        {
            return info with { Error = CoreText.Get("Update.InstallFailed", ex.Message) };
        }
    }

    private static string GetCurrentVersion()
    {
        try
        {
            // The version of the app, not of this library: only the app project sets one.
            var version = (Assembly.GetEntryAssembly() ?? Assembly.GetExecutingAssembly()).GetName().Version;
            return version is null ? "0.0.0" : $"{version.Major}.{version.Minor}.{version.Build}";
        }
        catch
        {
            return "0.0.0";
        }
    }
}