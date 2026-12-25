using Microsoft.Win32;
using WSLCC.Core.Cli;
using WSLCC.Core.Models;
using static WSLCC.Core.Services.ServiceSupport;

namespace WSLCC.Core.Services;

/// <param name="State">The word of wsl.exe, which is the same in every language of Windows: Running, Stopped, Exporting...</param>
/// <param name="DiskPath">Null for a distribution of WSL 1, which keeps its files in a folder.</param>
public sealed record WslDistro(string Name, string State, int Version, bool IsDefault, string? DiskPath, long DiskBytes)
{
    public bool IsRunning => State == "Running";
}

/// <param name="Name">What wsl --install takes.</param>
public sealed record OnlineDistro(string Name, string FriendlyName)
{
    public override string ToString() => FriendlyName;
}

/// <summary>The Linux distributions of WSL. They run in another virtual machine than the containers of wslc.</summary>
public interface IWslDistroService
{
    Task<IReadOnlyList<WslDistro>> ListAsync(CancellationToken ct = default);

    Task TerminateAsync(string name, CancellationToken ct = default);

    Task SetDefaultAsync(string name, CancellationToken ct = default);

    /// <summary>Gives the space that files no longer use back to Windows. WSL stops the distribution first.</summary>
    Task CompactAsync(string name, IProgress<string>? progress = null, CancellationToken ct = default);

    /// <summary>Writes the distribution to a .tar file, or to a copy of its disk when the path ends in .vhdx. WSL stops it first.</summary>
    Task ExportAsync(string name, string path, IProgress<string>? progress = null, CancellationToken ct = default);

    /// <summary>What Microsoft offers for download now. Asks the internet.</summary>
    Task<IReadOnlyList<OnlineDistro>> ListOnlineAsync(CancellationToken ct = default);

    /// <summary>Downloads and registers a distribution. Its first terminal asks for the name of the Linux user.</summary>
    /// <param name="name">Null keeps the name of the distribution.</param>
    Task InstallAsync(string distro, string? name, IProgress<string>? progress = null, CancellationToken ct = default);

    /// <summary>Registers a copy of an exported distribution, whose disk goes to the folder.</summary>
    Task ImportAsync(string name, string folder, string file, IProgress<string>? progress = null, CancellationToken ct = default);

    /// <summary>Removes the distribution and deletes its disk.</summary>
    Task UnregisterAsync(string name, CancellationToken ct = default);

    /// <summary>The processes of a distribution that runs. Asked for one that is stopped, WSL would start it.</summary>
    Task<LinuxUsage> GetUsageAsync(string name, CancellationToken ct = default);
}

public sealed class WslDistroService : IWslDistroService
{
    private const string DistrosKey = @"Software\Microsoft\Windows\CurrentVersion\Lxss";
    private const string DefaultDiskName = "ext4.vhdx";
    private const string DiskExtension = ".vhdx";
    private const string OnlineListHeader = "NAME ";

    // Lets a path be longer than 260 characters; the page shows the path without it.
    private const string LongPathPrefix = @"\\?\";

    private readonly WslcRunner _wsl;
    private readonly IWslcAuditService _audit;

    // Tests answer for the registry of this machine: name and path of the disk of each distribution.
    internal Func<IReadOnlyDictionary<string, string>> ReadDisks { get; init; } = ReadDisksFromRegistry;

    // A distribution that does not answer must not hold the page that asks.
    internal TimeSpan UsageLimit { get; init; } = LinuxProcessSampler.Limit;

    public WslDistroService(WslcRunner wsl, IWslcAuditService audit)
    {
        _wsl = wsl;
        _audit = audit;
    }

    public async Task<IReadOnlyList<WslDistro>> ListAsync(CancellationToken ct = default)
    {
        // With no distribution wsl.exe ends with an error, in the language of Windows.
        var disks = ReadDisks();
        if (disks.Count == 0) return [];
        return ParseList(await _wsl.RunAsync(["--list", "--verbose"], ct: ct).ConfigureAwait(false), disks);
    }

    internal static IReadOnlyList<WslDistro> ParseList(string output, IReadOnlyDictionary<string, string> disks)
    {
        var distros = new List<WslDistro>();
        // The first line has the titles of the columns. The default distribution has a '*' before its name.
        foreach (var line in output.Split('\n').Skip(1))
        {
            var parts = line.TrimStart('*', ' ').Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length != 3 || !int.TryParse(parts[2], out var version)) continue;
            var disk = version > 1 ? disks.GetValueOrDefault(parts[0]) : null;
            distros.Add(new WslDistro(parts[0], parts[1], version, line.StartsWith('*'), disk, SizeOf(disk)));
        }
        return distros;
    }

    public Task TerminateAsync(string name, CancellationToken ct = default)
        => ExecuteAsync("terminate", name, () => _wsl.RunAsync(["--terminate", name], ct: ct));

    public Task SetDefaultAsync(string name, CancellationToken ct = default)
        => ExecuteAsync("set-default", name, () => _wsl.RunAsync(["--set-default", name], ct: ct));

    public Task CompactAsync(string name, IProgress<string>? progress = null, CancellationToken ct = default)
        => ExecuteAsync("compact", name, () => _wsl.RunStreamingAsync(["--manage", name, "--compact"], progress, ct));

    public Task ExportAsync(string name, string path, IProgress<string>? progress = null, CancellationToken ct = default)
        => ExecuteAsync("export", name, async () =>
        {
            // wsl.exe empties the file it writes to, and deletes it when the export fails. Under a name of its own first,
            // an earlier export in the same place is lost only when a complete one replaces it.
            var partial = Path.ChangeExtension(path, WslcStorageLocations.PartialSuffix + Path.GetExtension(path));
            try
            {
                await _wsl.RunStreamingAsync(
                    IsDisk(path) ? ["--export", name, partial, "--format", "vhd"] : ["--export", name, partial], progress, ct).ConfigureAwait(false);
                HeldFile.Replace(partial, path);
            }
            catch
            {
                // The dialog that asks where to save makes the file, empty.
                if (new FileInfo(path) is { Exists: true, Length: 0 }) WslcStorageLocations.DeleteIncomplete(path);
                throw;
            }
            finally
            {
                WslcStorageLocations.DeleteIncomplete(partial);
            }
        });

    public async Task<IReadOnlyList<OnlineDistro>> ListOnlineAsync(CancellationToken ct = default)
        => ParseOnlineList(await _wsl.RunAsync(["--list", "--online"], ct: ct).ConfigureAwait(false));

    internal static IReadOnlyList<OnlineDistro> ParseOnlineList(string output)
        // Before the titles of the columns comes an explanation in the language of Windows.
        => [.. output.Split('\n')
            .SkipWhile(line => !line.StartsWith(OnlineListHeader, StringComparison.Ordinal))
            .Skip(1)
            .Select(line => line.Split((char[]?)null, 2, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            .Where(parts => parts.Length == 2)
            .Select(parts => new OnlineDistro(parts[0], parts[1]))];

    public Task InstallAsync(string distro, string? name, IProgress<string>? progress = null, CancellationToken ct = default)
        => ExecuteAsync("install", name ?? distro, () => _wsl.RunStreamingAsync(
            name is null ? ["--install", distro, "--no-launch"] : ["--install", distro, "--no-launch", "--name", name], progress, ct));

    public Task ImportAsync(string name, string folder, string file, IProgress<string>? progress = null, CancellationToken ct = default)
        => ExecuteAsync("import", name, async () =>
        {
            var target = Path.GetFullPath(Environment.ExpandEnvironmentVariables(folder));
            // wsl.exe makes only the last folder of the path.
            if (Path.GetDirectoryName(target) is { } parent) Directory.CreateDirectory(parent);
            await _wsl.RunStreamingAsync(
                IsDisk(file) ? ["--import", name, target, file, "--vhd"] : ["--import", name, target, file], progress, ct).ConfigureAwait(false);
        });

    private static bool IsDisk(string path) => path.EndsWith(DiskExtension, StringComparison.OrdinalIgnoreCase);

    public Task UnregisterAsync(string name, CancellationToken ct = default)
        => ExecuteAsync("unregister", name, () => _wsl.RunAsync(["--unregister", name], ct: ct));

    public async Task<LinuxUsage> GetUsageAsync(string name, CancellationToken ct = default)
        => LinuxProcessSampler.Parse(await WithinAsync(UsageLimit, "Usage.TimedOut", limited => _wsl.RunAsync(
            ["--distribution", name, "--exec", .. LinuxProcessSampler.Command], ct: limited), ct).ConfigureAwait(false));

    private Task ExecuteAsync(string action, string name, Func<Task> operation)
        => AuditedAsync(_audit, "wsl", action, name, operation);

    private static long SizeOf(string? disk)
    {
        try
        {
            return disk is null ? 0 : new FileInfo(disk).Length;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            // Registered, but its disk is on a drive that is not there now, or at a path that cannot be read.
            return 0;
        }
    }

    private static IReadOnlyDictionary<string, string> ReadDisksFromRegistry()
    {
        var disks = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        using var root = Registry.CurrentUser.OpenSubKey(DistrosKey);
        foreach (var id in root?.GetSubKeyNames() ?? [])
        {
            using var distro = root!.OpenSubKey(id);
            if (distro?.GetValue("DistributionName") is not string name || distro.GetValue("BasePath") is not string folder) continue;
            if (folder.StartsWith(LongPathPrefix, StringComparison.Ordinal)) folder = folder[LongPathPrefix.Length..];
            disks[name] = Path.Combine(folder, distro.GetValue("VhdFileName") as string ?? DefaultDiskName);
        }
        return disks;
    }
}
