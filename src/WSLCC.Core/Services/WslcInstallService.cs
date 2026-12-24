using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;
using WSLCC.Core.Cli;

namespace WSLCC.Core.Services;

public sealed record WslcInstallInfo(
    string? CurrentWslcVersion,
    string? LatestWslVersion,
    string? Error)
{
    public bool WslcInstalled => !string.IsNullOrEmpty(CurrentWslcVersion);

    public bool HasUpdate
    {
        get
        {
            if (string.IsNullOrEmpty(CurrentWslcVersion) || string.IsNullOrEmpty(LatestWslVersion)) return false;
            var cur = Normalize(CurrentWslcVersion);
            var latest = Normalize(LatestWslVersion);
            return Version.TryParse(cur, out var cv) && Version.TryParse(latest, out var lv) && lv > cv;
        }
    }

    private static string Normalize(string v)
    {
        v = v.Trim();
        if (v.StartsWith('v')) v = v[1..];
        return v;
    }
}

public interface IWslcInstallService
{
    Task<WslcInstallInfo> GetStatusAsync(CancellationToken ct = default);

    /// <summary>The newest stable WSL release on GitHub. wslc is not called.</summary>
    Task<(string? Version, string? Error)> GetLatestVersionAsync(CancellationToken ct = default);

    Task<string> RunInstallOrUpgradeAsync();
}

public sealed class WslcInstallService : IWslcInstallService
{
    private const string WslReleasesApi = "https://api.github.com/repos/microsoft/WSL/releases?per_page=40";

    internal const string UserAgent = "WSLCC";

    private static readonly TimeSpan ReleasesTimeout = TimeSpan.FromSeconds(12);

    // wslc answers in a fraction of a second; a session that hangs would hang the status read with it.
    private static readonly TimeSpan InfoTimeout = TimeSpan.FromSeconds(10);

    private readonly WslcRunner _runner;

    public WslcInstallService(WslcRunner runner) => _runner = runner;

    public async Task<WslcInstallInfo> GetStatusAsync(CancellationToken ct = default)
    {
        string? current = null;
        try
        {
            using var infoCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            infoCts.CancelAfter(InfoTimeout);
            var json = await _runner.RunAsync(["info", "--format", "json"], ct: infoCts.Token);
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("Client", out var client)
                && client.TryGetProperty("Version", out var ver))
                current = ver.ValueKind == JsonValueKind.String ? ver.GetString() : null;
        }
        catch
        {
        }

        var (latest, error) = await GetLatestVersionAsync(ct);
        return new WslcInstallInfo(current, latest, error);
    }

    public async Task<(string? Version, string? Error)> GetLatestVersionAsync(CancellationToken ct = default)
    {
        string? latest = null;
        try
        {
            using var http = new HttpClient { Timeout = ReleasesTimeout };
            http.DefaultRequestHeaders.UserAgent.ParseAdd(UserAgent);
            var json = await http.GetStringAsync(WslReleasesApi, ct);
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind == JsonValueKind.Array)
            {
                foreach (var release in doc.RootElement.EnumerateArray())
                {
                    if (release.TryGetProperty("prerelease", out var pre) && pre.ValueKind == JsonValueKind.True)
                        continue;
                    if (!release.TryGetProperty("tag_name", out var tag)) continue;
                    var tagValue = tag.GetString();
                    if (string.IsNullOrWhiteSpace(tagValue)) continue;
                    var candidate = tagValue.TrimStart('v');
                    if (!Version.TryParse(candidate, out var candidateVersion)) continue;
                    if (latest is null || !Version.TryParse(latest, out var best) || candidateVersion > best)
                        latest = candidate;
                }
            }
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            return (latest, ex.Message);
        }

        return (latest, null);
    }

    // The start returns only when the UAC prompt is answered: on the caller's thread it would freeze the window.
    public Task<string> RunInstallOrUpgradeAsync() => Task.Run(StartInstallOrUpgrade);

    private static Task<string> StartInstallOrUpgrade()
    {
        var psi = new ProcessStartInfo
        {
            FileName = "wsl.exe",
            Arguments = "--update",
            UseShellExecute = true,
            Verb = "runas",
            WorkingDirectory = Environment.SystemDirectory,
        };
        try
        {
            using var process = Process.Start(psi);
            return Task.FromResult(
                process is null
                    ? "未能启动 wsl.exe，请手动打开 PowerShell（管理员）执行：wsl --update"
                    : "已弹窗请求管理员权限，wsl --update 将更新 WSL（含正式版 wslc 容器组件）。请在弹出的窗口中选择“是”。");
        }
        catch (Win32Exception)
        {
            return Task.FromResult("管理员权限被拒绝或 wsl.exe 不可用，可手动执行：wsl --update");
        }
    }
}
