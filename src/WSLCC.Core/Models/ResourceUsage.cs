using System.Globalization;

namespace WSLCC.Core.Models;

/// <param name="CpuPercent">Of one core, as in wslc stats: a process that fills two cores has 200.</param>
public sealed record ProcessUsage(int Pid, string Name, double CpuPercent, long MemoryBytes);

/// <summary>What a virtual machine uses now and the most it may use. Every distribution of WSL 2 runs in the same one.</summary>
public sealed record VmMemory(long UsedBytes, long TotalBytes);

/// <summary>The processes of one container or distribution, and the memory of the virtual machine it runs in.</summary>
public sealed record LinuxUsage(IReadOnlyList<ProcessUsage> Processes, VmMemory Vm)
{
    public double CpuPercent => Processes.Sum(process => process.CpuPercent);

    // Memory that processes share counts once for each of them, as in top.
    public long MemoryBytes => Processes.Sum(process => process.MemoryBytes);
}

public sealed record UsageRow(string Name, bool IsContainer, double CpuPercent, long MemoryBytes);

/// <param name="Rows">Only what runs, the one with the most memory first.</param>
/// <param name="Distros">Null when no distribution runs.</param>
/// <param name="Containers">Null when no session of wslc runs.</param>
/// <param name="Error">What could not be measured, and why. The rest is still there.</param>
public sealed record UsageOverview(IReadOnlyList<UsageRow> Rows, VmMemory? Distros, VmMemory? Containers, string? Error);

/// <summary>Reads the sizes that wslc writes: "186.8MiB" in stats, and "3.65GB", where a GB has 1000 MB, in the images.</summary>
internal static class ByteSize
{
    private static readonly string[] BinaryUnits = ["B", "KIB", "MIB", "GIB", "TIB"];
    private static readonly string[] DecimalUnits = ["B", "KB", "MB", "GB", "TB"];

    public static long Parse(string text)
    {
        text = text.Trim();
        var digits = text.TakeWhile(c => char.IsAsciiDigit(c) || c == '.').Count();
        var unit = text[digits..].Trim().ToUpperInvariant();
        var step = 1024;
        var power = Array.IndexOf(BinaryUnits, unit);
        if (power < 0) (step, power) = (1000, Array.IndexOf(DecimalUnits, unit));
        // A size that does not fit is not a size: the conversion would make it the largest number there is.
        return power >= 0 && double.TryParse(text[..digits], NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value)
            && value * Math.Pow(step, power) is var bytes and < long.MaxValue
            ? (long)bytes
            : 0;
    }
}
