using Microsoft.UI.Xaml.Controls;
using WSLCC.App.ViewModels;
using WSLCC.Core.Models;

namespace WSLCC.App.Controls;

/// <summary>The processes that use the most CPU and memory. It measures once when it appears, and again on request.</summary>
public sealed partial class ProcessList : UserControl
{
    public ProcessListViewModel ViewModel { get; }

    public ProcessList(Func<Task<LinuxUsage>> measure)
    {
        ViewModel = new ProcessListViewModel(measure);
        InitializeComponent();
        Loaded += async (_, _) => await ViewModel.MeasureCommand.ExecuteAsync(null);
    }
}
