using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using WSLCC.Core.Services;
using WSLCC_App;

namespace WSLCC.App.ViewModels;

public partial class VolumesViewModel : ObservableObject
{
    private readonly IWslcVolumeService _volumes;
    private readonly IWslcPruneService _prune;

    public ObservableCollection<VolumeItemViewModel> Volumes { get; } = new();

    [ObservableProperty]
    public partial bool IsLoading { get; set; }

    [ObservableProperty]
    public partial bool HasVolumes { get; set; }

    [ObservableProperty]
    public partial string ErrorMessage { get; set; }

    [ObservableProperty]
    public partial bool HasError { get; set; }

    public VolumesViewModel(IWslcVolumeService volumes, IWslcPruneService prune)
    {
        _volumes = volumes;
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
            var list = await _volumes.ListAsync();
            if (request != _loadRequest) return;
            Volumes.Clear();
            foreach (var item in list)
                Volumes.Add(new VolumeItemViewModel(item));
            HasVolumes = Volumes.Count > 0;
        }
        catch (Exception ex)
        {
            if (request != _loadRequest) return;
            ErrorMessage = ex.Message;
            HasError = true;
        }
        finally
        {
            if (request == _loadRequest) IsLoading = false;
        }
    }

    public async Task DeleteAsync(VolumeItemViewModel volume)
    {
        try
        {
            await _volumes.DeleteAsync(volume.Source.Name);
            Volumes.Remove(volume);
            HasVolumes = Volumes.Count > 0;
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
            HasError = true;
        }
    }

    public async Task<string?> PruneAsync()
    {
        try
        {
            var output = await _prune.PruneVolumesAsync();
            await LoadAsync();
            return output;
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
            HasError = true;
            return null;
        }
    }
}