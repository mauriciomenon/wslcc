using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using WSLCC.App.Services;
using WSLCC.App.ViewModels;
using WSLCC.Core.Services;
using WSLCC_App;

namespace WSLCC.App.Pages;

public sealed partial class DataManagementPage : Page
{
    public DataManagementViewModel ViewModel { get; }

    public DataManagementPage()
    {
        InitializeComponent();
        ViewModel = new DataManagementViewModel(WslcHost.Default);
        DataContext = ViewModel;
        Loaded += async (_, _) => await ViewModel.RefreshAsync();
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

    // These operations overwrite or delete session data, so each one asks first and closing is the default answer.
    private async Task<bool> ConfirmAsync(string title, string message, string confirmText)
    {
        var dialog = new ContentDialog
        {
            Title = title,
            Content = message,
            PrimaryButtonText = confirmText,
            CloseButtonText = L.Get("About.Cancel"),
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = XamlRoot,
        };
        return await dialog.ShowQueuedAsync() == ContentDialogResult.Primary;
    }
}
