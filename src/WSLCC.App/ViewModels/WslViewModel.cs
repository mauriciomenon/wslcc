using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using WSLCC.Core.Models;
using WSLCC.Core.Services;
using WSLCC_App;

namespace WSLCC.App.ViewModels;

public sealed class DistroItemViewModel(WslDistro source)
{
    public WslDistro Source { get; } = source;

    public string Name => Source.Name;

    public bool IsRunning => Source.IsRunning;

    public bool IsNotDefault => !Source.IsDefault;

    public bool HasDisk => Source.DiskPath is not null;

    /// <summary>The disk is there now, and not on a drive that was taken out.</summary>
    public bool IsDiskPresent => Source.DiskBytes > 0;

    public string StateText { get; } = string.Join(" · ", Describe(source));

    public string DiskText { get; } = source.DiskPath is not { } path
        ? string.Empty
        : source.DiskBytes > 0
            ? L.GetFormat("WslPage.Disk", UsageText.Memory(source.DiskBytes), path)
            : L.GetFormat("WslPage.DiskMissing", path);

    private static IEnumerable<string> Describe(WslDistro distro)
    {
        // The words of wsl.exe, which it does not translate.
        yield return distro.State switch
        {
            "Running" => L.Get("WslPage.StateRunning"),
            "Stopped" => L.Get("WslPage.StateStopped"),
            "Installing" => L.Get("WslPage.StateInstalling"),
            "Uninstalling" => L.Get("WslPage.StateUninstalling"),
            "Converting" => L.Get("WslPage.StateConverting"),
            "Exporting" => L.Get("WslPage.StateExporting"),
            "Compacting" => L.Get("WslPage.StateCompacting"),
            _ => distro.State,
        };
        yield return $"WSL {distro.Version}";
        if (distro.IsDefault) yield return L.Get("WslPage.Default");
    }

    // Read by screen readers as the name of the list row.
    public override string ToString() => $"{Name}, {StateText}";
}

/// <summary>The distributions of WSL, and the two operations that reach them and the containers at once.</summary>
public sealed partial class WslViewModel : ObservableObject
{
    private readonly IWslDistroService _distros;
    private readonly IWslcSystemService _system;
    private CancellationTokenSource? _operation;
    private Task _load = Task.CompletedTask;
    private bool _loadAgain;

    public ObservableCollection<DistroItemViewModel> Distros { get; } = new();

    [ObservableProperty]
    public partial bool IsLoading { get; set; }

    /// <summary>An operation is running, also one that was sent to the background: the buttons of the page wait for it.</summary>
    [ObservableProperty]
    public partial bool IsBusy { get; set; }

    [ObservableProperty]
    public partial bool HasDistros { get; set; }

    /// <summary>The list was read and has nothing. After a failed reading it is not known, and the page does not say so.</summary>
    [ObservableProperty]
    public partial bool IsEmpty { get; set; }

    [ObservableProperty]
    public partial string ErrorMessage { get; set; }

    [ObservableProperty]
    public partial bool HasError { get; set; }

    [ObservableProperty]
    public partial string StatusMessage { get; set; }

    [ObservableProperty]
    public partial bool HasStatus { get; set; }

    public WslViewModel(IWslDistroService distros, IWslcSystemService system)
    {
        _distros = distros;
        _system = system;
        ErrorMessage = string.Empty;
        StatusMessage = string.Empty;
        RefreshCommand = new AsyncRelayCommand(() =>
        {
            HasError = false;
            return LoadAsync();
        });
    }

    public AsyncRelayCommand RefreshCommand { get; }

    /// <summary>
    /// What is asked for during a load runs once after it, and whoever asked waits for that one. An error that the page
    /// shows stays: it may be of an operation that ended while the user was on another page.
    /// </summary>
    public Task LoadAsync()
    {
        _loadAgain = !_load.IsCompleted;
        return _loadAgain ? _load : _load = LoadUntilCurrentAsync();
    }

    private async Task LoadUntilCurrentAsync()
    {
        // A list that is there stays on screen while it is read again.
        IsLoading = !HasDistros;
        Exception? error;
        do
        {
            _loadAgain = false;
            error = null;
            try
            {
                await ReadAsync();
            }
            catch (Exception ex)
            {
                error = ex;
            }
        }
        while (_loadAgain);
        IsLoading = false;
        // The error of an operation says more than the one of the list read after it.
        if (error is not null && !HasError) ShowError(error);
    }

    private async Task ReadAsync()
    {
        var distros = await _distros.ListAsync();
        Distros.Clear();
        foreach (var distro in distros) Distros.Add(new DistroItemViewModel(distro));
        HasDistros = Distros.Count > 0;
        IsEmpty = !HasDistros;
    }

    public Task TerminateAsync(DistroItemViewModel distro)
        => RunAsync(() => _distros.TerminateAsync(distro.Name), L.GetFormat("WslPage.Terminated", distro.Name));

    public Task SetDefaultAsync(DistroItemViewModel distro)
        => RunAsync(() => _distros.SetDefaultAsync(distro.Name), L.GetFormat("WslPage.DefaultSet", distro.Name));

    public Task UnregisterAsync(DistroItemViewModel distro)
        => RunAsync(() => _distros.UnregisterAsync(distro.Name), L.GetFormat("WslPage.Deleted", distro.Name));

    public Task RestartAllAsync() => RunAsync(() => _system.RestartWslAsync(), L.Get("WslPage.RestartAllDone"));

    public Task ShutdownAllAsync() => RunAsync(() => _system.ShutdownWslAsync(), L.Get("WslPage.ShutdownAllDone"));

    private async Task RunAsync(Func<Task> operation, string doneText)
    {
        try
        {
            await RunAsync(async () =>
            {
                await operation();
                return doneText;
            });
        }
        catch (Exception)
        {
            // The page shows it already, and no dialog waits for it.
        }
    }

    /// <summary>
    /// Runs one operation at a time. How it ended is said on the page, because the dialog of a long one may be closed by
    /// then, and is also given to the caller for that dialog: the text of the result, or the exception.
    /// </summary>
    private async Task<string> RunAsync(Func<Task<string>> operation)
    {
        if (IsBusy) return string.Empty;
        IsBusy = true;
        HasError = false;
        HasStatus = false;
        try
        {
            var done = await operation();
            StatusMessage = done;
            HasStatus = true;
            return done;
        }
        catch (Exception ex)
        {
            // The user stopped it: that is not an error.
            if (ex is not OperationCanceledException) ShowError(ex);
            throw;
        }
        finally
        {
            // Also after a failure: an operation that stopped half way may have changed the list.
            await LoadAsync();
            IsBusy = false;
        }
    }

    public Task<LinuxUsage> MeasureAsync(DistroItemViewModel distro) => _distros.GetUsageAsync(distro.Name);

    // The operations below take minutes. The caller shows their progress, their result and their failure in a dialog.

    /// <returns>What the disk took before and what it takes now.</returns>
    public Task<string> CompactAsync(DistroItemViewModel distro, IProgress<string> progress)
        => RunAsync(async () =>
        {
            await _distros.CompactAsync(distro.Name, progress);
            var now = distro.Source.DiskPath is { } disk ? new FileInfo(disk).Length : 0;
            return L.GetFormat("WslPage.CompactDone", distro.Name, UsageText.Memory(distro.Source.DiskBytes), UsageText.Memory(now));
        });

    public Task<string> ExportAsync(DistroItemViewModel distro, string path, IProgress<string> progress)
        => RunAsync(async () =>
        {
            await _distros.ExportAsync(distro.Name, path, progress, BeginOperation());
            return L.GetFormat("WslPage.ExportDone", distro.Name, path, UsageText.Memory(new FileInfo(path).Length));
        });

    public Task<IReadOnlyList<OnlineDistro>> ListOnlineAsync() => _distros.ListOnlineAsync();

    /// <param name="name">Null keeps the name of the distribution.</param>
    public Task<string> InstallAsync(string distro, string? name, IProgress<string> progress)
        => RunAsync(async () =>
        {
            await _distros.InstallAsync(distro, name, progress, BeginOperation());
            return L.GetFormat("WslPage.InstallDone", name ?? distro);
        });

    public Task<string> ImportAsync(string name, string folder, string file, IProgress<string> progress)
        => RunAsync(async () =>
        {
            await _distros.ImportAsync(name, folder, file, progress, BeginOperation());
            return L.GetFormat("WslPage.ImportDone", name);
        });

    private CancellationToken BeginOperation()
    {
        _operation?.Dispose();
        _operation = new CancellationTokenSource();
        return _operation.Token;
    }

    public void CancelCurrentOperation() => _operation?.Cancel();

    public void ShowError(Exception ex)
    {
        ErrorMessage = ex.Message;
        HasError = true;
    }
}
