using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using WSLCC.App.Services;
using WSLCC.App.ViewModels;
using WSLCC.Core.Services;
using WSLCC_App;

namespace WSLCC.App.Pages;

public sealed partial class VolumesPage : Page
{
    public VolumesViewModel ViewModel { get; }

    public VolumesPage()
    {
        InitializeComponent();
        ViewModel = new VolumesViewModel(WslcHost.Default.Volumes, WslcHost.Default.Prune);
        DataContext = ViewModel;
        IssueReporter.AttachTo(ErrorBar, L.Get("Feedback.Page.Volumes"), () => ViewModel.ErrorMessage);
        Loaded += async (_, _) => await ViewModel.LoadAsync();
    }

    private async void VolumeAction_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: VolumeItemViewModel volume }) return;
        if (await Dialogs.ConfirmAsync(
            XamlRoot, L.Get("VolumesPage.DeleteVolumeTitle"),
            L.GetFormat("VolumesPage.DeleteVolumeConfirm", volume.Source.Name),
            L.Get("VolumesPage.DeleteAction")))
            await ViewModel.DeleteAsync(volume);
    }

    private async void Prune_Click(object sender, RoutedEventArgs e)
    {
        if (!await Dialogs.ConfirmAsync(XamlRoot, L.Get("Prune.ConfirmTitle"), L.Get("Prune.VolumesConfirm"), L.Get("VolumesPage.DeleteAction"))) return;
        var output = await ViewModel.PruneAsync();
        // Null: the prune failed and the error bar says why.
        if (output is null) return;
        await Dialogs.ShowInfoAsync(
            XamlRoot, L.Get("Prune.ConfirmTitle"),
            string.IsNullOrWhiteSpace(output) ? L.GetFormat("Prune.ResultFormat", 0) : output);
    }
}