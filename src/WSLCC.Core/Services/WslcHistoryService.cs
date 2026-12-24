using WSLCC.Data;
using WSLCC.Core.Models;

namespace WSLCC.Core.Services;

public interface IWslcHistoryService
{
    Task RecordPullAsync(string imageRef, bool success, string? error, DateTimeOffset startedAt, DateTimeOffset? finishedAt);
    Task<IReadOnlyList<PullHistoryEntry>> QueryPullsAsync(int limit = 100);
    Task<long> CountPullsAsync();
    Task RecordContainerSnapshotAsync(IReadOnlyList<ContainerItem> items);
    Task<IReadOnlyList<ContainerSnapshotEntry>> QueryLatestSnapshotsAsync(int limit = 100);
    Task<IReadOnlyList<string>> QueryRunningInLastListingAsync();
    Task<long> CountSnapshotsAsync();
}

public sealed class WslcHistoryService : IWslcHistoryService
{
    private const string RunningState = "running";

    private readonly PullHistoryRepository _pullHistory;
    private readonly ContainerSnapshotRepository _snapshots;

    public WslcHistoryService(PullHistoryRepository pullHistory, ContainerSnapshotRepository snapshots)
    {
        _pullHistory = pullHistory;
        _snapshots = snapshots;
    }

    public Task RecordPullAsync(string imageRef, bool success, string? error, DateTimeOffset startedAt, DateTimeOffset? finishedAt)
        => _pullHistory.AddAsync(imageRef, success, error, startedAt, finishedAt);

    public Task<IReadOnlyList<PullHistoryEntry>> QueryPullsAsync(int limit = 100)
        => _pullHistory.QueryAsync(limit);

    public Task<long> CountPullsAsync()
        => _pullHistory.CountAsync();

    public Task RecordContainerSnapshotAsync(IReadOnlyList<ContainerItem> items)
    {
        var now = DateTimeOffset.Now;
        return _snapshots.AddRangeAsync(items.Select(i => new ContainerSnapshotEntry(
            i.Name, i.Image, i.State, i.Status, i.Ports, now)));
    }

    public Task<IReadOnlyList<ContainerSnapshotEntry>> QueryLatestSnapshotsAsync(int limit = 100)
        => _snapshots.QueryLatestAsync(limit);

    public async Task<IReadOnlyList<string>> QueryRunningInLastListingAsync()
        => RunningInLastListing(await _snapshots.QueryLastListingAsync().ConfigureAwait(false));

    /// <summary>
    /// The containers that ran in the newest listing among <paramref name="newestFirst"/>. Every row
    /// of one listing has the same time. Older listings do not count: a container the user stopped
    /// since then must stay stopped.
    /// </summary>
    public static IReadOnlyList<string> RunningInLastListing(IReadOnlyList<ContainerSnapshotEntry> newestFirst)
    {
        if (newestFirst.Count == 0) return [];
        var lastListing = newestFirst[0].ObservedAt;
        return newestFirst
            .Where(row => row.ObservedAt == lastListing
                && row.State?.Equals(RunningState, StringComparison.OrdinalIgnoreCase) == true)
            .Select(row => row.Name)
            .ToList();
    }

    public Task<long> CountSnapshotsAsync()
        => _snapshots.CountAsync();
}