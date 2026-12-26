using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using WSLCC.App.Services;
using WSLCC.App.ViewModels;
using WSLCC.Core.Models;
using WSLCC.Core.Services;
using WSLCC_App;

namespace WSLCC.App.Pages;

public sealed partial class ContainersPage : Page
{
    // The dialog with both parts fits the smallest window of the app.
    private const double DetailsMaxHeight = 460;
    private const double JsonMaxHeight = 300;

    // The fields of a new container. In a low window the title, the buttons and a margin around the dialog keep their room.
    private const double FieldsMaxHeight = 560;
    private const double RoomAroundFields = 224;

    public ContainersViewModel ViewModel { get; }

    private bool _isActive;

    public ContainersPage()
    {
        InitializeComponent();
        // A task left in the background reads the list again when it ends: that has to be the list on the screen.
        NavigationCacheMode = NavigationCacheMode.Enabled;
        ViewModel = new ContainersViewModel(
            WslcHost.Default.Containers, WslcHost.Default.Compose, WslcHost.Default.Settings,
            WslcHost.Default.History, WslcHost.Default.Prune);
        DataContext = ViewModel;
        IssueReporter.AttachTo(ErrorBar, L.Get("Feedback.Page.Containers"), () => ViewModel.ErrorMessage);
        Loaded += async (_, _) =>
        {
            _isActive = true;
            await ViewModel.LoadAsync();
            if (_isActive) ViewModel.StartAutoRefresh();
        };
        Unloaded += (_, _) =>
        {
            _isActive = false;
            ViewModel.StopAutoRefresh();
        };
    }

    private async void NewContainer_Click(object sender, RoutedEventArgs e)
    {
        if (await ShowCreateDialogAsync() is not { } options) return;
        await ShowProgressAsync(L.Get("ContainersPage.CreateContainerTitle"), async progress =>
        {
            await ViewModel.CreateContainerAsync(options, progress);
            return L.GetFormat("ContainersPage.CreatedFormat", options.Name);
        });
    }

    private async void CopyFiles_Click(object sender, RoutedEventArgs e)
    {
        var sourceBox = new TextBox
        {
            Header = L.Get("ContainersPage.CopySourceHeader"),
            PlaceholderText = L.Get("ContainersPage.CopySourceHeader"),
        };
        var targetBox = new TextBox
        {
            Header = L.Get("ContainersPage.CopyTargetHeader"),
            PlaceholderText = L.Get("ContainersPage.CopyTargetHeader"),
        };
        var followLinkBox = new CheckBox
        {
            Content = L.Get("ContainersPage.CopyFollowLink"),
            IsEnabled = await WslcHost.Default.Capabilities.SupportsAsync(WSLCC.Core.Cli.WslcFeature.CopyFollowLink),
        };
        var panel = new StackPanel { Spacing = 12 };
        panel.Children.Add(sourceBox);
        panel.Children.Add(targetBox);
        panel.Children.Add(followLinkBox);
        if (!await Dialogs.FillInAsync(
            XamlRoot, L.Get("ContainersPage.CopyTitle"), panel, L.Get("ContainersPage.CopyAction"),
            () => !string.IsNullOrWhiteSpace(sourceBox.Text) && !string.IsNullOrWhiteSpace(targetBox.Text))) return;
        try
        {
            await ViewModel.CopyFilesAsync(
                sourceBox.Text.Trim(), targetBox.Text.Trim(), followLinkBox.IsChecked == true);
            await Dialogs.ShowInfoAsync(XamlRoot, L.Get("ContainersPage.CopyTitle"), L.Get("ContainersPage.CopyDone"));
        }
        catch
        {
        }
    }

    private async void PruneStopped_Click(object sender, RoutedEventArgs e)
    {
        if (!await Dialogs.ConfirmAsync(
            XamlRoot, L.Get("Prune.ConfirmTitle"),
            L.Get("Prune.ContainersConfirm"),
            L.Get("ContainersPage.DeleteButton.Content"))) return;
        var output = await ViewModel.PruneStoppedAsync();
        // Null: the prune failed and the error bar says why.
        if (output is null) return;
        await Dialogs.ShowInfoAsync(
            XamlRoot, L.Get("Prune.ConfirmTitle"),
            string.IsNullOrWhiteSpace(output) ? L.GetFormat("Prune.ResultFormat", 0) : output);
    }

    private async void ComposeDeploy_Click(object sender, RoutedEventArgs e)
    {
        var path = await FilePickers.OpenComposeAsync();
        if (path is null) return;

        var services = await ViewModel.ParseComposeAsync(path);
        if (services.Count == 0) return;

        var defaultMirror = await ViewModel.GetRegistryMirrorAsync();
        var confirmPanel = new StackPanel { Spacing = 12 };
        var serviceText = new TextBlock
        {
            Text = string.Join(Environment.NewLine,
                services.Select(s => $"{s.ContainerName}  ←  {s.Image}")),
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        confirmPanel.Children.Add(serviceText);
        var mirrorBox = new TextBox
        {
            PlaceholderText = L.Get("ContainersPage.MirrorPlaceholder"),
            Header = L.Get("ContainersPage.MirrorHeader"),
            Text = defaultMirror,
        };
        confirmPanel.Children.Add(mirrorBox);
        var forcePullBox = new CheckBox
        {
            Content = L.Get("ContainersPage.ForcePull"),
        };
        confirmPanel.Children.Add(forcePullBox);

        var confirm = new ContentDialog
        {
            Title = L.Get("ContainersPage.ComposeDeployTitle"),
            Content = confirmPanel,
            PrimaryButtonText = L.Get("ContainersPage.DeployButton"),
            CloseButtonText = L.Get("ContainersPage.CancelButton"),
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = XamlRoot,
        };
        if (await confirm.ShowQueuedAsync() != ContentDialogResult.Primary) return;

        var mirror = string.IsNullOrWhiteSpace(mirrorBox.Text) ? null : mirrorBox.Text.Trim();
        var forcePull = forcePullBox.IsChecked == true;
        await ShowProgressAsync(L.Get("ContainersPage.ComposeDeployProgressTitle"), async progress =>
        {
            var results = await ViewModel.DeployComposeAsync(path, progress, mirror, forcePull);
            return string.Join(Environment.NewLine,
                results.Select(r => L.GetFormat(
                    r.Success ? "ContainersPage.DeployResultOk" : "ContainersPage.DeployResultFail",
                    r.ContainerName, r.Error)));
        });
    }

    private async void ComposeDown_Click(object sender, RoutedEventArgs e)
    {
        var path = await FilePickers.OpenComposeAsync();
        if (path is null) return;

        var services = await ViewModel.ParseComposeAsync(path);
        if (services.Count == 0) return;

        if (!await Dialogs.ConfirmAsync(
            XamlRoot, L.Get("ContainersPage.ComposeStopTitle"),
            L.GetFormat("ContainersPage.ComposeStopContent",
                string.Join("\n", services.Select(s => $"• {s.ContainerName}"))),
            L.Get("ContainersPage.StopAndDeleteButton"))) return;

        await ShowProgressAsync(L.Get("ContainersPage.ComposeStopProgressTitle"), async progress =>
        {
            var stopped = await ViewModel.StopComposeAsync(path, progress);
            return string.Join(Environment.NewLine, stopped.Select(s => L.GetFormat("ContainersPage.RemovedItem", s)));
        });
    }

    private Task ShowProgressAsync(string title, Func<IProgress<string>, Task<string>> run)
        => WSLCC.App.Controls.OperationProgressPanel.RunInDialogAsync(XamlRoot, title, run, ViewModel.CancelCurrentOperation);

    private async void ContainerAction_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: ContainerItemViewModel item }) return;
        switch (sender is FrameworkElement f ? f.Tag?.ToString() : null)
        {
            case "start":
                await ViewModel.StartContainerAsync(item);
                break;
            case "stop":
                await ViewModel.StopContainerAsync(item);
                break;
            case "restart":
                await ViewModel.RestartContainerAsync(item);
                break;
            case "delete":
                if (await Dialogs.ConfirmAsync(
                    XamlRoot, L.Get("ContainersPage.DeleteContainerTitle"),
                    L.GetFormat("ContainersPage.DeleteContainerConfirm", item.Source.Name),
                    L.Get("ContainersPage.DeleteButton.Content")))
                    await ViewModel.DeleteContainerAsync(item);
                break;
            case "logs":
                global::WSLCC_App.App.Main!.NavigateToLogs(item.Source.Name);
                break;
            case "inspect":
                await ShowInspectDialogAsync(item);
                break;
            case "terminal":
                TerminalLauncher.Open(WslcHost.Default.Runner.Session, "exec", "-it", item.Source.Name, "/bin/sh");
                break;
            case "web":
                if (item.WebUrl is not null)
                    await Windows.System.Launcher.LaunchUriAsync(new Uri(item.WebUrl));
                break;
        }
    }

    private async Task ShowInspectDialogAsync(ContainerItemViewModel container)
    {
        string json;
        try
        {
            json = await WslcHost.Default.Inspect.InspectContainerAsync(container.Source.Name);
        }
        catch (Exception ex)
        {
            await Dialogs.ShowInfoAsync(XamlRoot, L.Get("ContainersPage.InspectUnavailable"), ex.Message);
            return;
        }
        await Dialogs.ShowInfoAsync(
            XamlRoot,
            L.GetFormat(
                container.IsRunning ? "ContainersPage.ProcessesAndDetailsTitle" : "ContainersPage.ContainerDetailTitle", container.Source.Name),
            container.IsRunning ? DetailsWithProcesses(container.Source.Name, json) : Dialogs.TextViewer(json));
    }

    // What is using the machine comes first; the whole description of the container opens below it.
    private static ScrollViewer DetailsWithProcesses(string name, string json) => new()
    {
        MaxHeight = DetailsMaxHeight,
        Content = new StackPanel
        {
            Spacing = 16,
            Children =
            {
                new Controls.ProcessList(() => WslcHost.Default.Usage.GetContainerUsageAsync(name)),
                new Expander
                {
                    Header = L.Get("ContainersPage.FullDetails"),
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Left,
                    Content = Dialogs.TextViewer(json, JsonMaxHeight),
                },
            },
        },
    };

    private async Task<ContainerCreateOptions?> ShowCreateDialogAsync()
    {
        var nameBox = new TextBox
        {
            PlaceholderText = L.Get("ContainersPage.CreateNamePlaceholder"),
            Header = L.Get("ContainersPage.CreateNameHeader"),
        };
        var imageBox = new TextBox
        {
            PlaceholderText = L.Get("ContainersPage.CreateImagePlaceholder"),
            Header = L.Get("ContainersPage.CreateImageHeader"),
        };
        var portsBox = new TextBox
        {
            PlaceholderText = L.Get("ContainersPage.CreatePortsPlaceholder"),
            Header = L.Get("ContainersPage.CreatePortsHeader"),
        };
        var envBox = new TextBox
        {
            PlaceholderText = L.Get("ContainersPage.CreateEnvPlaceholder"),
            Header = L.Get("ContainersPage.CreateEnvHeader"),
        };
        var commandBox = new TextBox
        {
            PlaceholderText = L.Get("ContainersPage.CreateCommandPlaceholder"),
            Header = L.Get("ContainersPage.CreateCommandHeader"),
        };
        var volumeBox = new TextBox
        {
            PlaceholderText = L.Get("ContainersPage.CreateVolumePlaceholder"),
            Header = L.Get("ContainersPage.CreateVolumeHeader"),
        };
        var autoRemove = new CheckBox { Content = L.Get("ContainersPage.CreateAutoRemove") };
        var detached = new CheckBox { Content = L.Get("ContainersPage.CreateDetached"), IsChecked = true };

        var cpusBox = new TextBox { Header = L.Get("ContainersPage.CreateCpusPlaceholder") };
        var memoryBox = new TextBox { Header = L.Get("ContainersPage.CreateMemoryPlaceholder") };
        var hostnameBox = new TextBox { Header = L.Get("ContainersPage.CreateHostnamePlaceholder") };
        var workdirBox = new TextBox { Header = L.Get("ContainersPage.CreateWorkdirPlaceholder") };
        var userBox = new TextBox { Header = L.Get("ContainersPage.CreateUserPlaceholder") };
        var entrypointBox = new TextBox { Header = L.Get("ContainersPage.CreateEntrypointPlaceholder") };
        var networkBox = new TextBox { Header = L.Get("ContainersPage.CreateNetworkPlaceholder") };
        var stopTimeoutBox = new TextBox { Header = L.Get("ContainersPage.CreateStopTimeoutPlaceholder") };
        var shmSizeBox = new TextBox { Header = L.Get("ContainersPage.CreateShmSizePlaceholder") };
        var tmpfsBox = new TextBox { Header = L.Get("ContainersPage.CreateTmpfsPlaceholder") };
        var gpusBox = new CheckBox { Content = L.Get("ContainersPage.CreateGpus") };
        var healthCmdBox = new TextBox { Header = L.Get("ContainersPage.CreateHealthCmdPlaceholder") };
        var healthIntervalBox = new TextBox { Header = L.Get("ContainersPage.CreateHealthIntervalPlaceholder") };
        var healthTimeoutBox = new TextBox { Header = L.Get("ContainersPage.CreateHealthTimeoutPlaceholder") };
        var healthRetriesBox = new TextBox { Header = L.Get("ContainersPage.CreateHealthRetriesPlaceholder") };
        var healthStartPeriodBox = new TextBox { Header = L.Get("ContainersPage.CreateHealthStartPeriodPlaceholder") };
        var dnsBox = new TextBox { Header = L.Get("ContainersPage.CreateDnsPlaceholder") };
        var ulimitsBox = new TextBox { Header = L.Get("ContainersPage.CreateUlimitsPlaceholder") };
        var pullBox = new TextBox { Header = L.Get("ContainersPage.CreatePullPlaceholder") };
        var mountBox = new TextBox { Header = L.Get("ContainersPage.CreateMountPlaceholder") };
        var envFileBox = new TextBox { Header = L.Get("ContainersPage.CreateEnvFilePlaceholder") };
        var domainnameBox = new TextBox { Header = L.Get("ContainersPage.CreateDomainnamePlaceholder") };
        var networkAliasBox = new TextBox { Header = L.Get("ContainersPage.CreateNetworkAliasPlaceholder") };
        var noHealthcheckBox = new CheckBox { Content = L.Get("ContainersPage.CreateNoHealthcheck") };
        var publishAllBox = new CheckBox { Content = L.Get("ContainersPage.CreatePublishAll") };
        var capAddBox = new TextBox { Header = L.Get("ContainersPage.CreateCapAddPlaceholder") };
        var capDropBox = new TextBox { Header = L.Get("ContainersPage.CreateCapDropPlaceholder") };
        var restartBox = new ComboBox { Header = L.Get("ContainersPage.CreateRestartPlaceholder"), HorizontalAlignment = HorizontalAlignment.Stretch };
        restartBox.Items.Add(L.Get("ContainersPage.CreateRestartDefault"));
        restartBox.Items.Add("always");
        restartBox.Items.Add("no");
        restartBox.SelectedIndex = 0;

        var advancedPanel = new StackPanel { Spacing = 12 };
        advancedPanel.Children.Add(new TextBlock
        {
            Text = L.Get("ContainersPage.CreateAdvancedHeader"),
            Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"],
        });
        foreach (var element in new FrameworkElement[]
        {
            cpusBox, memoryBox, hostnameBox, domainnameBox, workdirBox, userBox, entrypointBox, networkBox,
            networkAliasBox, stopTimeoutBox, shmSizeBox, tmpfsBox, mountBox, envFileBox, gpusBox,
            publishAllBox, noHealthcheckBox, capAddBox, capDropBox, restartBox,
            healthCmdBox, healthIntervalBox, healthTimeoutBox, healthRetriesBox, healthStartPeriodBox,
            dnsBox, ulimitsBox, pullBox,
        })
            advancedPanel.Children.Add(element);

        var advancedExpander = new Expander
        {
            Header = L.Get("ContainersPage.CreateAdvancedHeader"),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Content = new ScrollViewer { MaxHeight = 360, Content = advancedPanel },
        };

        var panel = new StackPanel { Spacing = 12 };
        panel.Children.Add(nameBox);
        panel.Children.Add(imageBox);
        panel.Children.Add(portsBox);
        panel.Children.Add(envBox);
        panel.Children.Add(commandBox);
        panel.Children.Add(volumeBox);
        panel.Children.Add(autoRemove);
        panel.Children.Add(detached);
        panel.Children.Add(advancedExpander);

        var dialog = new ContentDialog
        {
            Title = L.Get("ContainersPage.CreateContainerTitle"),
            Content = new ScrollViewer { MaxHeight = Math.Min(FieldsMaxHeight, XamlRoot.Size.Height - RoomAroundFields), Content = panel },
            PrimaryButtonText = L.Get("ContainersPage.CreateButton"),
            CloseButtonText = L.Get("ContainersPage.CancelButton"),
            DefaultButton = ContentDialogButton.Primary,
            IsPrimaryButtonEnabled = false,
            XamlRoot = XamlRoot,
        };
        // The image is the only field a container cannot be created without. A command with an open quote is not the
        // one that was meant.
        void Check()
        {
            string? problem = null;
            try { WSLCC.Core.Cli.CommandLine.Split(commandBox.Text); }
            catch (InvalidDataException ex) { problem = ex.Message; }
            commandBox.Description = problem;
            dialog.IsPrimaryButtonEnabled = problem is null && !string.IsNullOrWhiteSpace(imageBox.Text);
        }
        imageBox.TextChanged += (_, _) => Check();
        commandBox.TextChanged += (_, _) => Check();
        // A container that is removed when it ends has nothing to restart, and wslc refuses the two options together.
        autoRemove.Checked += (_, _) => { restartBox.SelectedIndex = 0; restartBox.IsEnabled = false; };
        autoRemove.Unchecked += (_, _) => restartBox.IsEnabled = true;

        if (await dialog.ShowQueuedAsync() != ContentDialogResult.Primary) return null;

        var name = string.IsNullOrWhiteSpace(nameBox.Text)
            ? Guid.NewGuid().ToString("N")[..8]
            : nameBox.Text.Trim();
        var ports = SplitList(portsBox.Text);
        var envs = SplitList(envBox.Text);
        var volumes = SplitList(volumeBox.Text);
        var command = WSLCC.Core.Cli.CommandLine.Split(commandBox.Text);

        return new ContainerCreateOptions(
            name,
            imageBox.Text.Trim(),
            ports,
            envs,
            volumes,
            autoRemove.IsChecked == true,
            detached.IsChecked == true,
            Command: command,
            Cpus: Trim(cpusBox.Text),
            Memory: Trim(memoryBox.Text),
            Hostname: Trim(hostnameBox.Text),
            Workdir: Trim(workdirBox.Text),
            User: Trim(userBox.Text),
            Entrypoint: Trim(entrypointBox.Text),
            Network: Trim(networkBox.Text),
            StopTimeout: Trim(stopTimeoutBox.Text),
            ShmSize: Trim(shmSizeBox.Text),
            Gpus: gpusBox.IsChecked == true,
            Tmpfs: Trim(tmpfsBox.Text),
            PullPolicy: Trim(pullBox.Text),
            HealthCommand: Trim(healthCmdBox.Text),
            HealthInterval: Trim(healthIntervalBox.Text),
            HealthTimeout: Trim(healthTimeoutBox.Text),
            HealthRetries: Trim(healthRetriesBox.Text),
            HealthStartPeriod: Trim(healthStartPeriodBox.Text),
            Dns: SplitList(dnsBox.Text),
            Ulimits: SplitList(ulimitsBox.Text),
            Mounts: SplitList(mountBox.Text),
            EnvFiles: SplitList(envFileBox.Text),
            Domainname: Trim(domainnameBox.Text),
            NetworkAliases: SplitList(networkAliasBox.Text),
            PublishAll: publishAllBox.IsChecked == true,
            NoHealthcheck: noHealthcheckBox.IsChecked == true,
            CapAdd: SplitList(capAddBox.Text),
            CapDrop: SplitList(capDropBox.Text),
            Restart: restartBox.SelectedIndex switch { 1 => "always", 2 => "no", _ => null });
    }

    private static string? Trim(string? text)
        => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    private static string[] SplitList(string text)
        => text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
}