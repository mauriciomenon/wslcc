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

/// <summary>The Linux distributions of WSL. They run in another virtual machine than the containers of wslc.</summary>
public interface IWslDistroService
{
    Task<IReadOnlyList<WslDistro>> ListAsync(CancellationToken ct = default);

    Task TerminateAsync(string name, CancellationToken ct = default);

    Task SetDefaultAsync(string name, CancellationToken ct = default);

    /// <summary>Gives the space that files no longer use back to Windows. WSL stops the distribution first.</summary>
    Task CompactAsync(string name, CancellationToken ct = default);

    /// <summary>Writes the distribution to a .tar file, or to a copy of its disk when the path ends in .vhdx. WSL stops it first.</summary>
    Task ExportAsync(string name, string path, CancellationToken ct = default);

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

    // Lets a path be longer than 260 characters; the page shows the path without it.
    private const string LongPathPrefix = @"\\?\";

    private readonly WslcRunner _wsl;
    private readonly IWslcAuditService _audit;

    // Tests answer for the registry of this machine: name and path of the disk of each distribution.
    internal Func<IReadOnlyDictionary<string, string>> ReadDisks { get; init; } = ReadDisksFromRegistry;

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
        => ExecuteAsync("terminate", name, ["--terminate", name], ct);

    public Task SetDefaultAsync(string name, CancellationToken ct = default)
        => ExecuteAsync("set-default", name, ["--set-default", name], ct);

    public Task CompactAsync(string name, CancellationToken ct = default)
        => ExecuteAsync("compact", name, ["--manage", name, "--compact"], ct);

    public async Task ExportAsync(string name, string path, CancellationToken ct = default)
    {
        string[] args = path.EndsWith(DiskExtension, StringComparison.OrdinalIgnoreCase)
            ? ["--export", name, path, "--format", "vhd"]
            : ["--export", name, path];
        try
        {
            await ExecuteAsync("export", name, args, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // wsl.exe deletes the file of an export that fails, but not when it is stopped from outside.
            ElevatedRunner.TryDelete(path);
            throw;
        }
    }

    public Task UnregisterAsync(string name, CancellationToken ct = default)
        => ExecuteAsync("unregister", name, ["--unregister", name], ct);

    public async Task<LinuxUsage> GetUsageAsync(string name, CancellationToken ct = default)
        => LinuxProcessSampler.Parse(await _wsl.RunAsync(
            ["--distribution", name, "--exec", .. LinuxProcessSampler.Command], ct: ct).ConfigureAwait(false));

    private async Task ExecuteAsync(string action, string name, IReadOnlyList<string> args, CancellationToken ct)
    {
        var started = DateTimeOffset.Now;
        try
        {
            await _wsl.RunAsync(args, ct: ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            await SafeRecordAsync(() => _audit.RecordAsync("wsl", action, name, false, ex.Message, ElapsedMs(started))).ConfigureAwait(false);
            throw;
        }
        await SafeRecordAsync(() => _audit.RecordAsync("wsl", action, name, true, durationMs: ElapsedMs(started))).ConfigureAwait(false);
    }

    private static long SizeOf(string? disk)
    {
        try
        {
            return disk is null ? 0 : new FileInfo(disk).Length;
        }
        catch (IOException)
        {
            // Registered, but its disk is on a drive that is not there now.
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
