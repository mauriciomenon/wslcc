namespace WSLCC.Core.Services;

public sealed record WslcSessionStorage(string SessionName, string VhdxPath, long SizeBytes, DateTimeOffset LastWrite);

public sealed record WslcDataInventory(
    string StorageRoot,
    IReadOnlyList<WslcSessionStorage> Sessions,
    long TotalBytes,
    IReadOnlyList<string> Orphans)
{
    public string TotalText => FormatBytes(TotalBytes);

    public static string FormatBytes(long bytes)
    {
        if (bytes <= 0) return "0 B";
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double value = bytes;
        var index = 0;
        while (value >= 1024 && index < units.Length - 1)
        {
            value /= 1024;
            index++;
        }
        return $"{value:0.##} {units[index]}";
    }
}

public sealed record DataOperationResult(bool Success, string Message, IReadOnlyList<string> Details);

public interface IWslcDataManagementService
{
    Task<WslcDataInventory> InspectAsync(CancellationToken ct = default);

    Task<DataOperationResult> MigrateAsync(string newRoot, IProgress<string>? progress = null, CancellationToken ct = default);

    Task<DataOperationResult> BackupAsync(string targetDirectory, IProgress<string>? progress = null, CancellationToken ct = default);

    Task<DataOperationResult> RestoreAsync(string backupDirectory, IProgress<string>? progress = null, CancellationToken ct = default);

    Task<DataOperationResult> CleanOrphansAsync(IProgress<string>? progress = null, CancellationToken ct = default);
}

public sealed class WslcDataManagementService : IWslcDataManagementService
{
    private const int CopyBufferSize = 1024 * 1024;
    private const string DiskFilePattern = "*.vhdx";
    private const string RestoredSettingsSuffix = ".restore";

    private readonly IWslcSettingsFileService _settingsFile;
    private readonly string _defaultRoot;
    private readonly Func<string, long?> _availableBytes;

    public WslcDataManagementService(IWslcSettingsFileService settingsFile)
        : this(settingsFile, WslcStorageLocations.DefaultRoot, AvailableBytes)
    {
    }

    // The tests give a folder of their own and a made-up disk size, so that they never reach %LOCALAPPDATA%.
    internal WslcDataManagementService(
        IWslcSettingsFileService settingsFile, string defaultRoot, Func<string, long?> availableBytes)
    {
        _settingsFile = settingsFile;
        _defaultRoot = defaultRoot;
        _availableBytes = availableBytes;
    }

    /// <summary>
    /// 官方语义：storagePath 是会话存储的**基目录**，VHDX 实际位于
    /// &lt;storagePath&gt;\wslc\sessions\&lt;session&gt;\storage.vhdx。
    /// 未配置或配置为 default 时基目录为 %LOCALAPPDATA%。
    /// </summary>
    public string ResolveStorageRoot()
        => WslcStorageLocations.CustomRoot(_settingsFile.Read().StoragePath) ?? _defaultRoot;

    public Task<WslcDataInventory> InspectAsync(CancellationToken ct = default)
        => Task.Run(() =>
        {
            var root = ResolveStorageRoot();
            var sessions = new List<WslcSessionStorage>();
            var orphans = new List<string>();

            var sessionsDir = WslcStorageLocations.SessionsDirectory(root);
            if (Directory.Exists(sessionsDir))
            {
                foreach (var dir in Directory.EnumerateDirectories(sessionsDir))
                {
                    ct.ThrowIfCancellationRequested();
                    var vhdx = Path.Combine(dir, WslcStorageLocations.StorageDiskName);
                    if (!File.Exists(vhdx))
                    {
                        // A folder that cannot be read throws here: that is an error, never an orphan to delete.
                        if (!ContainsDisk(dir)) orphans.Add(Path.GetFileName(dir));
                        continue;
                    }

                    var info = new FileInfo(vhdx);
                    sessions.Add(new WslcSessionStorage(
                        Path.GetFileName(dir), vhdx, info.Length, info.LastWriteTimeUtc));
                }
            }

            var total = sessions.Sum(s => s.SizeBytes);
            return new WslcDataInventory(root, sessions, total, orphans);
        }, ct);

    public async Task<DataOperationResult> MigrateAsync(
        string newRoot, IProgress<string>? progress = null, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(newRoot))
            return new DataOperationResult(false, "目标路径为空。", []);

        var oldRoot = ResolveStorageRoot();
        var target = ExpandPath(newRoot);

        if (string.Equals(Path.GetFullPath(oldRoot), target, StringComparison.OrdinalIgnoreCase))
            return new DataOperationResult(false, "目标路径与当前路径相同。", []);

        if (WslcPathDiagnostics.FindReparsePoint(target) is { } link)
            return new DataOperationResult(false,
                "目标路径是重解析点（junction/符号链接），新版 wslc 的安全策略会拒绝遍历，请选择真实目录。", [link]);

        var sourceSessions = WslcStorageLocations.SessionsDirectory(oldRoot);
        var targetSessions = WslcStorageLocations.SessionsDirectory(target);

        if (!Directory.Exists(sourceSessions))
            return new DataOperationResult(false, $"当前存储路径下没有会话数据：{sourceSessions}", []);

        if (InvalidSettings(_settingsFile.FilePath) is { } refusal)
            return new DataOperationResult(false, refusal, []);

        var details = new List<string>();
        try
        {
            EnsureFreeSpace(target, StorageBytes(sourceSessions));
            Directory.CreateDirectory(targetSessions);
            foreach (var dir in Directory.EnumerateDirectories(sourceSessions))
            {
                ct.ThrowIfCancellationRequested();
                var name = Path.GetFileName(dir);
                var vhdx = Path.Combine(dir, WslcStorageLocations.StorageDiskName);
                if (!File.Exists(vhdx))
                {
                    details.Add($"跳过 {name}（无 storage.vhdx）");
                    continue;
                }

                var destination = Path.Combine(targetSessions, name);
                Directory.CreateDirectory(destination);
                var targetVhdx = Path.Combine(destination, WslcStorageLocations.StorageDiskName);

                progress?.Report($"复制会话 {name}（{WslcDataInventory.FormatBytes(new FileInfo(vhdx).Length)}）...");
                await CopyFileAsync(vhdx, targetVhdx, ct).ConfigureAwait(false);

                var sourceSize = new FileInfo(vhdx).Length;
                var targetSize = new FileInfo(targetVhdx).Length;
                if (sourceSize != targetSize)
                    return new DataOperationResult(false,
                        $"会话 {name} 复制后大小不一致（{sourceSize} != {targetSize}），已中止，原数据未改动。", details);

                details.Add($"已复制 {name}（{WslcDataInventory.FormatBytes(targetSize)}）");
            }

            progress?.Report("正在更新 settings.yaml 的 storagePath...");
            var current = _settingsFile.Read();
            _settingsFile.Write(new WslcSessionFileSettings(
                current.CpuCount, current.MemorySize, current.MaxStorageSize, target,
                current.DefaultBindingAddress, current.HostLoopback, current.IdleTimeout, current.CredentialStore));

            details.Add($"已将 storagePath 更新为 {target}");
            details.Add("原数据仍保留在原位置，确认新会话可正常启动后可手动删除。");
            return new DataOperationResult(true, "会话数据迁移完成。", details);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new DataOperationResult(false, $"迁移失败：{ex.Message}", details);
        }
    }

    public async Task<DataOperationResult> BackupAsync(
        string targetDirectory, IProgress<string>? progress = null, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(targetDirectory))
            return new DataOperationResult(false, "备份目录为空。", []);

        var inventory = await InspectAsync(ct).ConfigureAwait(false);
        if (inventory.Sessions.Count == 0)
            return new DataOperationResult(false, $"没有可备份的会话数据（{inventory.StorageRoot}）。", []);

        var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
        var backupRoot = Path.Combine(ExpandPath(targetDirectory), $"wslc-backup-{stamp}");
        if (Path.Exists(backupRoot))
            return new DataOperationResult(false, $"The backup folder already exists: {backupRoot}", []);

        var details = new List<string>();
        var complete = false;

        try
        {
            EnsureFreeSpace(backupRoot, inventory.TotalBytes);
            Directory.CreateDirectory(backupRoot);

            foreach (var session in inventory.Sessions)
            {
                ct.ThrowIfCancellationRequested();
                var destination = Path.Combine(backupRoot, session.SessionName);
                Directory.CreateDirectory(destination);
                var target = Path.Combine(destination, WslcStorageLocations.StorageDiskName);

                progress?.Report($"备份 {session.SessionName}（{WslcDataInventory.FormatBytes(session.SizeBytes)}）...");
                await CopyFileAsync(session.VhdxPath, target, ct).ConfigureAwait(false);

                if (new FileInfo(target).Length != session.SizeBytes)
                    return new DataOperationResult(false,
                        $"备份 {session.SessionName} 大小校验失败，备份可能不完整。", details);

                details.Add($"已备份 {session.SessionName}");
            }

            var settingsPath = _settingsFile.FilePath;
            if (File.Exists(settingsPath))
            {
                var settingsCopy = Path.Combine(backupRoot, WslcSettingsFileService.FileName);
                File.Copy(settingsPath, settingsCopy, overwrite: true);
                details.Add("已备份 settings.yaml");
            }

            details.Add($"备份目录：{backupRoot}");
            complete = true;
            return new DataOperationResult(true, "备份完成。", details);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new DataOperationResult(false, $"备份失败：{ex.Message}", details);
        }
        finally
        {
            // A restore from a backup that lacks sessions would look successful: an incomplete one does not stay.
            if (!complete) WslcStorageLocations.DeleteIncomplete(backupRoot);
        }
    }

    public async Task<DataOperationResult> RestoreAsync(
        string backupDirectory, IProgress<string>? progress = null, CancellationToken ct = default)
    {
        if (!string.IsNullOrWhiteSpace(backupDirectory)) backupDirectory = ExpandPath(backupDirectory);
        if (string.IsNullOrWhiteSpace(backupDirectory) || !Directory.Exists(backupDirectory))
            return new DataOperationResult(false, "备份目录不存在。", []);

        var settingsCopy = Path.Combine(backupDirectory, WslcSettingsFileService.FileName);
        if (InvalidSettings(settingsCopy) is { } refusal)
            return new DataOperationResult(false, refusal, []);

        var targetSessions = WslcStorageLocations.SessionsDirectory(ResolveStorageRoot());
        var details = new List<string>();

        try
        {
            EnsureFreeSpace(targetSessions, StorageBytes(backupDirectory));
            Directory.CreateDirectory(targetSessions);
            foreach (var dir in Directory.EnumerateDirectories(backupDirectory))
            {
                ct.ThrowIfCancellationRequested();
                var vhdx = Path.Combine(dir, WslcStorageLocations.StorageDiskName);
                if (!File.Exists(vhdx)) continue;

                var name = Path.GetFileName(dir);
                var destination = Path.Combine(targetSessions, name);
                Directory.CreateDirectory(destination);
                var target = Path.Combine(destination, WslcStorageLocations.StorageDiskName);

                progress?.Report($"恢复会话 {name}...");
                await CopyFileAsync(vhdx, target, ct).ConfigureAwait(false);
                details.Add($"已恢复 {name}");
            }

            if (File.Exists(settingsCopy))
            {
                // The sessions went to the current root, so the restored file keeps the current storagePath.
                // It is prepared beside settings.yaml and moved over it: storagePath never points elsewhere.
                var staged = new WslcSettingsFileService(_settingsFile.FilePath + RestoredSettingsSuffix);
                try
                {
                    File.Copy(settingsCopy, staged.FilePath, overwrite: true);
                    staged.Write(staged.Read() with { StoragePath = _settingsFile.Read().StoragePath });
                    File.Move(staged.FilePath, _settingsFile.FilePath, overwrite: true);
                }
                finally
                {
                    WslcStorageLocations.DeleteIncomplete(staged.FilePath);
                }

                details.Add("已恢复 settings.yaml");
            }

            if (details.Count == 0)
                return new DataOperationResult(false, "备份目录中没有可恢复的会话。", []);

            return new DataOperationResult(true, "恢复完成。", details);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new DataOperationResult(false, $"恢复失败：{ex.Message}", details);
        }
    }

    public async Task<DataOperationResult> CleanOrphansAsync(
        IProgress<string>? progress = null, CancellationToken ct = default)
    {
        var inventory = await InspectAsync(ct).ConfigureAwait(false);
        if (inventory.Orphans.Count == 0)
            return new DataOperationResult(true, "没有发现孤儿会话目录。", []);

        var sessionsDir = WslcStorageLocations.SessionsDirectory(inventory.StorageRoot);
        var details = new List<string>();
        var removed = 0;
        foreach (var name in inventory.Orphans)
        {
            ct.ThrowIfCancellationRequested();
            var path = Path.Combine(sessionsDir, name);
            try
            {
                progress?.Report($"清理孤儿目录 {name}...");
                if (WslcPathDiagnostics.IsReparsePoint(path))
                {
                    Directory.Delete(path, recursive: false);
                }
                else
                {
                    Directory.Delete(path, recursive: true);
                }
                details.Add($"已删除 {name}");
                removed++;
            }
            catch (Exception ex)
            {
                details.Add($"删除 {name} 失败：{ex.Message}");
            }
        }

        return new DataOperationResult(removed > 0,
            $"清理完成，共处理 {details.Count} 项。", details);
    }

    // swap.vhdx and the disks of named volumes (volumes\*.vhdx) live in the session folder too.
    // A junction is not followed, as the delete does not follow it either.
    internal static bool ContainsDisk(string directory)
        => Directory.EnumerateFiles(directory, DiskFilePattern).Any()
            || Directory.EnumerateDirectories(directory)
                .Any(sub => !WslcPathDiagnostics.IsReparsePoint(sub) && ContainsDisk(sub));

    // The copy is written beside the target and takes its name only when complete:
    // an interrupted copy never leaves a truncated disk where a good one was.
    internal static async Task CopyFileAsync(string source, string target, CancellationToken ct)
    {
        var partial = target + WslcStorageLocations.PartialSuffix;
        try
        {
            await using (var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read, CopyBufferSize, useAsync: true))
            await using (var output = new FileStream(partial, FileMode.Create, FileAccess.Write, FileShare.None, CopyBufferSize, useAsync: true))
            {
                var buffer = new byte[CopyBufferSize];
                int read;
                while ((read = await input.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
                {
                    await output.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                }

                // On the disk before the rename: after a power cut the target is the old file or the whole new one.
                output.Flush(flushToDisk: true);
            }

            File.Move(partial, target, overwrite: true);
        }
        catch
        {
            WslcStorageLocations.DeleteIncomplete(partial);
            throw;
        }
    }

    // Refused before anything is written: a copy that fills the disk can also break a running session.
    // A disk that replaces an existing one counts in full, because both exist until the rename.
    private void EnsureFreeSpace(string directory, long requiredBytes)
    {
        if (_availableBytes(directory) is { } available && available < requiredBytes)
            throw new IOException(
                $"Not enough free space for {directory}: {WslcDataInventory.FormatBytes(requiredBytes)} needed, {WslcDataInventory.FormatBytes(available)} free.");
    }

    // shortcut: DriveInfo knows drive letters only. A network share is not checked and a volume mounted in a
    // folder reports the drive above it; upgrade to GetDiskFreeSpaceEx when one of them is a real target.
    internal static long? AvailableBytes(string path)
        => Path.GetPathRoot(path) is [_, ':', ..] root ? new DriveInfo(root).AvailableFreeSpace : null;

    // A migration and a restore end by editing settings.yaml: one that does not parse is refused before any disk is copied.
    private static string? InvalidSettings(string path)
        => File.Exists(path) && WslcSettingsFileService.ParseError(File.ReadAllLines(path), out _) is { } invalid
            ? $"Nothing was changed: {path} is not valid YAML ({invalid}). Fix or remove that file, then try again."
            : null;

    // What a copy of every session below the folder writes.
    private static long StorageBytes(string sessionsDirectory)
        => Directory.EnumerateDirectories(sessionsDirectory)
            .Select(dir => new FileInfo(Path.Combine(dir, WslcStorageLocations.StorageDiskName)))
            .Where(disk => disk.Exists)
            .Sum(disk => disk.Length);

    // A path typed by the user may hold %VARIABLES%. wslc expands none, so settings.yaml gets the expanded path.
    private static string ExpandPath(string path)
        => Path.TrimEndingDirectorySeparator(Path.GetFullPath(Environment.ExpandEnvironmentVariables(path.Trim())));
}
