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

    public string Type => WordText.Of(_source.Type);

    public string Action => WordText.Of(_source.Action);

    public string Subject { get; }

    public string Details { get; }

    /// <summary>The whole record, for the tooltip. Built when the list shows the row, not for every event.</summary>
    public string Summary => _source.Summary;

    // Read by screen readers as the name of the list row.
    public override string ToString() => Summary;
}

public partial class EventsViewModel : ObservableObject
{
    // Rows kept on screen. A stream that runs for hours would otherwise grow the list without limit.
    private const int MaxEvents = 2000;

    // From this many new rows on, one list reset costs less than one insert per row.
    private const int ResetThreshold = 64;

    private static readonly TimeSpan DefaultPeriod = TimeSpan.FromHours(24);

    private readonly IWslcEventService _events;
    private CancellationTokenSource? _streamCts;

    // The query whose result the list waits for. A newer query or a stream takes its place.
    private CancellationTokenSource? _query;

    // The last query ended well: only then an empty list means that there are no events.
    private bool _wasRead;

    /// <summary>Newest event first, like the activity page.</summary>
    public BulkObservableCollection<EventItemViewModel> Events { get; } = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EmptyText))]
    public partial bool IsLoading { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EmptyText))]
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

    /// <summary>What the page says in the place of the list while there is none.</summary>
    public string EmptyText => IsLoading ? L.Get("Home.Loading")
        : IsStreaming ? L.Get("Events.Waiting")
        : _wasRead ? L.Get("Events.Empty")
        : "-";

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
        RefreshCommand = new AsyncRelayCommand(LoadAsync, () => IsSupported && !IsStreaming);
        ToggleStreamCommand = new RelayCommand(ToggleStream, () => IsSupported);
        ErrorMessage = string.Empty;
        SinceText = string.Empty;
        UntilText = string.Empty;
        FilterTypeText = string.Empty;
        FilterContainerText = string.Empty;
        // Until the version is read: the page does not say "not offered" while it still asks.
        IsSupported = true;
    }

    public async Task InitializeAsync()
    {
        IsLoading = true;
        try
        {
            IsSupported = await _events.IsSupportedAsync();
        }
        catch (Exception ex)
        {
            ShowError(ex);
            return;
        }
        finally
        {
            IsLoading = false;
        }
        if (IsSupported) await LoadAsync();
    }

    public async Task LoadAsync()
    {
        if (!IsSupported || IsStreaming) return;
        DropQuery();
        using var query = new CancellationTokenSource();
        _query = query;
        _wasRead = false;
        IsLoading = true;
        HasError = false;
        try
        {
            var entries = await _events.QueryAsync(BuildOptions(), query.Token);
            if (_query != query) return;
            Events.ReplaceAll(NewestFirst(entries));
            HasEvents = Events.Count > 0;
            _wasRead = true;
        }
        catch (Exception ex)
        {
            if (_query == query) ShowError(ex);
        }
        finally
        {
            if (_query == query) DropQuery();
        }
    }

    private void DropQuery()
    {
        _query?.Cancel();
        _query = null;
        IsLoading = false;
    }

    private void ToggleStream()
    {
        if (IsStreaming) StopStream();
        else _ = RunStreamAsync();
    }

    private async Task RunStreamAsync()
    {
        DropQuery();
        using var cts = new CancellationTokenSource();
        var incoming = BatchedProgress<WslcEventEntry>.ForCurrentContext(AddStreamed);
        _streamCts = cts;
        _wasRead = false;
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
            _wasRead = true;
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

    private void AddStreamed(IReadOnlyList<WslcEventEntry> batch)
    {
        if (batch.Count >= ResetThreshold)
        {
            Events.ReplaceAll(NewestFirst(batch).Concat(Events).Take(MaxEvents));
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
        if (!string.IsNullOrEmpty(type)) filters.Add(new WslcEventFilter("type", [WordText.ToEventType(type)]));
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
