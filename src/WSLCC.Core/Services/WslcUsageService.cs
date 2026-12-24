using System.Globalization;
using WSLCC.Core.Cli;
using WSLCC.Core.Models;

namespace WSLCC.Core.Services;

/// <summary>
/// What containers and distributions use now. It measures only what already runs: a question to a stopped session or
/// distribution would start it. For the same reason nothing here repeats on its own: a distribution that is asked
/// every few seconds never becomes idle, and WSL would not turn it off.
/// </summary>
public interface IWslcUsageService
{
    Task<UsageOverview> GetOverviewAsync(CancellationToken ct = default);

    /// <summary>The processes of a container that runs.</summary>
    Task<LinuxUsage> GetContainerUsageAsync(string nameOrId, CancellationToken ct = default);
}

public sealed class WslcUsageService : IWslcUsageService
{
    private readonly WslcRunner _runner;
    private readonly IWslcSystemService _system;
    private readonly IWslcContainerService _containers;
    private readonly IWslDistroService _distros;

    public WslcUsageService(
        WslcRunner runner, IWslcSystemService system, IWslcContainerService containers, IWslDistroService distros)
    {
        _runner = runner;
        _system = system;
        _containers = containers;
        _distros = distros;
    }

    private sealed record Part(IReadOnlyList<UsageRow> Rows, VmMemory? Vm, string? Error = null);

    public async Task<UsageOverview> GetOverviewAsync(CancellationToken ct = default)
    {
        var distrosTask = GuardAsync(() => MeasureDistrosAsync(ct));
        var containersTask = GuardAsync(() => MeasureContainersAsync(ct));
        var distros = await distrosTask.ConfigureAwait(false);
        var containers = await containersTask.ConfigureAwait(false);

        var errors = new[] { distros.Error, containers.Error }.OfType<string>().ToList();
        return new UsageOverview(
            [.. distros.Rows.Concat(containers.Rows).OrderByDescending(row => row.MemoryBytes)],
            distros.Vm,
            containers.Vm,
            errors.Count > 0 ? string.Join(Environment.NewLine, errors) : null);
    }

    // WSL that does not answer must not hide what the containers use, nor the other way round.
    private static async Task<Part> GuardAsync(Func<Task<Part>> measure)
    {
        try
        {
            return await measure().ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new Part([], null, ex.Message);
        }
    }

    private async Task<Part> MeasureDistrosAsync(CancellationToken ct)
    {
        // WSL 1 has no virtual machine: its processes are processes of Windows.
        var running = (await _distros.ListAsync(ct).ConfigureAwait(false)).Where(distro => distro.IsRunning && distro.Version > 1).ToList();
        // Each one on its own: a distribution that does not answer must not hide the others.
        var parts = await Task.WhenAll(running.Select(distro => GuardAsync(async () =>
        {
            var usage = await _distros.GetUsageAsync(distro.Name, ct).ConfigureAwait(false);
            return new Part([new UsageRow(distro.Name, false, usage.CpuPercent, usage.MemoryBytes)], usage.Vm);
        }))).ConfigureAwait(false);
        var errors = running.Zip(parts).Where(pair => pair.Second.Error is not null).Select(pair => $"{pair.First.Name}: {pair.Second.Error}").ToList();
        return new Part(
            [.. parts.SelectMany(part => part.Rows)],
            parts.Select(part => part.Vm).FirstOrDefault(vm => vm is not null),
            errors.Count > 0 ? string.Join(Environment.NewLine, errors) : null);
    }

    private async Task<Part> MeasureContainersAsync(CancellationToken ct)
    {
        if ((await _system.ListSessionsAsync(ct).ConfigureAwait(false)).Count == 0) return new Part([], null);
        var statsTask = _containers.GetStatsAsync(ct);
        var memory = await _runner.RunAsync(["system", "session", "run", "cat", "/proc/meminfo"], ct: ct).ConfigureAwait(false);
        var stats = await statsTask.ConfigureAwait(false);
        return new Part(
            [.. stats.Values.Select(stat => new UsageRow(stat.Name, true, ParsePercent(stat.CpuPerc), ByteSize.Parse(stat.MemUsage.Split('/')[0])))],
            LinuxProcessSampler.ParseMemory(memory));
    }

    private static double ParsePercent(string text)
        => double.TryParse(text.TrimEnd('%'), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value) ? value : 0;

    public async Task<LinuxUsage> GetContainerUsageAsync(string nameOrId, CancellationToken ct = default)
    {
        try
        {
            return LinuxProcessSampler.Parse(await _runner.RunAsync(
                ["exec", nameOrId, .. LinuxProcessSampler.Command], ct: ct).ConfigureAwait(false));
        }
        catch (WslcCliException ex) when (IsShellMissing(ex.Message))
        {
            throw new WslcCliException(CoreText.Get("Usage.NoShell", nameOrId));
        }
    }

    // The text comes from the container runtime inside Linux, which does not translate it.
    private static bool IsShellMissing(string message)
        => message.Contains("executable file not found", StringComparison.OrdinalIgnoreCase)
            || message.Contains("exec: \"sh\"", StringComparison.OrdinalIgnoreCase);
}
