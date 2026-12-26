using System.Runtime.InteropServices;
using Microsoft.UI;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI;
using WSLCC.App.Mini;
using WSLCC.App.Pages;
using WSLCC.App.Services;
using WSLCC.Core;
using WSLCC.Core.Services;

namespace WSLCC_App;

public sealed partial class MainWindow : Window
{
    private readonly TrayIconService _tray = new();
    private MiniWindow? _miniWindow;
    private bool _trayMiniPanelEnabled = true;
    private bool _forceExit;
    private bool _isClosing;
    private bool _isInFront;

    private const int MinimumWidth = 960;
    private const int MinimumHeight = 640;

    public MainWindow()
    {
        InitializeComponent();
        Title = L.Get("MainWindow.Title");
        AppVersionText.Text = $"v{AppVersion.Number}";

        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        AppTitleBar.ActualThemeChanged += (_, _) => ApplyWindowButtonColors();
        // 半高标题栏：Standard 为常规高度（约 32px），Tall 为 48px。
        AppWindow.TitleBar.PreferredHeightOption = TitleBarHeightOption.Standard;
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.ico"));
        _ = RestoreNavLayoutAsync();
        // The logs page receives its container this way, and needs it again after the tray released the page.
        NavFrame.Navigated += (_, e) => _lastPageParameter = e.Parameter;
        // Selected here and not in the markup: that selection arrives after the window loads,
        // and it opened the home page over the first-run guide.
        NavigateToHome();

        CreateTrayIcon();
        _ = RefreshTrayPreferencesAsync();

        Activated += (_, e) =>
        {
            _isInFront = e.WindowActivationState != WindowActivationState.Deactivated;
            RestorePageContent();
        };
        AppWindow.Closing += OnAppWindowClosing;

        if (Content is FrameworkElement root)
        {
            root.Loaded += (_, _) =>
            {
                ApplyMinimumSize(root.XamlRoot);
                root.XamlRoot.Changed += (changed, _) => ApplyMinimumSize(changed);
                if (_pendingBackdropStyle < 0) return;
                var style = _pendingBackdropStyle;
                _pendingBackdropStyle = -1;
                ApplyBackdropStyle(style);
            };
        }
    }

    // The presenter counts in pixels of the screen: at 150% a fixed 960 left the pages two thirds of the width they need.
    private void ApplyMinimumSize(XamlRoot root)
    {
        if (AppWindow.Presenter is not OverlappedPresenter presenter) return;
        var screen = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Nearest).WorkArea;
        presenter.PreferredMinimumWidth = Math.Min((int)(MinimumWidth * root.RasterizationScale), screen.Width);
        presenter.PreferredMinimumHeight = Math.Min((int)(MinimumHeight * root.RasterizationScale), screen.Height);
    }

    private int _pendingBackdropStyle = -1;
    private bool _hasBackdropStyle;
    private bool _hasTheme;

    private void CreateTrayIcon()
    {
        try
        {
            _tray.LeftClickRequested += OnTrayLeftClick;
            _tray.OpenRequested += ShowMainWindow;
            _tray.MiniPanelRequested += ToggleMiniWindow;
            _tray.SettingsRequested += ShowSettings;
            _tray.ExitRequested += ExitFromTray;
            _tray.ApplyTheme(ToElementTheme(App.CurrentTheme));
            _tray.Show(true);
        }
        catch (Exception ex)
        {
            App.WriteLog($"创建托盘图标失败：{ex}");
        }
    }

    internal static ElementTheme ToElementTheme(string theme) => theme switch
    {
        "dark" => ElementTheme.Dark,
        "light" => ElementTheme.Light,
        _ => ElementTheme.Default,
    };

    public void ApplyTitleBarTheme(string theme)
    {
        _hasTheme = true;
        AppWindow.TitleBar.PreferredTheme = ToElementTheme(theme) switch
        {
            ElementTheme.Dark => TitleBarTheme.Dark,
            ElementTheme.Light => TitleBarTheme.Light,
            _ => TitleBarTheme.UseDefaultAppMode,
        };
        ApplyWindowButtonColors();
    }

    // The TitleBar control gives the buttons of the active window the colours of the Windows theme, whatever theme the
    // app has: white on a light window. It does so on each change of theme, so these are set after it.
    private void ApplyWindowButtonColors()
    {
        var light = AppTitleBar.ActualTheme == ElementTheme.Light;
        var bar = AppWindow.TitleBar;
        bar.ButtonForegroundColor = bar.ButtonHoverForegroundColor = bar.ButtonPressedForegroundColor = light ? Colors.Black : Colors.White;
        bar.ButtonHoverBackgroundColor = light ? Color.FromArgb(255, 233, 233, 233) : Color.FromArgb(255, 45, 45, 45);
        bar.ButtonPressedBackgroundColor = light ? Color.FromArgb(255, 237, 237, 237) : Color.FromArgb(255, 41, 41, 41);
    }

    private void OnAppWindowClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (_forceExit)
        {
            _tray.Dispose();
            return;
        }

        // The saved answer is read without holding this thread; the window closes after that.
        args.Cancel = true;
        _ = CloseAsPreferredAsync();
    }

    private async Task CloseAsPreferredAsync()
    {
        // A second click on the close button must not ask the same question again.
        if (_isClosing) return;
        _isClosing = true;
        try
        {
            var behavior = "ask";
            try
            {
                behavior = await WslcHost.Default.Settings.GetCloseBehaviorAsync();
            }
            catch (Exception ex)
            {
                App.WriteLog($"The saved close behaviour could not be read: {ex}");
            }
            if (behavior == "tray") MinimizeToTray();
            else if (behavior == "exit") ExitFromTray();
            else await ShowCloseBehaviorDialogAsync();
        }
        finally
        {
            _isClosing = false;
        }
    }

    private async Task ShowCloseBehaviorDialogAsync()
    {
        var remember = new CheckBox { Content = L.Get("MainWindow.CloseDialogRemember"), VerticalAlignment = VerticalAlignment.Center };
        var dialog = new ContentDialog
        {
            Title = L.Get("MainWindow.CloseDialogTitle"),
            Content = new StackPanel
            {
                Spacing = 12,
                Children =
                {
                    new TextBlock { Text = L.Get("MainWindow.CloseDialogMessage"), TextWrapping = TextWrapping.Wrap },
                    remember,
                },
            },
            PrimaryButtonText = L.Get("MainWindow.CloseDialogMinimize"),
            SecondaryButtonText = L.Get("MainWindow.CloseDialogExit"),
            CloseButtonText = L.Get("MainWindow.CloseDialogCancel"),
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = this.Content?.XamlRoot,
        };

        var result = await dialog.ShowQueuedAsync();
        if (result == ContentDialogResult.Primary)
        {
            if (remember.IsChecked == true)
                try { await WslcHost.Default.Settings.SetCloseBehaviorAsync("tray"); } catch { }
            MinimizeToTray();
        }
        else if (result == ContentDialogResult.Secondary)
        {
            if (remember.IsChecked == true)
                try { await WslcHost.Default.Settings.SetCloseBehaviorAsync("exit"); } catch { }
            ExitFromTray();
        }
    }

    private void MinimizeToTray()
    {
        AppWindow.Hide();
        ReleasePageContent();
        _ = NotifyMinimizedAsync();
    }

    private async Task NotifyMinimizedAsync()
    {
        try
        {
            if (await WslcHost.Default.Settings.GetMinimizeNotifyEnabledAsync())
                _tray.ShowBalloon(L.Get("App.Title"), L.Get("MainWindow.MinimizedBalloon"));
        }
        catch (Exception ex)
        {
            App.WriteLog($"The notice of the tray could not be shown: {ex}");
        }
    }

    /// <summary>Says how a task left in the background ended. It stays above the pages until the user closes it.</summary>
    internal void ShowNotice(string title, string message, bool failed, Func<Task> showDetails)
    {
        var details = new Button { Content = L.Get("Column.Details") };
        details.Click += async (_, _) => await showDetails();
        var bar = new InfoBar
        {
            Title = title,
            Message = message,
            Severity = failed ? InfoBarSeverity.Error : InfoBarSeverity.Informational,
            ActionButton = details,
            IsOpen = true,
            // The sides of the pages.
            Margin = new Thickness(32, 16, 32, 0),
        };
        bar.Closed += (_, _) => NoticePanel.Children.Remove(bar);
        NoticePanel.Children.Insert(0, bar);
        // In the tray or behind another window the bar is not seen.
        if (_isInFront) return;
        try
        {
            _tray.ShowBalloon(title, message);
        }
        catch (Exception ex)
        {
            App.WriteLog($"The notice of the tray could not be shown: {ex}");
        }
    }

    private Type? _lastPageType;
    private object? _lastPageParameter;

    private void CaptureCurrentPage()
    {
        if (NavFrame.Content is not null)
            _lastPageType = NavFrame.Content.GetType();
        // The user may have chosen another container since the page opened.
        if (NavFrame.Content is LogsPage logs) _lastPageParameter = logs.ViewModel.SelectedContainerName;
    }

    private void ReleasePageContent()
    {
        try
        {
            CaptureCurrentPage();
            NavFrame.Content = null;
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Optimized, blocking: false);
            TrimWorkingSet();
        }
        catch (Exception ex)
        {
            App.WriteLog($"释放页面内容失败：{ex}");
        }
    }

    private static void TrimWorkingSet()
    {
        try
        {
            using var process = System.Diagnostics.Process.GetCurrentProcess();
            _ = EmptyWorkingSet(process.Handle);
        }
        catch
        {
        }
    }

    [DllImport("psapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EmptyWorkingSet(IntPtr hProcess);

    private void RestorePageContent()
    {
        if (NavFrame.Content is not null || _lastPageType is null) return;
        try
        {
            NavFrame.Navigate(_lastPageType, _lastPageParameter);
        }
        catch (Exception ex)
        {
            App.WriteLog($"恢复页面内容失败：{ex}");
            NavFrame.Navigate(typeof(HomePage));
        }
    }

    private void OnTrayLeftClick()
    {
        if (_trayMiniPanelEnabled) ToggleMiniWindow();
        else ShowMainWindow();
    }

    public async Task RefreshTrayPreferencesAsync()
    {
        try
        {
            _trayMiniPanelEnabled = await WslcHost.Default.Settings.GetTrayMiniPanelEnabledAsync();
        }
        catch (Exception ex)
        {
            App.WriteLog($"读取托盘偏好失败：{ex}");
        }
    }

    public void SetTrayMiniPanelEnabled(bool enabled) => _trayMiniPanelEnabled = enabled;

    public void StartMinimizedToTray() => MinimizeToTray();

    private void ToggleMiniWindow()
    {
        EnsureMiniWindow();
        _miniWindow!.ToggleVisible();
    }

    private void EnsureMiniWindow()
    {
        if (_miniWindow is not null) return;
        var mini = new MiniWindow();
        mini.Dismissed += (_, _) => _miniWindow = null;
        _miniWindow = mini;
    }

    public void ApplyMiniPanelTheme(string theme)
        => _miniWindow?.ApplyTheme(theme);

    public void ShowAndActivate()
    {
        RestorePageContent();
        AppWindow.Show();
        SetForegroundWindow(WinRT.Interop.WindowNative.GetWindowHandle(this));
    }

    public void ShowContainers()
    {
        SelectNavItem("containers");
        if (NavFrame.Content is not ContainersPage) NavFrame.Navigate(typeof(ContainersPage));
        ShowAndActivate();
    }

    private bool _suppressNavNavigation;

    private void SelectNavItem(string tag)
    {
        foreach (var item in NavView.MenuItems.OfType<NavigationViewItem>())
        {
            if (item.Tag is string value && value == tag)
            {
                _suppressNavNavigation = true;
                try
                {
                    NavView.SelectedItem = item;
                }
                finally
                {
                    _suppressNavNavigation = false;
                }
                return;
            }
        }
    }

    private void ShowMainWindow() => ShowAndActivate();

    private void ShowSettings()
    {
        RestorePageContent();
        ClearNavSelection();
        NavFrame.Navigate(typeof(SettingsPage));
        ShowAndActivate();
    }

    public void ApplyTrayTheme(string theme) => _tray.ApplyTheme(ToElementTheme(theme));

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    private void ExitFromTray()
    {
        _forceExit = true;
        CloseMiniWindow();
        _tray.Dispose();
        Close();
    }

    public void ExitForUpdate() => ExitFromTray();

    private void CloseMiniWindow()
    {
        if (_miniWindow is null) return;
        _miniWindow.ForceClose();
        _miniWindow = null;
    }

    /// <summary>背景材质：0=亚克力，1=Mica，2=纯色。不支持的会回退。</summary>
    public void ApplyBackdropStyle(int style)
    {
        _hasBackdropStyle = true;
        if (Content is not FrameworkElement root || !root.IsLoaded)
        {
            _pendingBackdropStyle = style;
            return;
        }

        try
        {
            switch (style)
            {
                case 1 when Microsoft.UI.Composition.SystemBackdrops.MicaController.IsSupported():
                    SystemBackdrop = new MicaBackdrop { Kind = MicaKind.Base };
                    break;
                case 2:
                    SystemBackdrop = null;
                    break;
                default:
                    if (Microsoft.UI.Composition.SystemBackdrops.DesktopAcrylicController.IsSupported())
                        SystemBackdrop = new AlwaysActiveAcrylicBackdrop();
                    else if (Microsoft.UI.Composition.SystemBackdrops.MicaController.IsSupported())
                        SystemBackdrop = new MicaBackdrop { Kind = MicaKind.Base };
                    else
                        SystemBackdrop = null;
                    break;
            }
        }
        catch
        {
        }
        _miniWindow?.ApplyBackdropStyle(style);
    }

    /// <summary>Called when App.Main is set: ApplyTheme needs it, and did nothing from the constructor.</summary>
    internal async Task InitializeAppearanceAsync()
    {
        try
        {
            var saved = await WslcHost.Default.Settings.GetBackdropStyleAsync();
            // One that the user chose while this was read is newer.
            if (!_hasBackdropStyle) ApplyBackdropStyle(saved);
            var theme = await WslcHost.Default.Settings.GetThemeAsync();
            if (!_hasTheme) global::WSLCC_App.App.ApplyTheme(theme);
        }
        catch (Exception ex)
        {
            App.WriteLog($"The saved appearance could not be applied: {ex}");
        }
    }

    public void NavigateToLogs(string containerName)
    {
        // 同步导航选中项：否则选中项仍停在「容器」，
        // 用户再点「容器」时 SelectionChanged 不触发，会卡在日志页无法退出。
        SelectNavItem("logs");
        NavFrame.Navigate(typeof(LogsPage), containerName);
    }

    public void NavigateToHome()
    {
        SelectNavItem("home");
        NavFrame.Navigate(typeof(HomePage));
    }

    public void ShowOnboarding()
    {
        RestorePageContent();
        ClearNavSelection();
        NavFrame.Navigate(typeof(OnboardingPage));
        ShowAndActivate();
    }

    private void ClearNavSelection()
    {
        _suppressNavNavigation = true;
        try
        {
            NavView.SelectedItem = null;
        }
        finally
        {
            _suppressNavNavigation = false;
        }
    }

    public void ApplyNavLayout(bool isTop)
        => NavView.PaneDisplayMode = isTop ? NavigationViewPaneDisplayMode.Top : NavigationViewPaneDisplayMode.Left;

    private async Task RestoreNavLayoutAsync()
    {
        try
        {
            var layout = await WslcHost.Default.Settings.GetNavLayoutAsync().ConfigureAwait(true);
            ApplyNavLayout(layout == "top");
        }
        catch (Exception ex)
        {
            App.WriteLog($"恢复导航布局失败：{ex}");
        }
    }

    private void NavView_SelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (_suppressNavNavigation) return;
        if (args.IsSettingsSelected)
        {
            NavFrame.Navigate(typeof(SettingsPage));
            return;
        }
        if (args.SelectedItem is not NavigationViewItem item) return;
        switch (item.Tag)
        {
            case "home":
                NavFrame.Navigate(typeof(HomePage));
                break;
            case "wsl":
                NavFrame.Navigate(typeof(WslPage));
                break;
            case "containers":
                NavFrame.Navigate(typeof(ContainersPage));
                break;
            case "compose":
                NavFrame.Navigate(typeof(ComposePage));
                break;
            case "images":
                NavFrame.Navigate(typeof(ImagesPage));
                break;
            case "volumes":
                NavFrame.Navigate(typeof(VolumesPage));
                break;
            case "networks":
                NavFrame.Navigate(typeof(NetworksPage));
                break;
            case "logs":
                NavFrame.Navigate(typeof(LogsPage));
                break;
            case "events":
                NavFrame.Navigate(typeof(EventsPage));
                break;
            case "activity":
                NavFrame.Navigate(typeof(ActivityPage));
                break;
            case "about":
                NavFrame.Navigate(typeof(AboutPage));
                break;
            default:
                throw new InvalidOperationException($"Unknown navigation item tag: {item.Tag}");
        }
    }
}