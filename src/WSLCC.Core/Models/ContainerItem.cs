using System.Globalization;

namespace WSLCC.Core.Models;

public sealed record ContainerItem(
    string Id,
    string Name,
    string Image,
    string State,
    string Status,
    string Ports,
    string? Command,
    string? CreatedAt);

public sealed record ContainerStats(
    string Name,
    string CpuPerc,
    string MemPerc,
    string MemUsage,
    int Pids)
{
    /// <summary>Of one core: a container that fills two cores has 200.</summary>
    public double CpuPercent => ParsePercent(CpuPerc);

    public double MemoryPercent => ParsePercent(MemPerc);

    public long MemoryBytes => ByteSize.Parse(MemUsage.Split('/')[0]);

    public long MemoryLimitBytes => ByteSize.Parse(MemUsage.Split('/')[^1]);

    private static double ParsePercent(string text)
        => double.TryParse(text.TrimEnd('%'), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value) ? value : 0;
}
