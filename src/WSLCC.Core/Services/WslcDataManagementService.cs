using System.Runtime.InteropServices;

namespace WSLCC.Core.Services;

public sealed record WslcSessionStorage(string SessionName, string VhdxPath, long SizeBytes, DateTimeOffset LastWrite);

public sealed record WslcDataInventory(
    string StorageRoot,
    IReadOnlyList<WslcSessionStorage> Sessions,
    long TotalBytes,
    IReadOnlyList<string> Orphans)
{
    /// <param name="culture">Null: the one of the current thread.</param>
    public static string FormatBytes(long bytes, IFormatProvider? culture = null)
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
        return $"{value.ToString("0.0", culture)} {units[index]}";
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
    private const string VolumesFolderName = "volumes";
    private const string StagedSettingsSuffix = ".restore";

    private readonly IWslcSettingsFileService _settingsFile;
    private readonly string _defaultRoot;
    private readonly Func<string, long?> _availableBytes;
    private int _running;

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

    /// <summary>One file of an operation. The name is the session, or settings.yaml.</summary>
    internal sealed record FileCopy(string Name, string Source, string Target, long Length)
    {
        public string Partial => Target + WslcStorageLocations.PartialSuffix;

        public string Replaced => Target + WslcStorageLocations.ReplacedSuffix;
    }

    /// <summary>
    /// 官方语义：storagePath 是会话存储的**基目录**，VHDX 实际位于
    /// &lt;storagePath&gt;\wslc\sessions\&lt;session&gt;\storage.vhdx。
    /// 未配置或配置为 default 时基目录为 %LOCALAPPDATA%。
    /// </summary>
    public string ResolveStorageRoot() => RootOf(_settingsFile);

    private string RootOf(IWslcSettingsFileService settingsFile)
        => WslcStorageLocations.CustomRoot(settingsFile.Read().StoragePath) ?? _defaultRoot;

    public Task<WslcDataInventory> InspectAsync(CancellationToken ct = default)
        => Task.Run(() => Inspect(ct), ct);

    private WslcDataInventory Inspect(CancellationToken ct)
    {
        var root = ResolveStorageRoot();
        var sessions = new List<WslcSessionStorage>();
        var orphans = new List<string>();

        foreach (var dir in FoldersIn(WslcStorageLocations.SessionsDirectory(root)))
        {
            ct.ThrowIfCancellationRequested();
            var name = Path.GetFileName(dir);
            var disk = new FileInfo(Path.Combine(dir, WslcStorageLocations.StorageDiskName));
            if (!disk.Exists)
            {
                // A folder that cannot be read throws here: that is an error, never an orphan to delete.
                if (!ContainsDisk(dir)) orphans.Add(name);
                continue;
            }

            var size = disk.Length + VolumeDisks(dir).Sum(volume => new FileInfo(volume).Length);
            sessions.Add(new WslcSessionStorage(name, disk.FullName, size, disk.LastWriteTimeUtc));
        }

        return new WslcDataInventory(root, sessions, sessions.Sum(s => s.SizeBytes), orphans);
    }

    public Task<DataOperationResult> MigrateAsync(
        string newRoot, IProgress<string>? progress = null, CancellationToken ct = default)
        => RunAloneAsync(reason => CoreText.Get("Data.MigrationFailed", reason), async details =>
        {
            if (string.IsNullOrWhiteSpace(newRoot)) return Refused(CoreText.Get("Data.TargetEmpty"));

            var oldRoot = ResolveStorageRoot();
            var target = ExpandPath(newRoot);
            if (string.Equals(Path.GetFullPath(oldRoot), target, StringComparison.OrdinalIgnoreCase))
                return Refused(CoreText.Get("Data.TargetSame"));

            var sourceSessions = WslcStorageLocations.SessionsDirectory(oldRoot);
            var targetSessions = WslcStorageLocations.SessionsDirectory(target);
            if (WslcPathDiagnostics.FindReparsePoint(target) is { } link)
                return Refused(CoreText.Get("Data.TargetReparse"), link);
            if (!Directory.Exists(sourceSessions))
                return Refused(CoreText.Get("Data.NoSessionData", sourceSessions));
            if (SettingsRefusal(_settingsFile.FilePath, target) is { } refusal) return refusal;

            var files = new List<FileCopy>();
            var hasVolumes = false;
            foreach (var dir in FoldersIn(sourceSessions))
            {
                var name = Path.GetFileName(dir);
                var disk = Path.Combine(dir, WslcStorageLocations.StorageDiskName);
                if (!File.Exists(disk))
                {
                    details.Add(CoreText.Get("Data.SkippedNoDisk", name));
                    continue;
                }

                files.Add(CopyOf(name, disk, Path.Combine(targetSessions, name, WslcStorageLocations.StorageDiskName)));
                hasVolumes |= VolumeDisks(dir).Count > 0;
            }

            if (LinkBelow(targetSessions, files) is { } inner)
                return Refused(CoreText.Get("Data.TargetReparse"), inner);

            var left = await CopyWithSettingsAsync(files, _settingsFile.FilePath, target, target, file => progress?.Report(IsSettings(file)
                ? CoreText.Get("Data.UpdatingStoragePath")
                : CoreText.Get("Data.CopyingSession", file.Name, WslcDataInventory.FormatBytes(file.Length))), ct).ConfigureAwait(false);

            details.AddRange(files.Select(file => CoreText.Get("Data.Copied", file.Name, WslcDataInventory.FormatBytes(file.Length))));
            details.AddRange(OldCopiesLeft(left));
            details.Add(CoreText.Get("Data.StoragePathUpdated", target));
            // wslc writes the full path of a volume disk into the session (WSLCVhdVolume.cpp): a copy would never be used.
            details.Add(hasVolumes
                ? CoreText.Get("Data.VolumesKeepPath", sourceSessions)
                : CoreText.Get("Data.OriginalKept"));
            return new DataOperationResult(true, CoreText.Get("Data.MigrationDone"), details);
        });

    public Task<DataOperationResult> BackupAsync(
        string targetDirectory, IProgress<string>? progress = null, CancellationToken ct = default)
        => RunAloneAsync(reason => CoreText.Get("Data.BackupFailed", reason), async details =>
        {
            if (string.IsNullOrWhiteSpace(targetDirectory)) return Refused(CoreText.Get("Data.BackupFolderEmpty"));

            var inventory = Inspect(ct);
            if (inventory.Sessions.Count == 0)
                return Refused(CoreText.Get("Data.NothingToBackUp", inventory.StorageRoot));

            var backupRoot = Path.Combine(ExpandPath(targetDirectory), $"wslc-backup-{DateTime.Now:yyyyMMdd-HHmmss}");
            if (Path.Exists(backupRoot)) return Refused(CoreText.Get("Data.BackupFolderExists", backupRoot));

            var files = inventory.Sessions
                .SelectMany(session => SessionFiles(Path.GetDirectoryName(session.VhdxPath)!, backupRoot)).ToList();
            var settings = _settingsFile.FilePath;
            if (File.Exists(settings))
                files.Add(CopyOf(WslcSettingsFileService.FileName, settings, Path.Combine(backupRoot, WslcSettingsFileService.FileName)));

            EnsureFreeSpace(backupRoot, files);
            await ReplaceFilesAsync(files, file => progress?.Report(
                CoreText.Get("Data.BackingUp", file.Name, WslcDataInventory.FormatBytes(file.Length))), ct).ConfigureAwait(false);

            details.AddRange(files.Select(file => file.Name).Distinct().Select(name => CoreText.Get("Data.BackedUp", name)));
            details.Add(CoreText.Get("Data.BackupFolder", backupRoot));
            // Said now, while the original is at hand, and not on the day of the restore.
            if (new WslcSettingsFileService(settings).StoragePathRefusal(inventory.StorageRoot) is { } reason)
                details.Add(CoreText.Get("Data.SettingsNotRestorable", reason));
            return new DataOperationResult(true, CoreText.Get("Data.BackupDone"), details);
        });

    public Task<DataOperationResult> RestoreAsync(
        string backupDirectory, IProgress<string>? progress = null, CancellationToken ct = default)
        => RunAloneAsync(reason => CoreText.Get("Data.RestoreFailed", reason), async details =>
        {
            var backup = string.IsNullOrWhiteSpace(backupDirectory) ? string.Empty : ExpandPath(backupDirectory);
            if (!Directory.Exists(backup)) return Refused(CoreText.Get("Data.BackupFolderMissing"));

            var root = ResolveStorageRoot();
            var targetSessions = WslcStorageLocations.SessionsDirectory(root);
            var files = FoldersIn(backup).SelectMany(dir => SessionFiles(dir, targetSessions)).ToList();
            if (files.Count == 0) return Refused(CoreText.Get("Data.NothingToRestore"));
            if (LinkBelow(targetSessions, files) is { } link)
                return Refused(CoreText.Get("Data.TargetReparse"), link);

            // The sessions go to the current root, so the restored file keeps the current storagePath.
            var settings = new WslcSettingsFileService(Path.Combine(backup, WslcSettingsFileService.FileName));
            var storagePath = _settingsFile.Read().StoragePath;
            if (SettingsRefusal(settings.FilePath, storagePath) is { } refusal) return refusal;

            var restored = files.Select(file => file.Name).Distinct().ToList();
            var hasVolumes = files.Count > restored.Count;
            Action<FileCopy> report = file => progress?.Report(CoreText.Get("Data.Restoring", file.Name));
            IReadOnlyList<string> left;
            if (File.Exists(settings.FilePath))
            {
                left = await CopyWithSettingsAsync(files, settings.FilePath, storagePath, targetSessions, report, ct).ConfigureAwait(false);
                restored.Add(WslcSettingsFileService.FileName);
            }
            else
            {
                EnsureFreeSpace(targetSessions, files);
                left = await ReplaceFilesAsync(files, report, ct).ConfigureAwait(false);
            }

            details.AddRange(restored.Select(name => CoreText.Get("Data.Restored", name)));
            details.AddRange(OldCopiesLeft(left));
            var oldRoot = RootOf(settings);
            if (hasVolumes && !string.Equals(oldRoot, root, StringComparison.OrdinalIgnoreCase))
                details.Add(CoreText.Get("Data.VolumesKeepPath", WslcStorageLocations.SessionsDirectory(oldRoot)));
            return new DataOperationResult(true, CoreText.Get("Data.RestoreDone"), details);
        });

    public Task<DataOperationResult> CleanOrphansAsync(
        IProgress<string>? progress = null, CancellationToken ct = default)
        => RunAloneAsync(failed: null, details =>
        {
            var inventory = Inspect(ct);
            if (inventory.Orphans.Count == 0)
                return Task.FromResult(new DataOperationResult(true, CoreText.Get("Data.NoOrphans"), []));

            var sessionsDir = WslcStorageLocations.SessionsDirectory(inventory.StorageRoot);
            var removed = 0;
            foreach (var name in inventory.Orphans)
            {
                ct.ThrowIfCancellationRequested();
                var path = Path.Combine(sessionsDir, name);
                try
                {
                    progress?.Report(CoreText.Get("Data.CleaningOrphan", name));
                    // A junction is removed itself; what it points to is not touched.
                    Directory.Delete(path, recursive: !WslcPathDiagnostics.IsReparsePoint(path));
                    details.Add(CoreText.Get("Compose.ItemRemoved", name));
                    removed++;
                }
                catch (Exception ex)
                {
                    details.Add(CoreText.Get("Compose.ItemRemoveFailed", name, ex.Message));
                }
            }

            return Task.FromResult(new DataOperationResult(removed == inventory.Orphans.Count,
                CoreText.Get("Data.CleanDone", removed, inventory.Orphans.Count), details));
        });

    // One operation at a time, whoever asks: the page is built again when it opens, so its buttons do not know
    // about an operation that an earlier page started. Null lets the exception reach the caller.
    private async Task<DataOperationResult> RunAloneAsync(
        Func<string, string>? failed, Func<List<string>, Task<DataOperationResult>> operation)
    {
        if (Interlocked.Exchange(ref _running, 1) == 1) return Refused(CoreText.Get("Data.Busy"));
        var details = new List<string>();
        try
        {
            return await Task.Run(() => operation(details)).ConfigureAwait(false);
        }
        catch (Exception ex) when (failed is not null && ex is not OperationCanceledException)
        {
            return new DataOperationResult(false, failed(ex.Message), details);
        }
        finally
        {
            Volatile.Write(ref _running, 0);
        }
    }

    private static DataOperationResult Refused(string message, params string[] details) => new(false, message, details);

    private static DataOperationResult? SettingsRefusal(string path, string? storagePath)
        => new WslcSettingsFileService(path).StoragePathRefusal(storagePath) is { } reason
            ? Refused(CoreText.Get("Data.SettingsInvalid", path, reason))
            : null;

    private static bool IsSettings(FileCopy file) => file.Name == WslcSettingsFileService.FileName;

    // In a fixed order, so that the same operation always meets the same session first.
    private static IEnumerable<string> FoldersIn(string directory)
        => Directory.Exists(directory) ? Directory.EnumerateDirectories(directory).Order(StringComparer.OrdinalIgnoreCase) : [];

    // The disks of named volumes. wslc makes swap.vhdx again at every start, so no copy needs that one.
    private static IReadOnlyList<string> VolumeDisks(string sessionFolder)
    {
        var volumes = Path.Combine(sessionFolder, VolumesFolderName);
        return Directory.Exists(volumes) ? Directory.GetFiles(volumes, DiskFilePattern) : [];
    }

    // Everything a session needs, or nothing when the folder has no storage.vhdx.
    private static IEnumerable<FileCopy> SessionFiles(string sessionFolder, string targetSessions)
    {
        var name = Path.GetFileName(sessionFolder);
        var disk = Path.Combine(sessionFolder, WslcStorageLocations.StorageDiskName);
        return File.Exists(disk)
            ? VolumeDisks(sessionFolder).Prepend(disk)
                .Select(path => CopyOf(name, path, Path.Combine(targetSessions, name, Path.GetRelativePath(sessionFolder, path))))
            : [];
    }

    private static FileCopy CopyOf(string name, string source, string target)
        => new(name, source, target, new FileInfo(source).Length);

    // wslc refuses a session behind a junction, and a copy would write to wherever the junction points.
    private static string? LinkBelow(string targetSessions, IEnumerable<FileCopy> files)
        => files.Select(file => WslcPathDiagnostics.FindReparsePoint(file.Target, targetSessions)).FirstOrDefault(link => link is not null);

    // The new settings.yaml is written beside the real one before any disk is copied, and takes its place with the disks.
    private async Task<IReadOnlyList<string>> CopyWithSettingsAsync(
        List<FileCopy> files, string settingsSource, string? storagePath, string targetDirectory, Action<FileCopy> onStart, CancellationToken ct)
    {
        EnsureFreeSpace(targetDirectory, files);
        var staged = new WslcSettingsFileService(_settingsFile.FilePath + StagedSettingsSuffix);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(staged.FilePath)!);
            if (File.Exists(settingsSource)) File.Copy(settingsSource, staged.FilePath, overwrite: true);
            staged.Write(staged.Read() with { StoragePath = storagePath });
            return await ReplaceFilesAsync(
                [.. files, CopyOf(WslcSettingsFileService.FileName, staged.FilePath, _settingsFile.FilePath)], onStart, ct).ConfigureAwait(false);
        }
        finally
        {
            WslcStorageLocations.DeleteIncomplete(staged.FilePath);
        }
    }

    // swap.vhdx and the disks of named volumes (volumes\*.vhdx) live in the session folder too.
    // After a power cut in the middle of an exchange, the only disk may be the one that waits under another name.
    // A junction is not followed, as the delete does not follow it either.
    internal static bool ContainsDisk(string directory)
        => Directory.EnumerateFiles(directory, DiskFilePattern).Any()
            || Directory.EnumerateFiles(directory, DiskFilePattern + WslcStorageLocations.ReplacedSuffix + "*").Any()
            || Directory.EnumerateDirectories(directory)
                .Any(sub => !WslcPathDiagnostics.IsReparsePoint(sub) && ContainsDisk(sub));

    /// <summary>
    /// Writes every copy beside its target, and only when all copies are complete gives them the names of the targets.
    /// Each old file waits under another name until the last copy is in its place: an operation that stops halfway
    /// puts the old files back and removes what it created.
    /// </summary>
    /// <returns>The old files that were not removed after the exchange: they still take their space on the disk.</returns>
    internal static async Task<IReadOnlyList<string>> ReplaceFilesAsync(
        IReadOnlyList<FileCopy> files, Action<FileCopy> onStart, CancellationToken ct)
    {
        foreach (var file in files) EnsureNotInUse(file);

        var written = new List<string>();
        var moved = new List<(string Target, string Old)>();
        try
        {
            foreach (var file in files)
            {
                ct.ThrowIfCancellationRequested();
                onStart(file);
                written.AddRange(CreateFolders(Path.GetDirectoryName(file.Target)!));
                written.Add(file.Partial);
                await WriteCopyAsync(file, ct).ConfigureAwait(false);
            }

            foreach (var file in files)
            {
                if (File.Exists(file.Target))
                {
                    var old = FreeOldName(file);
                    HeldFile.Replace(file.Target, old);
                    moved.Add((file.Target, old));
                }
                else
                {
                    written.Add(file.Target);
                }
                HeldFile.Replace(file.Partial, file.Target);
            }
        }
        catch (Exception failure)
        {
            // Newest first, so that a folder is empty when its turn comes.
            var lost = moved.AsEnumerable().Reverse().Where(file => !TryPutBack(file.Old, file.Target)).Select(file => file.Old).ToList();
            foreach (var path in written.AsEnumerable().Reverse()) WslcStorageLocations.DeleteIncomplete(path);
            if (lost.Count > 0)
                throw new IOException(CoreText.Get("Data.NotPutBack", failure.Message, string.Join(", ", lost)), failure);
            throw;
        }

        // Of every file, not only of the ones that waited now: after a power cut, an old file still has its other name
        // from an exchange that never ended.
        foreach (var old in files.SelectMany(OldFiles)) WslcStorageLocations.DeleteIncomplete(old);
        return [.. files.SelectMany(OldFiles)];
    }

    // After a power cut in the middle of an exchange, the file that waits is the one from before that exchange. It keeps
    // its name, because the next exchange may fail too: a second old file gets a number.
    private static string FreeOldName(FileCopy file)
    {
        var name = file.Replaced;
        for (var number = 2; Path.Exists(name); number++) name = file.Replaced + number;
        return name;
    }

    private static string[] OldFiles(FileCopy file)
    {
        var name = Path.GetFileName(file.Replaced);
        return [.. Directory.GetFiles(Path.GetDirectoryName(file.Target)!, name + "*")
            .Where(path => Path.GetFileName(path)[name.Length..].All(char.IsAsciiDigit))];
    }

    private static IEnumerable<string> OldCopiesLeft(IReadOnlyList<string> left)
        => left.Select(path => CoreText.Get("Data.OldCopyLeft", path));

    private static bool TryPutBack(string old, string target)
    {
        try
        {
            HeldFile.Replace(old, target);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    // The virtual machine of a running session keeps its disks open. Found out now, not after a copy of many gigabytes.
    private static void EnsureNotInUse(FileCopy file)
    {
        OpenFile(file.Source, FileAccess.Read, FileShare.Read).Dispose();
        if (File.Exists(file.Target)) OpenFile(file.Target, FileAccess.ReadWrite, FileShare.None).Dispose();
    }

    private static FileStream OpenFile(string path, FileAccess access, FileShare share)
    {
        try
        {
            return HeldFile.Retry(() => new FileStream(path, FileMode.Open, access, share, CopyBufferSize, useAsync: true));
        }
        catch (IOException ex) when (HeldFile.IsInUse(ex))
        {
            throw new IOException(CoreText.Get("Data.FileInUse", path), ex);
        }
    }

    /// <returns>The folders that did not exist, the outermost first.</returns>
    private static IEnumerable<string> CreateFolders(string folder)
    {
        var missing = new Stack<string>();
        for (var current = folder; !string.IsNullOrEmpty(current) && !Directory.Exists(current); current = Path.GetDirectoryName(current))
            missing.Push(current);
        Directory.CreateDirectory(folder);
        return missing;
    }

    private static async Task WriteCopyAsync(FileCopy file, CancellationToken ct)
    {
        await using var input = OpenFile(file.Source, FileAccess.Read, FileShare.Read);
        await using var output = new FileStream(file.Partial, FileMode.Create, FileAccess.Write, FileShare.None, CopyBufferSize, useAsync: true);
        await input.CopyToAsync(output, CopyBufferSize, ct).ConfigureAwait(false);
        // On the disk before the rename: after a power cut the target is the old file or the whole new one.
        output.Flush(flushToDisk: true);
        if (output.Length != file.Length)
            throw new IOException(CoreText.Get("Data.CopySizeMismatch", file.Name, file.Length, output.Length));
    }

    // Refused before anything is written: a copy that fills the disk can also break a running session.
    // A disk that replaces an existing one counts in full, because both exist until the rename.
    private void EnsureFreeSpace(string directory, IEnumerable<FileCopy> files)
    {
        var required = files.Sum(file => file.Length);
        if (_availableBytes(directory) is { } available && available < required)
            throw new IOException(CoreText.Get("Data.NotEnoughSpace",
                directory, WslcDataInventory.FormatBytes(required), WslcDataInventory.FormatBytes(available)));
    }

    // Asked for the nearest folder that exists, so a network share and a disk mounted in a folder count too.
    // Null when Windows does not answer: the copy then runs without this check.
    internal static long? AvailableBytes(string path)
    {
        var folder = Path.GetFullPath(path);
        while (!Directory.Exists(folder))
        {
            if (Path.GetDirectoryName(folder) is not { } parent) return null;
            folder = parent;
        }

        // The root of a share is found only with the separator at its end.
        folder = folder.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        return GetDiskFreeSpaceEx(folder, out var available, IntPtr.Zero, IntPtr.Zero)
            ? (long)Math.Min(available, long.MaxValue)
            : null;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetDiskFreeSpaceEx(string directory, out ulong available, IntPtr total, IntPtr totalFree);

    // A path typed by the user may hold %VARIABLES%. wslc expands none, so settings.yaml gets the expanded path.
    private static string ExpandPath(string path)
        => Path.TrimEndingDirectorySeparator(Path.GetFullPath(Environment.ExpandEnvironmentVariables(path.Trim())));
}
