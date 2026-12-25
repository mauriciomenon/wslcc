using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using WSLCC.App.Controls;
using WSLCC.App.Services;
using WSLCC.App.ViewModels;
using WSLCC.Core.Services;
using WSLCC_App;

namespace WSLCC.App.Pages;

public sealed partial class WslPage : Page
{
    // Where WSL puts the distributions that it installs itself.
    private const string DistrosFolder = @"%LOCALAPPDATA%\wsl";

    public WslViewModel ViewModel { get; }

    public WslPage()
    {
        InitializeComponent();
        // An operation may run for minutes: the page that started it is the one that waits for it and shows how it ended.
        NavigationCacheMode = NavigationCacheMode.Enabled;
        ViewModel = new WslViewModel(WslcHost.Default.Distros, WslcHost.Default.System);
        DataContext = ViewModel;
        IssueReporter.AttachTo(ErrorBar, L.Get("MainWindow.WslNavItem.Content"), () => ViewModel.ErrorMessage);
        Loaded += async (_, _) => await ViewModel.LoadAsync();
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        // These were on screen. The message of what ends from now on waits for the user to come back.
        ViewModel.HasStatus = false;
        ViewModel.HasError = false;
    }

    private async void RestartAll_Click(object sender, RoutedEventArgs e)
    {
        if (await Dialogs.ConfirmAsync(
            XamlRoot, L.Get("WslPage.RestartAllTitle"), L.Get("WslPage.RestartAllMessage"), L.Get("WslPage.RestartAll")))
            await ViewModel.RestartAllAsync();
    }

    private async void ShutdownAll_Click(object sender, RoutedEventArgs e)
    {
        if (await Dialogs.ConfirmAsync(
            XamlRoot, L.Get("WslPage.ShutdownAllTitle"), L.Get("WslPage.ShutdownAllMessage"), L.Get("WslPage.ShutdownAll")))
            await ViewModel.ShutdownAllAsync();
    }

    private async void DistroAction_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: DistroItemViewModel distro, Tag: string action }) return;
        switch (action)
        {
            case "terminal":
                TerminalLauncher.OpenDistro(distro.Name);
                break;
            case "files":
                OpenFiles(distro);
                break;
            case "processes":
                await Dialogs.ShowInfoAsync(
                    XamlRoot, L.GetFormat("Processes.Title", distro.Name), new ProcessList(() => ViewModel.MeasureAsync(distro)));
                break;
            case "terminate":
                if (await Dialogs.ConfirmAsync(
                    XamlRoot, L.GetFormat("WslPage.TerminateTitle", distro.Name), L.Get("WslPage.TerminateMessage"), L.Get("WslPage.Terminate")))
                    await ViewModel.TerminateAsync(distro);
                break;
            case "default":
                await ViewModel.SetDefaultAsync(distro);
                break;
            case "compact":
                await CompactAsync(distro);
                break;
            case "export":
                await ExportAsync(distro);
                break;
            case "delete":
                await DeleteAsync(distro);
                break;
        }
    }

    private void OpenFiles(DistroItemViewModel distro)
    {
        try
        {
            ExplorerLauncher.Open($@"\\wsl.localhost\{distro.Name}");
        }
        catch (Exception ex)
        {
            ViewModel.ShowError(ex);
        }
    }

    private async Task CompactAsync(DistroItemViewModel distro)
    {
        if (!await Dialogs.ConfirmAsync(
            XamlRoot, L.GetFormat("WslPage.CompactConfirmTitle", distro.Name), L.Get("WslPage.CompactMessage"), L.Get("WslPage.Compact"),
            confirmIsDefault: true)) return;
        // The service of WSL does the work and finishes it even when wsl.exe is stopped, so there is nothing to cancel.
        await OperationProgressPanel.RunInDialogAsync(
            XamlRoot, L.GetFormat("WslPage.CompactTitle", distro.Name), progress => ViewModel.CompactAsync(distro, progress), cancel: null);
    }

    private async Task ExportAsync(DistroItemViewModel distro)
    {
        var title = L.GetFormat("WslPage.ExportTitle", distro.Name);
        if (distro.IsRunning
            && !await Dialogs.ConfirmAsync(XamlRoot, title, L.Get("WslPage.ExportMessage"), L.Get("WslPage.Export"))) return;

        (string, string)[] types = distro.IsDiskPresent
            ? [(L.Get("WslPage.TypeTar"), ".tar"), (L.Get("WslPage.TypeDisk"), ".vhdx")]
            : [(L.Get("WslPage.TypeTar"), ".tar")];
        if (await FilePickers.SaveAsync($"{distro.Name}-{DateTime.Now:yyyyMMdd}", types) is not { } path) return;
        await RunAsync(title, progress => ViewModel.ExportAsync(distro, path, progress));
    }

    private async Task DeleteAsync(DistroItemViewModel distro)
    {
        var fields = new StackPanel { Spacing = 12 };
        if (!distro.IsNotDefault)
        {
            fields.Children.Add(new TextBlock
            {
                Text = L.GetFormat("WslPage.DeleteDefaultWarning", distro.Name),
                TextWrapping = TextWrapping.Wrap,
                Style = (Style)Application.Current.Resources["CriticalTextStyle"],
            });
        }
        fields.Children.Add(new TextBlock { Text = L.GetFormat("WslPage.DeleteMessage", distro.Name), TextWrapping = TextWrapping.Wrap });
        var nameBox = new TextBox();
        fields.Children.Add(nameBox);
        if (await Dialogs.FillInAsync(
            XamlRoot, L.GetFormat("WslPage.DeleteTitle", distro.Name), fields, L.Get("VolumesPage.DeleteAction"),
            () => nameBox.Text.Trim() == distro.Name))
            await ViewModel.UnregisterAsync(distro);
    }

    private async void Install_Click(object sender, RoutedEventArgs e)
    {
        var distroBox = new ComboBox
        {
            Header = L.Get("WslPage.InstallDistro"),
            PlaceholderText = L.Get("WslPage.InstallLoading"),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            IsEnabled = false,
        };
        var nameBox = new TextBox { Header = L.Get("WslPage.InstallName"), PlaceholderText = L.Get("WslPage.InstallNameHint") };
        var fields = new StackPanel { Spacing = 12, Children = { distroBox, nameBox } };
        // The list comes from the internet: the dialog opens at once and the list arrives in it.
        _ = FillAsync();

        var title = L.Get("WslPage.InstallTitle");
        if (!await Dialogs.FillInAsync(XamlRoot, title, fields, L.Get("WslPage.InstallButton"), () => distroBox.SelectedItem is not null)
            || distroBox.SelectedItem is not OnlineDistro distro) return;
        var name = string.IsNullOrWhiteSpace(nameBox.Text) ? null : nameBox.Text.Trim();
        await RunAsync(title, progress => ViewModel.InstallAsync(distro.Name, name, progress));

        async Task FillAsync()
        {
            try
            {
                distroBox.ItemsSource = await ViewModel.ListOnlineAsync();
                distroBox.PlaceholderText = L.Get("WslPage.InstallChoose");
                distroBox.IsEnabled = true;
            }
            catch (Exception ex)
            {
                distroBox.PlaceholderText = string.Empty;
                fields.Children.Add(new TextBlock
                {
                    Text = ex.Message,
                    TextWrapping = TextWrapping.Wrap,
                    Style = (Style)Application.Current.Resources["CriticalTextStyle"],
                });
            }
        }
    }

    private async void Import_Click(object sender, RoutedEventArgs e)
    {
        if (await FilePickers.OpenAsync(".tar", ".gz", ".xz", ".vhdx") is not { } file) return;

        // "ubuntu-24.04.tar.gz" gives "ubuntu-24.04".
        var suggested = Path.GetFileName(file);
        foreach (var ending in new[] { ".gz", ".xz", ".tar", ".vhdx" })
            if (suggested.EndsWith(ending, StringComparison.OrdinalIgnoreCase)) suggested = suggested[..^ending.Length];
        var nameBox = new TextBox { Header = L.Get("WslPage.ImportName"), Text = suggested };
        var folderBox = new TextBox { Header = L.Get("WslPage.ImportFolder"), Text = Path.Combine(DistrosFolder, suggested) };
        var fields = new StackPanel
        {
            Spacing = 12,
            Children = { new TextBlock { Text = file, TextWrapping = TextWrapping.Wrap }, nameBox, folderBox },
        };
        var title = L.Get("WslPage.ImportTitle");
        if (!await Dialogs.FillInAsync(
            XamlRoot, title, fields, L.Get("WslPage.ImportButton"),
            () => !string.IsNullOrWhiteSpace(nameBox.Text) && !string.IsNullOrWhiteSpace(folderBox.Text))) return;
        await RunAsync(title, progress => ViewModel.ImportAsync(nameBox.Text.Trim(), folderBox.Text.Trim(), file, progress));
    }

    private Task RunAsync(string title, Func<IProgress<string>, Task<string>> run)
        => OperationProgressPanel.RunInDialogAsync(XamlRoot, title, run, ViewModel.CancelCurrentOperation);
}
