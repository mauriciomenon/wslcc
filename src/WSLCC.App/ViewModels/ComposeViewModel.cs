using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using WSLCC.Core.Cli;
using WSLCC.Core.Services;
using WSLCC_App;

namespace WSLCC.App.ViewModels;

public sealed partial class ComposeProjectItemViewModel : ObservableObject
{
    public ComposeProjectStatus Source { get; }

    public ComposeProjectItemViewModel(ComposeProjectStatus source) => Source = source;

    // Read by screen readers as the name of the list row.
    public override string ToString() => Name;

    public string Name => Source.Name;

    public string? FilePath => Source.FilePath;

    public bool HasFilePath => !string.IsNullOrEmpty(Source.FilePath);

    public string Summary => L.GetFormat("ComposePage.Summary", Source.RunningCount, Source.Services.Count);

    public bool HasMissing => Source.Services.Any(s => s.IsMissing);

    public bool IsAllStopped => Source.RunningCount == 0;

    public string PrimaryActionText => IsAllStopped
        ? L.Get("ComposePage.ActionStartProject")
        : L.Get("ComposePage.ActionStopProject");

    public string ServicesText => string.Join(Environment.NewLine,
        Source.Services.Select(s => $"{s.ContainerName}  [{WslcPhrase.Translate(s.State)}]  {WslcPhrase.Translate(s.Status)}"));
}

public partial class ComposeViewModel : ObservableObject
{
    private readonly IWslcComposeService _compose;
    private readonly IWslcSettingsService _settings;
    private readonly IWslcAuditService _audit;

    public ObservableCollection<ComposeProjectItemViewModel> Projects { get; } = new();

    [ObservableProperty]
    public partial bool IsLoading { get; set; }

    [ObservableProperty]
    public partial string ErrorMessage { get; set; }

    [ObservableProperty]
    public partial bool HasError { get; set; }

    [ObservableProperty]
    public partial bool HasProjects { get; set; }

    public ComposeViewModel(IWslcComposeService compose, IWslcSettingsService settings, IWslcAuditService audit)
    {
        _compose = compose;
        _settings = settings;
        _audit = audit;
        ErrorMessage = string.Empty;
        RefreshCommand = new AsyncRelayCommand(LoadAsync);
    }

    private CancellationTokenSource? _operationCts;

    private CancellationToken BeginOperation()
    {
        _operationCts?.Dispose();
        _operationCts = new CancellationTokenSource();
        return _operationCts.Token;
    }

    public void CancelCurrentOperation()
    {
        try
        {
            _operationCts?.Cancel();
        }
        catch
        {
        }
    }

    public AsyncRelayCommand RefreshCommand { get; }

    // The newest listing wins: a visit to the page may ask for one while the one of an operation is on its way.
    private int _lastLoad;

    public async Task LoadAsync()
    {
        var load = ++_lastLoad;
        IsLoading = true;
        HasError = false;
        try
        {
            var projects = await _compose.ListProjectsAsync();
            if (load != _lastLoad) return;
            Projects.Clear();
            foreach (var project in projects)
                Projects.Add(new ComposeProjectItemViewModel(project));
            HasProjects = Projects.Count > 0;
        }
        catch (Exception ex)
        {
            if (load == _lastLoad) ShowError(ex);
        }
        finally
        {
            if (load == _lastLoad) IsLoading = false;
        }
    }

    public Task<string> GetRegistryMirrorAsync() => _settings.GetRegistryMirrorAsync();

    public Task<string> GetComposeDirectoryAsync() => _settings.GetComposeDirectoryAsync();

    public Task SetComposeDirectoryAsync(string directory) => _settings.SetComposeDirectoryAsync(directory);

    public Task<IReadOnlyList<ComposeDeploymentResult>> DeployFromContentAsync(
        string content, string? composeFilePath, string? overrideProjectName = null, IProgress<string>? progress = null, string? registryMirror = null, bool forcePull = false)
        => RunOperationAsync(ct => _compose.DeployFromContentAsync(content, composeFilePath, overrideProjectName, progress, registryMirror, forcePull, ct));

    public async Task<string?> ReadProjectFileAsync(string? filePath)
    {
        if (string.IsNullOrEmpty(filePath) || !File.Exists(filePath)) return null;
        try
        {
            return await File.ReadAllTextAsync(filePath);
        }
        catch
        {
            return null;
        }
    }

    public async Task<bool> SaveProjectFileAsync(string? filePath, string content)
    {
        if (string.IsNullOrEmpty(filePath) || string.IsNullOrWhiteSpace(content)) return false;
        try
        {
            var directory = Path.GetDirectoryName(Path.GetFullPath(filePath));
            if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
            await File.WriteAllTextAsync(filePath, content);
            await _audit.RecordAsync("compose", "edit", Path.GetFileName(filePath), true);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public Task<IReadOnlyList<string>> StartProjectAsync(string projectName, IProgress<string>? progress = null)
        => RunOperationAsync(ct => _compose.StartProjectAsync(projectName, progress, ct));

    public Task<IReadOnlyList<string>> StopProjectAsync(string projectName, IProgress<string>? progress = null)
        => RunOperationAsync(ct => _compose.StopProjectAsync(projectName, progress, ct));

    public Task<IReadOnlyList<string>> DeleteProjectAsync(string projectName, IProgress<string>? progress = null)
        => RunOperationAsync(ct => _compose.DeleteProjectAsync(projectName, progress, ct));

    public Task<IReadOnlyList<string>> RestartProjectAsync(string projectName, IProgress<string>? progress = null)
        => RunOperationAsync(ct => _compose.RestartProjectAsync(projectName, progress, ct));

    public Task<IReadOnlyList<ComposeDeploymentResult>> RebuildProjectAsync(
        string projectName, string? mirror, IProgress<string>? progress = null, bool forcePull = false)
        => RunOperationAsync(ct => _compose.RebuildProjectAsync(projectName, mirror, progress, forcePull, ct));

    private async Task<IReadOnlyList<T>> RunOperationAsync<T>(Func<CancellationToken, Task<IReadOnlyList<T>>> operation)
    {
        try
        {
            var results = await operation(BeginOperation());
            await LoadAsync();
            return results;
        }
        catch (OperationCanceledException)
        {
            // The user stopped it halfway: the list shows what was done, and the progress dialog says it was cancelled.
            await LoadAsync();
            throw;
        }
        catch (Exception ex)
        {
            // Shown here, and in the dialog or the notice of the operation, because the user may have left the page.
            ShowError(ex);
            throw;
        }
    }

    private void ShowError(Exception ex)
    {
        ErrorMessage = ex.Message;
        HasError = true;
    }
}