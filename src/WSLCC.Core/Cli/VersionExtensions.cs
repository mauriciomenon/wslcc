namespace WSLCC.Core.Cli;

public static class VersionExtensions
{
    /// <summary>wslc says 3.0.5.0 and its release has the name 3.0.5: every page shows the name.</summary>
    public static string ToShortVersion(this string version)
        => Version.TryParse(version, out var parsed) && parsed is { Build: >= 0, Revision: <= 0 } ? parsed.ToString(3) : version;
}
