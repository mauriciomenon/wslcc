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
    /// <summary>The place in <see cref="Sections"/> of the section that opens from the one of the hosting.</summary>
    public const int DataManagementSection = 7;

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

    /// <summary>There is something to install. The button runs wsl --update as administrator, whatever its text says.</summary>
    [ObservableProperty]
    public partial bool HasWslcAction { get; set; }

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
        new(L.Get("Settings.Hosting"), L.Get("Settings.HostingHint"), "\uE756"),
        new(L.Get("Settings.SessionSectionTitle.Text"), L.Get("Settings.SessionSectionHint"), "\uE9E9"),
        new(L.Get("Settings.ImageCompose"), L.Get("Settings.ImageComposeHint"), "\uEB9F"),
        new(L.Get("Settings.StartupTray"), L.Get("Settings.StartupSectionHint"), "\uE7E8"),
        new(L.Get("Settings.Appearance"), L.Get("Settings.AppearanceSectionHint"), "\uE790"),
        new(L.Get("Settings.WslcSectionTitle.Text"), L.Get("Settings.WslcManagementHint"), "\uE895"),
        new(L.Get("Settings.DatabaseSectionTitle.Text"), L.Get("Settings.DatabaseHint"), "\uE74E"),
        new(L.Get("DataManagement.Title"), L.Get("Settings.DataManagementHint"), "\uEDA2"),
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
    public bool IsDataManagementSelected => ActiveSectionIndex == DataManagementSection;

    // 首页分类卡片的实时摘要文本
    public string HostingSummary => L.GetFormat(
        "Settings.HostingModeSummary", HostingModeIndex == 1 ? L.Get("Settings.HostingModeManage") : L.Get("Settings.HostingModeFull"));

    public bool CanAutoCheckUpdate => WslcUpdateService.Enabled;

    public string AutoCheckUpdateHint => CanAutoCheckUpdate ? L.Get("Settings.AutoCheckUpdateHint") : WslcUpdateService.DisabledNotice;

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
        WslcActionText = string.Empty;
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
        RerunOnboardingCommand = new AsyncRelayCommand(RerunOnboardingAsync);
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
        OnPropertyChanged(nameof(IsDataManagementSelected));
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
        AutoSave(async () =>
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
        AutoSave(async () =>
        {
            await _host.Settings.SetBackdropStyleAsync(value);
            global::WSLCC_App.App.Main?.ApplyBackdropStyle(value);
        });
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
        AutoSave(async () =>
        {
            await _host.Settings.SetThemeAsync(value);
            global::WSLCC_App.App.ApplyTheme(value);
        });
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
        }
        catch (Exception ex)
        {
            ShowError(ex.Message);
            global::WSLCC_App.App.WriteLog($"设置自动保存失败：{ex}");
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
            ShowError(ex.Message);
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
            // The card above already says that all is well.
            ProvisioningMessage = state.Stage == WslcLifecycleStage.Running ? string.Empty : state.Health.Summary;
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

    private Task EnableComponentsAsync()
        => RunProvisioningAsync(progress => _host.Provisioning.EnableComponentsAsync(progress));

    private Task InstallWslAsync()
        => RunProvisioningAsync(progress => _host.Provisioning.InstallAsync(enableComponents: false, progress));

    private Task UpgradeWslAsync() => RunProvisioningAsync(progress => _host.Provisioning.UpgradeAsync(progress));

    public Task UninstallWslAsync(bool removeData)
        => RunProvisioningAsync(progress => _host.Provisioning.UninstallAsync(removeData, progress));

    private async Task RunProvisioningAsync(Func<IProgress<string>, Task<ProvisioningResult>> operation)
    {
        if (IsProvisioningBusy) return;
        IsProvisioningBusy = true;
        HasError = false;
        HasSaveMessage = false;
        try
        {
            var result = await operation(new Progress<string>(text => ProvisioningMessage = text));
            // In the bar at the top: the line below the buttons goes back to the health of wslc, read again below.
            if (result.Success) ShowDone(result.Message);
            else ShowError(result.Message);
        }
        catch (Exception ex)
        {
            ShowError(ex.Message);
        }
        finally
        {
            IsProvisioningBusy = false;
        }
        await RefreshProvisioningAsync(includeLatestVersion: false);
    }

    private static async Task RerunOnboardingAsync()
    {
        await global::WSLCC_App.App.ResetOnboardingAsync();
        global::WSLCC_App.App.ShowOnboarding();
    }

    // wsl.exe says 3.0.5.0 and the release has the name 3.0.5: one version reads the same in the two lines of the card.
    private static string VersionText(string version)
        => Version.TryParse(version, out var parsed) && parsed is { Build: >= 0, Revision: <= 0 } ? parsed.ToString(3) : version;

    private async Task CheckWslcAsync()
    {
        if (IsWslcBusy) return;
        IsWslcBusy = true;
        WslcActionMessage = L.Get("Settings.Checking");
        HasWslcAction = false;
        try
        {
            var info = await _host.Install.GetStatusAsync();
            _wslcChecked = true;
            WslcCurrentVersion = info.WslcInstalled ? VersionText(info.CurrentWslcVersion!) : L.Get("Settings.NotDetected");
            WslcLatestVersion = info.LatestWslVersion is { } latest ? VersionText(latest) : L.Get("Settings.QueryFailed");
            if (info.HasUpdate)
            {
                HasWslcAction = true;
                WslcActionText = L.Get("Settings.WslcActionUpgrade");
                WslcActionMessage = L.Get("Settings.UpdateAvailable");
            }
            else if (!info.WslcInstalled)
            {
                HasWslcAction = true;
                WslcActionText = L.Get("Settings.WslcActionInstall");
                WslcActionMessage = L.Get("Settings.WslcNotInstalled");
            }
            else
            {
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
            ShowError(ex.Message);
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
                    return UsageText.Memory(info.Exists ? info.Length : 0);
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
            ShowError(ex.Message);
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
            ShowDone(L.Get("Settings.AuditCleared"));
        }
        catch (Exception ex)
        {
            ShowError(ex.Message);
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
        ShowDone(L.Get("Settings.SessionDefaultsRestored"));
    }

    private void OpenSettingsFile() => ShowInExplorer(_host.SettingsFile.FilePath);

    private void OpenDatabaseFolder() => ShowInExplorer(_host.Database.DatabasePath);

    private void ShowInExplorer(string file)
    {
        try
        {
            // The folder of settings.yaml does not exist before wslc runs for the first time.
            if (Path.GetDirectoryName(file) is { Length: > 0 } folder) Directory.CreateDirectory(folder);
            Services.ExplorerLauncher.Show(file);
        }
        catch (Exception ex)
        {
            ShowError(ex.Message);
        }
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
            _host.Runner.Session = await _host.System.FindSessionAsync(name);
            ShowDone(L.Get("Settings.SessionSavedRestart"));
        }
        catch (Exception ex)
        {
            ShowError(ex.Message);
            global::WSLCC_App.App.WriteLog($"设置保存失败：{ex}");
        }
        finally
        {
            IsSavingSession = false;
        }
    }

    // Shown in a bar at the top of the page, for what the user asked for with a button. A switch that saves itself
    // shows its new position and needs no message.
    private void ShowDone(string message)
    {
        SaveMessage = message;
        HasSaveMessage = true;
    }

    private void ShowError(string message)
    {
        ErrorMessage = message;
        HasError = true;
    }
}
