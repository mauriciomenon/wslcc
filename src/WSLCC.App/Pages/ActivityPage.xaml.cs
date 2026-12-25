using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using WSLCC.App.Services;
using WSLCC.App.ViewModels;
using WSLCC.Core.Services;
using WSLCC_App;

namespace WSLCC.App.Pages;

public sealed partial class ActivityPage : Page
{
    // The most of the page that the first table takes.
    private const double AuditShare = 0.45;

    public ActivityViewModel ViewModel { get; }

    public ActivityPage()
    {
        InitializeComponent();
        ViewModel = new ActivityViewModel(WslcHost.Default);
        DataContext = ViewModel;
        IssueReporter.AttachTo(ErrorBar, L.Get("Feedback.Page.Activity"), () => ViewModel.ErrorMessage);
        Loaded += async (_, _) => await ViewModel.LoadAsync();
        SizeChanged += (_, e) => AuditCard.MaxHeight = e.NewSize.Height * AuditShare;
    }

    // Same question as ClearAudit_Click of the settings page: the records cannot be recovered.
    private async void ClearAudit_Click(object sender, RoutedEventArgs e)
    {
        if (await Dialogs.ConfirmAsync(
            XamlRoot, L.Get("Settings.ClearAuditDialogTitle"),
            L.Get("Settings.ClearAuditDialogMessage"),
            L.Get("Settings.ClearButton")))
            await ViewModel.ClearAuditCommand.ExecuteAsync(null);
    }
}