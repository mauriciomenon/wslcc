using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using WSLCC.App.ViewModels;
using WSLCC.Core.Services;
using WSLCC_App;

namespace WSLCC.App.Pages;

public sealed partial class LogsPage : Page
{
    private string? _pendingContainer;

    public LogsViewModel ViewModel { get; }

    public LogsPage()
    {
        InitializeComponent();
        ViewModel = new LogsViewModel(WslcHost.Default.Logs, WslcHost.Default.Containers);
        DataContext = ViewModel;
        IssueReporter.AttachTo(ErrorBar, L.Get("Feedback.Page.Logs"), () => ViewModel.ErrorMessage);
        Loaded += async (_, _) =>
        {
            // The container asked for goes in before the load, so its logs are the only ones read.
            var container = _pendingContainer;
            _pendingContainer = null;
            await ViewModel.LoadAsync(container);
        };
        Unloaded += (_, _) => ViewModel.CancelLoad();
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        if (e.Parameter is string containerName && containerName.Length > 0)
            _pendingContainer = containerName;
    }
}