using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using WSLCC.Core.Services;
using WSLCC_App;

namespace WSLCC.App.ViewModels;

public sealed record OnboardingStep(int Index, string Title, string Description, string State)
{
    // State stays "done"/"active"/"pending" for the logic; StateText is what the page shows.
    public string StateText => State switch
    {
        "done" => L.Get("Onboarding.StepDone"),
        "active" => L.Get("Onboarding.StepActive"),
        _ => L.Get("Onboarding.StepPending"),
    };
}

public partial class OnboardingViewModel : ObservableObject
{
    private readonly WslcHost _host;

    public ObservableCollection<OnboardingStep> Steps { get; } = new();

    [ObservableProperty]
    public partial int CurrentStep { get; set; }

    [ObservableProperty]
    public partial bool IsBusy { get; set; }

    [ObservableProperty]
    public partial string StatusText { get; set; }

    [ObservableProperty]
    public partial string DetailText { get; set; }

    [ObservableProperty]
    public partial bool HasError { get; set; }

    [ObservableProperty]
    public partial string ErrorText { get; set; }

    [ObservableProperty]
    public partial bool RebootRequired { get; set; }

    [ObservableProperty]
    public partial bool ComponentsEnabled { get; set; }

    [ObservableProperty]
    public partial bool PackageInstalled { get; set; }

    [ObservableProperty]
    public partial bool ReadyToUse { get; set; }

    [ObservableProperty]
    public partial string VersionText { get; set; }

    [ObservableProperty]
    public partial string HealthText { get; set; }

    [ObservableProperty]
    public partial string RebootHintText { get; set; }

    public OnboardingViewModel(WslcHost host)
    {
        _host = host;
        StatusText = string.Empty;
        DetailText = string.Empty;
        ErrorText = string.Empty;
        VersionText = string.Empty;
        HealthText = string.Empty;
        RebootHintText = string.Empty;
    }

    public AsyncRelayCommand RefreshCommand => new(RefreshAsync);

    public AsyncRelayCommand EnableComponentsCommand => new(EnableComponentsAsync);

    public AsyncRelayCommand InstallCommand => new(InstallAsync);

    public async Task RefreshAsync()
    {
        IsBusy = true;
        HasError = false;
        try
        {
            var state = await _host.Provisioning.GetStateAsync();
            Apply(state);
        }
        catch (Exception ex)
        {
            HasError = true;
            ErrorText = ex.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void Apply(WslcProvisioningState state)
    {
        ComponentsEnabled = state.Features.All(f => f.Enabled);
        PackageInstalled = state.Health.PackagePresent;
        RebootRequired = state.RebootRequired;
        ReadyToUse = state.Stage is WslcLifecycleStage.Running or WslcLifecycleStage.Installed;

        VersionText = string.IsNullOrEmpty(state.InstalledVersion)
            ? L.Get("Settings.WslcNotDetected")
            : L.GetFormat("Onboarding.InstalledVersion", state.InstalledVersion);

        HealthText = state.Health.Summary;

        RebootHintText = state.RebootRequired
            ? L.Get("Onboarding.RebootHint")
            : string.Empty;

        StatusText = state.Stage switch
        {
            WslcLifecycleStage.NotInstalled => L.Get("Onboarding.StageNotInstalled"),
            WslcLifecycleStage.RebootRequired => L.Get("Onboarding.StageRebootRequired"),
            WslcLifecycleStage.Installed => L.Get("Onboarding.StageInstalled"),
            WslcLifecycleStage.Running => L.Get("Settings.StageRunning"),
            WslcLifecycleStage.Degraded => L.Get("Onboarding.StageDegraded"),
            _ => L.Get("Onboarding.StageUnknown"),
        };

        DetailText = string.Join(
            L.Get("Onboarding.ListSeparator"),
            state.Features.Select(f => L.GetFormat("Onboarding.FeatureState", f.DisplayName, f.Enabled ? L.Get("Onboarding.FeatureEnabled") : L.Get("Onboarding.FeatureDisabled"))));

        BuildSteps(state);
    }

    private void BuildSteps(WslcProvisioningState state)
    {
        Steps.Clear();
        Steps.Add(new OnboardingStep(1, L.Get("Settings.EnableComponents"),
            L.Get("Onboarding.StepComponentsHint"),
            ComponentsEnabled ? "done" : "pending"));
        Steps.Add(new OnboardingStep(2, L.Get("Onboarding.StepInstall"),
            L.Get("Onboarding.StepInstallHint"),
            PackageInstalled ? "done" : (ComponentsEnabled ? "active" : "pending")));
        Steps.Add(new OnboardingStep(3, L.Get("Onboarding.StepHealth"),
            L.Get("Onboarding.StepHealthHint"),
            ReadyToUse ? "done" : (PackageInstalled ? "active" : "pending")));

        CurrentStep = Steps.FirstOrDefault(s => s.State == "active")?.Index ?? (ReadyToUse ? 3 : 1);
    }

    private async Task EnableComponentsAsync()
    {
        IsBusy = true;
        HasError = false;
        try
        {
            var progress = new Progress<string>(p => StatusText = p);
            var result = await _host.Provisioning.EnableComponentsAsync(progress);
            if (!result.Success)
            {
                HasError = true;
                ErrorText = result.Message;
                return;
            }
            RebootRequired = result.RebootRequired;
            StatusText = result.Message;
            await RefreshAsync();
        }
        catch (Exception ex)
        {
            HasError = true;
            ErrorText = ex.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task InstallAsync()
    {
        IsBusy = true;
        HasError = false;
        try
        {
            var progress = new Progress<string>(p => StatusText = p);
            var result = await _host.Provisioning.InstallAsync(enableComponents: false, progress);
            if (!result.Success)
            {
                HasError = true;
                ErrorText = result.Message;
                return;
            }
            RebootRequired = result.RebootRequired;
            StatusText = result.Message;
            await RefreshAsync();
        }
        catch (Exception ex)
        {
            HasError = true;
            ErrorText = ex.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }
}
