using System.Globalization;
using WSLCC.Core.Models;

namespace WSLCC.Core.Services;

/// <summary>
/// Measures the processes of a container or a distribution from /proc, which every Linux has. ps and top are
/// missing in many images, and their options differ from one system to the next.
/// </summary>
internal static class LinuxProcessSampler
{
    private const string Separator = "---";

    // No '$' and no quote mark: wsl.exe and wslc.exe put the command line together again on the way.
    private const string Script =
        "{ cat /proc/uptime /proc/[0-9]*/stat; echo " + Separator
        + "; sleep 1; cat /proc/uptime /proc/[0-9]*/stat; echo " + Separator + "; cat /proc/meminfo; } 2>/dev/null";

    // The clock of /proc/<pid>/stat, and the size of a page in the kernel that Microsoft ships for x64 and ARM64.
    private const int TicksPerSecond = 100;
    private const int PageSize = 4096;

    // An image without the sleep program gives two samples at once, and a CPU use computed from nothing.
    private const double ShortestInterval = 0.5;

    // Positions in /proc/<pid>/stat after the name (man 5 proc, fields 14, 15, 22 and 24).
    private const int UserTicks = 11;
    private const int SystemTicks = 12;
    private const int StartedAt = 19;
    private const int ResidentPages = 21;

    public static readonly IReadOnlyList<string> Command = ["sh", "-c", Script];

    // The script sleeps for one second between its samples. The rest is for a system that is busy, not for one that
    // does not answer.
    public static readonly TimeSpan Limit = TimeSpan.FromSeconds(10);

    private sealed record Entry(string Name, string StartedAt, long Ticks, long MemoryBytes);

    /// <exception cref="InvalidDataException">The text is not the output of <see cref="Command"/>.</exception>
    public static LinuxUsage Parse(string output)
    {
        var samples = output.ReplaceLineEndings("\n").Split($"{Separator}\n");
        if (samples.Length != 3) throw Unreadable();
        var (startedAt, before) = ReadProcesses(samples[0]);
        var (endedAt, after) = ReadProcesses(samples[1]);
        var seconds = endedAt - startedAt;

        // A process that is in one sample only is the cat of the script or lived less than a second. The start time tells
        // it apart from a later one that got the same number.
        var processes = after
            .Where(process => before.TryGetValue(process.Key, out var earlier) && earlier.StartedAt == process.Value.StartedAt)
            .Select(process => new ProcessUsage(
                process.Key,
                process.Value.Name,
                seconds >= ShortestInterval ? Math.Max(process.Value.Ticks - before[process.Key].Ticks, 0) * 100.0 / TicksPerSecond / seconds : 0,
                process.Value.MemoryBytes))
            .ToList();
        return new LinuxUsage(processes, ParseMemory(samples[2]));
    }

    /// <summary>Reads /proc/meminfo. What the kernel can give back at once, such as its file cache, does not count as used.</summary>
    /// <exception cref="InvalidDataException">The text is not the content of /proc/meminfo.</exception>
    public static VmMemory ParseMemory(string meminfo)
    {
        var values = meminfo.Split('\n')
            .Select(line => line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
            .Where(parts => parts.Length >= 2 && long.TryParse(parts[1], out var kilobytes) && kilobytes is >= 0 and <= long.MaxValue / 1024)
            .ToLookup(parts => parts[0], parts => long.Parse(parts[1], CultureInfo.InvariantCulture) * 1024);
        if (!values.Contains("MemTotal:") || !values.Contains("MemAvailable:")) throw Unreadable();
        var total = values["MemTotal:"].First();
        return new VmMemory(total - values["MemAvailable:"].First(), total);
    }

    private static (double Uptime, Dictionary<int, Entry> Processes) ReadProcesses(string text)
    {
        var lines = text.Split('\n');
        if (!double.TryParse(lines[0].Split(' ')[0], NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var uptime))
            throw Unreadable();

        var processes = new Dictionary<int, Entry>();
        foreach (var line in lines.Skip(1))
        {
            // 167 (a (strange) name) S 1 ...: the name ends at the last parenthesis.
            var open = line.IndexOf('(');
            var close = line.LastIndexOf(')');
            if (open < 1 || close < open || !int.TryParse(line[..open], out var pid)) continue;
            var fields = line[(close + 1)..].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (fields.Length <= ResidentPages
                || !long.TryParse(fields[UserTicks], out var user)
                || !long.TryParse(fields[SystemTicks], out var system)
                || !long.TryParse(fields[ResidentPages], out var pages))
                continue;
            // The text comes from inside a container, which may print anything: numbers that no kernel gives are no process.
            if (user < 0 || system < 0 || pages < 0 || user > long.MaxValue - system || pages > long.MaxValue / PageSize) continue;
            processes[pid] = new Entry(line[(open + 1)..close], fields[StartedAt], user + system, pages * PageSize);
        }
        return (uptime, processes);
    }

    private static InvalidDataException Unreadable() => new(CoreText.Get("Usage.Unreadable"));
}
