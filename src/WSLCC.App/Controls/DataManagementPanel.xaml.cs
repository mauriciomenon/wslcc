using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using WSLCC.App.Services;
using WSLCC.App.ViewModels;
using WSLCC.Core.Services;
using WSLCC_App;

namespace WSLCC.App.Controls;

/// <summary>The settings section with the data of the sessions. The page reads the data when it shows the section.</summary>
public sealed partial class DataManagementPanel : UserControl
{
    public DataManagementViewModel ViewModel { get; } = new(WslcHost.Default);

    public DataManagementPanel() => InitializeComponent();

    private async void BrowseBackup_Click(object sender, RoutedEventArgs e)
    {
        if (await FilePickers.FolderAsync() is { } path) ViewModel.BackupPath = path;
    }

    private async void BrowseRestore_Click(object sender, RoutedEventArgs e)
    {
        if (await FilePickers.FolderAsync() is { } path) ViewModel.RestorePath = path;
    }

    private async void BrowseMigrate_Click(object sender, RoutedEventArgs e)
    {
        if (await FilePickers.FolderAsync() is { } path) ViewModel.MigratePath = path;
    }

    private async void Restore_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(ViewModel.RestorePath)) return;
        var confirmed = await ConfirmAsync(
            L.Get("DataManagement.RestoreDialogTitle"),
            L.Get("DataManagement.RestoreDialogMessage"),
            L.Get("DataManagement.RestoreButton"));
        if (confirmed) await ViewModel.RestoreCommand.ExecuteAsync(null);
    }

    private async void Migrate_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(ViewModel.MigratePath)) return;
        var confirmed = await ConfirmAsync(
            L.Get("DataManagement.MigrateDialogTitle"),
            L.Get("DataManagement.MigrateDialogMessage"),
            L.Get("DataManagement.MigrateButton"));
        if (confirmed) await ViewModel.MigrateCommand.ExecuteAsync(null);
    }

    private async void CleanOrphans_Click(object sender, RoutedEventArgs e)
    {
        var confirmed = await ConfirmAsync(
            L.Get("DataManagement.CleanDialogTitle"),
            L.Get("DataManagement.CleanDialogMessage"),
            L.Get("DataManagement.CleanButton"));
        if (confirmed) await ViewModel.CleanOrphansCommand.ExecuteAsync(null);
    }

    // These operations overwrite or delete session data, so each one asks first.
    private Task<bool> ConfirmAsync(string title, string message, string confirmText)
        => Dialogs.ConfirmAsync(XamlRoot, title, message, confirmText);
}
