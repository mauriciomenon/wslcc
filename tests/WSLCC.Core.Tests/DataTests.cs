using System.Diagnostics;
using Microsoft.Data.Sqlite;
using WSLCC.Core.Services;
using WSLCC.Data;

// Every file of these tests is created in a folder of its own below the temp folder. No test reads or writes
// the settings.yaml of wslc, its session folder or the database of the app.
internal static class DataTests
{
    private const string Disk = WslcStorageLocations.StorageDiskName;
    private const string SettingsName = WslcSettingsFileService.FileName;
    private const string Partial = WslcStorageLocations.PartialSuffix;

    // The line that the settings page of older versions wrote: a plain YAML value cannot start with '%'.
    private const string BrokenSettings = "session:\n  cpuCount: 4\n  storagePath: %USERPROFILE%\\dados\n  memorySize: 8GB\n";

    private static readonly WslcSessionFileSettings None = WslcSessionFileSettings.Empty;

    public static IEnumerable<(string Name, Action Run)> Tests =>
    [
        ("settings: a value that plain YAML would misread is quoted and reads back", QuotesWhatPlainYamlWouldMisread),
        ("settings: a simple value is written as it is", KeepsSimpleValuesPlain),
        ("settings: a section header with a comment is found", FindsHeaderWithComment),
        ("settings: a file that does not parse is refused and left unchanged", RefusesFileThatDoesNotParse),
        ("settings: a layout that cannot be edited is refused and left unchanged", RefusesLayoutItCannotEdit),
        ("settings: a save that fails leaves the file as it was", FailedSaveLeavesTheFile),
        ("storage: only an absolute storagePath replaces the default root, as in wslc", OnlyAbsolutePathIsCustomRoot),
        ("storage: a junction is found in the path and in the folders above it", FindsJunctionInParents),
        ("data: a folder that holds any disk is not an orphan", FolderWithAnyDiskIsNotAnOrphan),
        ("data: cleaning that leaves a folder behind is a failure", CleaningThatLeavesAFolderFails),
        ("data: a session folder that cannot be read is an error, not an orphan", UnreadableFolderIsAnError),
        ("data: an interrupted copy keeps the old file and leaves no partial file", InterruptedCopyKeepsOldFile),
        ("data: restore keeps the current storagePath", RestoreKeepsStoragePath),
        ("data: restore keeps the current settings.yaml when the one of the backup cannot be edited", RestoreKeepsSettingsItCannotEdit),
        ("data: migrate and restore refuse a settings.yaml that does not parse, before any copy", RefusesBrokenSettingsBeforeAnyCopy),
        ("data: backup, migrate and restore refuse a disk that is too small", RefusesWhenDiskIsTooSmall),
        ("data: a backup that fails leaves no folder", FailedBackupLeavesNoFolder),
        ("data: a migration that fails removes its copies and nothing else", FailedMigrationRemovesItsCopies),
        ("data: backup and restore expand variables in the folder", BackupAndRestoreExpandVariables),
        ("data: migrate refuses a target below a junction", MigrateRefusesTargetBelowJunction),
        ("data: restore refuses a session folder that is a junction", RestoreRefusesJunction),
        ("data: backup and restore take the disks of named volumes, and a migration says where they stay", TakesVolumeDisks),
        ("data: a second operation is refused while one runs", RefusesSecondOperation),
        ("data: a copy that fails after the first one leaves everything as it was", FailureAfterTheFirstCopyChangesNothing),
        ("data: restore refuses a disk that is in use, before any copy", RestoreRefusesDiskInUse),
        ("data: a backup says that its settings.yaml cannot be restored, and settings alone are not a backup", BackupWarnsAboutSettings),
        ("settings: a value that the file resets does not come back from the database", DefaultInFileWinsOverDatabase),
        ("history: the last listing is read whole, however many containers it has", LastListingHasNoLimit),
        ("files: a file that a scanner holds for a moment is replaced all the same", WaitsForAScanner),
        ("files: an incomplete file that a scanner holds for a moment is removed all the same", RemovesAFileHeldForAMoment),
        ("data: a replacement that stops halfway puts the old files back", FailedReplacementPutsTheOldFilesBack),
        ("data: an old file that cannot go back is named, and is not an orphan", NamesAnOldFileThatCannotGoBack),
        ("data: an old file that is not removed after the exchange is named to the caller", NamesAnOldFileThatStays),
        ("data: an old file of an exchange that never ended stays while the next one fails, and goes when it ends", OldFileOfAnUnfinishedExchangeGoesWithTheNext),
        ("data: the next exchange does not write over the old file of one that never ended", OldFileOfAnUnfinishedExchangeIsNotOverwritten),
    ];

    // What another program does while an operation waits for a file: it happens in the wait itself, and no clock decides
    // whether it came in time.
    private static void Meanwhile(Action other, Action operation)
    {
        var wait = HeldFile.Wait;
        HeldFile.Wait = other;
        try
        {
            operation();
        }
        finally
        {
            HeldFile.Wait = wait;
        }
    }

    private static void RemovesAFileHeldForAMoment()
    {
        using var ws = new Workspace();
        var file = Workspace.Put(ws.In("copy.partial"), "half");
        using var scanner = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read);
        Meanwhile(scanner.Dispose, () => WslcStorageLocations.DeleteIncomplete(file));
        Check.True(!File.Exists(file), "the file is gone");
    }

    private static WslcDataManagementService.FileCopy NewCopy(Workspace ws, string name, bool hasOld = true)
    {
        var source = Workspace.Put(ws.In("new", name), "new " + name);
        var target = ws.In("old", name);
        return new(name, source, hasOld ? Workspace.Put(target, "old " + name) : target, new FileInfo(source).Length);
    }

    private static string OldFolder(Workspace ws)
        => string.Join(',', Directory.GetFiles(ws.In("old")).Order(StringComparer.Ordinal).Select(File.ReadAllText));

    // Takes the target of the last file after the check of the files in use, so that its turn in the exchange fails.
    private static Exception ReplaceWithLastTaken(IReadOnlyList<WslcDataManagementService.FileCopy> files)
    {
        FileStream? taken = null;
        try
        {
            Run(WslcDataManagementService.ReplaceFilesAsync(
                files,
                file => { if (file == files[^1]) taken = new FileStream(file.Target, FileMode.Open, FileAccess.Read, FileShare.None); },
                CancellationToken.None));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return ex;
        }
        finally
        {
            taken?.Dispose();
        }

        throw new InvalidOperationException("the replacement of a file in use did not fail");
    }

    private static void FailedReplacementPutsTheOldFilesBack()
    {
        using var ws = new Workspace();
        WslcDataManagementService.FileCopy[] files = [NewCopy(ws, "a.vhdx"), NewCopy(ws, "b.vhdx", hasOld: false), NewCopy(ws, "c.vhdx")];

        ReplaceWithLastTaken(files);
        Check.Equal("old a.vhdx,old c.vhdx", OldFolder(ws), "files after the replacement that failed");

        Run(WslcDataManagementService.ReplaceFilesAsync(files, _ => { }, CancellationToken.None));
        Check.Equal("new a.vhdx,new b.vhdx,new c.vhdx", OldFolder(ws), "files after the next replacement");
    }

    private static void NamesAnOldFileThatCannotGoBack()
    {
        using var ws = new Workspace();
        WslcDataManagementService.FileCopy[] files = [NewCopy(ws, "a.vhdx"), NewCopy(ws, "b.vhdx")];
        FileStream? taken = null;
        Exception error = null!;
        try
        {
            // The old file stays under its other name while the second replacement is tried again: it is taken then.
            Meanwhile(() => taken ??= OpenIfThere(files[0].Replaced, FileShare.None), () => error = ReplaceWithLastTaken(files));
            Check.True(taken is not null, "the old file had another name for a while");
        }
        finally
        {
            taken?.Dispose();
        }

        Check.True(error.Message.Contains(files[0].Replaced), $"the message says where the old file is: {error.Message}");
        Check.Equal("old a.vhdx", File.ReadAllText(files[0].Replaced), "the old file");

        // As after a power cut in the middle of the exchange.
        File.Delete(files[0].Target);
        File.Delete(files[1].Target);
        Check.True(WslcDataManagementService.ContainsDisk(ws.In("old")), "a folder with only that file is not an orphan");
    }

    private static void NamesAnOldFileThatStays()
    {
        using var ws = new Workspace();
        WslcDataManagementService.FileCopy[] files = [NewCopy(ws, "a.vhdx"), NewCopy(ws, "b.vhdx")];
        FileStream? scanner = null;
        FileStream? taken = null;
        IReadOnlyList<string> left = [];
        try
        {
            // A scanner holds the second file: the exchange waits, and the old first file is there under its other name.
            // Another program opens it and keeps it, and the scanner lets go.
            Meanwhile(
                () =>
                {
                    taken ??= OpenIfThere(files[0].Replaced, FileShare.Read);
                    scanner?.Dispose();
                },
                () => left = Run(WslcDataManagementService.ReplaceFilesAsync(
                    files,
                    file =>
                    {
                        if (file == files[^1]) scanner = new FileStream(file.Target, FileMode.Open, FileAccess.Read, FileShare.Read);
                    },
                    CancellationToken.None)));

            Check.True(taken is not null, "the old file had another name for a while");
            Check.Equal(files[0].Replaced, string.Join(',', left), "old files that stay");
            Check.Equal("new a.vhdx,old a.vhdx,new b.vhdx", OldFolder(ws), "files after the exchange");
        }
        finally
        {
            taken?.Dispose();
            scanner?.Dispose();
        }
    }

    // The file of another program, which can only open what is there.
    private static FileStream? OpenIfThere(string path, FileShare share)
        => File.Exists(path) ? new FileStream(path, FileMode.Open, FileAccess.Read, share) : null;

    private static void OldFileOfAnUnfinishedExchangeGoesWithTheNext()
    {
        using var ws = new Workspace();
        WslcDataManagementService.FileCopy[] files = [NewCopy(ws, "a.vhdx", hasOld: false), NewCopy(ws, "b.vhdx")];
        // As after a power cut between the two renames of an exchange: the old file has its other name, and no file has
        // the name of the target.
        Workspace.Put(files[0].Replaced, "older a.vhdx");

        ReplaceWithLastTaken(files);
        Check.Equal("older a.vhdx,old b.vhdx", OldFolder(ws), "files after an exchange that failed");

        var left = Run(WslcDataManagementService.ReplaceFilesAsync(files, _ => { }, CancellationToken.None));
        Check.Equal(string.Empty, string.Join(',', left), "old files that stay");
        Check.Equal("new a.vhdx,new b.vhdx", OldFolder(ws), "files after an exchange that ended");
    }

    private static void OldFileOfAnUnfinishedExchangeIsNotOverwritten()
    {
        using var ws = new Workspace();
        WslcDataManagementService.FileCopy[] files = [NewCopy(ws, "a.vhdx"), NewCopy(ws, "b.vhdx")];
        // As after a power cut between the two files: the first is already the new one, and its old file waits.
        Workspace.Put(files[0].Target, "from the first try");
        Workspace.Put(files[0].Replaced, "older a.vhdx");

        ReplaceWithLastTaken(files);
        Check.Equal("from the first try,older a.vhdx,old b.vhdx", OldFolder(ws), "files after a second exchange that failed");

        // Another cut, now in the second exchange.
        File.Move(files[0].Target, files[0].Replaced + "2");
        File.Delete(files[0].Replaced);
        File.Delete(files[1].Target);
        Check.True(WslcDataManagementService.ContainsDisk(ws.In("old")), "a folder with only the second old file is not an orphan");

        Workspace.Put(files[0].Replaced, "older a.vhdx");
        var left = Run(WslcDataManagementService.ReplaceFilesAsync(files, _ => { }, CancellationToken.None));
        Check.Equal(string.Empty, string.Join(',', left), "old files that stay");
        Check.Equal("new a.vhdx,new b.vhdx", OldFolder(ws), "files after an exchange that ended");
    }

    private static void WaitsForAScanner()
    {
        using var ws = new Workspace();
        var source = Workspace.Put(ws.In("new.txt"), "new");
        var target = Workspace.Put(ws.In("old.txt"), "old");
        using var scanner = new FileStream(target, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        Meanwhile(scanner.Dispose, () => HeldFile.Replace(source, target));
        Check.Equal("new", File.ReadAllText(target), "the file after the replacement");

        // Whoever keeps the file makes the operation fail, and soon.
        Workspace.Put(source, "newer");
        using (new FileStream(target, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        {
            Exception? error = null;
            try { HeldFile.Replace(source, target); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { error = ex; }
            Check.True(error is not null, "a file that stays in use is an error");
        }
        Check.Equal("new", File.ReadAllText(target), "the file after the refused replacement");
    }

    private static void QuotesWhatPlainYamlWouldMisread()
    {
        using var ws = new Workspace();
        string[] values =
        [
            @"%USERPROFILE%\dados", @"D:\my #1 data", "key: value", " padded ", "'quoted'", "\"quoted\"", "it's",
            "- item", "? item", ": item", "[a]", "{a}", "a, b", "&a", "*a", "!a", "|", ">", "@a", "`a", "#a", "",
        ];
        foreach (var value in values)
        {
            ws.Settings.Write(None with { StoragePath = value, CredentialStore = value });
            var read = ws.Settings.Read();
            Check.Equal(value, read.StoragePath, "value in the session section");
            Check.Equal(value, read.CredentialStore, "value at the top level");
        }

        Check.Equal(@"'%USERPROFILE%\dados'", WslcSettingsFileService.FormatScalar(@"%USERPROFILE%\dados"), "a value that starts with %");
        Check.Equal("'''quoted'''", WslcSettingsFileService.FormatScalar("'quoted'"), "a quote inside the quotes");
    }

    // wslc reads cpuCount and idleTimeout as numbers: what needs no quotes must stay without them.
    private static void KeepsSimpleValuesPlain()
    {
        foreach (var value in new[] { "8", "default", "8GB", "127.0.0.1", @"D:\WslcData", "host.wslc.internal", "wincred" })
            Check.Equal(value, WslcSettingsFileService.FormatScalar(value), "a simple value");
    }

    private static void FindsHeaderWithComment()
    {
        using var ws = new Workspace();
        File.WriteAllText(ws.Settings.FilePath, "session:   # tuned by hand\n  cpuCount: 4\n");

        ws.Settings.Write(None with { CpuCount = "8" });
        Check.Equal("8", ws.Settings.Read().CpuCount, "value under the header");
        var lines = File.ReadAllLines(ws.Settings.FilePath);
        Check.Equal("session:   # tuned by hand", string.Join('|', lines.Where(line => line.StartsWith("session"))), "header lines");
    }

    private static void RefusesFileThatDoesNotParse()
    {
        using var ws = new Workspace();
        File.WriteAllText(ws.Settings.FilePath, BrokenSettings);

        var error = Throws<InvalidDataException>(() => ws.Settings.Write(None with { StoragePath = @"D:\ok" }));
        Check.True(error.Message.Contains("line 3"), $"the message names the line: {error.Message}");
        Check.Equal(BrokenSettings, File.ReadAllText(ws.Settings.FilePath), "content after the refused save");
    }

    private static void RefusesLayoutItCannotEdit()
    {
        using var ws = new Workspace();
        const string Flow = "session: {cpuCount: 4}\n";
        File.WriteAllText(ws.Settings.FilePath, Flow);
        Check.Equal("4", ws.Settings.Read().CpuCount, "the reader understands this layout");

        Throws<InvalidDataException>(() => ws.Settings.Write(None with { CpuCount = "8" }));
        Check.Equal(Flow, File.ReadAllText(ws.Settings.FilePath), "content after the refused save");
    }

    private static void FailedSaveLeavesTheFile()
    {
        using var ws = new Workspace();
        var before = File.ReadAllText(ws.Settings.FilePath);
        // A folder in the place where the new content is written first makes the save fail after every check.
        Directory.CreateDirectory(ws.Settings.FilePath + Partial);

        Throws<UnauthorizedAccessException>(() => ws.Settings.Write(None with { CpuCount = "8" }));
        Check.Equal(before, File.ReadAllText(ws.Settings.FilePath), "content after the failed save");

        ws.Settings.Write(None with { CpuCount = "8" });
        Check.Equal("8", ws.Settings.Read().CpuCount, "value after the next save");
        Check.True(!Path.Exists(ws.Settings.FilePath + Partial), "no partial file stays after a save");
    }

    private static void OnlyAbsolutePathIsCustomRoot()
    {
        Check.Equal(@"D:\data", WslcStorageLocations.CustomRoot(@"D:\data\"), "an absolute path");
        Check.Equal(@"D:\%TEMP%\data", WslcStorageLocations.CustomRoot(@"D:\%TEMP%\data"), "a variable inside an absolute path");
        foreach (var value in new[] { null, "", "default", "data", @"\data", "D:data", @"%TEMP%\data" })
            Check.True(WslcStorageLocations.CustomRoot(value) is null, $"'{value}' leaves the default root");

        var folders = WslcStorageLocations.Resolve(@"D:\data");
        Check.Equal(2, folders.Count, "folders with a custom root");
        Check.Equal(@"D:\data\wslc", folders[1], "data folder of the custom root");
        Check.Equal(1, WslcStorageLocations.Resolve(WslcStorageLocations.DefaultRoot).Count, "the default root given as storagePath");
        Check.Equal(1, WslcStorageLocations.Resolve("default").Count, "folders without a custom root");
    }

    private static void FindsJunctionInParents()
    {
        using var ws = new Workspace();
        var real = Directory.CreateDirectory(ws.In("real")).FullName;
        var link = ws.In("link");
        CreateJunction(link, real);

        Check.True(WslcPathDiagnostics.IsReparsePoint(link), "the junction itself");
        Check.True(!WslcPathDiagnostics.IsReparsePoint(real), "a real folder");
        Check.Equal(link, WslcPathDiagnostics.FindReparsePoint(Path.Combine(link, "new", "deeper")), "a folder that does not exist yet, below the junction");
        Check.Equal(
            WslcPathDiagnostics.FindReparsePoint(ws.Folder),
            WslcPathDiagnostics.FindReparsePoint(Path.Combine(real, "new")),
            "a path with no junction of its own");
        Check.Equal(link, string.Join('|', WslcPathDiagnostics.DetectUntrustedReparsePoints(link, real, null)), "paths reported");
    }

    private static void FolderWithAnyDiskIsNotAnOrphan()
    {
        using var ws = new Workspace();
        ws.Session("live");
        ws.Session("swap-only", "swap.vhdx");
        var volume = ws.Session("volume-only", Path.Combine("volumes", "data.vhdx"));
        ws.Session("leftover", "notes.txt");
        Directory.CreateDirectory(Path.Combine(ws.Sessions, "empty"));

        var inventory = Run(ws.Data.InspectAsync());
        Check.Equal("live", string.Join(',', inventory.Sessions.Select(session => session.SessionName)), "sessions");
        Check.Equal("empty,leftover", string.Join(',', inventory.Orphans.Order(StringComparer.Ordinal)), "orphans");

        var result = Run(ws.Data.CleanOrphansAsync());
        Check.True(result.Success, result.Message);
        Check.Equal("live,swap-only,volume-only", string.Join(',', ws.SessionNames()), "folders left");
        Check.True(File.Exists(volume), "the disk of the named volume is still there");
    }

    private static void CleaningThatLeavesAFolderFails()
    {
        using var ws = new Workspace();
        var held = ws.Session("held", "notes.txt");
        ws.Session("free", "notes.txt");

        DataOperationResult result;
        using (new FileStream(held, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            result = Run(ws.Data.CleanOrphansAsync());
        }

        Check.True(!result.Success, "one folder stayed");
        Check.True(result.Message.Contains("1 of 2"), $"message: {result.Message}");
        Check.Equal(2, result.Details.Count, "the folder that could not be removed is reported");
        Check.True(File.Exists(held), "the folder is still there");
    }

    private static void UnreadableFolderIsAnError()
    {
        using var ws = new Workspace();
        var gone = Directory.CreateDirectory(ws.In("gone")).FullName;
        var dangling = Path.Combine(Directory.CreateDirectory(ws.Sessions).FullName, "dangling");
        CreateJunction(dangling, gone);
        // The junction now points nowhere: what the session folder holds cannot be listed.
        Directory.Delete(gone);

        Throws<IOException>(() => Run(ws.Data.InspectAsync()));
        Throws<IOException>(() => Run(ws.Data.CleanOrphansAsync()));
        Check.True(WslcPathDiagnostics.IsReparsePoint(dangling), "nothing was deleted");
    }

    private static void InterruptedCopyKeepsOldFile()
    {
        using var ws = new Workspace();
        var source = Workspace.Put(ws.In("source.vhdx"), "new disk");
        var target = Workspace.Put(ws.In("target.vhdx"), "old disk");
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();

        Throws<OperationCanceledException>(
            () => Run(Replace(source, target, cancelled.Token)));
        Check.Equal("old disk", File.ReadAllText(target), "target after the interrupted copy");
        Check.True(!File.Exists(target + Partial), "no partial file stays after the interrupted copy");

        Run(Replace(source, target, CancellationToken.None));
        Check.Equal("new disk", File.ReadAllText(target), "target after the complete copy");
        Check.True(!File.Exists(target + Partial), "no partial file stays after the complete copy");

        static Task Replace(string source, string target, CancellationToken ct)
            => WslcDataManagementService.ReplaceFilesAsync(
                [new WslcDataManagementService.FileCopy("one", source, target, new FileInfo(source).Length)], _ => { }, ct);
    }

    private static void RestoreKeepsStoragePath()
    {
        using var ws = new Workspace();
        var disk = ws.Session("one", text: "old disk");
        var backup = ws.Backup($"session:\n  cpuCount: 2\n  storagePath: {ws.In("elsewhere")}\n");

        var result = Run(ws.Data.RestoreAsync(backup));
        Check.True(result.Success, result.Message);
        Check.Equal("disk of the backup", File.ReadAllText(disk), "disk in the current root");
        var settings = ws.Settings.Read();
        Check.Equal(ws.Root, settings.StoragePath, "storagePath after the restore");
        Check.Equal("2", settings.CpuCount, "a value that came from the backup");
        Check.Equal(SettingsName, string.Join(',', ws.FileNames()), "files beside settings.yaml");
    }

    private static void RestoreKeepsSettingsItCannotEdit()
    {
        using var ws = new Workspace();
        var disk = ws.Session("one", text: "old disk");
        var before = File.ReadAllText(ws.Settings.FilePath);
        // The reader accepts this layout, but the line editor cannot give it the current storagePath.
        var backup = ws.Backup($"session: {{storagePath: '{ws.In("elsewhere")}'}}\n");

        var result = Run(ws.Data.RestoreAsync(backup));
        Check.True(!result.Success, "the restore reports the failure");
        Check.Equal(before, File.ReadAllText(ws.Settings.FilePath), "settings.yaml after the failed restore");
        Check.Equal("old disk", File.ReadAllText(disk), "disk after the failed restore");
        Check.Equal(SettingsName, string.Join(',', ws.FileNames()), "files beside settings.yaml");
    }

    private static void RefusesBrokenSettingsBeforeAnyCopy()
    {
        using var ws = new Workspace();
        var disk = ws.Session("one", text: "old disk");
        var before = File.ReadAllText(ws.Settings.FilePath);

        var restored = Run(ws.Data.RestoreAsync(ws.Backup(BrokenSettings)));
        Check.True(!restored.Success && restored.Message.Contains(SettingsName), $"restore: {restored.Message}");
        Check.Equal("old disk", File.ReadAllText(disk), "disk after the refused restore");
        Check.Equal(before, File.ReadAllText(ws.Settings.FilePath), "settings.yaml after the refused restore");

        // With a settings.yaml that does not parse, wslc and the app use the default root.
        File.WriteAllText(ws.Settings.FilePath, BrokenSettings);
        Workspace.Put(Path.Combine(WslcStorageLocations.SessionsDirectory(ws.DefaultRoot), "one", Disk), "disk");
        var migrated = Run(ws.Data.MigrateAsync(ws.In("new-root")));
        Check.True(!migrated.Success && migrated.Message.Contains(SettingsName), $"migrate: {migrated.Message}");
        Check.True(!Directory.Exists(ws.In("new-root")), "the migration copied nothing");
    }

    private static void RefusesWhenDiskIsTooSmall()
    {
        using var ws = new Workspace();
        var disk = ws.Session("one", text: "a disk of 20 bytes..");
        var backup = ws.Backup(settings: null);
        ws.FreeBytes = 10;

        var backedUp = Run(ws.Data.BackupAsync(ws.In("backups")));
        Check.True(!backedUp.Success && backedUp.Message.Contains("free space"), $"backup: {backedUp.Message}");
        Check.True(!Directory.Exists(ws.In("backups")), "the backup wrote nothing");

        var migrated = Run(ws.Data.MigrateAsync(ws.In("new-root")));
        Check.True(!migrated.Success && migrated.Message.Contains("free space"), $"migrate: {migrated.Message}");
        Check.True(!Directory.Exists(ws.In("new-root")), "the migration wrote nothing");

        var restored = Run(ws.Data.RestoreAsync(backup));
        Check.True(!restored.Success && restored.Message.Contains("free space"), $"restore: {restored.Message}");
        Check.Equal("a disk of 20 bytes..", File.ReadAllText(disk), "disk after the refused restore");

        // With the free space of the real disk the same migration goes through.
        ws.FreeBytes = null;
        migrated = Run(ws.Data.MigrateAsync(ws.In("new-root")));
        Check.True(migrated.Success, migrated.Message);
        Check.Equal(ws.In("new-root"), ws.Data.ResolveStorageRoot(), "root after the migration");
        Check.Equal(
            "a disk of 20 bytes..",
            File.ReadAllText(Path.Combine(WslcStorageLocations.SessionsDirectory(ws.In("new-root")), "one", Disk)),
            "disk in the new root");
        Check.True(File.Exists(disk), "the old disk stays");
        Check.True(WslcDataManagementService.AvailableBytes(@"\\localhost\wslcc-no-such-share\folder") is null, "a network share that does not answer is not measured");
    }

    private static void FailedBackupLeavesNoFolder()
    {
        using var ws = new Workspace();
        ws.Session("a-copied");
        var inUse = ws.Session("b-in-use");
        var target = Directory.CreateDirectory(ws.In("backups")).FullName;

        DataOperationResult result;
        // As the disk of a running session: it cannot be opened for reading.
        using (new FileStream(inUse, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            result = Run(ws.Data.BackupAsync(target));
        }

        Check.True(!result.Success, "the backup failed");
        Check.Equal(0, Directory.EnumerateFileSystemEntries(target).Count(), "entries left in the backup folder");
    }

    private static void FailedMigrationRemovesItsCopies()
    {
        using var ws = new Workspace();
        ws.Session("a-copied");
        var inUse = ws.Session("b-in-use");
        var target = WslcStorageLocations.SessionsDirectory(ws.In("new-root"));
        var other = Workspace.Put(Path.Combine(target, "already-there", Disk), "disk of another session");

        DataOperationResult result;
        using (new FileStream(inUse, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            result = Run(ws.Data.MigrateAsync(ws.In("new-root")));
        }

        Check.True(!result.Success, "the migration failed");
        Check.Equal("already-there", string.Join(',', Directory.EnumerateDirectories(target).Select(Path.GetFileName)), "folders in the target");
        Check.Equal("disk of another session", File.ReadAllText(other), "the disk that was there");
        Check.Equal(ws.Root, ws.Settings.Read().StoragePath, "storagePath after the failed migration");
    }

    private static void BackupAndRestoreExpandVariables()
    {
        const string Variable = "WSLCC_TEST_FOLDER";
        using var ws = new Workspace();
        var disk = ws.Session("one", text: "disk at the backup");
        var typed = ws.In($"%{Variable}%", "backups");
        Environment.SetEnvironmentVariable(Variable, "expanded");
        try
        {
            var backedUp = Run(ws.Data.BackupAsync(typed));
            Check.True(backedUp.Success, backedUp.Message);
            var backup = Path.GetFileName(Directory.EnumerateDirectories(ws.In("expanded", "backups")).Single());

            File.WriteAllText(disk, "changed after the backup");
            var restored = Run(ws.Data.RestoreAsync(Path.Combine(typed, backup)));
            Check.True(restored.Success, restored.Message);
            Check.Equal("disk at the backup", File.ReadAllText(disk), "disk after the restore");
            Check.Equal(ws.Root, ws.Settings.Read().StoragePath, "storagePath after the restore");
        }
        finally
        {
            Environment.SetEnvironmentVariable(Variable, null);
        }
    }

    private static void MigrateRefusesTargetBelowJunction()
    {
        using var ws = new Workspace();
        ws.Session("one");
        var real = Directory.CreateDirectory(ws.In("real")).FullName;
        var link = ws.In("link");
        CreateJunction(link, real);

        var result = Run(ws.Data.MigrateAsync(Path.Combine(link, "new-root")));
        Check.True(!result.Success, "the migration is refused");
        Check.Equal(link, string.Join('|', result.Details), "the junction is named");
        Check.Equal(0, Directory.EnumerateFileSystemEntries(real).Count(), "entries written through the junction");
        Check.Equal(ws.Root, ws.Settings.Read().StoragePath, "storagePath after the refused migration");
    }

    private static void RestoreRefusesJunction()
    {
        using var ws = new Workspace();
        var elsewhere = Workspace.Put(ws.In("elsewhere", Disk), "disk of another program");
        var link = Path.Combine(Directory.CreateDirectory(ws.Sessions).FullName, "one");
        CreateJunction(link, ws.In("elsewhere"));

        var result = Run(ws.Data.RestoreAsync(ws.Backup(settings: null)));
        Check.True(!result.Success, "the restore is refused");
        Check.Equal(link, string.Join('|', result.Details), "the junction is named");
        Check.Equal("disk of another program", File.ReadAllText(elsewhere), "the file behind the junction");
    }

    private static void TakesVolumeDisks()
    {
        using var ws = new Workspace();
        var disk = ws.Session("one", text: "disk at the backup");
        var volume = ws.Session("one", Path.Combine("volumes", "data.vhdx"), "volume at the backup");
        ws.Session("one", "swap.vhdx", "swap");

        var backedUp = Run(ws.Data.BackupAsync(ws.In("backups")));
        Check.True(backedUp.Success, backedUp.Message);
        var backup = Directory.EnumerateDirectories(ws.In("backups")).Single();
        Check.True(!File.Exists(Path.Combine(backup, "one", "swap.vhdx")), "swap.vhdx is not copied: wslc makes it again");

        File.WriteAllText(disk, "changed");
        File.WriteAllText(volume, "changed");
        var restored = Run(ws.Data.RestoreAsync(backup));
        Check.True(restored.Success, restored.Message);
        Check.Equal("disk at the backup", File.ReadAllText(disk), "disk after the restore");
        Check.Equal("volume at the backup", File.ReadAllText(volume), "volume after the restore");

        var migrated = Run(ws.Data.MigrateAsync(ws.In("new-root")));
        Check.True(migrated.Success, migrated.Message);
        Check.True(migrated.Details[^1].Contains(ws.Sessions), $"the folder that is still needed is named: {migrated.Details[^1]}");
    }

    private static void RefusesSecondOperation()
    {
        using var ws = new Workspace();
        ws.Session("one");
        var orphan = ws.Session("leftover", "notes.txt");
        DataOperationResult? second = null;

        var first = Run(ws.Data.BackupAsync(ws.In("backups"), new OnReport(() => second ??= Run(ws.Data.CleanOrphansAsync()))));
        Check.True(first.Success, first.Message);
        Check.True(second is { Success: false }, "the second operation is refused");
        Check.True(File.Exists(orphan), "the second operation did nothing");
        Check.True(Run(ws.Data.CleanOrphansAsync()).Success, "the next operation runs");
    }

    private static void FailureAfterTheFirstCopyChangesNothing()
    {
        using var ws = new Workspace();
        var first = ws.Session("a", text: "disk a");
        var second = ws.Session("b", text: "disk b");
        var backups = Directory.CreateDirectory(ws.In("backups")).FullName;

        // The second disk is taken when the copy of the first one starts, after the check of the files in use.
        var backedUp = WhileTaken(second, taker => ws.Data.BackupAsync(backups, taker));
        Check.True(!backedUp.Success, "the backup failed");
        Check.Equal(0, Directory.EnumerateFileSystemEntries(backups).Count(), "entries left in the backup folder");

        var migrated = WhileTaken(second, taker => ws.Data.MigrateAsync(ws.In("new-root"), taker));
        Check.True(!migrated.Success, "the migration failed");
        Check.True(!Directory.Exists(ws.In("new-root")), "no folder of the migration stays");
        Check.Equal(ws.Root, ws.Settings.Read().StoragePath, "storagePath after the failed migration");

        var backup = ws.In("backup");
        Workspace.Put(Path.Combine(backup, "a", Disk), "backup of a");
        var source = Workspace.Put(Path.Combine(backup, "b", Disk), "backup of b");
        var restored = WhileTaken(source, taker => ws.Data.RestoreAsync(backup, taker));
        Check.True(!restored.Success, "the restore failed");
        Check.Equal("disk a", File.ReadAllText(first), "the first disk after the failed restore");
        Check.Equal("disk b", File.ReadAllText(second), "the second disk after the failed restore");
        Check.Equal("a,b", string.Join(',', ws.SessionNames()), "session folders");
        Check.Equal(1, Directory.EnumerateFiles(Path.GetDirectoryName(first)!).Count(), "files beside the first disk");

        static DataOperationResult WhileTaken(string path, Func<IProgress<string>, Task<DataOperationResult>> operation)
        {
            FileStream? taken = null;
            try
            {
                return Run(operation(new OnReport(() => taken ??= new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))));
            }
            finally
            {
                taken?.Dispose();
            }
        }
    }

    private static void RestoreRefusesDiskInUse()
    {
        using var ws = new Workspace();
        var disk = ws.Session("one", text: "disk in use");
        var backup = ws.Backup(settings: null);

        DataOperationResult result;
        using (new FileStream(disk, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            result = Run(ws.Data.RestoreAsync(backup));
        }

        Check.True(!result.Success && result.Message.Contains(disk), $"the disk is named: {result.Message}");
        Check.Equal("disk in use", File.ReadAllText(disk), "disk after the refused restore");
    }

    private static void BackupWarnsAboutSettings()
    {
        using var ws = new Workspace();
        ws.Session("one");
        // The reader accepts this layout; a restore could not give it the storagePath of that day.
        File.WriteAllText(ws.Settings.FilePath, $"session: {{storagePath: '{ws.Root}'}}\n");
        var backedUp = Run(ws.Data.BackupAsync(ws.In("backups")));
        Check.True(backedUp.Success, backedUp.Message);
        Check.True(backedUp.Details[^1].Contains("must be fixed"), $"last detail: {backedUp.Details[^1]}");

        Workspace.Put(ws.In("settings-only", SettingsName), "session:\n  cpuCount: 2\n");
        var restored = Run(ws.Data.RestoreAsync(ws.In("settings-only")));
        Check.True(!restored.Success, "a folder without a session is not a backup");
    }

    private static void DefaultInFileWinsOverDatabase()
    {
        using var ws = new Workspace();
        var db = ws.OpenDatabase();
        var service = new WslcSettingsService(new SettingsRepository(db), ws.Settings);
        Run(service.SetSessionOptionsAsync(Run(service.GetSessionOptionsAsync()) with { StoragePath = @"D:\old", CpuCount = "6" }));

        // As a user who undoes the choice by hand.
        File.WriteAllText(ws.Settings.FilePath, "session:\n  storagePath: default\n");
        var options = Run(service.GetSessionOptionsAsync());
        Check.Equal(string.Empty, options.StoragePath, "storagePath that the file resets");
        Check.Equal("6", options.CpuCount, "a key that the file does not have");
        Check.Equal(string.Empty, Run(service.GetSnapshotAsync()).SessionOptions.StoragePath, "the same value in the snapshot");
    }

    private static void LastListingHasNoLimit()
    {
        const int Containers = 130;
        using var ws = new Workspace();
        var snapshots = new ContainerSnapshotRepository(ws.OpenDatabase());
        var older = DateTimeOffset.Now.AddMinutes(-5);
        Run(snapshots.AddRangeAsync([new ContainerSnapshotEntry("gone", "image", "running", null, null, older)]));
        Run(snapshots.AddRangeAsync(Enumerable.Range(0, Containers)
            .Select(i => new ContainerSnapshotEntry($"c{i}", "image", "running", null, null, older.AddMinutes(1)))));

        var running = Run(new WslcHistoryService(new PullHistoryRepository(ws.OpenDatabase()), snapshots).QueryRunningInLastListingAsync());
        Check.Equal(Containers, running.Count, "running containers of the last listing");
        Check.True(!running.Contains("gone"), "an older listing does not count");
    }

    // Progress<T> reports later, on another thread; this one runs the action inside the operation.
    private sealed class OnReport(Action action) : IProgress<string>
    {
        public void Report(string value) => action();
    }

    private static T Run<T>(Task<T> task) => task.GetAwaiter().GetResult();

    private static void Run(Task task) => task.GetAwaiter().GetResult();

    private static T Throws<T>(Action action)
        where T : Exception
    {
        try
        {
            action();
        }
        catch (T expected)
        {
            return expected;
        }

        throw new InvalidOperationException($"{typeof(T).Name} was not thrown");
    }

    // mklink /J needs no privilege; a symbolic link would need administrator rights or the developer mode.
    private static void CreateJunction(string link, string target)
    {
        var start = new ProcessStartInfo(Environment.GetEnvironmentVariable("ComSpec") ?? "cmd.exe", ["/c", "mklink", "/J", link, target])
        {
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        using var process = Process.Start(start) ?? throw new InvalidOperationException("the command shell did not start");
        var output = process.StandardOutput.ReadToEnd() + process.StandardError.ReadToEnd();
        process.WaitForExit();
        Check.True(process.ExitCode == 0, $"mklink /J failed: {output.Trim()}");
    }

    // The storage root, the default root and settings.yaml of one test, all inside one folder that Dispose removes.
    private sealed class Workspace : IDisposable
    {
        public Workspace()
        {
            Folder = Path.Combine(Path.GetTempPath(), "wslcc-data-tests", Guid.NewGuid().ToString("N"));
            Root = Directory.CreateDirectory(In("root")).FullName;
            Settings = new WslcSettingsFileService(In(SettingsName));
            Settings.Write(None with { StoragePath = Root });
            Data = new WslcDataManagementService(
                Settings, DefaultRoot, path => FreeBytes ?? WslcDataManagementService.AvailableBytes(path));
            Check.Equal(Root, Data.ResolveStorageRoot(), "storage root of the test");
        }

        public string Folder { get; }

        public string Root { get; }

        // Stands for %LOCALAPPDATA%: a test that loses its storagePath still works inside its own folder.
        public string DefaultRoot => In("default");

        public string Sessions => WslcStorageLocations.SessionsDirectory(Root);

        public WslcSettingsFileService Settings { get; }

        public WslcDataManagementService Data { get; }

        // Null measures the real disk.
        public long? FreeBytes { get; set; }

        public static string Put(string path, string text)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, text);
            return path;
        }

        public string In(params string[] parts) => Path.Combine([Folder, .. parts]);

        public string Session(string name, string file = Disk, string text = "disk")
            => Put(Path.Combine(Sessions, name, file), text);

        // A backup folder with the session "one" and, when given, a settings.yaml.
        public string Backup(string? settings)
        {
            Put(In("backup", "one", Disk), "disk of the backup");
            if (settings is not null) Put(In("backup", SettingsName), settings);
            return In("backup");
        }

        public IEnumerable<string?> SessionNames()
            => Directory.EnumerateDirectories(Sessions).Select(Path.GetFileName).Order(StringComparer.Ordinal);

        public WslcDatabase OpenDatabase()
        {
            var db = new WslcDatabase(In("wslcc.db"));
            Run(db.InitializeAsync());
            return db;
        }

        public IEnumerable<string?> FileNames() => Directory.EnumerateFiles(Folder).Select(Path.GetFileName);

        // A recursive delete reports "access denied" for a junction, so the junctions go first, each on its own.
        public void Dispose()
        {
            // A closed SQLite connection keeps its file open for the next one.
            SqliteConnection.ClearAllPools();
            foreach (var link in Directory.GetDirectories(Folder, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0 })
                .Where(WslcPathDiagnostics.IsReparsePoint))
                Directory.Delete(link);
            Directory.Delete(Folder, recursive: true);
        }
    }
}
