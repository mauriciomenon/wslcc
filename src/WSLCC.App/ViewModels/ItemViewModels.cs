using CommunityToolkit.Mvvm.ComponentModel;
using WSLCC.App.Services;
using WSLCC.Core.Cli;
using WSLCC.Core.Models;
using WSLCC_App;

namespace WSLCC.App.ViewModels;

public sealed partial class VolumeItemViewModel : ObservableObject
{
    public VolumeItem Source { get; }

    public string Name => Source.Name;

    public string Driver => Source.Driver;

    public string Mountpoint => string.IsNullOrEmpty(Source.Mountpoint) ? "-" : Source.Mountpoint;

    public string Scope => string.IsNullOrEmpty(Source.Scope) ? "-" : Source.Scope;

    public VolumeItemViewModel(VolumeItem source) => Source = source;

    // Read by screen readers as the name of the list row.
    public override string ToString() => Name;
}

public sealed partial class NetworkItemViewModel : ObservableObject
{
    public NetworkItem Source { get; }

    public string Name => Source.Name;

    public string Driver => $"{L.Get("NetworksPage.DriverLabel")}: {(string.IsNullOrEmpty(Source.Driver) ? "-" : Source.Driver)}";

    public string Scope => string.IsNullOrEmpty(Source.Scope) ? "-" : Source.Scope;

    public string Id => $"ID: {Source.Id}";

    public string Ipv4 => string.IsNullOrEmpty(Source.IPv4) ? "-" : Source.IPv4;

    public string Ipv6 => string.IsNullOrEmpty(Source.IPv6) ? "-" : Source.IPv6;

    public bool IsInternal => Source.Internal.Equals("true", StringComparison.OrdinalIgnoreCase);

    public string InternalText => IsInternal ? L.Get("NetworksPage.InternalLabel") : "-";

    public NetworkItemViewModel(NetworkItem source) => Source = source;

    // Read by screen readers as the name of the list row.
    public override string ToString() => Name;
}

public sealed partial class ImageItemViewModel : ObservableObject
{
    public ImageItem Source { get; }

    public string Name => Source.FullName;

    public string Id => Source.Id;

    public string Size => Source.SizeBytes > 0 ? UsageText.Memory(Source.SizeBytes) : Source.Size;

    public string CreatedAt => string.IsNullOrEmpty(Source.DisplayCreated) ? "-" : WslcPhrase.Translate(Source.DisplayCreated);

    public string Digest => string.IsNullOrEmpty(Source.DisplayDigest) ? "-" : Source.DisplayDigest;

    public bool HasDigest => !string.IsNullOrEmpty(Source.DisplayDigest);

    public ImageItemViewModel(ImageItem source) => Source = source;

    // Read by screen readers as the name of the list row.
    public override string ToString() => Name;
}

public sealed partial class ContainerItemViewModel : ObservableObject
{
    private ContainerStats? _stats;

    public ContainerItem Source { get; private set; }

    public string Name => Source.Name;

    // Read by screen readers as the name of the list row.
    public override string ToString() => Name;

    public string Image => Source.Image;

    public string State => Source.State;

    public string Status => Source.Status;

    // One text for each port: a line break falls between two ports and never inside one.
    public IReadOnlyList<string> Ports { get; private set; }

    public bool IsRunning => Source.State.Equals("running", StringComparison.OrdinalIgnoreCase);

    public string StateGlyph => IsRunning ? "\uE7BA" : "\uE769";

    public string StateText => WslcPhrase.Translate(Source.State);

    public string ResourceText
    {
        get
        {
            if (_stats is null) return L.Get("ContainersPage.NoResourceData");
            return L.GetFormat(
                "ContainersPage.ResourceFormat", UsageText.Cpu(_stats.CpuPercent),
                $"{UsageText.Memory(_stats.MemoryBytes)} / {UsageText.Memory(_stats.MemoryLimitBytes)}",
                UsageText.Cpu(_stats.MemoryPercent));
        }
    }

    public string? WebUrl => PublishedPort.WebUrl(Source.Ports);

    public bool HasWebUrl => WebUrl is not null;

    [ObservableProperty]
    public partial Microsoft.UI.Xaml.Media.ImageSource? IconSource { get; set; }

    [ObservableProperty]
    public partial bool HasIcon { get; set; }

    private string? _iconUrlResolved;

    /// <summary>Finds the icon of each container that publishes a web page and has none yet.</summary>
    public static async Task LoadIconsAsync(IReadOnlyList<ContainerItemViewModel> items)
    {
        foreach (var item in items) await item.LoadIconAsync();
    }

    private async Task LoadIconAsync()
    {
        if (!IsRunning || WebUrl is not { } url || url.Equals(_iconUrlResolved, StringComparison.OrdinalIgnoreCase)) return;
        Microsoft.UI.Xaml.Media.ImageSource? icon = null;
        try
        {
            var icons = ContainerIconService.Shared;
            var path = icons.TryGetCached(url) ?? await icons.ResolveAsync(url);
            if (path is not null) icon = await ContainerIconLoader.LoadAsync(path);
        }
        catch (Exception ex)
        {
            global::WSLCC_App.App.WriteLog($"容器图标解析失败（{Name}）：{ex}");
        }
        // The container may publish another address by now, and the next listing looks for the icon of that one.
        if (WebUrl != url) return;
        _iconUrlResolved = url;
        IconSource = icon;
        HasIcon = icon is not null;
    }

    public ContainerItemViewModel(ContainerItem source, ContainerStats? stats = null)
    {
        Source = source;
        Ports = SplitPorts(source.Ports);
        _stats = stats;
    }

    private static IReadOnlyList<string> SplitPorts(string ports)
        => string.IsNullOrEmpty(ports) ? ["-"] : ports.Split(", ");

    public void UpdateStats(ContainerStats? stats)
    {
        _stats = stats;
        OnPropertyChanged(nameof(ResourceText));
    }

    public void UpdateSource(ContainerItem source)
    {
        // A new list makes the card build its port texts again, so it changes only with the ports.
        var portsChanged = source.Ports != Source.Ports;
        Source = source;
        OnPropertyChanged(nameof(Name));
        OnPropertyChanged(nameof(Image));
        OnPropertyChanged(nameof(State));
        OnPropertyChanged(nameof(Status));
        if (portsChanged)
        {
            Ports = SplitPorts(source.Ports);
            OnPropertyChanged(nameof(Ports));
        }
        OnPropertyChanged(nameof(IsRunning));
        OnPropertyChanged(nameof(StateGlyph));
        OnPropertyChanged(nameof(StateText));
        OnPropertyChanged(nameof(WebUrl));
        OnPropertyChanged(nameof(HasWebUrl));
    }
}