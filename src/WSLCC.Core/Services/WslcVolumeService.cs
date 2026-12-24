using System.Text.Json;
using WSLCC.Core.Cli;
using WSLCC.Core.Models;
using static WSLCC.Core.Services.ServiceSupport;

namespace WSLCC.Core.Services;

public interface IWslcVolumeService
{
    Task<IReadOnlyList<VolumeItem>> ListAsync(CancellationToken ct = default);
    Task DeleteAsync(string name, CancellationToken ct = default);
}

public sealed class WslcVolumeService : IWslcVolumeService
{
    private readonly WslcRunner _runner;
    private readonly IWslcAuditService _audit;

    public WslcVolumeService(WslcRunner runner, IWslcAuditService audit)
    {
        _runner = runner;
        _audit = audit;
    }

    public async Task<IReadOnlyList<VolumeItem>> ListAsync(CancellationToken ct = default)
    {
        var lines = await _runner.RunJsonLinesAsync(["volume", "list", "--format", "json"], ct).ConfigureAwait(false);
        return lines.Select(Parse).ToList();
    }

    public Task DeleteAsync(string name, CancellationToken ct = default)
        => AuditedAsync(_audit, "volume", "delete", name, () => _runner.RunAsync(["volume", "rm", name], ct: ct));

    private static VolumeItem Parse(JsonElement e)
    {
        var name = JsonGet(e, "Name") ?? "";
        var driver = JsonGet(e, "Driver") ?? "";
        var mountpoint = JsonGet(e, "Mountpoint", "MountPoint");
        var scope = JsonGet(e, "Scope");
        return new VolumeItem(name, driver, mountpoint, scope);
    }
}