using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Xaml;
using WSLCC.Core.Cli;
using WSLCC.Core.Services;
using WSLCC.Data;
using WSLCC_App;

namespace WSLCC.App.ViewModels;

internal static class ResultText
{
    /// <summary>The database keeps the result in English.</summary>
    public static string Of(string result) => result switch
    {
        "success" => L.Get("Result.success"),
        "failure" => L.Get("Result.failure"),
        _ => result,
    };

    /// <summary>A failure stands out in red. Null: the colour of the text around it.</summary>
    public static Style? StyleOf(string result)
        => result == "failure" ? (Style)Application.Current.Resources["CriticalTextStyle"] : null;
}

public sealed partial class AuditLogItemViewModel : ObservableObject
{
    private const int MillisecondsPerSecond = 1000;

    public AuditLogEntry Source { get; }

    public AuditLogItemViewModel(AuditLogEntry source) => Source = source;

    // Read by screen readers as the name of the list row.
    public override string ToString() => $"{TimeText} {Category} {Action} {Detail} {Result}";

    public string TimeText => WslcTimestamp.ToDisplay(Source.Timestamp);

    public string Category => WordText.Of(Source.Category);

    public string Action => WordText.Of(Source.Action);

    // A prune has no name to tell: its detail is the word "unused".
    public string Detail => Source.Action == "prune" ? WordText.Of(Source.Detail ?? string.Empty) : Source.Detail ?? string.Empty;

    public string Result => ResultText.Of(Source.Result);

    public Style? ResultStyle => ResultText.StyleOf(Source.Result);

    public string DurationText => Source.DurationMs switch
    {
        null => string.Empty,
        >= MillisecondsPerSecond => L.GetFormat("Activity.Seconds", Source.DurationMs / (double)MillisecondsPerSecond),
        _ => L.GetFormat("Activity.Milliseconds", Source.DurationMs),
    };
}

public sealed partial class PullHistoryItemViewModel : ObservableObject
{
    public PullHistoryEntry Source { get; }

    public PullHistoryItemViewModel(PullHistoryEntry source) => Source = source;

    // Read by screen readers as the name of the list row.
    public override string ToString() => $"{TimeText} {ImageRef} {Status}";

    public string TimeText => WslcTimestamp.ToDisplay(Source.StartedAt);

    public string ImageRef => Source.ImageRef;

    public string Status => ResultText.Of(Source.Status);

    public Style? StatusStyle => ResultText.StyleOf(Source.Status);

    public string Error => Source.Error ?? string.Empty;
}

public partial class ActivityViewModel : ObservableObject
{
    private readonly WslcHost _host;

    public ObservableCollection<AuditLogItemViewModel> AuditEntries { get; } = new();

    public ObservableCollection<PullHistoryItemViewModel> PullEntries { get; } = new();

    [ObservableProperty]
    public partial bool HasAuditEntries { get; set; }

    [ObservableProperty]
    public partial bool HasPullEntries { get; set; }

    /// <summary>False until the first read ends: the page does not say "empty" before it knows.</summary>
    [ObservableProperty]
    public partial bool IsAuditEmpty { get; set; }

    [ObservableProperty]
    public partial bool ArePullsEmpty { get; set; }

    [ObservableProperty]
    public partial bool IsLoading { get; set; }

    [ObservableProperty]
    public partial string ErrorMessage { get; set; }

    [ObservableProperty]
    public partial bool HasError { get; set; }

    public ActivityViewModel(WslcHost host)
    {
        _host = host;
        ErrorMessage = string.Empty;
        RefreshCommand = new AsyncRelayCommand(LoadAsync);
        ClearAuditCommand = new AsyncRelayCommand(ClearAuditAsync);
    }

    public AsyncRelayCommand RefreshCommand { get; }

    public AsyncRelayCommand ClearAuditCommand { get; }

    public async Task LoadAsync()
    {
        IsLoading = true;
        HasError = false;
        try
        {
            var audits = await _host.Audit.QueryAsync(200);
            AuditEntries.Clear();
            foreach (var entry in audits)
                AuditEntries.Add(new AuditLogItemViewModel(entry));
            HasAuditEntries = AuditEntries.Count > 0;
            IsAuditEmpty = !HasAuditEntries;

            var pulls = await _host.History.QueryPullsAsync(100);
            PullEntries.Clear();
            foreach (var entry in pulls)
                PullEntries.Add(new PullHistoryItemViewModel(entry));
            HasPullEntries = PullEntries.Count > 0;
            ArePullsEmpty = !HasPullEntries;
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

    public async Task ClearAuditAsync()
    {
        try
        {
            await _host.Audit.ClearAsync();
            await LoadAsync();
        }
        catch (Exception ex)
        {
            ShowError(ex);
        }
    }

    private void ShowError(Exception ex)
    {
        ErrorMessage = ex.Message;
        HasError = true;
    }
}