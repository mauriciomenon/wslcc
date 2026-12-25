using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using WSLCC.App.Services;
using WSLCC.Core;
using WSLCC.Core.Services;
using WSLCC_App;

namespace WSLCC.App.Pages;

public sealed partial class AboutPage : Page
{
    public AboutPage()
    {
        InitializeComponent();
        // The commit tells one test build from the next, which has the same version.
        VersionText.Text = AppVersion.Commit.Length > 0 ? $"{AppVersion.Number} ({AppVersion.Commit})" : AppVersion.Number;
        LanguagesText.Text = L.GetFormat("About.Languages", string.Join(", ",
            L.Get("Settings.LanguagePortuguese"), L.Get("Settings.LanguageEnglish"), L.Get("Settings.LanguageSimplifiedChinese")));
        Loaded += OnLoaded;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        AppLogoImage.Source = LoadAssetImage("Assets", "AppIcon.png");
        AvatarDsuk.ImageSource = LoadAssetImage("Assets", "Avatars", "iwvw.png");
        AvatarLemon.ImageSource = LoadAssetImage("Assets", "Avatars", "lemonno2333.png");

        CheckUpdateButton.IsEnabled = WslcUpdateService.Enabled;
        // With the updates off a check asks nobody: it only gives the notice that says so.
        var last = WslcUpdateService.Enabled ? WslcUpdateService.LastResult : await WslcHost.Default.Update.CheckAsync();
        if (last is not null) ApplyUpdateBanner(last);
    }

    private static BitmapImage? LoadAssetImage(params string[] relativeParts)
    {
        try
        {
            var parts = new[] { AppContext.BaseDirectory }.Concat(relativeParts).ToArray();
            var path = Path.Combine(parts);
            return File.Exists(path) ? new BitmapImage(new Uri(path)) : null;
        }
        catch
        {
            return null;
        }
    }

    private async void CheckUpdate_Click(object sender, RoutedEventArgs e)
    {
        CheckUpdateButton.IsEnabled = false;
        UpdateStatusText.Text = L.Get("About.Checking");
        var info = await WslcHost.Default.Update.CheckAsync();
        ApplyUpdateBanner(info);
        CheckUpdateButton.IsEnabled = true;
    }

    private void ApplyUpdateBanner(UpdateInfo info)
    {
        if (info.Error is not null)
        {
            UpdateStatusText.Text = L.GetFormat("About.CheckFailed", info.Error);
            UpdateActionsPanel.Visibility = Visibility.Collapsed;
            return;
        }

        LatestVersionText.Text = info.LatestVersion ?? L.Get("About.NotChecked");
        if (info.HasUpdate)
        {
            UpdateStatusText.Text = L.GetFormat("About.NewVersionFound", info.LatestVersion);
            UpdateActionsPanel.Visibility = Visibility.Visible;
            if (info.ReleaseUrl is not null)
                ReleaseLink.NavigateUri = new Uri(info.ReleaseUrl);
            return;
        }

        UpdateActionsPanel.Visibility = Visibility.Collapsed;
        UpdateStatusText.Text = info.LatestVersion is null
            ? info.Notice ?? L.Get("About.NoReleaseInfo")
            : L.GetFormat("About.UpToDate", info.LatestVersion);
    }

    private async void DownloadUpdate_Click(object sender, RoutedEventArgs e)
    {
        var info = WslcUpdateService.LastResult;
        if (info is null || !info.HasUpdate)
        {
            UpdateStatusText.Text = L.Get("About.CheckUpdateFirst");
            return;
        }

        if (!await Dialogs.ConfirmAsync(
            XamlRoot, L.Get("About.DownloadAndUpdate"),
            L.GetFormat("About.DownloadConfirm", info.LatestVersion),
            L.Get("About.DownloadAndUpdate"))) return;

        DownloadUpdateBtn.IsEnabled = false;
        UpdateStatusText.Text = L.Get("About.Downloading");

        var progress = new Progress<double>(p => UpdateStatusText.Text = L.GetFormat("About.DownloadingPercent", p * 100));
        var result = await WslcHost.Default.Update.DownloadAndInstallAsync(info.DownloadUrl, progress);

        if (result.Error is not null)
        {
            UpdateStatusText.Text = result.Error;
            DownloadUpdateBtn.IsEnabled = true;
            return;
        }

        UpdateStatusText.Text = L.Get("About.InstallerLaunched");
        await Task.Delay(500);
        global::WSLCC_App.App.Main?.ExitForUpdate();
    }
}