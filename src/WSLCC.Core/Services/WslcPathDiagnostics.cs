namespace WSLCC.Core.Services;

public static class WslcPathDiagnostics
{
    /// <summary>The junctions and symbolic links that the paths are or go through, each one once.</summary>
    public static IReadOnlyList<string> DetectUntrustedReparsePoints(params string?[] paths)
        => paths
            .Where(path => !string.IsNullOrWhiteSpace(path))
            .Select(path => TryFindReparsePoint(path!))
            .OfType<string>()
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

    // Text that is not a path is skipped, and the other paths still count.
    private static string? TryFindReparsePoint(string path)
    {
        try
        {
            return FindReparsePoint(Environment.ExpandEnvironmentVariables(path));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or IOException)
        {
            return null;
        }
    }

    /// <summary>True when the path itself is a junction or symbolic link. False also when it cannot be read.</summary>
    public static bool IsReparsePoint(string path)
    {
        try
        {
            if (Directory.Exists(path))
                return new DirectoryInfo(path).Attributes.HasFlag(FileAttributes.ReparsePoint);
            if (File.Exists(path))
                return new FileInfo(path).Attributes.HasFlag(FileAttributes.ReparsePoint);
        }
        catch
        {
        }
        return false;
    }

    /// <summary>
    /// The path, or the nearest folder above it, that is a junction or symbolic link; null when there is none.
    /// wslc refuses a path that crosses one at any level, and a folder that does not exist yet has none itself.
    /// </summary>
    /// <param name="below">The search stops at this folder, which is not checked. Null goes up to the drive.</param>
    public static string? FindReparsePoint(string path, string? below = null)
    {
        for (var current = Path.GetFullPath(path);
            !string.IsNullOrEmpty(current) && !string.Equals(current, below, StringComparison.OrdinalIgnoreCase);
            current = Path.GetDirectoryName(current))
        {
            if (IsReparsePoint(current)) return current;
        }
        return null;
    }

    public static string SettingsDirectory
        => WslcStorageLocations.DataDirectory(WslcStorageLocations.DefaultRoot);
}

/// <summary>
/// wslc 数据目录可能出现在两处：默认的 %LOCALAPPDATA%\wslc，以及自定义
/// storagePath 下的 &lt;storagePath&gt;\wslc。重解析点检测需要同时覆盖。
/// </summary>
public static class WslcStorageLocations
{
    public const string DataFolderName = "wslc";
    public const string SessionsFolderName = "sessions";
    public const string StorageDiskName = "storage.vhdx";

    // A copy or a new settings.yaml is written under this name beside its target and renamed when complete.
    internal const string PartialSuffix = ".partial";

    // A file that a copy replaces waits under this name until every copy of the operation is in its place.
    internal const string ReplacedSuffix = ".replaced";

    /// <summary>The base folder wslc uses when storagePath is not set.</summary>
    public static string DefaultRoot
        => Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

    /// <summary>
    /// The base folder that a storagePath of settings.yaml selects, or null when wslc uses the default one.
    /// As in wslc (WSLCUserSettings.cpp): only an absolute path counts and %VARIABLES% are not expanded.
    /// </summary>
    public static string? CustomRoot(string? storagePath)
        => storagePath is not null && Path.IsPathFullyQualified(storagePath)
            ? Path.TrimEndingDirectorySeparator(Path.GetFullPath(storagePath))
            : null;

    public static string DataDirectory(string root) => Path.Combine(root, DataFolderName);

    public static string SessionsDirectory(string root) => Path.Combine(root, DataFolderName, SessionsFolderName);

    /// <summary>
    /// Removes what a failed copy or save left behind; a folder goes only when it is empty.
    /// Best effort: the caller reports the failure that led here.
    /// </summary>
    internal static void DeleteIncomplete(string path)
    {
        try
        {
            HeldFile.Retry(() =>
            {
                if (Directory.Exists(path)) Directory.Delete(path);
                else File.Delete(path);
                return true;
            });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    public static IReadOnlyList<string> Resolve()
    {
        string? storagePath = null;
        try
        {
            storagePath = WslcHost.Default.SettingsFile.Read().StoragePath;
        }
        catch
        {
        }

        return Resolve(storagePath);
    }

    /// <summary>The same list for a storagePath the caller has already read, without WslcHost.Default.</summary>
    public static IReadOnlyList<string> Resolve(string? storagePath)
    {
        var result = new List<string> { WslcPathDiagnostics.SettingsDirectory };
        if (CustomRoot(storagePath) is { } root)
        {
            var custom = DataDirectory(root);
            if (!result.Contains(custom, StringComparer.OrdinalIgnoreCase)) result.Add(custom);
        }

        return result;
    }

    public static IReadOnlyList<string> DetectReparsePoints()
        => WslcPathDiagnostics.DetectUntrustedReparsePoints(Resolve().ToArray());
}
