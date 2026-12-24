using System.Runtime.InteropServices;
using System.Text;
using WSLCC.Core.Cli;
using WSLCC.Core.Models;
using static WSLCC.Core.Services.ServiceSupport;

namespace WSLCC.Core.Services;

public sealed record WslcLogOptions(
    int? Tail = null,
    bool Timestamps = false,
    bool Details = false,
    string? Since = null,
    string? Until = null);

public interface IWslcLogService
{
    Task<string> GetLogsAsync(string nameOrId, WslcLogOptions? options = null, CancellationToken ct = default);
}

public sealed class WslcLogService : IWslcLogService
{
    private readonly WslcRunner _runner;

    public WslcLogService(WslcRunner runner) => _runner = runner;

    public Task<string> GetLogsAsync(string nameOrId, WslcLogOptions? options = null, CancellationToken ct = default)
        => GetCleanLogsAsync(nameOrId, options, ct);

    private async Task<string> GetCleanLogsAsync(string nameOrId, WslcLogOptions? options, CancellationToken ct)
    {
        // The timestamps are always asked for: MergeByTime needs them to order the two streams.
        var args = new List<string> { "logs", "--timestamps" };
        if (options is not null)
        {
            if (options.Tail is int tail) { args.Add("-n"); args.Add(tail.ToString()); }
            if (options.Details) args.Add("--details");
            if (!string.IsNullOrWhiteSpace(options.Since)) { args.Add("--since"); args.Add(options.Since.Trim()); }
            if (!string.IsNullOrWhiteSpace(options.Until)) { args.Add("--until"); args.Add(options.Until.Trim()); }
        }
        args.Add(nameOrId);

        // wslc repeats the container's streams: what the container wrote to its error stream comes on
        // the error stream of wslc, with exit code 0. Both hold log lines; on a failure the second holds the message.
        var output = new List<string>();
        var error = new List<string>();
        var exitCode = await _runner.StreamLinesAsync(args, output.Add, error.Add, ct).ConfigureAwait(false);
        if (exitCode != WslcRunner.SuccessExitCode)
            throw WslcRunner.CreateFailure(exitCode, string.Join('\n', error));

        return AnsiText.Strip(MergeByTime(output, error, options?.Timestamps == true));
    }

    /// <summary>
    /// Joins the lines of the two streams in the order the container wrote them. Each stream keeps
    /// the order of its own lines; the order between the two is lost in the pipes and comes back from
    /// the timestamp at the start of each line.
    /// </summary>
    internal static string MergeByTime(IReadOnlyList<string> output, IReadOnlyList<string> error, bool keepTimestamps)
    {
        var outputLines = ReadTimes(output, keepTimestamps);
        var errorLines = ReadTimes(error, keepTimestamps);
        var text = new StringBuilder();
        var nextOutput = 0;
        var nextError = 0;
        while (nextOutput < outputLines.Count || nextError < errorLines.Count)
        {
            // On the same instant the standard output goes first.
            var takeOutput = nextError >= errorLines.Count
                || (nextOutput < outputLines.Count && outputLines[nextOutput].Time <= errorLines[nextError].Time);
            text.Append(takeOutput ? outputLines[nextOutput++].Text : errorLines[nextError++].Text).Append('\n');
        }
        return text.ToString();
    }

    private static List<(DateTimeOffset Time, string Text)> ReadTimes(IReadOnlyList<string> lines, bool keepTimestamps)
    {
        var result = new List<(DateTimeOffset Time, string Text)>(lines.Count);
        // A line without a timestamp of its own stays with the line before it.
        var time = DateTimeOffset.MinValue;
        foreach (var line in lines)
        {
            var text = line;
            var space = line.IndexOf(' ');
            if (WslcTimestamp.TryParse(space < 0 ? line : line[..space], out var parsed))
            {
                time = parsed;
                if (!keepTimestamps) text = space < 0 ? string.Empty : line[(space + 1)..];
            }
            result.Add((time, text));
        }
        return result;
    }
}

public interface IWslcInspectService
{
    Task<string> InspectContainerAsync(string nameOrId, bool includeSize = false, CancellationToken ct = default);
    Task<string> InspectImageAsync(string nameOrId, CancellationToken ct = default);
}

public sealed class WslcInspectService : IWslcInspectService
{
    private readonly WslcRunner _runner;

    public WslcInspectService(WslcRunner runner) => _runner = runner;

    public Task<string> InspectContainerAsync(string nameOrId, bool includeSize = false, CancellationToken ct = default)
        => _runner.RunAsync(includeSize ? ["inspect", "-s", nameOrId] : ["inspect", nameOrId], ct: ct);

    public Task<string> InspectImageAsync(string nameOrId, CancellationToken ct = default)
        => _runner.RunAsync(["image", "inspect", nameOrId], ct: ct);
}

public interface IWslcSystemService
{
    Task<IReadOnlyList<WslcSessionInfo>> ListSessionsAsync(CancellationToken ct = default);

    /// <summary>The configured session when it exists. Null means the default session of wslc.</summary>
    Task<string?> FindSessionAsync(string? configuredName, CancellationToken ct = default);
    Task TerminateSessionsAsync(CancellationToken ct = default);

    /// <summary>Stops every container session and every distribution.</summary>
    Task ShutdownWslAsync(CancellationToken ct = default);

    /// <summary>The same, and then starts the container session again. A distribution starts when it is used.</summary>
    Task RestartWslAsync(CancellationToken ct = default);

    Task<ResourceQuota> GetResourceQuotaAsync(CancellationToken ct = default);
}

public sealed class WslcSystemService : IWslcSystemService
{
    private const string DefaultStorageLimit = "1 TB";

    private static readonly TimeSpan PauseBeforeStart = TimeSpan.FromMilliseconds(1500);

    private readonly WslcRunner _runner;
    private readonly WslcRunner _wsl;
    private readonly IWslcSettingsFileService _settingsFile;
    private readonly IWslcAuditService _audit;

    /// <param name="wsl">Runs wsl.exe.</param>
    public WslcSystemService(WslcRunner runner, WslcRunner wsl, IWslcSettingsFileService settingsFile, IWslcAuditService audit)
    {
        _runner = runner;
        _wsl = wsl;
        _settingsFile = settingsFile;
        _audit = audit;
    }

    public async Task<IReadOnlyList<WslcSessionInfo>> ListSessionsAsync(CancellationToken ct = default)
    {
        var output = await _runner.RunAsync(["system", "session", "list"], ct: ct).ConfigureAwait(false);
        var sessions = new List<WslcSessionInfo>();
        foreach (var line in output.Split('\n'))
        {
            var parts = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2) continue;
            if (!uint.TryParse(parts[0], out var id)) continue;
            uint? pid = null;
            if (parts.Length > 1 && uint.TryParse(parts[1], out var p)) pid = p;
            var name = parts.Length > 2 ? string.Join(" ", parts.Skip(2)) : string.Empty;
            sessions.Add(new WslcSessionInfo(id, name, pid));
        }
        return sessions;
    }

    public async Task<string?> FindSessionAsync(string? configuredName, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(configuredName)) return null;
        try
        {
            var sessions = await ListSessionsAsync(ct).ConfigureAwait(false);
            return sessions.Any(session => session.Name.Equals(configuredName, StringComparison.OrdinalIgnoreCase)) ? configuredName : null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // wslc that cannot list its sessions still has a default one.
            return null;
        }
    }

    public Task TerminateSessionsAsync(CancellationToken ct = default)
        => _runner.RunAsync(["system", "session", "terminate"], ct: ct);

    public Task ShutdownWslAsync(CancellationToken ct = default)
        => AuditedAsync(_audit, "wsl", "shutdown", "wsl --shutdown", () => ShutdownAsync(ct));

    private async Task ShutdownAsync(CancellationToken ct)
    {
        // 先尝试优雅终止 wslc 会话，再执行 wsl --shutdown 彻底关闭 WSL 虚拟机与全部发行版。
        try
        {
            using var termCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            termCts.CancelAfter(TimeSpan.FromSeconds(5));
            await _runner.RunAsync(
                ["system", "session", "terminate"],
                new WslcRunner.RunOptions(CheckOutputForErrors: false),
                termCts.Token).ConfigureAwait(false);
        }
        catch when (!ct.IsCancellationRequested)
        {
        }

        await _wsl.RunAsync(["--shutdown"], ct: ct).ConfigureAwait(false);
    }

    public Task RestartWslAsync(CancellationToken ct = default)
        => AuditedAsync(_audit, "wsl", "restart", "wsl --shutdown + start", async () =>
        {
            await ShutdownAsync(ct).ConfigureAwait(false);
            await Task.Delay(PauseBeforeStart, ct).ConfigureAwait(false);
            // 通过 wslc list 隐式拉起 WSL 与容器会话（无需依赖已安装 Linux 发行版）。
            await _runner.RunAsync(["list", "--format", "json"], ct: ct).ConfigureAwait(false);
        });

    public async Task<ResourceQuota> GetResourceQuotaAsync(CancellationToken ct = default)
    {
        var settings = _settingsFile.Read();
        return new ResourceQuota(
            Configured(settings.CpuCount),
            Configured(settings.MemorySize),
            Configured(settings.MaxStorageSize) ?? DefaultStorageLimit,
            Math.Max(GetTotalPhysicalMemoryGb() / 2, 1));

        static string? Configured(string? value)
            => string.IsNullOrEmpty(value) || value == WslcSettingsFileService.DefaultSentinel ? null : value;
    }

    private static long GetTotalPhysicalMemoryGb()
    {
        try
        {
            var status = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
            if (GlobalMemoryStatusEx(ref status))
                return (long)(status.ullTotalPhys / (1024.0 * 1024 * 1024));
        }
        catch
        {
        }
        return 0;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    private struct MEMORYSTATUSEX
    {
        public uint dwLength;
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX lpBuffer);
}
