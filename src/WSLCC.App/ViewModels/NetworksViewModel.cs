using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using WSLCC.Core.Services;

namespace WSLCC.App.ViewModels;

public partial class NetworksViewModel : ObservableObject
{
    private static readonly string[] BuiltInNetworks = ["bridge", "host", "none"];

    private readonly INetworkService _networks;
    private readonly IWslcPruneService _prune;

    public ObservableCollection<NetworkItemViewModel> Networks { get; } = new();

    [ObservableProperty]
    public partial bool IsLoading { get; set; }

    [ObservableProperty]
    public partial bool HasNetworks { get; set; }

    /// <summary>A network besides the ones that wslc creates itself, which a prune never deletes.</summary>
    [ObservableProperty]
    public partial bool HasRemovableNetworks { get; set; }

    [ObservableProperty]
    public partial string ErrorMessage { get; set; }

    [ObservableProperty]
    public partial bool HasError { get; set; }

    public NetworksViewModel(INetworkService networks, IWslcPruneService prune)
    {
        _networks = networks;
        _prune = prune;
        ErrorMessage = string.Empty;
        RefreshCommand = new AsyncRelayCommand(LoadAsync);
    }

    public AsyncRelayCommand RefreshCommand { get; }

    // Number of the newest listing. A refresh and an operation may ask for one at the same time, and only the newest may write.
    private int _loadRequest;

    public async Task LoadAsync()
    {
        var request = ++_loadRequest;
        IsLoading = true;
        HasError = false;
        try
        {
            var list = await _networks.ListAsync();
            if (request != _loadRequest) return;
            Networks.Clear();
            foreach (var item in list)
                Networks.Add(new NetworkItemViewModel(item));
            UpdateCounts();
        }
        catch (Exception ex)
        {
            if (request == _loadRequest) ShowError(ex);
        }
        finally
        {
            if (request == _loadRequest) IsLoading = false;
        }
    }

    public async Task CreateAsync(string name, string? driver, string? subnet, string? gateway, string? ipRange, bool @internal, bool ipv6)
    {
        try
        {
            await _networks.CreateAsync(
                name,
                string.IsNullOrWhiteSpace(driver) ? null : driver,
                Array.Empty<string>(),
                Array.Empty<string>(),
                string.IsNullOrWhiteSpace(subnet) ? null : subnet,
                string.IsNullOrWhiteSpace(gateway) ? null : gateway,
                string.IsNullOrWhiteSpace(ipRange) ? null : ipRange,
                @internal,
                ipv6);
            await LoadAsync();
        }
        catch (Exception ex)
        {
            ShowError(ex);
        }
    }

    public async Task DeleteAsync(NetworkItemViewModel network)
    {
        try
        {
            await _networks.RemoveAsync(network.Source.Name);
            Networks.Remove(network);
            UpdateCounts();
        }
        catch (Exception ex)
        {
            ShowError(ex);
        }
    }

    public async Task ConnectAsync(string network, string container)
    {
        try
        {
            await _networks.ConnectAsync(network, container, Array.Empty<string>(), null);
            await LoadAsync();
        }
        catch (Exception ex)
        {
            ShowError(ex);
        }
    }

    public async Task DisconnectAsync(string network, string container)
    {
        try
        {
            await _networks.DisconnectAsync(network, container, force: true);
            await LoadAsync();
        }
        catch (Exception ex)
        {
            ShowError(ex);
        }
    }

    public async Task<string?> InspectAsync(string network)
    {
        try
        {
            return await _networks.InspectAsync(network);
        }
        catch (Exception ex)
        {
            ShowError(ex);
            return null;
        }
    }

    public async Task<string?> PruneAsync()
    {
        try
        {
            var output = await _prune.PruneNetworksAsync();
            await LoadAsync();
            return output;
        }
        catch (Exception ex)
        {
            ShowError(ex);
            return null;
        }
    }

    private void UpdateCounts()
    {
        HasNetworks = Networks.Count > 0;
        HasRemovableNetworks = Networks.Any(network => !BuiltInNetworks.Contains(network.Source.Name));
    }

    private void ShowError(Exception ex)
    {
        ErrorMessage = ex.Message;
        HasError = true;
    }
}
