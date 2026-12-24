using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using WSLCC.App.Services;
using WSLCC.App.ViewModels;
using WSLCC.Core.Services;
using WSLCC_App;

namespace WSLCC.App.Pages;

public sealed partial class ActivityPage : Page
{
    public ActivityViewModel ViewModel { get; }

    public ActivityPage()
    {
        InitializeComponent();
        ViewModel = new ActivityViewModel(WslcHost.Default);
        DataContext = ViewModel;
        IssueReporter.AttachTo(ErrorBar, L.Get("Feedback.Page.Activity"), () => ViewModel.ErrorMessage);
        Loaded += async (_, _) => await ViewModel.LoadAsync();
    }

    // Same question as ClearAudit_Click of the settings page: the records cannot be recovered.
    private async void ClearAudit_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new ContentDialog
        {
            Title = L.Get("Settings.ClearAuditDialogTitle"),
            Content = L.Get("Settings.ClearAuditDialogMessage"),
            PrimaryButtonText = L.Get("Settings.ClearButton"),
            CloseButtonText = L.Get("About.Cancel"),
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = XamlRoot,
        };

        if (await dialog.ShowQueuedAsync() == ContentDialogResult.Primary)
            await ViewModel.ClearAuditCommand.ExecuteAsync(null);
    }
}