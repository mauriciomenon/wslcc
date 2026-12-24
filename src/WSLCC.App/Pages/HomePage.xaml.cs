using Microsoft.UI.Xaml.Controls;
using WSLCC.App.Services;
using WSLCC.App.ViewModels;
using WSLCC.Core.Services;
using WSLCC_App;

namespace WSLCC.App.Pages;

public sealed partial class HomePage : Page
{
    public HomeViewModel ViewModel { get; }

    public HomePage()
    {
        InitializeComponent();
        ViewModel = new HomeViewModel(WslcHost.Default);
        DataContext = ViewModel;
        IssueReporter.AttachTo(ErrorBar, L.Get("Feedback.Page.Home"), () => ViewModel.ErrorMessage);
        Loaded += async (_, _) => await ViewModel.LoadAsync();
    }

    private void OpenSessionTerminal_Click(object sender, Microsoft.UI.Xaml.RoutedEventArgs e)
    {
        if (sender is not Microsoft.UI.Xaml.FrameworkElement { Tag: string sessionName } || string.IsNullOrWhiteSpace(sessionName))
            return;
        TerminalLauncher.Open(sessionName, "system", "session", "shell");
    }

    private async void StartSessions_Click(object sender, Microsoft.UI.Xaml.RoutedEventArgs e)
        => await ViewModel.StartSessionsAsync();

    private async void TerminateSessions_Click(object sender, Microsoft.UI.Xaml.RoutedEventArgs e)
    {
        if (await Dialogs.ConfirmAsync(
            XamlRoot, L.Get("HomePage.TerminateDialogTitle"),
            L.Get("HomePage.TerminateDialogMessage"),
            L.Get("HomePage.TerminateDialogConfirm")))
            await ViewModel.TerminateSessionsAsync();
    }

    private async void RestartSessions_Click(object sender, Microsoft.UI.Xaml.RoutedEventArgs e)
    {
        if (await Dialogs.ConfirmAsync(
            XamlRoot, L.Get("HomePage.RestartDialogTitle"),
            L.Get("HomePage.RestartDialogMessage"),
            L.Get("HomePage.RestartDialogConfirm")))
            await ViewModel.RestartSessionsAsync();
    }
}