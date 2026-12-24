using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using WSLCC.Core.Cli;
using WSLCC.Core.Services;
using WSLCC_App;

namespace WSLCC.App.ViewModels;

/// <summary>One row of the events list. An event never changes, so the row binds once.</summary>
public sealed class EventItemViewModel
{
    private readonly WslcEventEntry _source;

    public EventItemViewModel(WslcEventEntry source)
    {
        _source = source;
        TimeText = source.TimeText;
        Subject = source.Subject;
        Details = source.Details;
    }

    public string TimeText { get; }

    public string Type => _source.Type;

    public string Action => _source.Action;

    public string Subject { get; }

    public string Details { get; }

    /// <summary>The whole record, for the tooltip. Built when the list shows the row, not for every event.</summary>
    public string Summary => _source.Summary;
}

public partial class EventsViewModel : ObservableObject
{
    // Rows kept on screen. A stream that runs for hours would otherwise grow the list without limit.
    private const int MaxEvents = 2000;

    // From this many new rows on, one list reset costs less than one insert per row.
    private const int ResetThreshold = 64;

    private static readonly TimeSpan DefaultPeriod = TimeSpan.FromHours(1);

    private readonly IWslcEventService _events;
    private readonly SynchronizationContext _ui;
    private CancellationTokenSource? _streamCts;

    /// <summary>Newest event first, like the activity page.</summary>
    public BulkObservableCollection<EventItemViewModel> Events { get; } = new();

    [ObservableProperty]
    public partial bool IsLoading { get; set; }

    [ObservableProperty]
    public partial bool IsStreaming { get; set; }

    [ObservableProperty]
    public partial bool IsSupported { get; set; }

    [ObservableProperty]
    public partial string ErrorMessage { get; set; }

    [ObservableProperty]
    public partial bool HasError { get; set; }

    [ObservableProperty]
    public partial bool HasEvents { get; set; }

    public bool Unsupported => !IsSupported;

    public string StreamButtonText => IsStreaming ? L.Get("Events.StopStream") : L.Get("Events.StartStream");

    [ObservableProperty]
    public partial string SinceText { get; set; }

    [ObservableProperty]
    public partial string UntilText { get; set; }

    [ObservableProperty]
    public partial string FilterTypeText { get; set; }

    [ObservableProperty]
    public partial string FilterContainerText { get; set; }

    public IAsyncRelayCommand RefreshCommand { get; }

    // Not an async command: that one disables its button while it runs, and this button must stop the stream.
    public IRelayCommand ToggleStreamCommand { get; }

    partial void OnIsStreamingChanged(bool value)
    {
        OnPropertyChanged(nameof(StreamButtonText));
        RefreshCommand.NotifyCanExecuteChanged();
    }

    partial void OnIsSupportedChanged(bool value)
    {
        OnPropertyChanged(nameof(Unsupported));
        RefreshCommand.NotifyCanExecuteChanged();
        ToggleStreamCommand.NotifyCanExecuteChanged();
    }

    public EventsViewModel(IWslcEventService events)
    {
        _events = events;
        _ui = SynchronizationContext.Current
            ?? throw new InvalidOperationException("EventsViewModel must be created on the UI thread.");
        RefreshCommand = new AsyncRelayCommand(LoadAsync, () => IsSupported && !IsStreaming);
        ToggleStreamCommand = new RelayCommand(ToggleStream, () => IsSupported);
        ErrorMessage = string.Empty;
        SinceText = string.Empty;
        UntilText = string.Empty;
        FilterTypeText = string.Empty;
        FilterContainerText = string.Empty;
    }

    public async Task InitializeAsync()
    {
        try
        {
            IsSupported = await _events.IsSupportedAsync();
        }
        catch
        {
            IsSupported = false;
        }
        if (IsSupported) await LoadAsync();
    }

    public async Task LoadAsync()
    {
        if (!IsSupported || IsStreaming) return;
        IsLoading = true;
        HasError = false;
        try
        {
            var entries = await _events.QueryAsync(BuildOptions());
            // A stream that started while the query ran owns the list now.
            if (IsStreaming) return;
            Events.ReplaceAll(NewestFirst(entries));
            HasEvents = Events.Count > 0;
        }
        catch (Exception ex)
        {
            ShowError(ex);
        }
        finally
        {
            IsLoading = false;
        }
    }

    private void ToggleStream()
    {
        if (IsStreaming) StopStream();
        else _ = RunStreamAsync();
    }

    private async Task RunStreamAsync()
    {
        using var cts = new CancellationTokenSource();
        var incoming = new BatchedProgress<WslcEventEntry>(PostToUi, AddStreamed);
        _streamCts = cts;
        IsStreaming = true;
        HasError = false;
        // The stream replays the selected period before it follows new events, so the list starts empty.
        Events.ReplaceAll([]);
        HasEvents = false;
        try
        {
            await _events.StreamAsync(BuildOptions(), incoming, cts.Token);
            // A stream that reached its end time may still hold the last rows.
            incoming.Deliver();
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            ShowError(ex);
        }
        finally
        {
            incoming.Close();
            _streamCts = null;
            IsStreaming = false;
        }
    }

    public void StopStream()
    {
        _streamCts?.Cancel();
    }

    private bool PostToUi(Action action)
    {
        _ui.Post(static state => ((Action)state!)(), action);
        return true;
    }

    private void AddStreamed(IReadOnlyList<WslcEventEntry> batch)
    {
        if (batch.Count >= ResetThreshold)
        {
            Events.ReplaceAll(NewestFirst(batch).Concat(Events).Take(MaxEvents).ToList());
        }
        else
        {
            foreach (var entry in batch)
                Events.Insert(0, new EventItemViewModel(entry));
            while (Events.Count > MaxEvents)
                Events.RemoveAt(Events.Count - 1);
        }
        HasEvents = Events.Count > 0;
    }

    // wslc lists the oldest event first.
    private static IEnumerable<EventItemViewModel> NewestFirst(IReadOnlyList<WslcEventEntry> entries)
    {
        var oldestKept = Math.Max(entries.Count - MaxEvents, 0);
        for (var index = entries.Count - 1; index >= oldestKept; index--)
            yield return new EventItemViewModel(entries[index]);
    }

    private WslcEventOptions BuildOptions()
    {
        var filters = new List<WslcEventFilter>();
        var type = FilterTypeText?.Trim();
        if (!string.IsNullOrEmpty(type)) filters.Add(new WslcEventFilter("type", [type]));
        var container = FilterContainerText?.Trim();
        if (!string.IsNullOrEmpty(container)) filters.Add(new WslcEventFilter("container", [container]));

        var since = SinceText?.Trim();
        if (string.IsNullOrEmpty(since))
            since = DateTimeOffset.UtcNow.Subtract(DefaultPeriod).ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);

        return new WslcEventOptions(
            since,
            string.IsNullOrWhiteSpace(UntilText) ? null : UntilText.Trim(),
            filters.Count > 0 ? filters : null);
    }

    private void ShowError(Exception ex)
    {
        ErrorMessage = ex.Message;
        HasError = true;
    }
}
