using System.Collections.ObjectModel;
using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using WSLCC.Core.Cli;
using WSLCC.Core.Services;
using WSLCC_App;

namespace WSLCC.App.ViewModels;

public partial class ImagesViewModel : ObservableObject
{
    private readonly IWslcImageService _images;
    private readonly IWslcPruneService _prune;
    private readonly IWslcCapabilities _capabilities;

    // Number of the newest listing. A filter change starts one while another still runs, and only the newest may write.
    private int _loadRequest;

    public ObservableCollection<ImageItemViewModel> Images { get; } = new();

    [ObservableProperty]
    public partial bool IsLoading { get; set; }

    [ObservableProperty]
    public partial bool IsPulling { get; set; }

    [ObservableProperty]
    public partial string PullText { get; set; }

    [ObservableProperty]
    public partial string PullImageText { get; set; }

    [ObservableProperty]
    public partial ImageItemViewModel? SelectedImage { get; set; }

    [ObservableProperty]
    public partial string ErrorMessage { get; set; }

    [ObservableProperty]
    public partial bool HasError { get; set; }

    [ObservableProperty]
    public partial bool HasImages { get; set; }

    /// <summary>Something for the prune to delete.</summary>
    [ObservableProperty]
    public partial bool HasDanglingImages { get; set; }

    [ObservableProperty]
    public partial bool ShowIntermediate { get; set; }

    [ObservableProperty]
    public partial bool ShowDigests { get; set; }

    [ObservableProperty]
    public partial bool PullAllTags { get; set; }

    [ObservableProperty]
    public partial bool PullAllTagsSupported { get; set; }

    [ObservableProperty]
    public partial bool DigestSupported { get; set; }

    public ImagesViewModel(IWslcImageService images, IWslcPruneService prune, IWslcCapabilities capabilities)
    {
        _images = images;
        _prune = prune;
        _capabilities = capabilities;
        PullText = string.Empty;
        PullImageText = string.Empty;
        ErrorMessage = string.Empty;
        RefreshCommand = new AsyncRelayCommand(LoadAsync);
        PullCommand = new AsyncRelayCommand(PullAsync);
        CancelPullCommand = PullCommand.CreateCancelCommand();
    }

    public AsyncRelayCommand RefreshCommand { get; }

    public AsyncRelayCommand PullCommand { get; }

    /// <summary>Stops the pull that is running. It can run only while PullCommand runs.</summary>
    public ICommand CancelPullCommand { get; }

    partial void OnShowIntermediateChanged(bool value) => _ = LoadAsync();

    partial void OnShowDigestsChanged(bool value) => _ = LoadAsync();

    public async Task InitializeCapabilitiesAsync()
    {
        try
        {
            DigestSupported = await _capabilities
                .SupportsAsync(WSLCC.Core.Cli.WslcFeature.ImageDigests);
            PullAllTagsSupported = await _capabilities
                .SupportsAsync(WSLCC.Core.Cli.WslcFeature.PullAllTags);
        }
        catch
        {
            DigestSupported = false;
            PullAllTagsSupported = false;
        }
    }

    public async Task LoadAsync()
    {
        var request = ++_loadRequest;
        IsLoading = true;
        HasError = false;
        try
        {
            var list = await _images.ListAsync(ShowIntermediate, ShowDigests);
            if (request != _loadRequest) return;
            Images.Clear();
            foreach (var item in list)
                Images.Add(new ImageItemViewModel(item));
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

    public async Task<string?> InspectAsync(ImageItemViewModel image)
    {
        try
        {
            return await _images.InspectAsync(image.Source.Reference);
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
            var output = await _prune.PruneImagesAsync();
            await LoadAsync();
            return output;
        }
        catch (Exception ex)
        {
            ShowError(ex);
            return null;
        }
    }

    public async Task PullAsync(CancellationToken ct = default)
    {
        var imageRef = PullImageText?.Trim();
        if (string.IsNullOrWhiteSpace(imageRef)) return;
        IsPulling = true;
        PullText = L.GetFormat("ImagesPage.PullingFormat", imageRef);
        HasError = false;
        // A burst of progress lines costs one update, with its last line.
        var progress = BatchedProgress<string>.ForCurrentContext(lines => PullText = lines[^1]);
        try
        {
            try
            {
                await _images.PullAsync(imageRef, PullAllTags, progress, ct);
            }
            finally
            {
                // A line still on its way must not replace the result text below.
                progress.Close();
            }
            PullText = L.GetFormat("ImagesPage.PulledFormat", imageRef);
            await LoadAsync();
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // The user stopped the pull: that is a result, not an error.
            PullText = L.Get("ContainersPage.Cancelled");
        }
        catch (Exception ex)
        {
            PullText = L.GetFormat("ImagesPage.PullFailedFormat", ex.Message);
            ShowError(ex);
        }
        finally
        {
            IsPulling = false;
        }
    }

    public async Task DeleteImageAsync(ImageItemViewModel image)
    {
        try
        {
            await _images.DeleteAsync(image.Source.Reference);
            Images.Remove(image);
            UpdateCounts();
        }
        catch (Exception ex)
        {
            ShowError(ex);
        }
    }

    private void UpdateCounts()
    {
        HasImages = Images.Count > 0;
        HasDanglingImages = Images.Any(image => image.Source.IsDangling);
    }

    private void ShowError(Exception ex)
    {
        ErrorMessage = ex.Message;
        HasError = true;
    }
}