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

    // For each question to wsl.exe or wslc.exe: one that does not answer must not hold the page that asks.
    internal TimeSpan Limit { get; init; } = LinuxProcessSampler.Limit;

    private Task<T> WithinAsync<T>(Func<CancellationToken, Task<T>> ask, CancellationToken ct)
        => ServiceSupport.WithinAsync(Limit, "Usage.TimedOut", ask, ct);

    private sealed record Part(IReadOnlyList<UsageRow> Rows, VmMemory? Vm, string? Error = null);

    public async Task<UsageOverview> GetOverviewAsync(CancellationToken ct = default)
    {
        var parts = await Task.WhenAll(
            GuardAsync(() => MeasureDistrosAsync(ct), ct), GuardAsync(() => MeasureContainersAsync(ct), ct)).ConfigureAwait(false);
        var (distros, containers) = (parts[0], parts[1]);
        return new UsageOverview(
            [.. distros.Rows.Concat(containers.Rows).OrderByDescending(row => row.MemoryBytes)],
            distros.Vm,
            containers.Vm,
            JoinErrors(distros.Error, containers.Error));
    }

    // WSL that does not answer must not hide what the containers use, nor the other way round.
    private static async Task<Part> GuardAsync(Func<Task<Part>> measure, CancellationToken ct)
    {
        try
        {
            return await measure().ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            // A cancellation that the caller did not ask for is the time limit of this part.
            return new Part([], null, ex is OperationCanceledException ? CoreText.Get("Usage.TimedOut") : ex.Message);
        }
    }

    // Two questions to one program that does not answer fail with the same words: these are shown once.
    private static string? JoinErrors(params IEnumerable<string?> errors)
        => string.Join(Environment.NewLine, errors.OfType<string>().Distinct()) is { Length: > 0 } text ? text : null;

    private async Task<Part> MeasureDistrosAsync(CancellationToken ct)
    {
        // WSL 1 has no virtual machine: its processes are processes of Windows.
        var running = (await WithinAsync(_distros.ListAsync, ct).ConfigureAwait(false)).Where(distro => distro.IsRunning && distro.Version > 1).ToList();
        // Each one on its own: a distribution that does not answer must not hide the others.
        var parts = await Task.WhenAll(running.Select(distro => GuardAsync(async () =>
        {
            var usage = await _distros.GetUsageAsync(distro.Name, ct).ConfigureAwait(false);
            return new Part([new UsageRow(distro.Name, false, usage.CpuPercent, usage.MemoryBytes)], usage.Vm);
        }, ct))).ConfigureAwait(false);
        return new Part(
            [.. parts.SelectMany(part => part.Rows)],
            parts.Select(part => part.Vm).FirstOrDefault(vm => vm is not null),
            JoinErrors(running.Zip(parts).Where(pair => pair.Second.Error is not null).Select(pair => $"{pair.First.Name}: {pair.Second.Error}")));
    }

    private async Task<Part> MeasureContainersAsync(CancellationToken ct)
    {
        if ((await WithinAsync(_system.ListSessionsAsync, ct).ConfigureAwait(false)).Count == 0) return new Part([], null);
        // Each question on its own: the containers count without the memory of their virtual machine, and it without them.
        var parts = await Task.WhenAll(
            GuardAsync(async () =>
            {
                var stats = await _containers.GetStatsAsync(ct).ConfigureAwait(false);
                return new Part(
                    [.. stats.Values.Select(stat => new UsageRow(stat.Name, true, ParsePercent(stat.CpuPerc), ByteSize.Parse(stat.MemUsage.Split('/')[0])))],
                    null);
            }, ct),
            GuardAsync(async () => new Part([], LinuxProcessSampler.ParseMemory(await WithinAsync(limited => _runner.RunAsync(
                ["system", "session", "run", "cat", "/proc/meminfo"], ct: limited), ct).ConfigureAwait(false))), ct)).ConfigureAwait(false);
        return new Part(parts[0].Rows, parts[1].Vm, JoinErrors(parts[0].Error, parts[1].Error));
    }

    private static double ParsePercent(string text)
        => double.TryParse(text.TrimEnd('%'), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value) ? value : 0;

    public async Task<LinuxUsage> GetContainerUsageAsync(string nameOrId, CancellationToken ct = default)
    {
        try
        {
            return LinuxProcessSampler.Parse(await WithinAsync(limited => _runner.RunAsync(
                ["exec", nameOrId, .. LinuxProcessSampler.Command], ct: limited), ct).ConfigureAwait(false));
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
