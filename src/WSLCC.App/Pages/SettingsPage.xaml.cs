using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using WSLCC.App.Services;
using WSLCC.App.ViewModels;
using WSLCC.Core.Services;
using WSLCC_App;

namespace WSLCC.App.Pages;

public sealed partial class SettingsPage : Page
{
    public SettingsViewModel ViewModel { get; }

    public SettingsPage()
    {
        // 先构造 ViewModel 再 InitializeComponent，确保 x:Bind 首帧即可绑定到有效实例。
        ViewModel = new SettingsViewModel(WslcHost.Default);
        InitializeComponent();
        NavigationCacheMode = Microsoft.UI.Xaml.Navigation.NavigationCacheMode.Enabled;
        DataContext = ViewModel;
        IssueReporter.AttachTo(ErrorBar, L.Get("Feedback.Page.Settings"), () => ViewModel.ErrorMessage);
        Loaded += async (_, _) =>
        {
            // The page is kept while another one is shown, and the disks may have changed since.
            if (ViewModel.IsDataManagementSelected) RefreshData();
            await ViewModel.LoadAsync();
        };
    }

    private void NavigateToSection(int index)
    {
        ViewModel.OpenSection(index);
        SubPageScrollViewer.ChangeView(null, 0, null, disableAnimation: true);
        PlaySlideInAnimation(SubPageView, SubPageTranslate, fromOffset: 24);
    }

    private void NavigateBackHome()
    {
        ViewModel.GoHome();
        PlaySlideInAnimation(HomeView, HomeTranslate, fromOffset: -20);
    }

    private static void PlaySlideInAnimation(UIElement target, TranslateTransform transform, double fromOffset)
    {
        var ease = new ExponentialEase { EasingMode = EasingMode.EaseOut, Exponent = 5 };
        var duration = TimeSpan.FromMilliseconds(220);

        var slide = new DoubleAnimation
        {
            From = fromOffset,
            To = 0,
            Duration = duration,
            EasingFunction = ease,
        };
        Storyboard.SetTarget(slide, transform);
        Storyboard.SetTargetProperty(slide, nameof(TranslateTransform.X));

        var fade = new DoubleAnimation
        {
            From = 0,
            To = 1,
            Duration = TimeSpan.FromMilliseconds(160),
            EasingFunction = ease,
        };
        Storyboard.SetTarget(fade, target);
        Storyboard.SetTargetProperty(fade, nameof(UIElement.Opacity));

        var sb = new Storyboard();
        sb.Children.Add(slide);
        sb.Children.Add(fade);
        sb.Begin();
    }

    private void Back_Click(object sender, RoutedEventArgs e) => NavigateBackHome();

    private void BreadcrumbBar_ItemClicked(BreadcrumbBar sender, BreadcrumbBarItemClickedEventArgs args)
    {
        if (args.Index == 0) NavigateBackHome();
    }

    private void OpenHosting_Click(object sender, RoutedEventArgs e) => NavigateToSection(0);

    private void OpenSession_Click(object sender, RoutedEventArgs e) => NavigateToSection(1);

    private void OpenMirror_Click(object sender, RoutedEventArgs e) => NavigateToSection(2);

    private void OpenStartup_Click(object sender, RoutedEventArgs e) => NavigateToSection(3);

    private void OpenAppearance_Click(object sender, RoutedEventArgs e) => NavigateToSection(4);

    private void OpenWslc_Click(object sender, RoutedEventArgs e) => NavigateToSection(5);

    private void OpenDatabase_Click(object sender, RoutedEventArgs e) => NavigateToSection(6);

    private void OpenDataManagement_Click(object sender, RoutedEventArgs e)
    {
        NavigateToSection(SettingsViewModel.DataManagementSection);
        RefreshData();
    }

    // The command does not run twice at the same time, nor during a backup.
    private void RefreshData()
    {
        if (DataPanel.ViewModel.RefreshCommand.CanExecute(null)) DataPanel.ViewModel.RefreshCommand.Execute(null);
    }

    private async void BrowseStoragePath_Click(object sender, RoutedEventArgs e)
    {
        if (await FilePickers.FolderAsync() is { } path) ViewModel.StoragePath = path;
    }

    private async void BrowseComposeDirectory_Click(object sender, RoutedEventArgs e)
    {
        if (await FilePickers.FolderAsync() is { } path) ViewModel.ComposeDirectory = path;
    }

    private async void UninstallWsl_Click(object sender, RoutedEventArgs e)
    {
        var removeDataBox = new CheckBox
        {
            Content = L.Get("Settings.UninstallRemoveData"),
            IsChecked = false,
        };
        var content = new StackPanel
        {
            Spacing = 12,
            Children =
            {
                new TextBlock { Text = L.Get("Settings.UninstallDialogMessage"), TextWrapping = TextWrapping.Wrap },
                removeDataBox,
            },
        };
        if (await Dialogs.ConfirmAsync(
            XamlRoot, L.Get("Settings.UninstallDialogTitle"), content, L.Get("Settings.UninstallDialogConfirm")))
            await ViewModel.UninstallWslAsync(removeDataBox.IsChecked == true);
    }

    private async void ClearAudit_Click(object sender, RoutedEventArgs e)
    {
        if (await Dialogs.ConfirmAsync(
            XamlRoot, L.Get("Settings.ClearAuditDialogTitle"),
            L.Get("Settings.ClearAuditDialogMessage"),
            L.Get("Settings.ClearButton")))
            await ViewModel.ClearAuditLogAsync();
    }
}
