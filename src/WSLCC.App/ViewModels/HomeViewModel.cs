using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using WSLCC.Core.Models;
using WSLCC.Core.Services;
using WSLCC_App;

namespace WSLCC.App.ViewModels;

public partial class HomeViewModel : ObservableObject
{
    private static readonly TimeSpan SessionReadyTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan SessionPollInterval = TimeSpan.FromSeconds(2);

    private readonly WslcHost _host;

    [ObservableProperty]
    public partial bool IsLoading { get; set; }

    [ObservableProperty]
    public partial bool IsSessionBusy { get; set; }

    [ObservableProperty]
    public partial string WslcVersion { get; set; }

    [ObservableProperty]
    public partial string KernelVersion { get; set; }

    [ObservableProperty]
    public partial string WindowsVersion { get; set; }

    [ObservableProperty]
    public partial string SettingsFile { get; set; }

    [ObservableProperty]
    public partial string SessionManagerVersion { get; set; }

    [ObservableProperty]
    public partial string ActiveSessions { get; set; }

    [ObservableProperty]
    public partial string MissingComponents { get; set; }

    [ObservableProperty]
    public partial string ApiStatus { get; set; }

    [ObservableProperty]
    public partial string ImagesCount { get; set; }

    [ObservableProperty]
    public partial string ContainersCount { get; set; }

    [ObservableProperty]
    public partial string RunningContainersCount { get; set; }

    [ObservableProperty]
    public partial string StoppedContainersCount { get; set; }

    [ObservableProperty]
    public partial string QuotaCpu { get; set; }

    [ObservableProperty]
    public partial string QuotaMemory { get; set; }

    [ObservableProperty]
    public partial string QuotaStorage { get; set; }

    [ObservableProperty]
    public partial string TodayText { get; set; }

    [ObservableProperty]
    public partial string ErrorMessage { get; set; }

    [ObservableProperty]
    public partial bool HasError { get; set; }

    [ObservableProperty]
    public partial string StatusMessage { get; set; }

    [ObservableProperty]
    public partial bool HasStatus { get; set; }

    [ObservableProperty]
    public partial string NetworkWarningText { get; set; }

    [ObservableProperty]
    public partial bool HasNetworkWarning { get; set; }

    [ObservableProperty]
    public partial string DatabasePath { get; set; }

    [ObservableProperty]
    public partial string AuditCount { get; set; }

    [ObservableProperty]
    public partial string PullCount { get; set; }

    [ObservableProperty]
    public partial string SnapshotCount { get; set; }

    public ObservableCollection<WslcSessionInfo> SessionList { get; } = new();

    public ObservableCollection<VmUsageViewModel> VirtualMachines { get; } = new();

    /// <summary>The containers and distributions that run, the one with the most memory first.</summary>
    public ObservableCollection<UsageRowViewModel> UsageRows { get; } = new();

    [ObservableProperty]
    public partial bool IsMeasuring { get; set; }

    /// <summary>When the use was measured, or that it is being measured.</summary>
    [ObservableProperty]
    public partial string UsageCaption { get; set; }

    [ObservableProperty]
    public partial bool HasUsageRows { get; set; }

    [ObservableProperty]
    public partial bool HasNothingRunning { get; set; }

    [ObservableProperty]
    public partial string UsageError { get; set; }

    [ObservableProperty]
    public partial bool HasUsageError { get; set; }

    [ObservableProperty]
    public partial bool HasGuidance { get; set; }

    public ObservableCollection<string> GuidanceSteps { get; } = new();

    public string ContainerDetailText
        => L.GetFormat("Home.ContainerDetail", RunningContainersCount, StoppedContainersCount);

    partial void OnRunningContainersCountChanged(string value)
        => OnPropertyChanged(nameof(ContainerDetailText));

    partial void OnStoppedContainersCountChanged(string value)
        => OnPropertyChanged(nameof(ContainerDetailText));

    public HomeViewModel(WslcHost host)
    {
        _host = host;
        WslcVersion = "-";
        KernelVersion = "-";
        WindowsVersion = "-";
        SettingsFile = "-";
        SessionManagerVersion = "-";
        ActiveSessions = "-";
        MissingComponents = L.Get("Home.Unknown");
        ApiStatus = "-";
        ImagesCount = "-";
        ContainersCount = "-";
        RunningContainersCount = "-";
        StoppedContainersCount = "-";
        QuotaCpu = "-";
        QuotaMemory = "-";
        QuotaStorage = "-";
        TodayText = L.GetFormat("Home.TodayText", DateTime.Today);
        DatabasePath = "-";
        AuditCount = "-";
        PullCount = "-";
        SnapshotCount = "-";
        UsageCaption = string.Empty;
        UsageError = string.Empty;
        RefreshCommand = new AsyncRelayCommand(LoadAsync);
    }

    public AsyncRelayCommand RefreshCommand { get; }

    public async Task LoadAsync()
    {
        IsLoading = true;
        HasError = false;
        HasGuidance = false;
        HasStatus = false;
        HasNetworkWarning = false;
        NetworkWarningText = "";
        StatusMessage = "";
        try
        {
            var info = await _host.Environment.GetEnvironmentAsync();
            if (info.Client is null && info.Server is null)
            {
                ErrorMessage = string.IsNullOrWhiteSpace(info.Error)
                    ? L.Get("Home.EnvUnavailable")
                    : L.Get("Home.EnvUnavailable") + Environment.NewLine + info.Error;
                HasError = true;
                BuildGuidance(ErrorMessage);
            }
            if (info.Client is { } client)
            {
                WslcVersion = client.Version;
                KernelVersion = client.KernelVersion;
                WindowsVersion = client.WindowsVersion;
                SettingsFile = client.SettingsFile;
            }
            if (info.Server is { } server)
            {
                SessionManagerVersion = server.SessionManagerVersion;
                ActiveSessions = server.Sessions.Count.ToString();
                SessionList.Clear();
                foreach (var s in server.Sessions)
                    SessionList.Add(s);
            }

            var componentsOk = info.MissingComponents.Count == 0;
            MissingComponents = componentsOk ? L.Get("Home.ComponentsReady") : string.Join(", ", info.MissingComponents);
            ApiStatus = info.ApiAvailable ? L.Get("Home.ApiStatusNative") : L.Get("Home.ApiStatusCli");

            DatabasePath = _host.Database.DatabasePath;
            AuditCount = (await _host.Audit.CountAsync()).ToString();
            PullCount = (await _host.History.CountPullsAsync()).ToString();
            SnapshotCount = (await _host.History.CountSnapshotsAsync()).ToString();
            var quota = await _host.System.GetResourceQuotaAsync();
            QuotaCpu = quota.Cpu ?? L.Get("Home.QuotaAllCores");
            QuotaMemory = quota.Memory ?? L.GetFormat("Home.QuotaHalfMemory", quota.DefaultMemoryGb);
            QuotaStorage = quota.Storage;

            await LoadCountsAsync();
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
            HasError = true;
            BuildGuidance(ex.Message);
        }
        finally
        {
            IsLoading = false;
        }
        // Takes some seconds: the rest of the page does not wait for it.
        _ = MeasureUsageAsync();
    }

    private async Task MeasureUsageAsync()
    {
        if (IsMeasuring) return;
        IsMeasuring = true;
        UsageCaption = L.Get("Usage.Measuring");
        try
        {
            var usage = await _host.Usage.GetOverviewAsync();
            VirtualMachines.Clear();
            if (usage.Distros is { } distros) VirtualMachines.Add(new VmUsageViewModel(L.Get("Usage.Distros"), distros));
            if (usage.Containers is { } containers) VirtualMachines.Add(new VmUsageViewModel(L.Get("Usage.Containers"), containers));
            UsageRows.Clear();
            foreach (var row in usage.Rows) UsageRows.Add(new UsageRowViewModel(row));
            HasUsageRows = UsageRows.Count > 0;
            HasNothingRunning = !HasUsageRows && usage.Error is null;
            UsageError = usage.Error ?? string.Empty;
            HasUsageError = usage.Error is not null;
            UsageCaption = L.GetFormat("Usage.MeasuredAt", DateTime.Now);
        }
        catch (Exception ex)
        {
            UsageCaption = string.Empty;
            UsageError = ex.Message;
            HasUsageError = true;
        }
        finally
        {
            IsMeasuring = false;
        }
    }

    private void BuildGuidance(string message)
    {
        GuidanceSteps.Clear();
        var text = message ?? "";
        var missingWslc = text.Contains("无法识别的命令", StringComparison.OrdinalIgnoreCase)
            || text.Contains("not recognized", StringComparison.OrdinalIgnoreCase)
            || text.Contains("not found", StringComparison.OrdinalIgnoreCase)
            || text.Contains("未找到 wslc", StringComparison.OrdinalIgnoreCase)
            || text.Contains("wslc.exe", StringComparison.OrdinalIgnoreCase);
        var networkIssue = text.Contains("网络", StringComparison.OrdinalIgnoreCase)
            || text.Contains("超时", StringComparison.OrdinalIgnoreCase)
            || text.Contains("timeout", StringComparison.OrdinalIgnoreCase)
            || text.Contains("拒绝", StringComparison.OrdinalIgnoreCase)
            || text.Contains("refused", StringComparison.OrdinalIgnoreCase)
            || text.Contains("E_UNEXPECTED", StringComparison.OrdinalIgnoreCase)
            || text.Contains("灾难性故障", StringComparison.OrdinalIgnoreCase)
            || text.Contains("catastrophic", StringComparison.OrdinalIgnoreCase);

        GuidanceSteps.Add(missingWslc
            ? L.Get("Home.GuidanceMissingWslc")
            : L.Get("Home.GuidanceConfirmWslc"));

        GuidanceSteps.Add(L.Get("Home.GuidanceStartSession"));

        var reparse = text.Contains("800701c0", StringComparison.OrdinalIgnoreCase)
            || text.Contains("不受信任的装入点", StringComparison.OrdinalIgnoreCase)
            || text.Contains("untrusted mount point", StringComparison.OrdinalIgnoreCase);
        if (reparse || WslcStorageLocations.DetectReparsePoints().Count > 0)
        {
            GuidanceSteps.Add(L.Get("Home.GuidanceReparse"));
        }

        if (networkIssue)
        {
            GuidanceSteps.Add(L.Get("Home.GuidanceNetwork"));
            var tunInterfaces = WslcNetworkDiagnostics.DetectProxyTunInterfaces();
            if (tunInterfaces.Count > 0)
            {
                HasNetworkWarning = true;
                NetworkWarningText = L.GetFormat("Home.NetworkWarning",
                    string.Join(L.Get("Home.NetworkInterfaceSeparator"), tunInterfaces));
                GuidanceSteps.Add(L.Get("Home.GuidanceTunMode"));
            }
            else
            {
                GuidanceSteps.Add(L.Get("Home.GuidanceTunFallback"));
            }
        }

        GuidanceSteps.Add(L.Get("Home.GuidanceRetry"));

        HasGuidance = true;
    }

    public Task TerminateSessionsAsync()
        => RunExclusiveAsync(async () =>
        {
            await _host.System.TerminateSessionsAsync();
            ShowNoSessions();
            return L.Get("Home.TerminateReady");
        });

    public Task StartSessionsAsync()
        => RunExclusiveAsync(() => StartSessionAndReloadAsync("Home.StartReady", "Home.StartSlow"));

    public Task RestartSessionsAsync()
        => RunExclusiveAsync(async () =>
        {
            // With no session to end, wslc fails, and the start below is all there is to do.
            if ((await _host.System.ListSessionsAsync()).Count > 0)
                await _host.System.TerminateSessionsAsync();
            return await StartSessionAndReloadAsync("Home.RestartReady", "Home.RestartRecovering");
        });

    /// <summary>
    /// Runs one operation on the sessions at a time; the three buttons share <see cref="IsSessionBusy"/>.
    /// The operation returns the text for the status bar.
    /// </summary>
    private async Task RunExclusiveAsync(Func<Task<string>> operation)
    {
        if (IsSessionBusy) return;
        IsSessionBusy = true;
        HasError = false;
        HasStatus = false;
        try
        {
            var done = await operation();
            // The page was read again at the end, and what failed there says more than "done".
            if (HasError) return;
            StatusMessage = done;
            HasStatus = true;
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
            HasError = true;
        }
        finally
        {
            IsSessionBusy = false;
        }
    }

    // 不调用 LoadAsync()，避免 wslc 命令立刻再次拉起 WSL 虚拟机。
    private void ShowNoSessions()
    {
        SessionList.Clear();
        ActiveSessions = "0";
        RunningContainersCount = "0";
        StoppedContainersCount = ContainersCount;
        // It asks which sessions run before anything else, and so starts none.
        _ = MeasureUsageAsync();
    }

    private async Task<string> StartSessionAndReloadAsync(string readyKey, string slowKey)
    {
        // 会话由容器命令隐式拉起：执行一次容器列表即会创建会话。
        await _host.Containers.ListAsync();
        return await ReloadWhenReadyAsync(readyKey, slowKey);
    }

    private async Task<string> ReloadWhenReadyAsync(string readyKey, string slowKey)
    {
        var ready = await WaitForSessionReadyAsync();
        await LoadAsync();
        return L.Get(ready ? readyKey : slowKey);
    }

    private async Task<bool> WaitForSessionReadyAsync()
    {
        var deadline = DateTime.UtcNow + SessionReadyTimeout;
        while (DateTime.UtcNow < deadline)
        {
            try
            {
                var env = await _host.Environment.GetEnvironmentAsync();
                if (env.Server is { Sessions.Count: > 0 })
                    return true;
            }
            catch
            {
            }
            await Task.Delay(SessionPollInterval);
        }
        return false;
    }

    private async Task LoadCountsAsync()
    {
        try
        {
            ImagesCount = (await _host.Images.ListAsync()).Count.ToString();
        }
        catch
        {
            ImagesCount = "-";
        }
        try
        {
            var containers = await _host.Containers.ListAsync();
            ContainersCount = containers.Count.ToString();
            RunningContainersCount = containers.Count(c => c.State.Equals("running", StringComparison.OrdinalIgnoreCase)).ToString();
            StoppedContainersCount = containers.Count(c => !c.State.Equals("running", StringComparison.OrdinalIgnoreCase)).ToString();
        }
        catch
        {
            ContainersCount = "-";
            RunningContainersCount = "-";
            StoppedContainersCount = "-";
        }
    }
}