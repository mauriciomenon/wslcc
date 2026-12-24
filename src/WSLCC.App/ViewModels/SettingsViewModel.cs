using System.Collections.ObjectModel;
using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using WSLCC.Core.Services;
using WSLCC_App;

namespace WSLCC.App.ViewModels;

public sealed record SettingsSectionModel(string Title, string Description, string Glyph);

public partial class SettingsViewModel : ObservableObject
{
    private readonly WslcHost _host;
    private bool _suppressAutoSave = true;
    private bool _provisioningLoaded;
    private bool _wslcChecked;

    [ObservableProperty]
    public partial string SessionName { get; set; }

    [ObservableProperty]
    public partial string StoragePath { get; set; }

    [ObservableProperty]
    public partial string CpuCount { get; set; }

    [ObservableProperty]
    public partial string MemoryMb { get; set; }

    [ObservableProperty]
    public partial string RegistryMirror { get; set; }

    [ObservableProperty]
    public partial int BackdropStyle { get; set; }

    [ObservableProperty]
    public partial string Theme { get; set; }

    [ObservableProperty]
    public partial string Language { get; set; }

    public IReadOnlyList<ThemeOption> LanguageOptions { get; } =
    [
        new("system", L.Get("Settings.LanguageSystem")),
        new("zh-Hans", L.Get("Settings.LanguageSimplifiedChinese")),
        new("en-US", L.Get("Settings.LanguageEnglish")),
        new("pt-BR", L.Get("Settings.LanguagePortuguese"))
    ];

    public ObservableCollection<ThemeOption> ThemeOptions { get; } = new()
    {
        new("default", L.Get("Settings.ThemeSystem")),
        new("light", L.Get("Settings.ThemeLight")),
        new("dark", L.Get("Settings.ThemeDark")),
    };

    public ObservableCollection<BackdropOption> BackdropOptions { get; } = new()
    {
        new(0, L.Get("Settings.BackdropAcrylic")),
        new(1, L.Get("Settings.BackdropMica")),
        new(2, L.Get("Settings.BackdropSolid")),
    };

    [ObservableProperty]
    public partial string ComposeDirectory { get; set; }

    [ObservableProperty]
    public partial string MaxStorageSize { get; set; }

    [ObservableProperty]
    public partial string IdleTimeout { get; set; }

    [ObservableProperty]
    public partial string BindingAddress { get; set; }

    [ObservableProperty]
    public partial string HostLoopback { get; set; }

    public record CredentialStoreOption(string Value, string Label);

    [ObservableProperty]
    public partial string CredentialStore { get; set; }

    public ObservableCollection<CredentialStoreOption> CredentialStoreOptions { get; } = new()
    {
        new("wincred", L.Get("Settings.CredentialStoreWincred")),
        new("file", L.Get("Settings.CredentialStoreFile")),
    };

    public bool IsLoaded { get; private set; }

    public string SettingsFilePath => _host.SettingsFile.FilePath;

    [ObservableProperty]
    public partial string DatabasePath { get; set; }

    [ObservableProperty]
    public partial string DatabaseFileSize { get; set; }

    [ObservableProperty]
    public partial string AuditCount { get; set; }

    [ObservableProperty]
    public partial string PullCount { get; set; }

    [ObservableProperty]
    public partial string SnapshotCount { get; set; }

    [ObservableProperty]
    public partial string SaveMessage { get; set; }

    [ObservableProperty]
    public partial bool HasSaveMessage { get; set; }

    [ObservableProperty]
    public partial string ErrorMessage { get; set; }

    [ObservableProperty]
    public partial bool HasError { get; set; }

    [ObservableProperty]
    public partial string WslcCurrentVersion { get; set; }

    [ObservableProperty]
    public partial string WslcLatestVersion { get; set; }

    [ObservableProperty]
    public partial string WslcActionText { get; set; }

    [ObservableProperty]
    public partial string WslcActionMessage { get; set; }

    [ObservableProperty]
    public partial bool IsProvisioningBusy { get; set; }

    [ObservableProperty]
    public partial bool IsSavingSession { get; set; }

    [ObservableProperty]
    public partial bool IsWslcBusy { get; set; }

    [ObservableProperty]
    public partial bool IsDatabaseBusy { get; set; }

    public record CloseBehaviorOption(string Value, string Label);

    public record BackdropOption(int Value, string Label);

    public record ThemeOption(string Value, string Label);

    [ObservableProperty]
    public partial string CloseBehavior { get; set; }

    [ObservableProperty]
    public partial string ProvisioningStage { get; set; }

    [ObservableProperty]
    public partial string ProvisioningVersion { get; set; }

    [ObservableProperty]
    public partial string ProvisioningMessage { get; set; }

    public bool HasProvisioningMessage => !string.IsNullOrWhiteSpace(ProvisioningMessage);

    partial void OnProvisioningMessageChanged(string value)
        => OnPropertyChanged(nameof(HasProvisioningMessage));

    [ObservableProperty]
    public partial int HostingModeIndex { get; set; }

    [ObservableProperty]
    public partial int NavLayoutIndex { get; set; }

    public ObservableCollection<NavLayoutOption> NavLayoutOptions { get; } = new()
    {
        new(0, L.Get("Settings.NavLayoutLeft")),
        new(1, L.Get("Settings.NavLayoutTop")),
    };

    public record NavLayoutOption(int Value, string Label);

    public ObservableCollection<HostingModeOption> HostingModeOptions { get; } = new()
    {
        new(0, L.Get("Settings.HostingModeFull")),
        new(1, L.Get("Settings.HostingModeManage")),
    };

    public record HostingModeOption(int Value, string Label);

    [ObservableProperty]
    public partial bool StartupEnabled { get; set; }

    [ObservableProperty]
    public partial bool StartupContainersEnabled { get; set; }

    [ObservableProperty]
    public partial bool AutoCheckUpdate { get; set; }

    [ObservableProperty]
    public partial bool MinimizeTrayNotify { get; set; }

    [ObservableProperty]
    public partial bool TrayMiniPanel { get; set; }

    [ObservableProperty]
    public partial bool StartMinimized { get; set; }

    public ObservableCollection<CloseBehaviorOption> CloseBehaviorOptions { get; } = new()
    {
        new("ask", L.Get("Settings.CloseBehaviorAsk")),
        new("tray", L.Get("Settings.CloseBehaviorTray")),
        new("exit", L.Get("Settings.CloseBehaviorExit")),
    };

    public ObservableCollection<string> BreadcrumbItems { get; } = new();

    public ObservableCollection<SettingsSectionModel> Sections { get; } = new()
    {
        new(L.Get("Settings.Hosting"), L.Get("Settings.HostingHint"), "\uE7F1"),
        new(L.Get("Settings.SessionSectionTitle.Text"), L.Get("Settings.SessionSectionHint"), "\uE8B7"),
        new(L.Get("Settings.ImageCompose"), L.Get("Settings.ImageComposeHint"), "\uE8F4"),
        new(L.Get("Settings.StartupTray"), L.Get("Settings.StartupSectionHint"), "\uE7E8"),
        new(L.Get("Settings.Appearance"), L.Get("Settings.AppearanceSectionHint"), "\uE790"),
        new(L.Get("Settings.WslcSectionTitle.Text"), L.Get("Settings.WslcManagementHint"), "\uE946"),
        new(L.Get("Settings.DatabaseSectionTitle.Text"), L.Get("Settings.DatabaseHint"), "\uE74E"),
    };

    /// <summary>-1 表示显示分类列表（设置首页）。>=0 表示进入了对应子页。</summary>
    [ObservableProperty]
    public partial int ActiveSectionIndex { get; set; }

    public bool IsHomeVisible => ActiveSectionIndex < 0;

    public bool IsSubPageVisible => ActiveSectionIndex >= 0;

    public string ActiveSectionTitle => ActiveSectionIndex >= 0 && ActiveSectionIndex < Sections.Count
        ? Sections[ActiveSectionIndex].Title
        : string.Empty;

    public bool IsHostingSelected => ActiveSectionIndex == 0;
    public bool IsSessionSelected => ActiveSectionIndex == 1;
    public bool IsMirrorSelected => ActiveSectionIndex == 2;
    public bool IsStartupSelected => ActiveSectionIndex == 3;
    public bool IsAppearanceSelected => ActiveSectionIndex == 4;
    public bool IsWslcSelected => ActiveSectionIndex == 5;
    public bool IsDatabaseSelected => ActiveSectionIndex == 6;

    // 首页分类卡片的实时摘要文本
    public string HostingSummary => HostingModeIndex == 1 ? L.Get("Settings.HostingModeManage") : L.Get("Settings.HostingModeFull");

    public string AppearanceSummary
    {
        get
        {
            var themeLabel = ThemeOptions.FirstOrDefault(t => t.Value == Theme)?.Label ?? L.Get("Settings.ThemeSystem");
            var backdropLabel = BackdropOptions.FirstOrDefault(b => b.Value == BackdropStyle)?.Label ?? L.Get("Settings.BackdropAcrylic");
            var navLabel = NavLayoutIndex == 1 ? L.Get("Settings.NavLayoutTopSummary") : L.Get("Settings.NavLayoutLeftSummary");
            return $"{themeLabel} · {backdropLabel} · {navLabel}";
        }
    }

    public string MirrorSummary => string.IsNullOrWhiteSpace(RegistryMirror)
        ? L.Get("Settings.ImageComposeHint")
        : L.GetFormat("Settings.MirrorSummary", RegistryMirror);

    public string StartupSummary
    {
        get
        {
            var closeLabel = CloseBehaviorOptions.FirstOrDefault(c => c.Value == CloseBehavior)?.Label ?? L.Get("Settings.CloseAskEveryTime");
            return StartupEnabled ? L.GetFormat("Settings.StartupSummaryOn", closeLabel) : L.GetFormat("Settings.StartupSummaryOff", closeLabel);
        }
    }

    public IAsyncRelayCommand LoadCommand { get; }
    public IAsyncRelayCommand SaveCommand { get; }
    public IAsyncRelayCommand CheckWslcCommand { get; }
    public IAsyncRelayCommand InstallWslcCommand { get; }
    public IAsyncRelayCommand RefreshProvisioningCommand { get; }
    public IAsyncRelayCommand EnableComponentsCommand { get; }
    public IAsyncRelayCommand InstallWslCommand { get; }
    public IAsyncRelayCommand UpgradeWslCommand { get; }
    public IAsyncRelayCommand RefreshDatabaseStatsCommand { get; }
    public IRelayCommand OpenDataManagementCommand { get; }
    public IRelayCommand RerunOnboardingCommand { get; }
    public IRelayCommand ResetMirrorCommand { get; }
    public IRelayCommand ResetSessionDefaultsCommand { get; }
    public IRelayCommand OpenSettingsFileCommand { get; }
    public IRelayCommand OpenDatabaseFolderCommand { get; }

    public SettingsViewModel(WslcHost host)
    {
        _host = host;
        ActiveSectionIndex = -1;
        Language = "system";
        SessionName = string.Empty;
        StoragePath = string.Empty;
        CpuCount = string.Empty;
        MemoryMb = string.Empty;
        RegistryMirror = string.Empty;
        ComposeDirectory = string.Empty;
        MaxStorageSize = string.Empty;
        IdleTimeout = string.Empty;
        BindingAddress = string.Empty;
        HostLoopback = string.Empty;
        CredentialStore = "wincred";
        Theme = "default";
        DatabasePath = _host.Database.DatabasePath;
        DatabaseFileSize = "-";
        AuditCount = "-";
        PullCount = "-";
        SnapshotCount = "-";
        SaveMessage = string.Empty;
        ErrorMessage = string.Empty;
        WslcCurrentVersion = "-";
        WslcLatestVersion = "-";
        WslcActionText = L.Get("Settings.WslcActionInstallOrUpgrade");
        WslcActionMessage = L.Get("Settings.WslcCheckPrompt");
        CloseBehavior = "ask";
        ProvisioningStage = L.Get("Settings.StageNotChecked");
        ProvisioningVersion = "-";
        ProvisioningMessage = string.Empty;

        LoadCommand = new AsyncRelayCommand(LoadAsync);
        SaveCommand = new AsyncRelayCommand(SaveSessionAsync);
        CheckWslcCommand = new AsyncRelayCommand(CheckWslcAsync);
        InstallWslcCommand = new AsyncRelayCommand(InstallWslcAsync);
        RefreshProvisioningCommand = new AsyncRelayCommand(() => RefreshProvisioningAsync(includeLatestVersion: true));
        EnableComponentsCommand = new AsyncRelayCommand(EnableComponentsAsync);
        InstallWslCommand = new AsyncRelayCommand(InstallWslAsync);
        UpgradeWslCommand = new AsyncRelayCommand(UpgradeWslAsync);
        RefreshDatabaseStatsCommand = new AsyncRelayCommand(RefreshDatabaseStatsAsync);
        OpenDataManagementCommand = new RelayCommand(OpenDataManagement);
        RerunOnboardingCommand = new RelayCommand(RerunOnboarding);
        ResetMirrorCommand = new RelayCommand(ResetMirror);
        ResetSessionDefaultsCommand = new RelayCommand(ResetSessionDefaults);
        OpenSettingsFileCommand = new RelayCommand(OpenSettingsFile);
        OpenDatabaseFolderCommand = new RelayCommand(OpenDatabaseFolder);
    }

    partial void OnActiveSectionIndexChanged(int value)
    {
        BreadcrumbItems.Clear();
        if (value >= 0 && value < Sections.Count)
        {
            BreadcrumbItems.Add(L.Get("Settings.TitleText.Text"));
            BreadcrumbItems.Add(Sections[value].Title);
        }

        HasSaveMessage = false;
        HasError = false;

        OnPropertyChanged(nameof(IsHomeVisible));
        OnPropertyChanged(nameof(IsSubPageVisible));
        OnPropertyChanged(nameof(ActiveSectionTitle));
        OnPropertyChanged(nameof(IsHostingSelected));
        OnPropertyChanged(nameof(IsSessionSelected));
        OnPropertyChanged(nameof(IsMirrorSelected));
        OnPropertyChanged(nameof(IsStartupSelected));
        OnPropertyChanged(nameof(IsAppearanceSelected));
        OnPropertyChanged(nameof(IsWslcSelected));
        OnPropertyChanged(nameof(IsDatabaseSelected));
    }

    public void OpenSection(int index)
    {
        if (index < 0 || index >= Sections.Count) return;
        ActiveSectionIndex = index;

        // 按需懒加载耗时较长的子页数据，避免进入设置首页时卡顿
        if (index == 0 && !_provisioningLoaded && !IsProvisioningBusy)
        {
            _ = LoadProvisioningAsync();
        }
        else if (index == 5 && !_wslcChecked && !IsWslcBusy)
        {
            _ = CheckWslcAsync();
        }
        else if (index == 6 && !IsDatabaseBusy)
        {
            _ = RefreshDatabaseStatsAsync();
        }
    }

    public void GoHome() => ActiveSectionIndex = -1;

    partial void OnStartupEnabledChanged(bool value)
    {
        OnPropertyChanged(nameof(StartupSummary));
        if (_suppressAutoSave) return;
        _ = RunAutoSaveAsync(async () =>
        {
            var ok = await Task.Run(() => _host.Startup.SetEnabled(value));
            if (!ok) throw new InvalidOperationException(L.Get("Settings.StartupRegistryFailed"));
        });
    }

    partial void OnStartupContainersEnabledChanged(bool value)
        => AutoSave(() => _host.Settings.SetStartupContainersEnabledAsync(value));

    partial void OnAutoCheckUpdateChanged(bool value)
        => AutoSave(() => _host.Settings.SetAutoCheckUpdateEnabledAsync(value));

    partial void OnMinimizeTrayNotifyChanged(bool value)
        => AutoSave(() => _host.Settings.SetMinimizeNotifyEnabledAsync(value));

    partial void OnTrayMiniPanelChanged(bool value)
    {
        if (_suppressAutoSave) return;
        global::WSLCC_App.App.Main?.SetTrayMiniPanelEnabled(value);
        AutoSave(() => _host.Settings.SetTrayMiniPanelEnabledAsync(value));
    }

    partial void OnCloseBehaviorChanged(string value)
    {
        if (string.IsNullOrEmpty(value)) return;
        OnPropertyChanged(nameof(StartupSummary));
        AutoSave(() => _host.Settings.SetCloseBehaviorAsync(value));
    }

    partial void OnStartMinimizedChanged(bool value)
        => AutoSave(() => _host.Settings.SetStartMinimizedAsync(value));

    partial void OnHostingModeIndexChanged(int value)
    {
        if (value < 0) return;
        OnPropertyChanged(nameof(HostingSummary));
        if (_suppressAutoSave) return;
        AutoSave(() => _host.Settings.SetHostingModeAsync(
            value == 1 ? WslcHostingMode.ManageInstalled : WslcHostingMode.FullHosting));
    }

    partial void OnNavLayoutIndexChanged(int value)
    {
        if (value < 0) return;
        OnPropertyChanged(nameof(AppearanceSummary));
        if (_suppressAutoSave) return;
        global::WSLCC_App.App.Main?.ApplyNavLayout(value == 1);
        AutoSave(() => _host.Settings.SetNavLayoutAsync(value == 1 ? "top" : "left"));
    }

    partial void OnBackdropStyleChanged(int value)
    {
        if (value < 0) return;
        OnPropertyChanged(nameof(AppearanceSummary));
        if (_suppressAutoSave) return;
        _ = ApplyBackdropStyleAsync(value);
    }

    partial void OnLanguageChanged(string value)
    {
        if (!string.IsNullOrEmpty(value))
            AutoSave(() => _host.Settings.SetLanguageAsync(value));
    }

    partial void OnThemeChanged(string value)
    {
        if (string.IsNullOrEmpty(value)) return;
        OnPropertyChanged(nameof(AppearanceSummary));
        if (_suppressAutoSave) return;
        _ = ApplyThemeAsync(value);
    }

    partial void OnRegistryMirrorChanged(string value)
    {
        OnPropertyChanged(nameof(MirrorSummary));
        AutoSave(() => _host.Settings.SetRegistryMirrorAsync(value));
    }

    partial void OnComposeDirectoryChanged(string value)
        => AutoSave(() => _host.Settings.SetComposeDirectoryAsync(value));

    private void AutoSave(Func<Task> save)
    {
        if (_suppressAutoSave) return;
        _ = RunAutoSaveAsync(save);
    }

    private async Task RunAutoSaveAsync(Func<Task> save)
    {
        HasError = false;
        try
        {
            await save();
            NotifyAutoSaved();
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
            HasError = true;
            global::WSLCC_App.App.WriteLog($"设置自动保存失败：{ex}");
        }
    }

    private void NotifyAutoSaved()
    {
        SaveMessage = L.Get("Settings.Saved");
        HasSaveMessage = true;
    }

    public async Task ApplyThemeAsync(string theme)
    {
        if (_suppressAutoSave) return;
        HasError = false;
        try
        {
            await _host.Settings.SetThemeAsync(theme);
            global::WSLCC_App.App.ApplyTheme(theme);
            SaveMessage = L.Get("Settings.AppearanceApplied");
            HasSaveMessage = true;
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
            HasError = true;
        }
    }

    public async Task ApplyBackdropStyleAsync(int style)
    {
        if (_suppressAutoSave) return;
        HasError = false;
        try
        {
            await _host.Settings.SetBackdropStyleAsync(style);
            global::WSLCC_App.App.Main?.ApplyBackdropStyle(style);
            SaveMessage = L.Get("Settings.AppearanceApplied");
            HasSaveMessage = true;
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
            HasError = true;
        }
    }

    public async Task LoadAsync()
    {
        _suppressAutoSave = true;
        HasError = false;
        try
        {
            var snapshotTask = _host.Settings.GetSnapshotAsync();
            var startupTask = Task.Run(() => _host.Startup.IsEnabled());
            await Task.WhenAll(snapshotTask, startupTask);

            var s = await snapshotTask;
            SessionName = s.SessionName;
            StoragePath = s.SessionOptions.StoragePath;
            CpuCount = s.SessionOptions.CpuCount;
            MemoryMb = s.SessionOptions.MemoryMb;
            MaxStorageSize = s.SessionOptions.MaxStorageSize;
            IdleTimeout = s.SessionOptions.IdleTimeout;
            BindingAddress = s.SessionOptions.DefaultBindingAddress;
            HostLoopback = s.SessionOptions.HostLoopback;
            CredentialStore = string.IsNullOrEmpty(s.SessionOptions.CredentialStore) ? "wincred" : s.SessionOptions.CredentialStore;

            RegistryMirror = s.RegistryMirror;
            BackdropStyle = s.BackdropStyle;
            Theme = s.Theme;
            ComposeDirectory = s.ComposeDirectory;

            CloseBehavior = s.CloseBehavior;
            StartupEnabled = await startupTask;
            StartupContainersEnabled = s.StartupContainersEnabled;
            AutoCheckUpdate = s.AutoCheckUpdateEnabled;
            MinimizeTrayNotify = s.MinimizeNotifyEnabled;
            TrayMiniPanel = s.TrayMiniPanelEnabled;
            StartMinimized = s.StartMinimized;
            HostingModeIndex = s.HostingMode == WslcHostingMode.ManageInstalled ? 1 : 0;
            NavLayoutIndex = s.NavLayout == "top" ? 1 : 0;
            Language = s.Language;

            DatabasePath = _host.Database.DatabasePath;

            OnPropertyChanged(nameof(HostingSummary));
            OnPropertyChanged(nameof(AppearanceSummary));
            OnPropertyChanged(nameof(MirrorSummary));
            OnPropertyChanged(nameof(StartupSummary));
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
            HasError = true;
        }
        finally
        {
            IsLoaded = true;
            _suppressAutoSave = false;
        }
    }

    public async Task LoadProvisioningAsync()
    {
        ProvisioningStage = L.Get("Settings.StageChecking");
        await RefreshProvisioningAsync(includeLatestVersion: false);
    }

    private async Task RefreshProvisioningAsync(bool includeLatestVersion)
    {
        if (IsProvisioningBusy) return;
        IsProvisioningBusy = true;
        try
        {
            var state = await _host.Provisioning.GetStateAsync(includeLatestVersion);
            _provisioningLoaded = true;
            ProvisioningStage = state.Stage switch
            {
                WslcLifecycleStage.NotInstalled => L.Get("Settings.StageNotInstalled"),
                WslcLifecycleStage.RebootRequired => L.Get("Settings.StageRebootRequired"),
                WslcLifecycleStage.Installed => L.Get("Settings.StageInstalled"),
                WslcLifecycleStage.Running => L.Get("Settings.StageRunning"),
                WslcLifecycleStage.Degraded => L.Get("Settings.StageDegraded"),
                _ => L.Get("Home.Unknown"),
            };
            ProvisioningVersion = string.IsNullOrEmpty(state.InstalledVersion)
                ? L.Get("Settings.WslcNotDetected")
                : $"wslc {state.InstalledVersion}";
            if (state.HasUpdate)
                ProvisioningVersion += L.GetFormat("Settings.UpgradeAvailableSuffix", state.LatestVersion);
            if (!string.IsNullOrEmpty(state.Health.Summary))
                ProvisioningMessage = state.Health.Summary;
        }
        catch (Exception ex)
        {
            ProvisioningStage = L.Get("Settings.StageCheckFailed");
            ProvisioningMessage = ex.Message;
        }
        finally
        {
            IsProvisioningBusy = false;
        }
    }

    private async Task EnableComponentsAsync()
    {
        if (IsProvisioningBusy) return;
        IsProvisioningBusy = true;
        HasError = false;
        try
        {
            var progress = new Progress<string>(p => ProvisioningMessage = p);
            var result = await _host.Provisioning.EnableComponentsAsync(progress);
            ProvisioningMessage = result.Message;
            if (!result.Success)
            {
                ErrorMessage = result.Message;
                HasError = true;
            }
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
            HasError = true;
        }
        finally
        {
            IsProvisioningBusy = false;
        }
        await RefreshProvisioningAsync(includeLatestVersion: false);
    }

    private async Task InstallWslAsync()
    {
        if (IsProvisioningBusy) return;
        IsProvisioningBusy = true;
        HasError = false;
        try
        {
            var progress = new Progress<string>(p => ProvisioningMessage = p);
            var result = await _host.Provisioning.InstallAsync(enableComponents: false, progress);
            ProvisioningMessage = result.Message;
            if (!result.Success)
            {
                ErrorMessage = result.Message;
                HasError = true;
            }
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
            HasError = true;
        }
        finally
        {
            IsProvisioningBusy = false;
        }
        await RefreshProvisioningAsync(includeLatestVersion: false);
    }

    private async Task UpgradeWslAsync()
    {
        if (IsProvisioningBusy) return;
        IsProvisioningBusy = true;
        HasError = false;
        try
        {
            var progress = new Progress<string>(p => ProvisioningMessage = p);
            var result = await _host.Provisioning.UpgradeAsync(progress);
            ProvisioningMessage = result.Message;
            if (!result.Success)
            {
                ErrorMessage = result.Message;
                HasError = true;
            }
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
            HasError = true;
        }
        finally
        {
            IsProvisioningBusy = false;
        }
        await RefreshProvisioningAsync(includeLatestVersion: false);
    }

    public async Task UninstallWslAsync(bool removeData)
    {
        if (IsProvisioningBusy) return;
        IsProvisioningBusy = true;
        HasError = false;
        try
        {
            var progress = new Progress<string>(p => ProvisioningMessage = p);
            var result = await _host.Provisioning.UninstallAsync(removeData, progress);
            ProvisioningMessage = result.Message;
            if (result.Success)
            {
                SaveMessage = result.Message;
                HasSaveMessage = true;
            }
            else
            {
                ErrorMessage = result.Message;
                HasError = true;
            }
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
            HasError = true;
        }
        finally
        {
            IsProvisioningBusy = false;
        }
        await RefreshProvisioningAsync(includeLatestVersion: false);
    }

    private static void OpenDataManagement()
        => global::WSLCC_App.App.Main?.NavigateToDataManagement();

    private static void RerunOnboarding()
    {
        global::WSLCC_App.App.ResetOnboarding();
        global::WSLCC_App.App.ShowOnboarding();
    }

    private async Task CheckWslcAsync()
    {
        if (IsWslcBusy) return;
        IsWslcBusy = true;
        WslcActionMessage = L.Get("Settings.Checking");
        try
        {
            var info = await _host.Install.GetStatusAsync();
            _wslcChecked = true;
            WslcCurrentVersion = info.WslcInstalled ? info.CurrentWslcVersion! : L.Get("Settings.NotDetected");
            WslcLatestVersion = info.LatestWslVersion ?? L.Get("Settings.QueryFailed");
            if (info.HasUpdate)
            {
                WslcActionText = L.Get("Settings.WslcActionUpgrade");
                WslcActionMessage = L.Get("Settings.UpdateAvailable");
            }
            else if (!info.WslcInstalled)
            {
                WslcActionText = L.Get("Settings.WslcActionInstall");
                WslcActionMessage = L.Get("Settings.WslcNotInstalled");
            }
            else
            {
                WslcActionText = L.Get("Settings.WslcActionRecheck");
                WslcActionMessage = info.Error is not null
                    ? L.GetFormat("Settings.CheckFailed", info.Error)
                    : L.Get("Settings.UpToDate");
            }
        }
        catch (Exception ex)
        {
            WslcActionMessage = L.GetFormat("Settings.CheckFailed", ex.Message);
        }
        finally
        {
            IsWslcBusy = false;
        }
    }

    private async Task InstallWslcAsync()
    {
        if (IsWslcBusy) return;
        IsWslcBusy = true;
        try
        {
            WslcActionMessage = await _host.Install.RunInstallOrUpgradeAsync();
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
            HasError = true;
        }
        finally
        {
            IsWslcBusy = false;
        }
    }

    public async Task RefreshDatabaseStatsAsync()
    {
        if (IsDatabaseBusy) return;
        IsDatabaseBusy = true;
        try
        {
            var auditTask = _host.Audit.CountAsync();
            var pullTask = _host.History.CountPullsAsync();
            var snapTask = _host.History.CountSnapshotsAsync();
            var sizeTask = Task.Run(() =>
            {
                try
                {
                    var info = new FileInfo(_host.Database.DatabasePath);
                    return info.Exists ? FormatFileSize(info.Length) : "0 B";
                }
                catch
                {
                    return "-";
                }
            });

            await Task.WhenAll(auditTask, pullTask, snapTask, sizeTask);

            DatabasePath = _host.Database.DatabasePath;
            AuditCount = (await auditTask).ToString();
            PullCount = (await pullTask).ToString();
            SnapshotCount = (await snapTask).ToString();
            DatabaseFileSize = await sizeTask;
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
            HasError = true;
        }
        finally
        {
            IsDatabaseBusy = false;
        }
    }

    public async Task ClearAuditLogAsync()
    {
        if (IsDatabaseBusy) return;
        IsDatabaseBusy = true;
        HasError = false;
        try
        {
            await _host.Audit.ClearAsync();
            SaveMessage = L.Get("Settings.AuditCleared");
            HasSaveMessage = true;
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
            HasError = true;
        }
        finally
        {
            IsDatabaseBusy = false;
        }
        await RefreshDatabaseStatsAsync();
    }

    private void ResetMirror()
    {
        RegistryMirror = WslcSettingsService.DefaultRegistryMirror;
    }

    private void ResetSessionDefaults()
    {
        SessionName = string.Empty;
        StoragePath = string.Empty;
        CpuCount = string.Empty;
        MemoryMb = string.Empty;
        MaxStorageSize = string.Empty;
        IdleTimeout = string.Empty;
        BindingAddress = string.Empty;
        HostLoopback = string.Empty;
        CredentialStore = "wincred";
        SaveMessage = L.Get("Settings.SessionDefaultsRestored");
        HasSaveMessage = true;
    }

    private void OpenSettingsFile()
    {
        try
        {
            var path = _host.SettingsFile.FilePath;
            if (File.Exists(path))
            {
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });
            }
            else
            {
                var dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir))
                {
                    Directory.CreateDirectory(dir);
                    Process.Start(new ProcessStartInfo("explorer.exe", $"\"{dir}\"") { UseShellExecute = true });
                }
            }
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
            HasError = true;
        }
    }

    private void OpenDatabaseFolder()
    {
        try
        {
            var path = _host.Database.DatabasePath;
            if (File.Exists(path))
            {
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });
            }
            else
            {
                var dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
                    Process.Start(new ProcessStartInfo("explorer.exe", $"\"{dir}\"") { UseShellExecute = true });
            }
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
            HasError = true;
        }
    }

    private static async Task<string?> ResolveSessionNameAsync(string configuredName)
    {
        if (string.IsNullOrWhiteSpace(configuredName)) return null;
        try
        {
            var sessions = await WslcHost.Default.System.ListSessionsAsync().ConfigureAwait(false);
            if (sessions.Any(s => s.Name.Equals(configuredName, StringComparison.OrdinalIgnoreCase)))
                return configuredName;
        }
        catch
        {
        }
        return null;
    }

    public async Task SaveSessionAsync()
    {
        if (IsSavingSession) return;
        IsSavingSession = true;
        HasSaveMessage = false;
        HasError = false;
        try
        {
            var name = string.IsNullOrWhiteSpace(SessionName) ? WslcHost.SessionName : SessionName.Trim();
            // 留空表示沿用官方默认（storagePath 缺省为 %LOCALAPPDATA%），不写入显式值。
            var storage = StoragePath.Trim();
            var cpu = CpuCount.Trim();
            var mem = MemoryMb.Trim();

            await _host.Settings.SetSessionConfigAsync(new SessionConfig(name, storage, cpu, mem));
            await _host.Settings.SetSessionOptionsAsync(new WslcSessionOptions(
                storage,
                cpu,
                mem,
                MaxStorageSize.Trim(),
                IdleTimeout.Trim(),
                BindingAddress.Trim(),
                HostLoopback.Trim(),
                CredentialStore));
            _host.Runner.Session = await ResolveSessionNameAsync(name);
            SaveMessage = L.Get("Settings.SessionSavedRestart");
            HasSaveMessage = true;
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
            HasError = true;
            global::WSLCC_App.App.WriteLog($"设置保存失败：{ex}");
        }
        finally
        {
            IsSavingSession = false;
        }
    }

    private static string FormatFileSize(long bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        if (bytes < 1024 * 1024) return $"{bytes / 1024.0:F1} KB";
        if (bytes < 1024L * 1024 * 1024) return $"{bytes / (1024.0 * 1024):F2} MB";
        return $"{bytes / (1024.0 * 1024 * 1024):F2} GB";
    }
}
