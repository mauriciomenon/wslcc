using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using WSLCC.Core.Services;
using WSLCC_App;

namespace WSLCC.App.ViewModels;

public sealed class SessionStorageViewModel
{
    public SessionStorageViewModel(WslcSessionStorage storage)
    {
        Name = storage.SessionName;
        SizeText = UsageText.Memory(storage.SizeBytes);
    }

    public string Name { get; }

    public string SizeText { get; }
}

public partial class DataManagementViewModel : ObservableObject
{
    private readonly WslcHost _host;

    public ObservableCollection<SessionStorageViewModel> Sessions { get; } = new();

    [ObservableProperty]
    public partial string StorageRoot { get; set; }

    [ObservableProperty]
    public partial string SummaryText { get; set; }

    [ObservableProperty]
    public partial string OrphanText { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanCleanOrphans))]
    public partial bool HasOrphans { get; set; }

    public bool CanCleanOrphans => HasOrphans && !IsBusy;

    [ObservableProperty]
    public partial string Message { get; set; }

    [ObservableProperty]
    public partial bool HasMessage { get; set; }

    [ObservableProperty]
    public partial string ErrorMessage { get; set; }

    [ObservableProperty]
    public partial bool HasError { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanCleanOrphans))]
    [NotifyPropertyChangedFor(nameof(CanBackup))]
    [NotifyPropertyChangedFor(nameof(CanRestore))]
    [NotifyPropertyChangedFor(nameof(CanMigrate))]
    public partial bool IsBusy { get; set; }

    // Without its folder, each of these operations would do nothing and say nothing.
    public bool CanBackup => !IsBusy && !string.IsNullOrWhiteSpace(BackupPath);

    public bool CanRestore => !IsBusy && !string.IsNullOrWhiteSpace(RestorePath);

    public bool CanMigrate => !IsBusy && !string.IsNullOrWhiteSpace(MigratePath);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanBackup))]
    public partial string BackupPath { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanRestore))]
    public partial string RestorePath { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanMigrate))]
    public partial string MigratePath { get; set; }

    public DataManagementViewModel(WslcHost host)
    {
        _host = host;
        StorageRoot = string.Empty;
        SummaryText = string.Empty;
        OrphanText = string.Empty;
        Message = string.Empty;
        ErrorMessage = string.Empty;
        BackupPath = string.Empty;
        RestorePath = string.Empty;
        MigratePath = string.Empty;
        // One instance of each command, so that no operation starts while another one runs.
        RefreshCommand = new AsyncRelayCommand(RefreshAsync, CanRun);
        BackupCommand = new AsyncRelayCommand(BackupAsync, CanRun);
        RestoreCommand = new AsyncRelayCommand(RestoreAsync, CanRun);
        MigrateCommand = new AsyncRelayCommand(MigrateAsync, CanRun);
        CleanOrphansCommand = new AsyncRelayCommand(CleanOrphansAsync, CanRun);
    }

    public AsyncRelayCommand RefreshCommand { get; }

    public AsyncRelayCommand BackupCommand { get; }

    public AsyncRelayCommand RestoreCommand { get; }

    public AsyncRelayCommand MigrateCommand { get; }

    public AsyncRelayCommand CleanOrphansCommand { get; }

    private bool CanRun() => !IsBusy;

    partial void OnIsBusyChanged(bool value)
    {
        RefreshCommand.NotifyCanExecuteChanged();
        BackupCommand.NotifyCanExecuteChanged();
        RestoreCommand.NotifyCanExecuteChanged();
        MigrateCommand.NotifyCanExecuteChanged();
        CleanOrphansCommand.NotifyCanExecuteChanged();
    }

    public async Task RefreshAsync()
    {
        HasError = false;
        await LoadInventoryAsync();
    }

    // Does not clear the error: RunAsync reloads the inventory after an operation that may have failed.
    private async Task LoadInventoryAsync()
    {
        IsBusy = true;
        try
        {
            var inventory = await _host.DataManagement.InspectAsync();
            StorageRoot = inventory.StorageRoot;
            Sessions.Clear();
            foreach (var session in inventory.Sessions)
                Sessions.Add(new SessionStorageViewModel(session));

            SummaryText = inventory.Sessions.Count == 0
                ? L.Get("DataManagement.NoSessionData")
                : L.GetFormat("DataManagement.Summary", inventory.Sessions.Count, UsageText.Memory(inventory.TotalBytes));

            HasOrphans = inventory.Orphans.Count > 0;
            OrphanText = inventory.Orphans.Count == 0
                ? L.Get("DataManagement.NoOrphans")
                : L.GetFormat("DataManagement.OrphansFound", inventory.Orphans.Count, string.Join(L.Get("DataManagement.ListSeparator"), inventory.Orphans));
        }
        catch (Exception ex)
        {
            // The error of the operation that came before this reload stays on the page.
            if (HasError) return;
            HasError = true;
            ErrorMessage = ex.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void SetResult(DataOperationResult result)
    {
        // The details say which session or folder it was, and matter most when the operation failed.
        var text = string.Join(Environment.NewLine, result.Details.Prepend(result.Message));
        if (result.Success)
        {
            Message = text;
            HasMessage = true;
        }
        else
        {
            HasMessage = false;
            ErrorMessage = text;
            HasError = true;
        }
    }

    private async Task BackupAsync()
    {
        var path = BackupPath.Trim();
        if (string.IsNullOrWhiteSpace(path)) return;
        await RunAsync(async progress => SetResult(await _host.DataManagement.BackupAsync(path, progress)));
    }

    private async Task RestoreAsync()
    {
        var path = RestorePath.Trim();
        if (string.IsNullOrWhiteSpace(path)) return;
        await RunAsync(async progress => SetResult(await _host.DataManagement.RestoreAsync(path, progress)));
    }

    private async Task MigrateAsync()
    {
        var path = MigratePath.Trim();
        if (string.IsNullOrWhiteSpace(path)) return;
        await RunAsync(async progress => SetResult(await _host.DataManagement.MigrateAsync(path, progress)));
    }

    private async Task CleanOrphansAsync()
    {
        await RunAsync(async progress => SetResult(await _host.DataManagement.CleanOrphansAsync(progress)));
    }

    private async Task RunAsync(Func<IProgress<string>, Task> action)
    {
        IsBusy = true;
        HasMessage = false;
        HasError = false;
        try
        {
            var progress = new Progress<string>(p =>
            {
                Message = p;
                HasMessage = true;
            });
            await action(progress);
            await LoadInventoryAsync();
        }
        catch (Exception ex)
        {
            HasError = true;
            ErrorMessage = ex.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }
}
