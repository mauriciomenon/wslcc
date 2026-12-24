using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using WSLCC.App.Services;
using WSLCC.App.ViewModels;
using WSLCC.Core.Services;
using WSLCC_App;

namespace WSLCC.App.Pages;

public sealed partial class OnboardingPage : Page
{
    public OnboardingViewModel ViewModel { get; }

    public OnboardingPage()
    {
        ViewModel = new OnboardingViewModel(WslcHost.Default);
        InitializeComponent();
        DataContext = ViewModel;
        FullHostingRadio.IsChecked = true;
        Loaded += async (_, _) =>
        {
            await SelectSavedModeAsync();
            await ViewModel.RefreshAsync();
        };
    }

    // "Later" saves the mode that is selected, so the page starts at the saved mode and not always at full hosting.
    private async Task SelectSavedModeAsync()
    {
        try
        {
            if (await WslcHost.Default.Settings.GetHostingModeAsync() == WslcHostingMode.ManageInstalled)
                ManageInstalledRadio.IsChecked = true;
        }
        catch (Exception ex)
        {
            global::WSLCC_App.App.WriteLog($"Onboarding: the saved hosting mode could not be read: {ex}");
        }
    }

    private void Mode_Checked(object sender, RoutedEventArgs e)
    {
        if (FullHostingPanel is null || ManageInstalledPanel is null) return;
        var fullHosting = FullHostingRadio.IsChecked == true;
        FullHostingPanel.Visibility = fullHosting ? Visibility.Visible : Visibility.Collapsed;
        ManageInstalledPanel.Visibility = fullHosting ? Visibility.Collapsed : Visibility.Visible;
    }

    private async void Continue_Click(object sender, RoutedEventArgs e)
    {
        var mode = FullHostingRadio.IsChecked == true
            ? WslcHostingMode.FullHosting
            : WslcHostingMode.ManageInstalled;

        await WslcHost.Default.Settings.SetHostingModeAsync(mode);

        if (mode == WslcHostingMode.FullHosting && !ViewModel.ReadyToUse)
        {
            // "Later" leaves like the Later button of the page: the mode is saved above and the
            // onboarding stays pending, so the next start shows it again, as the message says.
            if (!await ShowIncompleteDialogAsync())
                global::WSLCC_App.App.Main?.NavigateToHome();
            return;
        }

        await WslcHost.Default.Settings.SetOnboardingCompletedAsync(true);
        global::WSLCC_App.App.Main?.NavigateToHome();
    }

    private async void Skip_Click(object sender, RoutedEventArgs e)
    {
        var mode = FullHostingRadio.IsChecked == true
            ? WslcHostingMode.FullHosting
            : WslcHostingMode.ManageInstalled;

        await WslcHost.Default.Settings.SetHostingModeAsync(mode);
        global::WSLCC_App.App.Main?.NavigateToHome();
    }

    /// <returns>True when the user stays on the page to finish the setup.</returns>
    private async Task<bool> ShowIncompleteDialogAsync()
    {
        var dialog = new ContentDialog
        {
            Title = L.Get("Onboarding.IncompleteTitle"),
            Content = string.IsNullOrEmpty(ViewModel.RebootHintText)
                ? L.Get("Onboarding.IncompleteMessage")
                : ViewModel.RebootHintText,
            PrimaryButtonText = L.Get("Onboarding.IncompleteContinue"),
            CloseButtonText = L.Get("Onboarding.Later"),
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = XamlRoot,
        };
        return await dialog.ShowQueuedAsync() == ContentDialogResult.Primary;
    }
}
