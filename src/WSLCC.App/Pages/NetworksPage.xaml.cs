using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using WSLCC.App.Services;
using WSLCC.App.ViewModels;
using WSLCC.Core.Services;
using WSLCC_App;

namespace WSLCC.App.Pages;

public sealed partial class NetworksPage : Page
{
    public NetworksViewModel ViewModel { get; }

    public NetworksPage()
    {
        InitializeComponent();
        ViewModel = new NetworksViewModel(WslcHost.Default.Networks, WslcHost.Default.Prune);
        DataContext = ViewModel;
        IssueReporter.AttachTo(ErrorBar, L.Get("Feedback.Page.Networks"), () => ViewModel.ErrorMessage);
        Loaded += async (_, _) => await ViewModel.LoadAsync();
    }

    private async void Create_Click(object sender, RoutedEventArgs e)
    {
        var nameBox = new TextBox { Header = L.Get("NetworksPage.CreateNamePlaceholder") };
        var driverBox = new TextBox { Header = L.Get("NetworksPage.CreateDriverPlaceholder") };
        var subnetBox = new TextBox { Header = L.Get("NetworksPage.CreateSubnetPlaceholder") };
        var gatewayBox = new TextBox { Header = L.Get("NetworksPage.CreateGatewayPlaceholder") };
        var ipRangeBox = new TextBox { Header = L.Get("NetworksPage.CreateIpRangePlaceholder") };
        var internalBox = new CheckBox { Content = L.Get("NetworksPage.CreateInternal") };
        var ipv6Box = new CheckBox { Content = L.Get("NetworksPage.CreateIpv6") };

        var panel = new StackPanel { Spacing = 12 };
        panel.Children.Add(nameBox);
        panel.Children.Add(driverBox);
        panel.Children.Add(subnetBox);
        panel.Children.Add(gatewayBox);
        panel.Children.Add(ipRangeBox);
        panel.Children.Add(internalBox);
        panel.Children.Add(ipv6Box);

        if (!await Dialogs.FillInAsync(
            XamlRoot, L.Get("NetworksPage.CreateNetworkTitle"), panel, L.Get("NetworksPage.CreateButton"),
            () => !string.IsNullOrWhiteSpace(nameBox.Text))) return;

        await ViewModel.CreateAsync(
            nameBox.Text.Trim(),
            driverBox.Text,
            subnetBox.Text,
            gatewayBox.Text,
            ipRangeBox.Text,
            internalBox.IsChecked == true,
            ipv6Box.IsChecked == true);
    }

    private async void Prune_Click(object sender, RoutedEventArgs e)
    {
        if (!await Dialogs.ConfirmAsync(
            XamlRoot, L.Get("NetworksPage.PruneConfirmTitle"),
            L.Get("NetworksPage.PruneConfirmMessage"),
            L.Get("NetworksPage.DeleteAction"))) return;

        var output = await ViewModel.PruneAsync();
        // Null: the prune failed and the error bar says why.
        if (output is null) return;
        await Dialogs.ShowInfoAsync(
            XamlRoot, L.Get("NetworksPage.PruneConfirmTitle"),
            string.IsNullOrWhiteSpace(output) ? L.GetFormat("NetworksPage.PrunedFormat", 0) : output);
    }

    private async void NetworkAction_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: NetworkItemViewModel item }) return;
        switch (sender is FrameworkElement f ? f.Tag?.ToString() : null)
        {
            case "delete":
                if (await Dialogs.ConfirmAsync(
                    XamlRoot, L.Get("NetworksPage.DeleteNetworkTitle"),
                    L.GetFormat("NetworksPage.DeleteNetworkConfirm", item.Source.Name),
                    L.Get("NetworksPage.DeleteAction")))
                    await ViewModel.DeleteAsync(item);
                break;
            case "connect":
                if (await AskContainerAsync(L.GetFormat("NetworksPage.ConnectTitle", item.Name), L.Get("NetworksPage.ConnectAction")) is { } joining)
                    await ViewModel.ConnectAsync(item.Name, joining);
                break;
            case "disconnect":
                if (await AskContainerAsync(L.GetFormat("NetworksPage.DisconnectTitle", item.Name), L.Get("NetworksPage.DisconnectAction")) is { } leaving)
                    await ViewModel.DisconnectAsync(item.Name, leaving);
                break;
            case "inspect":
                var json = await ViewModel.InspectAsync(item.Source.Name);
                if (json is null) return;
                await Dialogs.ShowInfoAsync(XamlRoot, L.Get("NetworksPage.InspectTitle"), Dialogs.TextViewer(json));
                break;
        }
    }

    /// <returns>The name of a container, or null when the user gave up.</returns>
    private async Task<string?> AskContainerAsync(string title, string actionText)
    {
        var fields = new StackPanel();
        var nameBox = new TextBox { Header = L.Get("NetworksPage.ConnectPlaceholder") };
        fields.Children.Add(nameBox);
        return await Dialogs.FillInAsync(XamlRoot, title, fields, actionText, () => !string.IsNullOrWhiteSpace(nameBox.Text))
            ? nameBox.Text.Trim()
            : null;
    }
}
