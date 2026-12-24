using System.Runtime.InteropServices;
using System.Text;
using WSLCC.Core.Cli;
using WSLCC.Core.Models;
using YamlDotNet.RepresentationModel;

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
    Task TerminateSessionsAsync(CancellationToken ct = default);
    Task ShutdownWslAsync(CancellationToken ct = default);
    Task StartWslAsync(CancellationToken ct = default);
    Task RestartWslAsync(CancellationToken ct = default);
    Task<ResourceQuota> GetResourceQuotaAsync(CancellationToken ct = default);
}

public sealed class WslcSystemService : IWslcSystemService
{
    private const string WslUtf8Variable = "WSL_UTF8";

    private readonly WslcRunner _runner;
    private readonly IWslcSettingsFileService _settingsFile;

    public WslcSystemService(WslcRunner runner, IWslcSettingsFileService settingsFile)
    {
        _runner = runner;
        _settingsFile = settingsFile;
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

    public Task TerminateSessionsAsync(CancellationToken ct = default)
        => _runner.RunAsync(["system", "session", "terminate"], ct: ct);

    public async Task ShutdownWslAsync(CancellationToken ct = default)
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
        catch
        {
        }

        await RunWslExeAsync(["--shutdown"], ct).ConfigureAwait(false);
    }

    public async Task StartWslAsync(CancellationToken ct = default)
    {
        // 通过 wslc list 隐式拉起 WSL 与容器会话（无需依赖已安装 Linux 发行版）。
        await _runner.RunAsync(
            ["list", "--format", "json"],
            new WslcRunner.RunOptions(CheckOutputForErrors: false),
            ct).ConfigureAwait(false);
    }

    public async Task RestartWslAsync(CancellationToken ct = default)
    {
        await ShutdownWslAsync(ct).ConfigureAwait(false);
        await Task.Delay(1500, ct).ConfigureAwait(false);
        await StartWslAsync(ct).ConfigureAwait(false);
    }

    private static async Task RunWslExeAsync(IReadOnlyList<string> args, CancellationToken ct)
    {
        var psi = new System.Diagnostics.ProcessStartInfo
        {
            FileName = "wsl.exe",
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        // Without this variable wsl.exe writes UTF-16 to a pipe, and a message with an accent arrives broken.
        psi.Environment[WslUtf8Variable] = "1";
        foreach (var arg in args) psi.ArgumentList.Add(arg);

        using var process = System.Diagnostics.Process.Start(psi)
            ?? throw new InvalidOperationException("无法启动 wsl.exe。");

        var stdoutTask = process.StandardOutput.ReadToEndAsync(ct);
        var stderrTask = process.StandardError.ReadToEndAsync(ct);
        try
        {
            await process.WaitForExitAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            WslcRunner.KillProcessTree(process);
            throw;
        }
        var stdout = (await stdoutTask.ConfigureAwait(false)).Trim();
        var stderr = (await stderrTask.ConfigureAwait(false)).Trim();

        if (process.ExitCode != 0)
        {
            var detail = !string.IsNullOrWhiteSpace(stderr) ? stderr : stdout;
            throw new InvalidOperationException(
                string.IsNullOrWhiteSpace(detail)
                    ? $"wsl.exe {string.Join(' ', args)} 执行失败（退出码 {process.ExitCode}）。"
                    : detail);
        }
    }

    public async Task<ResourceQuota> GetResourceQuotaAsync(CancellationToken ct = default)
    {
        var settings = _settingsFile.Read();
        var cpu = string.IsNullOrEmpty(settings.CpuCount) || settings.CpuCount == WslcSettingsFileService.DefaultSentinel
            ? "全部核心"
            : settings.CpuCount;
        var storage = string.IsNullOrEmpty(settings.MaxStorageSize) || settings.MaxStorageSize == WslcSettingsFileService.DefaultSentinel
            ? "1 TB"
            : settings.MaxStorageSize;
        var memory = string.IsNullOrEmpty(settings.MemorySize) || settings.MemorySize == WslcSettingsFileService.DefaultSentinel
            ? $"物理内存一半（约 {Math.Max(GetTotalPhysicalMemoryGb() / 2, 1)} GB）"
            : settings.MemorySize;
        return new ResourceQuota(cpu, memory, storage);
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
