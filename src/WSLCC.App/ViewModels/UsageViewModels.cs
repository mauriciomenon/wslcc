using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using WSLCC.Core.Models;
using WSLCC.Core.Services;
using WSLCC_App;

namespace WSLCC.App.ViewModels;

/// <summary>CPU and memory as every list shows them: one decimal, in the language of the app.</summary>
internal static class UsageText
{
    public static string Cpu(double percent) => L.GetFormat("Usage.Percent", percent);

    public static string Memory(long bytes) => WslcDataInventory.FormatBytes(bytes, "0.0", L.Culture);
}

/// <summary>What a virtual machine uses now, of the most it may use.</summary>
public sealed class VmUsageViewModel(string label, VmMemory memory)
{
    public string Label { get; } = label;

    public double Percent { get; } = memory.TotalBytes > 0 ? 100.0 * memory.UsedBytes / memory.TotalBytes : 0;

    public string Text { get; } = L.GetFormat("Usage.OfLimit", UsageText.Memory(memory.UsedBytes), UsageText.Memory(memory.TotalBytes));

    // Read by screen readers.
    public override string ToString() => $"{Label}: {Text}";
}

/// <summary>One container or distribution that runs.</summary>
public sealed class UsageRowViewModel(UsageRow row)
{
    public string Name { get; } = row.Name;

    public string Kind { get; } = row.IsContainer ? L.Get("Usage.KindContainer") : L.Get("MainWindow.WslNavItem.Content");

    public string Cpu { get; } = UsageText.Cpu(row.CpuPercent);

    public string Memory { get; } = UsageText.Memory(row.MemoryBytes);

    public override string ToString() => $"{Name}, {Kind}: {Cpu}, {Memory}";
}

public sealed class ProcessRowViewModel(ProcessUsage process)
{
    public string Name { get; } = process.Name;

    public string Pid { get; } = process.Pid.ToString();

    public string Cpu { get; } = UsageText.Cpu(process.CpuPercent);

    public string Memory { get; } = UsageText.Memory(process.MemoryBytes);

    public override string ToString() => $"{Name}: {Cpu}, {Memory}";
}

/// <summary>The processes of one container or distribution that use the most CPU and the most memory.</summary>
public sealed partial class ProcessListViewModel : ObservableObject
{
    private const int RowsPerList = 5;

    private readonly Func<Task<LinuxUsage>> _measure;

    [ObservableProperty]
    public partial bool HasResult { get; set; }

    [ObservableProperty]
    public partial bool HasCpuRows { get; set; }

    [ObservableProperty]
    public partial string TotalText { get; set; }

    [ObservableProperty]
    public partial string ErrorMessage { get; set; }

    [ObservableProperty]
    public partial bool HasError { get; set; }

    [ObservableProperty]
    public partial IReadOnlyList<ProcessRowViewModel> TopCpu { get; set; }

    [ObservableProperty]
    public partial IReadOnlyList<ProcessRowViewModel> TopMemory { get; set; }

    public ProcessListViewModel(Func<Task<LinuxUsage>> measure)
    {
        _measure = measure;
        TotalText = string.Empty;
        ErrorMessage = string.Empty;
        TopCpu = [];
        TopMemory = [];
        MeasureCommand = new AsyncRelayCommand(MeasureAsync);
    }

    /// <summary>It does not run twice at the same time; <c>IsRunning</c> says that a measurement is on.</summary>
    public AsyncRelayCommand MeasureCommand { get; }

    private async Task MeasureAsync()
    {
        HasError = false;
        try
        {
            var usage = await _measure();
            TopCpu = Rows(usage.Processes.Where(process => process.CpuPercent > 0).OrderByDescending(process => process.CpuPercent));
            TopMemory = Rows(usage.Processes.OrderByDescending(process => process.MemoryBytes));
            HasCpuRows = TopCpu.Count > 0;
            TotalText = L.GetFormat(
                "Processes.Total", usage.Processes.Count, UsageText.Cpu(usage.CpuPercent), UsageText.Memory(usage.MemoryBytes));
            HasResult = true;
        }
        catch (Exception ex)
        {
            // Numbers of an earlier measurement beside the error would look like the ones of now.
            HasResult = false;
            TotalText = string.Empty;
            ErrorMessage = ex.Message;
            HasError = true;
        }
    }

    private static IReadOnlyList<ProcessRowViewModel> Rows(IEnumerable<ProcessUsage> processes)
        => [.. processes.Take(RowsPerList).Select(process => new ProcessRowViewModel(process))];
}
