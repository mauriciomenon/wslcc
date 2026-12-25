using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using WSLCC.App.Services;
using WSLCC.App.ViewModels;
using WSLCC.Core.Models;
using WSLCC.Core.Services;
using WSLCC_App;

namespace WSLCC.App.Pages;

public sealed partial class ImagesPage : Page
{
    public ImagesViewModel ViewModel { get; }

    public ImagesPage()
    {
        InitializeComponent();
        ViewModel = new ImagesViewModel(WslcHost.Default.Images, WslcHost.Default.Prune, WslcHost.Default.Capabilities);
        DataContext = ViewModel;
        IssueReporter.AttachTo(ErrorBar, L.Get("Feedback.Page.Images"), () => ViewModel.ErrorMessage);
        Loaded += async (_, _) =>
        {
            await ViewModel.InitializeCapabilitiesAsync();
            await ViewModel.LoadAsync();
        };
    }

    private async void ImageAction_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: ImageItemViewModel image }) return;
        switch (sender is FrameworkElement f ? f.Tag?.ToString() : null)
        {
            case "inspect":
                var json = await ViewModel.InspectAsync(image);
                if (json is null) return;
                await Dialogs.ShowInfoAsync(XamlRoot, L.Get("ImagesPage.InspectTitle"), Dialogs.TextViewer(json));
                break;
            default:
                if (await ConfirmDeleteAsync(image.Source)) await ViewModel.DeleteImageAsync(image);
                break;
        }
    }

    // A left-over can go. An image with a name is what containers are made of, and one in use is worse to lose.
    private Task<bool> ConfirmDeleteAsync(ImageItem image)
    {
        if (image.IsDangling)
        {
            return Dialogs.ConfirmAsync(
                XamlRoot, L.Get("ImagesPage.DeleteImageTitle"),
                L.GetFormat("ImagesPage.DeleteDanglingConfirm", image.Id),
                L.Get("ImagesPage.DeleteAction"));
        }
        var content = new StackPanel { Spacing = 12 };
        if (image.Containers > 0)
        {
            content.Children.Add(new TextBlock
            {
                Text = L.GetFormat("ImagesPage.DeleteInUse", image.Containers),
                TextWrapping = TextWrapping.Wrap,
                Style = (Style)Application.Current.Resources["CriticalTextStyle"],
            });
        }
        content.Children.Add(new TextBlock
        {
            Text = L.GetFormat("ImagesPage.DeleteImageConfirm", image.FullName),
            TextWrapping = TextWrapping.Wrap,
        });
        if (image.Containers == 0) content.Children.Add(new TextBlock { Text = L.Get("ImagesPage.DeleteNotUsed"), TextWrapping = TextWrapping.Wrap });
        return Dialogs.ConfirmAsync(XamlRoot, L.Get("ImagesPage.DeleteBaseTitle"), content, L.Get("ImagesPage.DeleteAction"));
    }

    private async void Prune_Click(object sender, RoutedEventArgs e)
    {
        if (!await Dialogs.ConfirmAsync(XamlRoot, L.Get("Prune.ConfirmTitle"), L.Get("Prune.ImagesConfirm"), L.Get("ImagesPage.DeleteAction"))) return;
        var output = await ViewModel.PruneAsync();
        // Null: the prune failed and the error bar says why.
        if (output is null) return;
        await Dialogs.ShowInfoAsync(
            XamlRoot, L.Get("Prune.ConfirmTitle"),
            string.IsNullOrWhiteSpace(output) ? L.GetFormat("Prune.ResultFormat", 0) : output);
    }
}