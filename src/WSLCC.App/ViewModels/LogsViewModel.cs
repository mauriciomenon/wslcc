using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using WSLCC.Core.Services;

namespace WSLCC.App.ViewModels;

public partial class LogsViewModel : ObservableObject
{
    // Lines asked for when the page opens. An empty box asks wslc for the whole log, which can be very large.
    private const int DefaultTailLines = 1000;

    private readonly IWslcLogService _logs;
    private readonly IWslcContainerService _containers;

    // The request whose result the page shows: a listing followed by a log read, or a log read alone.
    // A newer request cancels it, which also stops its wslc process.
    private CancellationTokenSource? _request;

    // True while LoadAsync changes the list and the selection, so that change does not start a load of its own.
    private bool _updatingSelection;

    public ObservableCollection<string> ContainerNames { get; } = new();

    [ObservableProperty]
    public partial bool IsLoading { get; set; }

    [ObservableProperty]
    public partial string SelectedContainerName { get; set; }

    [ObservableProperty]
    public partial string LogText { get; set; }

    [ObservableProperty]
    public partial string ErrorMessage { get; set; }

    [ObservableProperty]
    public partial bool HasError { get; set; }

    [ObservableProperty]
    public partial string TailText { get; set; }

    [ObservableProperty]
    public partial bool ShowTimestamps { get; set; }

    [ObservableProperty]
    public partial bool ShowDetails { get; set; }

    [ObservableProperty]
    public partial string SinceText { get; set; }

    [ObservableProperty]
    public partial string UntilText { get; set; }

    public IAsyncRelayCommand RefreshCommand { get; }

    public IAsyncRelayCommand LoadLogsCommand { get; }

    public LogsViewModel(IWslcLogService logs, IWslcContainerService containers)
    {
        _logs = logs;
        _containers = containers;
        RefreshCommand = new AsyncRelayCommand(() => LoadAsync());
        LoadLogsCommand = new AsyncRelayCommand(LoadLogsAsync);
        SelectedContainerName = string.Empty;
        LogText = string.Empty;
        ErrorMessage = string.Empty;
        TailText = DefaultTailLines.ToString(CultureInfo.InvariantCulture);
        SinceText = string.Empty;
        UntilText = string.Empty;
    }

    /// <summary>Reads the container names, selects one and loads its logs once.</summary>
    /// <param name="preferredContainer">The container to select; without it the current selection stays.</param>
    public async Task LoadAsync(string? preferredContainer = null)
    {
        using var request = BeginRequest();
        try
        {
            var names = (await _containers.ListAsync(ct: request.Token)).Select(c => c.Name).ToList();
            if (!IsCurrent(request)) return;
            var current = SelectedContainerName;
            _updatingSelection = true;
            try
            {
                // Emptying the list makes the ComboBox write an empty selection back, so it changes only when it must.
                if (!ContainerNames.SequenceEqual(names))
                {
                    ContainerNames.Clear();
                    foreach (var name in names)
                        ContainerNames.Add(name);
                }
                SelectedContainerName = PickContainer(preferredContainer, current, names);
            }
            finally
            {
                _updatingSelection = false;
            }
            await ReadLogsAsync(request);
        }
        catch (Exception ex)
        {
            ShowErrorOf(request, ex);
        }
        finally
        {
            EndRequest(request);
        }
    }

    public async Task LoadLogsAsync()
    {
        using var request = BeginRequest();
        try
        {
            await ReadLogsAsync(request);
        }
        catch (Exception ex)
        {
            ShowErrorOf(request, ex);
        }
        finally
        {
            EndRequest(request);
        }
    }

    private async Task ReadLogsAsync(CancellationTokenSource request)
    {
        if (string.IsNullOrWhiteSpace(SelectedContainerName))
        {
            // No container: the text of the one that was selected before must not stay on the page.
            LogText = string.Empty;
            return;
        }
        var options = new WslcLogOptions(
            int.TryParse(TailText?.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var tail) ? tail : null,
            ShowTimestamps,
            ShowDetails,
            string.IsNullOrWhiteSpace(SinceText) ? null : SinceText.Trim(),
            string.IsNullOrWhiteSpace(UntilText) ? null : UntilText.Trim());
        var text = await _logs.GetLogsAsync(SelectedContainerName, options, request.Token);
        if (IsCurrent(request)) LogText = text;
    }

    /// <summary>Stops the request that is running, if any. The page calls it when it goes away.</summary>
    public void CancelLoad()
    {
        _request?.Cancel();
        _request = null;
        IsLoading = false;
    }

    private CancellationTokenSource BeginRequest()
    {
        CancelLoad();
        var request = new CancellationTokenSource();
        _request = request;
        IsLoading = true;
        HasError = false;
        return request;
    }

    private bool IsCurrent(CancellationTokenSource request) => ReferenceEquals(_request, request);

    private void EndRequest(CancellationTokenSource request)
    {
        if (!IsCurrent(request)) return;
        _request = null;
        IsLoading = false;
    }

    // A request that was replaced or cancelled has nothing to show; a failed one shows its error and no old text.
    private void ShowErrorOf(CancellationTokenSource request, Exception ex)
    {
        if (!IsCurrent(request) || ex is OperationCanceledException) return;
        LogText = string.Empty;
        ShowError(ex);
    }

    partial void OnSelectedContainerNameChanged(string value)
    {
        if (!_updatingSelection) _ = LoadLogsAsync();
    }

    // The caller's choice wins even when it is not in the list; the old selection stays only while it exists.
    private static string PickContainer(string? preferred, string? current, List<string> names)
    {
        if (!string.IsNullOrEmpty(preferred)) return preferred;
        if (!string.IsNullOrEmpty(current) && names.Contains(current)) return current;
        return names.Count > 0 ? names[0] : string.Empty;
    }

    private void ShowError(Exception ex)
    {
        ErrorMessage = ex.Message;
        HasError = true;
    }
}
