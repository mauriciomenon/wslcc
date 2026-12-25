using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Xaml;
using WSLCC.Core.Cli;
using WSLCC.Core.Models;
using WSLCC.Core.Services;
using WSLCC_App;

namespace WSLCC.App.ViewModels;

public partial class ContainersViewModel : ObservableObject
{
    private readonly IWslcContainerService _containers;
    private readonly IWslcComposeService _compose;
    private readonly IWslcSettingsService _settings;
    private readonly IWslcHistoryService _history;
    private readonly IWslcPruneService _prune;
    private readonly DispatcherTimer _statsTimer;

    public ObservableCollection<ContainerItemViewModel> Containers { get; } = new();

    [ObservableProperty]
    public partial bool IsLoading { get; set; }

    [ObservableProperty]
    public partial string ErrorMessage { get; set; }

    [ObservableProperty]
    public partial bool HasError { get; set; }

    [ObservableProperty]
    public partial bool HasContainers { get; set; }

    /// <summary>Something for the prune to delete. One that is paused counts too: in doubt the button works.</summary>
    [ObservableProperty]
    public partial bool HasStoppedContainers { get; set; }

    [ObservableProperty]
    public partial string NetworkWarningText { get; set; }

    [ObservableProperty]
    public partial bool HasNetworkWarning { get; set; }

    [ObservableProperty]
    public partial string ReparseWarningText { get; set; }

    [ObservableProperty]
    public partial bool HasReparseWarning { get; set; }

    [ObservableProperty]
    public partial ContainerItemViewModel? SelectedContainer { get; set; }

    public ContainersViewModel(
        IWslcContainerService containers, IWslcComposeService compose, IWslcSettingsService settings,
        IWslcHistoryService history, IWslcPruneService prune)
    {
        _containers = containers;
        _compose = compose;
        _settings = settings;
        _history = history;
        _prune = prune;
        ErrorMessage = string.Empty;
        RefreshCommand = new AsyncRelayCommand(() => LoadAsync(forceFull: true));
        _statsTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        _statsTimer.Tick += async (_, _) => await RefreshStatsAsync();
    }

    public void StartAutoRefresh() => _statsTimer.Start();

    public void StopAutoRefresh() => _statsTimer.Stop();

    private CancellationTokenSource? _operationCts;
    private string? _lastStatsError;
    private bool _statsRefreshing;

    private CancellationToken BeginOperation()
    {
        _operationCts?.Dispose();
        _operationCts = new CancellationTokenSource();
        return _operationCts.Token;
    }

    public void CancelCurrentOperation()
    {
        try
        {
            _operationCts?.Cancel();
        }
        catch
        {
        }
    }

    private async Task RefreshStatsAsync()
    {
        // A listing that takes longer than the timer interval must not pile up calls.
        if (_statsRefreshing) return;
        _statsRefreshing = true;
        try
        {
            var stats = await _containers.GetStatsAsync();
            _lastStatsError = null;
            foreach (var item in Containers)
            {
                stats.TryGetValue(item.Source.Name, out var stat);
                item.UpdateStats(stat);
            }
        }
        catch (Exception ex)
        {
            if (ex.Message == _lastStatsError) return;
            _lastStatsError = ex.Message;
            global::WSLCC_App.App.WriteLog($"容器统计刷新失败：{ex}");
            CheckReparseWarning(ex.Message);
        }
        finally
        {
            _statsRefreshing = false;
        }
    }

    public AsyncRelayCommand RefreshCommand { get; }

    private bool _hasLoadedOnce;

    // The newest listing wins: an operation and the user may ask for one while another is on its way.
    private int _lastLoad;

    public async Task LoadAsync() => await LoadAsync(forceFull: false);

    public async Task LoadAsync(bool forceFull)
    {
        // 首次进入或用户主动刷新才显示骨架屏；从其它页面返回时走软刷新，
        // 保留现有列表与滚动位置，只更新数据，避免闪一下加载中。
        var load = ++_lastLoad;
        var fullRefresh = forceFull || !_hasLoadedOnce;
        if (fullRefresh) IsLoading = true;
        HasError = false;
        HasNetworkWarning = false;
        HasReparseWarning = false;

        try
        {
            var list = await _containers.ListAsync();

            // 软刷新时统计失败不应影响列表展示，单独兜住。
            IReadOnlyDictionary<string, ContainerStats> stats;
            string? statsError = null;
            try
            {
                stats = await _containers.GetStatsAsync();
            }
            catch (Exception ex)
            {
                stats = new Dictionary<string, ContainerStats>(StringComparer.OrdinalIgnoreCase);
                statsError = ex.Message;
                if (ex.Message != _lastStatsError)
                {
                    _lastStatsError = ex.Message;
                    global::WSLCC_App.App.WriteLog($"容器统计获取失败：{ex}");
                }
            }

            var snapshotPorts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var snap in await _history.QueryLatestSnapshotsAsync())
            {
                // The newest listing comes first, and its ports count.
                if (!string.IsNullOrEmpty(snap.Ports))
                    snapshotPorts.TryAdd(snap.Name, snap.Ports);
            }

            if (load != _lastLoad) return;
            if (statsError is not null) CheckReparseWarning(statsError);
            MergeContainers(list, snapshotPorts);
            foreach (var item in Containers)
            {
                stats.TryGetValue(item.Source.Name, out var stat);
                item.UpdateStats(stat);
            }
            UpdateCounts();
            _hasLoadedOnce = true;
            _ = ContainerItemViewModel.LoadIconsAsync([.. Containers]);
        }
        catch (Exception ex)
        {
            if (load == _lastLoad) ShowError(ex);
        }
        finally
        {
            if (load == _lastLoad) IsLoading = false;
        }
    }

    private void MergeContainers(IReadOnlyList<ContainerItem> list, IReadOnlyDictionary<string, string> snapshotPorts)
    {
        var byName = Containers.ToDictionary(x => x.Source.Name, StringComparer.OrdinalIgnoreCase);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in list)
        {
            seen.Add(item.Name);
            var ports = item.Ports.Length > 0
                ? item.Ports
                : snapshotPorts.TryGetValue(item.Name, out var cachedPorts) && cachedPorts.Length > 0
                    ? cachedPorts
                    : "";
            if (byName.TryGetValue(item.Name, out var vm))
            {
                var merged = ports.Length > 0 ? item with { Ports = ports } : item with { Ports = vm.Source.Ports };
                vm.UpdateSource(merged);
            }
            else
            {
                var fresh = ports.Length > 0 ? item with { Ports = ports } : item;
                Containers.Add(new ContainerItemViewModel(fresh));
            }
        }
        for (var i = Containers.Count - 1; i >= 0; i--)
        {
            if (!seen.Contains(Containers[i].Source.Name))
                Containers.RemoveAt(i);
        }
    }

    public Task StartContainerAsync(ContainerItemViewModel item)
        => ExecuteContainerOpAsync(item, c => _containers.StartAsync(c.Source.Name));
    public Task StopContainerAsync(ContainerItemViewModel item)
        => ExecuteContainerOpAsync(item, c => _containers.StopAsync(c.Source.Name));

    public Task RestartContainerAsync(ContainerItemViewModel item)
        => ExecuteContainerOpAsync(item, c => _containers.RestartAsync(c.Source.Name));

    public Task DeleteContainerAsync(ContainerItemViewModel item)
        => ExecuteRemoveAsync(item);

    /// <summary>Creates and starts a container. The caller shows the failure, so it is not caught here.</summary>
    public async Task CreateContainerAsync(ContainerCreateOptions options, IProgress<string> progress)
    {
        await _containers.RunAsync(options, progress, BeginOperation());
        await LoadAsync();
    }

    public Task<string> GetRegistryMirrorAsync() => _settings.GetRegistryMirrorAsync();

    public async Task<IReadOnlyList<ComposeDeploymentResult>> DeployComposeAsync(
        string composeFilePath, IProgress<string>? progress = null, string? registryMirror = null, bool forcePull = false)
    {
        try
        {
            var results = await _compose.DeployAsync(composeFilePath, progress, registryMirror, forcePull, BeginOperation());
            await LoadAsync();
            return results;
        }
        catch (OperationCanceledException)
        {
            await LoadAsync();
            throw;
        }
        catch (Exception ex)
        {
            // Shown here, and in the dialog or the notice of the operation, because the user may have left the page.
            ShowError(ex);
            throw;
        }
    }

    public async Task<IReadOnlyList<ComposeServiceDefinition>> ParseComposeAsync(string composeFilePath)
    {
        try
        {
            var info = await _compose.LoadProjectAsync(composeFilePath);
            return info.Services;
        }
        catch (Exception ex)
        {
            ShowError(ex);
            return Array.Empty<ComposeServiceDefinition>();
        }
    }

    public async Task<IReadOnlyList<string>> StopComposeAsync(
        string composeFilePath, IProgress<string>? progress = null)
    {
        try
        {
            var stopped = await _compose.StopAsync(composeFilePath, progress, BeginOperation());
            await LoadAsync();
            return stopped;
        }
        catch (OperationCanceledException)
        {
            await LoadAsync();
            throw;
        }
        catch (Exception ex)
        {
            ShowError(ex);
            throw;
        }
    }

    public async Task CopyFilesAsync(string source, string target, bool followLink = false)
    {
        try
        {
            await _containers.CopyAsync(source, target, followLink);
        }
        catch (Exception ex)
        {
            ShowError(ex);
            throw;
        }
    }

    public async Task<string?> PruneStoppedAsync()
    {
        try
        {
            var output = await _prune.PruneContainersAsync();
            await LoadAsync();
            return output;
        }
        catch (Exception ex)
        {
            ShowError(ex);
            return null;
        }
    }

    private async Task ExecuteContainerOpAsync(
        ContainerItemViewModel item, Func<ContainerItemViewModel, Task> operation)
    {
        try
        {
            await operation(item);
            var updated = await _containers.InspectAsync(item.Source.Name);
            if (updated is not null)
            {
                var merged = updated.Ports.Length > 0
                    ? updated
                    : updated with { Ports = item.Source.Ports };
                item.UpdateSource(merged);
                UpdateCounts();
            }
            else
            {
                await LoadAsync();
            }
        }
        catch (Exception ex)
        {
            ShowError(ex);
        }
    }

    private async Task ExecuteRemoveAsync(ContainerItemViewModel item)
    {
        try
        {
            await _containers.RemoveAsync(item.Source.Name, force: true);
            Containers.Remove(item);
            UpdateCounts();
        }
        catch (Exception ex)
        {
            ShowError(ex);
        }
    }

    private void UpdateCounts()
    {
        HasContainers = Containers.Count > 0;
        HasStoppedContainers = Containers.Any(item => !item.IsRunning);
    }

    private void ShowError(Exception ex)
    {
        ErrorMessage = ex.Message;
        HasError = true;
        CheckNetworkWarning(ex.Message);
        CheckReparseWarning(ex.Message);
    }

    private void CheckReparseWarning(string message)
    {
        var reparse = WslcErrorText.IsJunctionRefused(message);
        var paths = reparse
            ? WslcStorageLocations.DetectReparsePoints()
            : [];
        if (!reparse && paths.Count == 0)
        {
            HasReparseWarning = false;
            return;
        }
        HasReparseWarning = true;
        ReparseWarningText = paths.Count > 0
            ? L.GetFormat("ContainersPage.ReparseWarningWithPaths",
                string.Join(L.Get("ContainersPage.ListSeparator"), paths))
            : L.Get("ContainersPage.ReparseWarning");
    }

    private void CheckNetworkWarning(string message)
    {
        HasNetworkWarning = false;
        NetworkWarningText = "";
        if (!WslcErrorText.MayBeNetwork(message)) return;
        var tunInterfaces = WslcNetworkDiagnostics.DetectProxyTunInterfaces();
        if (tunInterfaces.Count == 0) return;
        HasNetworkWarning = true;
        NetworkWarningText = L.GetFormat("ContainersPage.NetworkWarning",
            string.Join(L.Get("ContainersPage.ListSeparator"), tunInterfaces));
    }
}