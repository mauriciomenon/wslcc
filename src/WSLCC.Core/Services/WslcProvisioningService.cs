using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using WSLCC.Core.Cli;

namespace WSLCC.Core.Services;

public enum WslcLifecycleStage
{
    Unknown,
    NotInstalled,
    Installing,
    RebootRequired,
    Installed,
    Running,
    Degraded,
}

public enum WslcHostingMode
{
    ManageInstalled,
    FullHosting,
}

public sealed record WslcFeatureState(string FeatureName, string DisplayName, bool Enabled, bool RebootPending);

public sealed record WslcHealthReport(
    bool PackagePresent,
    bool ComponentsReady,
    bool SessionManagerReachable,
    bool DataPlaneResponsive,
    string Summary);

public sealed record WslcProvisioningState(
    WslcLifecycleStage Stage,
    string? InstalledVersion,
    string? LatestVersion,
    bool HasUpdate,
    bool RebootRequired,
    IReadOnlyList<WslcFeatureState> Features,
    WslcHealthReport Health);

public sealed record ProvisioningResult(bool Success, string Message, bool RebootRequired);

public interface IWslcProvisioningService
{
    Task<WslcProvisioningState> GetStateAsync(CancellationToken ct = default);

    Task<WslcProvisioningState> GetStateAsync(bool includeLatestVersion, CancellationToken ct = default);

    Task<ProvisioningResult> InstallAsync(bool enableComponents, IProgress<string>? progress = null, CancellationToken ct = default);

    Task<ProvisioningResult> UpgradeAsync(IProgress<string>? progress = null, CancellationToken ct = default);

    Task<ProvisioningResult> UninstallAsync(bool removeData, IProgress<string>? progress = null, CancellationToken ct = default);

    Task<ProvisioningResult> EnableComponentsAsync(IProgress<string>? progress = null, CancellationToken ct = default);

    Task<WslcHealthReport> DiagnoseHealthAsync(CancellationToken ct = default);
}

public sealed partial class WslcProvisioningService : IWslcProvisioningService
{
    private const string VmPlatformFeature = "VirtualMachinePlatform";
    private const string WslFeature = "Microsoft-Windows-Subsystem-Linux";

    // msiexec and dism end with this code when the change needs a restart to take effect.
    private const int RebootRequiredExitCode = 3010;

    private const string UninstallKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";
    private const string WslProductName = "Windows Subsystem for Linux";

    // "O=Microsoft Corporation" as a whole part of the signer's name, not as the start of a longer name.
    internal const string MsiSignerPattern = "(^|, )O=Microsoft Corporation(, |$)";

    // wslc answers a probe in a fraction of a second; a session that hangs never answers.
    private static readonly TimeSpan ClientProbeTimeout = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan DataPlaneProbeTimeout = TimeSpan.FromSeconds(2);

    private static readonly TimeSpan MsiDownloadTimeout = TimeSpan.FromMinutes(15);

    private static readonly string WindowsDirectory = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
    private static readonly string PendingXmlPath = Path.Combine(WindowsDirectory, "WinSxS", "pending.xml");

    // A process that is not elevated cannot change a file an elevated one creates here.
    private static readonly string MsiStagingDirectory = Path.Combine(WindowsDirectory, "Temp");

    private readonly WslcRunner _runner;
    private readonly IElevatedRunner _elevated;
    private readonly IWslcInstallService _install;
    private readonly IWslcSettingsFileService _settingsFile;
    private readonly IWslcCapabilities _capabilities;
    private IReadOnlyList<WslcFeatureState>? _enabledFeatures;

    // Tests replace the WMI query, which takes 2 to 3 seconds.
    internal Func<CancellationToken, Task<IReadOnlyList<WslcFeatureState>>> QueryFeatures { get; init; } = QueryFeaturesAsync;

    // Tests answer for the registry of this machine.
    internal Func<string?> FindProductCode { get; init; } = FindWslProductCode;

    public WslcProvisioningService(
        WslcRunner runner, IElevatedRunner elevated, IWslcInstallService install, IWslcSettingsFileService settingsFile,
        IWslcCapabilities capabilities)
    {
        _runner = runner;
        _elevated = elevated;
        _install = install;
        _settingsFile = settingsFile;
        _capabilities = capabilities;
    }

    public async Task<WslcProvisioningState> GetStateAsync(CancellationToken ct = default)
        => await GetStateAsync(includeLatestVersion: true, ct).ConfigureAwait(false);

    /// <summary>
    /// 读取托管状态。<paramref name="includeLatestVersion"/> 为 false 时跳过
    /// GitHub 网络请求，只做本地探测（组件状态、wslc 版本、健康检查），
    /// 用于设置页打开这类需要快速返回的场景。
    /// </summary>
    public async Task<WslcProvisioningState> GetStateAsync(bool includeLatestVersion, CancellationToken ct = default)
    {
        // 三段探测相互独立且全部放在后台线程并行执行，避免阻塞 UI 线程，
        // 同时只做一次 WMI 查询，把总耗时从「串行求和」压到「并行取最大」。
        var featuresTask = ReadFeaturesAsync(ct);
        var runtimeTask = ProbeWslcRuntimeAsync(ct);
        var versionTask = ReadInstalledVersionAsync(ct);

        await Task.WhenAll(featuresTask, runtimeTask, versionTask).ConfigureAwait(false);

        var features = await featuresTask.ConfigureAwait(false);
        var runtime = await runtimeTask.ConfigureAwait(false);
        var installed = await versionTask.ConfigureAwait(false);

        var componentsReady = features.All(f => f.Enabled);
        var health = new WslcHealthReport(
            runtime.PackagePresent,
            componentsReady,
            runtime.SessionManagerReachable,
            runtime.DataPlaneResponsive,
            runtime.Summary);

        string? latest = null;
        if (includeLatestVersion)
        {
            (latest, _) = await _install.GetLatestVersionAsync(ct).ConfigureAwait(false);
        }

        var hasUpdate = installed is not null
            && latest is not null
            && Version.TryParse(installed, out var current)
            && Version.TryParse(latest, out var newest)
            && newest > current;

        var rebootPending = features.Any(f => f.RebootPending) || IsRebootPending();

        var stage = DetermineStage(health, rebootPending, installed);

        // A session that answers needs no restart, whatever else on the machine waits for one.
        return new WslcProvisioningState(
            stage, installed, latest, hasUpdate, rebootPending && stage != WslcLifecycleStage.Running, features, health);
    }

    private async Task<string?> ReadInstalledVersionAsync(CancellationToken ct)
    {
        try
        {
            using var versionCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            versionCts.CancelAfter(ClientProbeTimeout);
            var json = await _runner.RunAsync(
                ["version", "--format", "json"],
                new WslcRunner.RunOptions(CheckOutputForErrors: false), versionCts.Token).ConfigureAwait(false);
            return ParseClientVersion(json);
        }
        catch
        {
            return null;
        }
    }

    internal static WslcLifecycleStage DetermineStage(WslcHealthReport health, bool rebootPending, string? installed)
    {
        if (!health.PackagePresent) return WslcLifecycleStage.NotInstalled;
        // Windows Update also sets the restart markers: they count only while the session does not answer.
        if (rebootPending && !(health.SessionManagerReachable && health.DataPlaneResponsive))
            return WslcLifecycleStage.RebootRequired;
        if (!health.ComponentsReady) return WslcLifecycleStage.Degraded;
        if (installed is null) return WslcLifecycleStage.Degraded;
        if (!health.SessionManagerReachable) return WslcLifecycleStage.Installed;
        return health.DataPlaneResponsive ? WslcLifecycleStage.Running : WslcLifecycleStage.Degraded;
    }

    public async Task<WslcHealthReport> DiagnoseHealthAsync(CancellationToken ct = default)
    {
        var featuresTask = ReadFeaturesAsync(ct);
        var runtimeTask = ProbeWslcRuntimeAsync(ct);
        await Task.WhenAll(featuresTask, runtimeTask).ConfigureAwait(false);

        var components = await featuresTask.ConfigureAwait(false);
        var runtime = await runtimeTask.ConfigureAwait(false);
        return new WslcHealthReport(
            runtime.PackagePresent,
            components.All(f => f.Enabled),
            runtime.SessionManagerReachable,
            runtime.DataPlaneResponsive,
            runtime.Summary);
    }

    private sealed record WslcRuntimeProbe(
        bool PackagePresent,
        bool SessionManagerReachable,
        bool DataPlaneResponsive,
        string Summary);

    private async Task<WslcRuntimeProbe> ProbeWslcRuntimeAsync(CancellationToken ct)
    {
        var packagePresent = await Task.Run(() => WslcRunner.FindExecutable() is not null, ct).ConfigureAwait(false);
        if (!packagePresent)
        {
            return new WslcRuntimeProbe(false, false, false, CoreText.Get("Provision.NotInstalled"));
        }

        var sessionManagerReachable = false;
        var dataPlaneResponsive = false;

        try
        {
            using var infoCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            infoCts.CancelAfter(ClientProbeTimeout);
            var info = await _runner.RunAsync(
                ["info", "--format", "json"],
                new WslcRunner.RunOptions(CheckOutputForErrors: false), infoCts.Token).ConfigureAwait(false);
            sessionManagerReachable = info.Contains("\"Server\"", StringComparison.Ordinal);
        }
        catch
        {
            sessionManagerReachable = false;
        }

        // 官方实现：info --format json 在会话服务不可达时整条命令失败，
        // 因此「info 成功但数据面命令失败」是会话虚拟机残留的可靠信号。
        // 这里用短超时探测，避免僵尸会话状态下卡住。
        if (sessionManagerReachable)
        {
            dataPlaneResponsive = await SucceedsAsync(
                ["list", "--format", "json"], DataPlaneProbeTimeout, ct).ConfigureAwait(false);
        }

        var summary = (sessionManagerReachable, dataPlaneResponsive) switch
        {
            (true, true) => CoreText.Get("Provision.Healthy"),
            (true, false) => CoreText.Get("Provision.DataPlaneDown"),
            (false, _) => CoreText.Get("Provision.ManagerDown"),
        };

        return new WslcRuntimeProbe(true, sessionManagerReachable, dataPlaneResponsive, summary);
    }

    /// <summary>True when wslc ends the command with exit code 0 inside the time limit.</summary>
    internal async Task<bool> SucceedsAsync(IReadOnlyList<string> args, TimeSpan limit, CancellationToken ct)
    {
        using var limitCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limitCts.CancelAfter(limit);
        try
        {
            // The exit code decides: run as a probe, RunAsync also returns the output of a command that failed.
            return await _runner.StreamLinesAsync(args, static _ => { }, static _ => { }, limitCts.Token).ConfigureAwait(false)
                == WslcRunner.SuccessExitCode;
        }
        catch
        {
            return false;
        }
    }

    // These commands replace or remove wslc, and not only when the exit code is 0 (3010, a timeout):
    // what is cached about wslc is void after any of them.
    private async Task<ElevatedResult> RunInstallerAsync(Task<ElevatedResult> installer)
    {
        try
        {
            return await installer.ConfigureAwait(false);
        }
        finally
        {
            _capabilities.Invalidate();
        }
    }

    // The program did not run to its end (refused prompt, timeout, no start): the next attempt would only open another prompt.
    private static bool EndsChain(ElevatedResult result) => result.Failure != ElevatedFailure.None;

    // Null when the installer failed. With 3010 it did its work and Windows asks for a restart: the next attempt of the
    // chain would install the same thing again.
    private static ProvisioningResult? Finished(ElevatedResult result, string done)
        => result.ExitCode switch
        {
            0 => new ProvisioningResult(true, done, false),
            RebootRequiredExitCode => new ProvisioningResult(true, $"{done} {CoreText.Get("Provision.UninstalledRestart")}", true),
            _ => null,
        };

    public async Task<ProvisioningResult> InstallAsync(
        bool enableComponents, IProgress<string>? progress = null, CancellationToken ct = default)
    {
        if (enableComponents)
        {
            var components = await EnableComponentsAsync(progress, ct).ConfigureAwait(false);
            if (!components.Success) return components;
            if (components.RebootRequired)
                return new ProvisioningResult(true, CoreText.Get("Provision.ComponentsOnRestart"), true);
        }

        progress?.Report(CoreText.Get("Provision.Installing"));
        var result = await RunInstallerAsync(_elevated.RunAsync(
            SystemPrograms.Wsl, ["--install", "--no-distribution", "--no-launch"], ct)).ConfigureAwait(false);

        if (Finished(result, CoreText.Get("Provision.Installed")) is { } installed) return installed;
        if (EndsChain(result)) return new ProvisioningResult(false, result.Output, false);

        progress?.Report(CoreText.Get("Provision.InstallRetryWeb"));
        var webRetry = await RunInstallerAsync(_elevated.RunAsync(
            SystemPrograms.Wsl, ["--install", "--no-distribution", "--no-launch", "--web-download"], ct)).ConfigureAwait(false);
        if (Finished(webRetry, CoreText.Get("Provision.InstalledWeb")) is { } installedFromWeb) return installedFromWeb;
        if (EndsChain(webRetry)) return new ProvisioningResult(false, webRetry.Output, false);

        progress?.Report(CoreText.Get("Provision.InstallMsiFallback"));
        var fallback = await InstallFromMsiAsync(progress, ct).ConfigureAwait(false);
        if (fallback.Success) return fallback;

        return new ProvisioningResult(false,
            CoreText.Get("Provision.InstallFailed", Truncate(result.Output), Truncate(fallback.Message)), false);
    }

    private async Task<ProvisioningResult> InstallFromMsiAsync(IProgress<string>? progress, CancellationToken ct)
    {
        var (version, _) = await _install.GetLatestVersionAsync(ct).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(version))
            return new ProvisioningResult(false, CoreText.Get("Provision.NoVersion"), false);

        var fileName = MsiFileName(version, RuntimeInformation.OSArchitecture);
        var url = $"https://github.com/microsoft/WSL/releases/download/{version}/{fileName}";
        var target = Path.Combine(Path.GetTempPath(), fileName);
        try
        {
            return await DownloadAndInstallMsiAsync(version, url, target, progress, ct).ConfigureAwait(false);
        }
        finally
        {
            // Deleted here and not by the elevated script: an administrator must not delete a path the user controls.
            ElevatedRunner.TryDelete(target);
        }
    }

    private async Task<ProvisioningResult> DownloadAndInstallMsiAsync(
        string version, string url, string target, IProgress<string>? progress, CancellationToken ct)
    {
        progress?.Report(CoreText.Get("Provision.DownloadingMsi", version));
        try
        {
            // HttpClient.Timeout ends when the headers arrive: the body needs a limit of its own.
            using var downloadCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            downloadCts.CancelAfter(MsiDownloadTimeout);
            using var http = new HttpClient { Timeout = MsiDownloadTimeout };
            http.DefaultRequestHeaders.UserAgent.ParseAdd(WslcInstallService.UserAgent);
            using var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, downloadCts.Token).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            await using var source = await response.Content.ReadAsStreamAsync(downloadCts.Token).ConfigureAwait(false);
            await using var targetStream = File.Create(target);
            await source.CopyToAsync(targetStream, downloadCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return new ProvisioningResult(false,
                CoreText.Get("Provision.DownloadMsiTimedOut", MsiDownloadTimeout.TotalMinutes), false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new ProvisioningResult(false, CoreText.Get("Provision.DownloadMsiFailed", ex.Message), false);
        }

        progress?.Report(CoreText.Get("Provision.InstallingMsi"));
        var result = await RunInstallerAsync(_elevated.RunScriptAsync(
            BuildMsiInstallScript(target, MsiStagingDirectory, SystemPrograms.MsiExec), ct)).ConfigureAwait(false);

        if (result.ExitCode is 0 or RebootRequiredExitCode)
        {
            var reboot = result.ExitCode == RebootRequiredExitCode;
            return new ProvisioningResult(true,
                reboot ? CoreText.Get("Provision.MsiInstalledRestart") : CoreText.Get("Provision.MsiInstalled"), reboot);
        }

        return new ProvisioningResult(false, CoreText.Get("Provision.MsiFailed", result.ExitCode, Truncate(result.Output)), false);
    }

    public async Task<ProvisioningResult> UpgradeAsync(IProgress<string>? progress = null, CancellationToken ct = default)
    {
        progress?.Report(CoreText.Get("Provision.Updating"));
        var result = await RunInstallerAsync(_elevated.RunAsync(SystemPrograms.Wsl, ["--update"], ct)).ConfigureAwait(false);
        if (Finished(result, CoreText.Get("Provision.Updated")) is { } updated) return updated;
        if (EndsChain(result)) return new ProvisioningResult(false, result.Output, false);

        progress?.Report(CoreText.Get("Provision.UpdateRetryWeb"));
        var webRetry = await RunInstallerAsync(
            _elevated.RunAsync(SystemPrograms.Wsl, ["--update", "--web-download"], ct)).ConfigureAwait(false);
        if (Finished(webRetry, CoreText.Get("Provision.UpdatedWeb")) is { } updatedFromWeb) return updatedFromWeb;
        if (EndsChain(webRetry)) return new ProvisioningResult(false, webRetry.Output, false);

        progress?.Report(CoreText.Get("Provision.UpdateMsiFallback"));
        var fallback = await InstallFromMsiAsync(progress, ct).ConfigureAwait(false);
        if (fallback.Success) return fallback;

        return new ProvisioningResult(false,
            CoreText.Get("Provision.UpdateFailed", Truncate(result.Output), Truncate(fallback.Message)), false);
    }

    public async Task<ProvisioningResult> UninstallAsync(
        bool removeData, IProgress<string>? progress = null, CancellationToken ct = default)
    {
        progress?.Report(CoreText.Get("Provision.StoppingSessions"));
        try
        {
            await _runner.RunAsync(
                ["system", "session", "terminate"],
                new WslcRunner.RunOptions(CheckOutputForErrors: false), ct).ConfigureAwait(false);
        }
        catch
        {
        }

        progress?.Report(CoreText.Get("Provision.Uninstalling"));
        var result = await RunInstallerAsync(_elevated.RunAsync(SystemPrograms.Wsl, ["--uninstall"], ct)).ConfigureAwait(false);
        if (EndsChain(result)) return new ProvisioningResult(false, result.Output, false);

        var detail = string.Empty;
        // wsl --uninstall that asks for a restart has removed the package: msiexec is not asked a second time.
        var reboot = result.ExitCode == RebootRequiredExitCode;
        if (!result.Success && !reboot)
        {
            // MSI 安装的 WSL 没有 wsl --uninstall 路径，按注册表卸载项走 msiexec。
            progress?.Report(CoreText.Get("Provision.UninstallMsiFallback"));
            var productCode = FindProductCode();
            if (productCode is null)
                return new ProvisioningResult(false, CoreText.Get("Provision.UninstallFailed", Truncate(result.Output)), false);

            var msi = await RunInstallerAsync(_elevated.RunAsync(
                SystemPrograms.MsiExec, ["/x", productCode, "/qn", "/norestart"], ct)).ConfigureAwait(false);
            reboot = msi.ExitCode == RebootRequiredExitCode;
            if (!msi.Success && !reboot)
                return new ProvisioningResult(false, CoreText.Get("Provision.UninstallFailed",
                    Truncate(msi.Output) + CoreText.Get("Provision.DetailMsiExitCode", msi.ExitCode)), false);
            detail = CoreText.Get("Provision.DetailMsi");
        }

        var restart = reboot ? " " + CoreText.Get("Provision.UninstalledRestart") : string.Empty;
        if (removeData)
        {
            progress?.Report(CoreText.Get("Provision.DeletingData"));
            var (removed, failed) = RemoveDataDirectories(_settingsFile);
            var message = removed.Count == 0
                ? CoreText.Get("Provision.Uninstalled", detail)
                : CoreText.Get("Provision.UninstalledDataDeleted", detail, string.Join(", ", removed));
            if (failed.Count > 0) message += " " + CoreText.Get("Provision.DataNotDeleted", string.Join("; ", failed));
            // The data was part of the request: what stayed on the disk is an error, and the message says that wslc is gone.
            return new ProvisioningResult(failed.Count == 0, message + restart, reboot);
        }

        return new ProvisioningResult(true, CoreText.Get("Provision.UninstalledDataKept", detail) + restart, reboot);
    }

    // Any user can read this key: no UAC prompt just to look the code up.
    private static string? FindWslProductCode()
    {
        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
            using var products = machine.OpenSubKey(UninstallKey);
            if (products is null) continue;
            foreach (var code in products.GetSubKeyNames().Where(name => name.StartsWith('{') && name.EndsWith('}')))
            {
                using var product = products.OpenSubKey(code);
                if (product?.GetValue("DisplayName") as string == WslProductName) return code;
            }
        }
        return null;
    }

    /// <summary>The name of the installer in a WSL release: wsl.2.6.1.0.x64.msi.</summary>
    internal static string MsiFileName(string version, Architecture architecture)
        => $"wsl.{version}.0.{(architecture == Architecture.Arm64 ? "arm64" : "x64")}.msi";

    /// <summary>
    /// The elevated script that installs a downloaded MSI. The download sits in a folder any program of the user
    /// can write to, so the script checks and installs a copy that only an administrator can change. Modules load
    /// from the Windows folder only: a module folder of the user must not run elevated.
    /// </summary>
    internal static string BuildMsiInstallScript(string msiPath, string stagingDirectory, string installer)
        => $$"""
            $ErrorActionPreference = 'Stop'
            $env:PSModulePath = "$PSHOME\Modules"
            $code = 1
            $copy = Join-Path {{ElevatedRunner.Quote(stagingDirectory)}} ('wslcc-' + [guid]::NewGuid().ToString('N') + '.msi')
            try {
                Copy-Item -LiteralPath {{ElevatedRunner.Quote(msiPath)}} -Destination $copy
                $signature = Get-AuthenticodeSignature -LiteralPath $copy
                if ($signature.Status -ne 'Valid' -or $signature.SignerCertificate.Subject -notmatch {{ElevatedRunner.Quote(MsiSignerPattern)}}) {
                    Write-Output ({{ElevatedRunner.Quote(CoreText.Get("Provision.MsiNotSigned"))}} -f $signature.Status)
                } else {
                    & {{ElevatedRunner.Quote(installer)}} /i $copy /qn /norestart | Out-Null
                    $code = $LASTEXITCODE
                }
            } catch {
                Write-Output "$_"
            } finally {
                Remove-Item -LiteralPath $copy -Force -ErrorAction SilentlyContinue
            }
            exit $code
            """;

    public async Task<ProvisioningResult> EnableComponentsAsync(
        IProgress<string>? progress = null, CancellationToken ct = default)
    {
        var features = await ReadFeaturesAsync(ct).ConfigureAwait(false);
        var disabled = features.Where(f => !f.Enabled).Select(f => f.FeatureName).ToList();
        if (disabled.Count == 0)
            return new ProvisioningResult(true, CoreText.Get("Provision.ComponentsAlreadyOn"), IsRebootPending());

        progress?.Report(CoreText.Get("Provision.EnablingComponents", string.Join(", ", disabled)));
        var args = new List<string> { "/online", "/enable-feature" };
        foreach (var feature in disabled)
        {
            args.Add("/featurename:" + feature);
        }
        args.Add("/all");
        args.Add("/norestart");

        var result = await _elevated.RunAsync(SystemPrograms.Dism, args, ct).ConfigureAwait(false);
        var reboot = result.ExitCode == RebootRequiredExitCode || IsRebootPending();
        if (result.ExitCode is 0 or RebootRequiredExitCode)
            return new ProvisioningResult(true,
                reboot ? CoreText.Get("Provision.ComponentsRestart") : CoreText.Get("Provision.ComponentsOn"), reboot);

        return new ProvisioningResult(false, CoreText.Get("Provision.EnableFailed", result.ExitCode, Truncate(result.Output)), false);
    }

    private static (string FeatureName, string FallbackDisplay)[] TrackedFeatures =>
    [
        (VmPlatformFeature, CoreText.Get("Provision.FeatureVmPlatform")),
        (WslFeature, CoreText.Get("Provision.FeatureWsl")),
    ];

    // Kept only when both are on: a component that is off can be turned on while the app runs.
    private async Task<IReadOnlyList<WslcFeatureState>> ReadFeaturesAsync(CancellationToken ct)
    {
        if (_enabledFeatures is { } known) return known;
        var features = await QueryFeatures(ct).ConfigureAwait(false);
        if (features.All(f => f.Enabled)) _enabledFeatures = features;
        return features;
    }

    /// <summary>
    /// 查询系统组件状态。
    /// 关键：走 WMI（Win32_OptionalFeature），非提权即可读；
    /// 必须放在 Task.Run 后台线程中并合并为单次 WMI 查询，防止阻塞 UI 线程。
    /// </summary>
    private static Task<IReadOnlyList<WslcFeatureState>> QueryFeaturesAsync(CancellationToken ct)
        => Task.Run<IReadOnlyList<WslcFeatureState>>(() =>
        {
            ct.ThrowIfCancellationRequested();
            var found = new Dictionary<string, WslcFeatureState>(StringComparer.OrdinalIgnoreCase);
            try
            {
                var where = string.Join(" OR ", TrackedFeatures.Select(f => $"Name = '{f.FeatureName}'"));
                using var searcher = new System.Management.ManagementObjectSearcher(
                    $"SELECT Name, Caption, InstallState FROM Win32_OptionalFeature WHERE {where}");
                foreach (var item in searcher.Get())
                {
                    ct.ThrowIfCancellationRequested();
                    using var obj = item as System.Management.ManagementObject;
                    if (obj is null) continue;
                    var name = obj["Name"]?.ToString();
                    if (string.IsNullOrWhiteSpace(name)) continue;

                    // InstallState: 1=Enabled, 2=Disabled, 3=Absent, 4=Unknown
                    var state = obj["InstallState"] is { } raw && int.TryParse(raw.ToString(), out var code) ? code : 4;
                    var enabled = state == 1;
                    var display = obj["Caption"]?.ToString();
                    var fallback = TrackedFeatures.FirstOrDefault(f => f.FeatureName.Equals(name, StringComparison.OrdinalIgnoreCase)).FallbackDisplay ?? name;
                    if (string.IsNullOrWhiteSpace(display)) display = fallback;
                    found[name] = new WslcFeatureState(name, display!, enabled, false);
                }
            }
            catch
            {
            }

            var features = new List<WslcFeatureState>(TrackedFeatures.Length);
            foreach (var (featureName, fallbackDisplay) in TrackedFeatures)
            {
                features.Add(found.TryGetValue(featureName, out var state)
                    ? state
                    : new WslcFeatureState(featureName, fallbackDisplay, false, false));
            }
            return features;
        }, ct);

    private static bool IsRebootPending()
    {
        try
        {
            // 只看与系统组件/更新相关的标记。
            // PendingFileRenameOperations 常被第三方安装器（如 EdgeUpdate）写入，
            // 据此判定「需要重启」会误报，故不纳入。
            if (File.Exists(PendingXmlPath)) return true;

            if (Microsoft.Win32.Registry.GetValue(
                    @"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\RebootPending",
                    null, null) is not null) return true;

            if (Microsoft.Win32.Registry.GetValue(
                    @"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\RebootInProgress",
                    null, null) is not null) return true;

            if (Microsoft.Win32.Registry.GetValue(
                    @"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate\Auto Update\RebootRequired",
                    null, null) is not null) return true;
        }
        catch
        {
        }
        return false;
    }

    internal static (IReadOnlyList<string> Removed, IReadOnlyList<string> Failed) RemoveDataDirectories(IWslcSettingsFileService settingsFile)
    {
        var removed = new List<string>();
        var failed = new List<string>();

        // 自定义 storagePath 时数据在 <storagePath>\wslc；绝不能删到 %LOCALAPPDATA% 或盘符根。
        var candidates = WslcStorageLocations.Resolve(settingsFile.Read().StoragePath)
            .Where((path, index) => index == 0 || IsSafeToDelete(path));

        foreach (var path in candidates)
        {
            try
            {
                if (!Directory.Exists(path)) continue;
                var info = new DirectoryInfo(path);
                if (info.Attributes.HasFlag(FileAttributes.ReparsePoint))
                {
                    info.Delete();
                    removed.Add(path);
                    continue;
                }
                info.Delete(recursive: true);
                removed.Add(path);
            }
            catch (Exception ex)
            {
                failed.Add($"{path} ({ex.Message})");
            }
        }
        return (removed, failed);
    }

    private static bool IsSafeToDelete(string path)
    {
        try
        {
            var full = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar);
            if (full.Length == 0) return false;

            var parent = Path.GetDirectoryName(full);
            if (string.IsNullOrEmpty(parent)) return false;

            var root = Path.GetPathRoot(full);
            if (!string.IsNullOrEmpty(root)
                && string.Equals(full, root.TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase))
                return false;

            foreach (var special in new[]
            {
                Environment.SpecialFolder.LocalApplicationData,
                Environment.SpecialFolder.ApplicationData,
                Environment.SpecialFolder.UserProfile,
                Environment.SpecialFolder.Windows,
            })
            {
                var value = Environment.GetFolderPath(special);
                if (!string.IsNullOrEmpty(value)
                    && string.Equals(full, Path.GetFullPath(value).TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase))
                    return false;
            }

            return true;
        }
        catch
        {
            return false;
        }
    }

    private static string? ParseClientVersion(string json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("Client", out var client)
                && client.TryGetProperty("Version", out var version))
                return version.GetString();
        }
        catch
        {
        }
        return null;
    }

    private static string Truncate(string text, int max = 300)
    {
        text = text.Trim();
        if (text.Length == 0) return CoreText.Get("Provision.NoOutput");
        return text.Length <= max ? text : text[..max] + "…";
    }
}
