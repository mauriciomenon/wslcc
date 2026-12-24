namespace WSLCC.Core.Models;

public sealed record WslcClientInfo(string Version, string WindowsVersion, string KernelVersion, string SettingsFile);

public sealed record WslcSessionInfo(uint Id, string Name, uint? CreatorPid)
{
    // Read by screen readers as the name of the list row.
    public override string ToString() => Name;
}

public sealed record WslcServerInfo(string SessionManagerVersion, IReadOnlyList<WslcSessionInfo> Sessions);

public sealed record WslcEnvironmentInfo(
    WslcClientInfo? Client,
    WslcServerInfo? Server,
    IReadOnlyList<string> MissingComponents,
    bool ApiAvailable,
    string? Error = null);

/// <summary>The limits of a session. A null CPU means all cores; a null memory means half of the machine, about DefaultMemoryGb.</summary>
public sealed record ResourceQuota(string? Cpu, string? Memory, string Storage, long DefaultMemoryGb);
