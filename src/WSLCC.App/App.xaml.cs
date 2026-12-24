using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Data;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using Microsoft.Windows.AppLifecycle;
using WSLCC.Core.Services;
using Windows.UI;

namespace WSLCC_App;

public partial class App : Application
{
    private Window? _window;

    public static MainWindow? Main { get; private set; }

    private static readonly string LogPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "WSLCC", "app-crash.log");

    public App()
    {
#if WSLCC_FRAMEWORK_DEPENDENT
        WslcUpdateService.InstallerAssetName = "WSLCC-Setup-framework.exe";
#else
        WslcUpdateService.InstallerAssetName = "WSLCC-Setup.exe";
#endif
        UnhandledException += (_, e) =>
        {
            WriteLog($"UnhandledException: {e.Exception}");
            // Without a window the app would end with no sign of life. The box of the system needs no XAML, which may be what failed.
            if (Main is null)
                _ = MessageBoxW(IntPtr.Zero, L.GetFormat("App.StartFailed", e.Exception.Message, LogPath), "WSLCC", MessageBoxIconError);
        };
        AppDomain.CurrentDomain.UnhandledException += (_, e) => WriteLog($"AppDomain: {e.ExceptionObject}");
        TaskScheduler.UnobservedTaskException += (_, e) => WriteLog($"UnobservedTask: {e.Exception}");
    }

    private const uint MessageBoxIconError = 0x10;

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int MessageBoxW(IntPtr owner, string text, string caption, uint type);

    public static void WriteLog(string message)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(LogPath)!);
            File.AppendAllText(LogPath, $"[{DateTime.Now:O}] {message}{Environment.NewLine}");
        }
        catch
        {
        }
    }

    public static void ApplyTheme(string theme)
    {
        CurrentTheme = theme;

        var window = Main;
        if (window?.Content is FrameworkElement root)
        {
            root.RequestedTheme = MainWindow.ToElementTheme(theme);
        }
        window?.ApplyTitleBarTheme(theme);
        window?.ApplyMiniPanelTheme(theme);
        window?.ApplyTrayTheme(theme);
    }

    public static string CurrentTheme { get; private set; } = "default";

    private const string SingleInstanceKey = "WSLCC.Main";

    // Time for the window to show before the containers of the previous run are started.
    private static readonly TimeSpan RestoreDelay = TimeSpan.FromSeconds(3);

    private static AppInstance? _primaryInstance;

    protected override async void OnLaunched(Microsoft.UI.Xaml.LaunchActivatedEventArgs args)
    {
        if (!TryAcquireSingleInstance())
        {
            return;
        }

        var language = "system";
        try
        {
            await WslcHost.Default.InitializeAsync();
            language = await WslcHost.Default.Settings.GetLanguageAsync();
        }
        catch (Exception ex)
        {
            WriteLog($"InitializeAsync failed: {ex}");
        }
        L.SetLanguage(language);
        // Read before the window exists: the first page lists the containers, and that listing writes
        // a snapshot taken after the restart, where nothing runs yet.
        var containersToRestore = await ReadContainersLeftRunningAsync();
        InitializeComponent();
        ApplyAccentContrast();
        _window = new MainWindow();
        Main = (MainWindow)_window;
        _ = Main.InitializeAppearanceAsync();
        _window.Activate();
        var onboardingPending = await IsOnboardingPendingAsync().ConfigureAwait(false);
        if (onboardingPending)
        {
            // 初始化未完成时不缩到托盘，否则用户看不到引导。
            Main?.DispatcherQueue.TryEnqueue(() => Main?.ShowOnboarding());
        }
        _ = ApplySessionFromSettingsAsync();
        _ = RestoreContainersAsync(containersToRestore);
        _ = AutoCheckUpdateAsync();
        _ = MigrateLegacyComposeAsync();
        if (!onboardingPending)
            _ = ApplyStartMinimizedAsync();
    }

    // Only the look of some buttons depends on it: it must not end the app.
    private void ApplyAccentContrast()
    {
        try
        {
            WSLCC.App.Services.AccentContrast.Apply(Resources);
        }
        catch (Exception ex)
        {
            WriteLog($"The text colour for the accent could not be set: {ex}");
        }
    }

    // Like the settings read above, a database that cannot be read must not end the app.
    private static async Task<bool> IsOnboardingPendingAsync()
    {
        try
        {
            return !await WslcHost.Default.Settings.GetOnboardingCompletedAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            WriteLog($"The onboarding state could not be read: {ex}");
            return false;
        }
    }

    private static bool TryAcquireSingleInstance()
    {
        try
        {
            var instance = AppInstance.FindOrRegisterForKey(SingleInstanceKey);
            if (!instance.IsCurrent)
            {
                _ = instance.RedirectActivationToAsync(AppInstance.GetCurrent().GetActivatedEventArgs());
                Environment.Exit(0);
                return false;
            }

            _primaryInstance = instance;
            instance.Activated += OnPrimaryInstanceActivated;
            return true;
        }
        catch (Exception ex)
        {
            WriteLog($"单实例注册失败，按普通启动处理：{ex}");
            return true;
        }
    }

    private static void OnPrimaryInstanceActivated(object? sender, AppActivationArguments args)
    {
        Main?.DispatcherQueue.TryEnqueue(() => Main?.ShowAndActivate());
    }

    public static void ResetOnboarding()
    {
        try
        {
            _ = WslcHost.Default.Settings.SetOnboardingCompletedAsync(false);
        }
        catch (Exception ex)
        {
            WriteLog($"重置初始化状态失败：{ex}");
        }
    }

    public static void ShowOnboarding()
    {
        Main?.DispatcherQueue.TryEnqueue(() => Main?.ShowOnboarding());
    }

    private static async Task ApplyStartMinimizedAsync()
    {
        try
        {
            if (!await WslcHost.Default.Settings.GetStartMinimizedAsync().ConfigureAwait(false)) return;
            await Task.Delay(200).ConfigureAwait(false);
            Main?.DispatcherQueue.TryEnqueue(() => Main?.StartMinimizedToTray());
        }
        catch (Exception ex)
        {
            WriteLog($"启动最小化失败：{ex}");
        }
    }

    private static async Task ApplySessionFromSettingsAsync()
    {
        try
        {
            var session = await WslcHost.Default.Settings.GetSessionConfigAsync().ConfigureAwait(false);
            WslcHost.Default.Runner.Session = await ResolveSessionNameAsync(session.Name).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            WriteLog($"应用会话配置失败：{ex}");
        }
    }

    /// <summary>The configured session when it exists; null means the default session of wslc.</summary>
    internal static async Task<string?> ResolveSessionNameAsync(string configuredName)
    {
        if (string.IsNullOrWhiteSpace(configuredName)) return null;
        try
        {
            var sessions = await WslcHost.Default.System.ListSessionsAsync().ConfigureAwait(false);
            if (sessions.Any(s => s.Name.Equals(configuredName, StringComparison.OrdinalIgnoreCase)))
                return configuredName;
            WriteLog($"会话 '{configuredName}' 不存在，回退到 wslc 默认会话。");
        }
        catch (Exception ex)
        {
            WriteLog($"校验会话 '{configuredName}' 失败，回退到默认会话：{ex}");
        }
        return null;
    }

    private static async Task MigrateLegacyComposeAsync()
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
            await WslcHost.Default.Compose.MigrateLegacyComposeProjectsAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            WriteLog($"迁移旧 Compose 目录失败：{ex}");
        }
    }

    private static async Task AutoCheckUpdateAsync()
    {
        try
        {
            var enabled = await WslcHost.Default.Settings.GetAutoCheckUpdateEnabledAsync().ConfigureAwait(false);
            if (!enabled) return;
            await Task.Delay(TimeSpan.FromSeconds(4)).ConfigureAwait(false);
            _ = WslcHost.Default.Update.CheckAsync();
        }
        catch (Exception ex)
        {
            WriteLog($"检查更新失败：{ex}");
        }
    }

    /// <summary>The containers that ran in the last listing of the previous run; empty when the option is off.</summary>
    private static async Task<IReadOnlyList<string>> ReadContainersLeftRunningAsync()
    {
        try
        {
            var enabled = await WslcHost.Default.Settings.GetStartupContainersEnabledAsync().ConfigureAwait(false);
            if (!enabled) return [];

            return await WslcHost.Default.History.QueryRunningInLastListingAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            WriteLog($"恢复开机容器失败：{ex}");
            return [];
        }
    }

    private static async Task RestoreContainersAsync(IReadOnlyList<string> names)
    {
        if (names.Count == 0) return;
        await Task.Delay(RestoreDelay).ConfigureAwait(false);
        foreach (var name in names)
        {
            try
            {
                await WslcHost.Default.Containers.StartAsync(name).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                WriteLog($"启动容器 {name} 失败：{ex}");
            }
        }
    }
}
