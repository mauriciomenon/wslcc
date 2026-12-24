using WSLCC.Core.Cli;
using WSLCC.Core.Models;
using WSLCC.Core.Services;
using WSLCC.Data;

/// <summary>Distributions and resource use, with one script in the place of wsl.exe and wslc.exe: no test touches the WSL of the machine.</summary>
internal static class UsageTests
{
    private const string Meminfo = "MemTotal:        4000 kB\nMemFree:          100 kB\nMemAvailable:    3000 kB\n";

    // Writes down each call and answers with the file of the command.
    private const string Program = """
        @echo off
        >>"%~dp0calls.txt" echo %*
        if "%~1"=="--list" type "%~dp0distros.txt"
        if "%~1"=="--distribution" type "%~dp0sample.txt"
        if "%~1"=="--unregister" (echo There is no distribution with that name.& exit /b 1)
        if "%~1"=="--export" >"%~3" echo the export
        if exist "%~dp0slow%~1.txt" ping -n 30 127.0.0.1 >nul
        if "%~2"=="Broken" exit /b 1
        if "%~2"=="--online" type "%~dp0online.txt"
        if "%~1"=="stats" type "%~dp0stats.txt"
        if "%~3"=="list" type "%~dp0sessions.txt"
        if "%~3"=="run" type "%~dp0meminfo.txt"
        if "%~1"=="exec" (echo OCI runtime exec failed: exec: "sh": executable file not found in $PATH 1>&2& exit /b 127)
        exit /b 0
        """;

    public static IEnumerable<(string Name, Action Run)> Tests =>
    [
        ("usage: processes come from two samples of /proc", ProcessesComeFromTwoSamples),
        ("usage: text that is not a sample is an error", RefusesOtherText),
        ("usage: a size of wslc stats becomes bytes", ReadsSizes),
        ("distros: the list of wsl.exe has the default, the state and the disk", ReadsDistroList),
        ("distros: with none registered, wsl.exe is not asked", NoDistroIsNotAnError),
        ("distros: each operation is one command of wsl.exe and one audit record", OperationsAreRecorded),
        ("distros: an export that fails keeps the earlier one", FailedExportKeepsTheEarlierOne),
        ("distros: what Microsoft offers is read below the explanation in the language of Windows", ReadsOnlineList),
        ("usage: the overview joins what runs, the largest first", OverviewJoinsWhatRuns),
        ("usage: the overview starts nothing that is stopped", OverviewStartsNothing),
        ("usage: a container without a shell says so", ContainerWithoutShell),
        ("usage: containers that take too long do not hide the distributions", SlowContainersHideNothing),
        ("usage: containers stay when the memory of their virtual machine cannot be read", UnreadableMemoryKeepsTheRows),
        ("distros: an export that fails or is cancelled leaves no empty file", FailedExportLeavesNoEmptyFile),
        ("distros: a disk at a path that cannot be read has no size", UnreadableDiskPathHasNoSize),
        ("sessions: a listing that fails in any way means the default session", FailedListingMeansDefaultSession),
    ];

    // Long enough for the program to start, far less than it would run.
    private const int ShortLimitMs = 500;

    private static string Stat(int pid, string name, long ticks, long pages, long startedAt = 0)
    {
        var fields = Enumerable.Repeat("0", 40).ToArray();
        fields[19] = startedAt.ToString();
        fields[0] = "S";
        fields[11] = ticks.ToString();
        fields[21] = pages.ToString();
        return $"{pid} ({name}) {string.Join(' ', fields)}\n";
    }

    private static string Sample()
        => "100.00 5.00\n" + Stat(1, "init", 10, 256) + Stat(7, "a (strange) name", 50, 512) + Stat(8, "ends", 5, 1)
            + Stat(12, "old owner of a number", 5, 1)
            + "---\n102.00 5.00\n" + Stat(1, "init", 10, 256) + Stat(7, "a (strange) name", 350, 1024) + Stat(9, "starts", 5, 1)
            + Stat(12, "new owner of a number", 5, 1, startedAt: 9)
            + "---\n" + Meminfo;

    private static void ProcessesComeFromTwoSamples()
    {
        var usage = LinuxProcessSampler.Parse(Sample());
        Check.Equal("1:init,7:a (strange) name", string.Join(',', usage.Processes.Select(p => $"{p.Pid}:{p.Name}")), "processes in both samples");
        Check.Equal(0.0, usage.Processes[0].CpuPercent, "CPU of an idle process");
        // 300 ticks of 10 ms in 2 seconds: one core and a half.
        Check.Equal(150.0, usage.Processes[1].CpuPercent, "CPU of a busy process");
        Check.Equal(1024L * 4096, usage.Processes[1].MemoryBytes, "memory in the second sample");
        Check.Equal((1024L + 256) * 4096, usage.MemoryBytes, "memory of all");
        Check.Equal(new VmMemory(1000 * 1024, 4000 * 1024), usage.Vm, "memory of the virtual machine");
        Check.True(!LinuxProcessSampler.Command[2].Contains('$') && !LinuxProcessSampler.Command[2].Contains('"'), "the script passes through a command line unchanged");
    }

    private static void RefusesOtherText()
    {
        foreach (var text in new[] { "", "sh: not found", "100.00 5.00\n---\n", Sample().Replace("MemAvailable", "Other") })
        {
            var refused = false;
            try { LinuxProcessSampler.Parse(text); }
            catch (InvalidDataException) { refused = true; }
            Check.True(refused, $"refused: '{text}'");
        }
    }

    private static void ReadsSizes()
    {
        Check.Equal(195873996L, ByteSize.Parse("186.8MiB "), "MiB");
        Check.Equal(2L * 1024 * 1024 * 1024, ByteSize.Parse("2GiB"), "GiB");
        Check.Equal(512L, ByteSize.Parse("512B"), "bytes");
        Check.Equal(0L, ByteSize.Parse("-"), "no size");
    }

    private static void ReadsDistroList()
    {
        using var ws = new Workspace();
        File.WriteAllText(ws.In("ext4.vhdx"), "a disk");
        ws.Disks["Debian"] = ws.In("ext4.vhdx");
        ws.Disks["Old"] = ws.In("folder-of-wsl-1");
        ws.Disks["Gone"] = ws.In("missing", "ext4.vhdx");

        var distros = Run(ws.Distros.ListAsync());
        Check.Equal("Debian,Old,Gone", string.Join(',', distros.Select(d => d.Name)), "names");
        Check.Equal(new WslDistro("Debian", "Running", 2, true, ws.In("ext4.vhdx"), 6), distros[0], "the default distribution");
        Check.True(distros[0].IsRunning && !distros[1].IsRunning, "states");
        Check.True(distros[1].DiskPath is null, "WSL 1 has no disk file");
        Check.Equal(0L, distros[2].DiskBytes, "a disk that is not there");
    }

    private static void NoDistroIsNotAnError()
    {
        using var ws = new Workspace();
        Check.Equal(0, Run(ws.Distros.ListAsync()).Count, "distributions");
        Check.Equal(string.Empty, ws.Calls(), "calls");
    }

    private static void OperationsAreRecorded()
    {
        using var ws = new Workspace();
        ws.Distros.TerminateAsync("Debian").GetAwaiter().GetResult();
        ws.Distros.SetDefaultAsync("Debian").GetAwaiter().GetResult();
        ws.Distros.CompactAsync("Debian").GetAwaiter().GetResult();
        ws.Distros.ExportAsync("Debian", ws.In("copy.tar")).GetAwaiter().GetResult();
        ws.Distros.ExportAsync("Debian", ws.In("copy.VHDX")).GetAwaiter().GetResult();
        ws.Distros.InstallAsync("Ubuntu", null).GetAwaiter().GetResult();
        ws.Distros.InstallAsync("Ubuntu", "work").GetAwaiter().GetResult();
        ws.Distros.ImportAsync("two", ws.In("new", "two"), "copy.tar").GetAwaiter().GetResult();
        ws.Distros.ImportAsync("two", ws.In("new", "two"), "copy.vhdx").GetAwaiter().GetResult();
        Check.Equal(
            "--terminate Debian|--set-default Debian|--manage Debian --compact|--export Debian <>copy.partial.tar"
                + "|--export Debian <>copy.partial.VHDX --format vhd|--install Ubuntu --no-launch|--install Ubuntu --no-launch --name work"
                + @"|--import two <>new\two copy.tar|--import two <>new\two copy.vhdx --vhd",
            ws.Calls().Replace(ws.In() + Path.DirectorySeparatorChar, "<>"), "commands");
        Check.True(Directory.Exists(ws.In("new")) && !Directory.Exists(ws.In("new", "two")), "wsl.exe makes the last folder itself");

        var message = string.Empty;
        try { ws.Distros.UnregisterAsync("Nothing").GetAwaiter().GetResult(); }
        catch (WslcCliException ex) { message = ex.Message; }
        Check.True(message.Contains("no distribution"), $"what wsl.exe wrote: {message}");
        Check.Equal(
            "terminate:True,set-default:True,compact:True,export:True,export:True,install:True,install:True,import:True,import:True,unregister:False",
            string.Join(',', ws.Audit.Records), "audit records");
    }

    private static void FailedExportKeepsTheEarlierOne()
    {
        using var ws = new Workspace();
        var target = ws.In("copy.tar");
        File.WriteAllText(target, "the export of yesterday");

        var failed = false;
        try { ws.Distros.ExportAsync("Broken", target).GetAwaiter().GetResult(); }
        catch (WslcCliException) { failed = true; }
        Check.True(failed, "the failure reaches the caller");
        Check.Equal("the export of yesterday", File.ReadAllText(target), "the earlier export");
        Check.Equal(1, Directory.GetFiles(ws.In(), "copy*").Length, "no partial file stays");

        ws.Distros.ExportAsync("Debian", target).GetAwaiter().GetResult();
        Check.Equal("the export", File.ReadAllText(target).Trim(), "the new export");
        Check.Equal(1, Directory.GetFiles(ws.In(), "copy*").Length, "no partial file stays after a complete export");
    }

    private static void ReadsOnlineList()
    {
        using var ws = new Workspace();
        File.WriteAllText(ws.In("online.txt"),
            "A seguir esta uma lista de distribuicoes validas.\nInstale usando 'wsl.exe --install <Distro>'.\n\n"
                + "NAME               FRIENDLY NAME\nUbuntu-24.04       Ubuntu 24.04 LTS\narchlinux          Arch Linux\n");
        Check.Equal(
            "Ubuntu-24.04=Ubuntu 24.04 LTS,archlinux=Arch Linux",
            string.Join(',', Run(ws.Distros.ListOnlineAsync()).Select(distro => $"{distro.Name}={distro}")), "distributions");
        Check.Equal(0, WslDistroService.ParseOnlineList("no list at all").Count, "text without the titles");
    }

    private static void OverviewJoinsWhatRuns()
    {
        using var ws = new Workspace();
        ws.Disks["Debian"] = ws.In("ext4.vhdx");
        File.WriteAllText(ws.In("sessions.txt"), "Id  Pid  Name\n1   6912  wslc-cli\n");

        var overview = Run(ws.Usage.GetOverviewAsync());
        Check.Equal(null, overview.Error, "error");
        Check.Equal("web:True:1.5,Debian:False:150", string.Join(',', overview.Rows.Select(
            row => FormattableString.Invariant($"{row.Name}:{row.IsContainer}:{row.CpuPercent}"))), "rows");
        Check.Equal(ByteSize.Parse("186.8MiB"), overview.Rows[0].MemoryBytes, "memory of the container");
        Check.Equal(new VmMemory(1000 * 1024, 4000 * 1024), overview.Distros, "virtual machine of WSL");
        Check.Equal(new VmMemory(1000 * 1024, 4000 * 1024), overview.Containers, "virtual machine of wslc");
    }

    private static void OverviewStartsNothing()
    {
        using var ws = new Workspace();
        ws.Disks["Old"] = ws.In("folder-of-wsl-1");
        File.WriteAllText(ws.In("distros.txt"), "  NAME    STATE    VERSION\n* Old     Stopped  2\n");

        var overview = Run(ws.Usage.GetOverviewAsync());
        Check.True(overview is { Rows.Count: 0, Distros: null, Containers: null, Error: null }, "nothing to show");
        Check.Equal("--list --verbose|system session list", string.Join('|', ws.Calls().Split('|').Order(StringComparer.Ordinal)), "only the two lists were read");
    }

    private static void ContainerWithoutShell()
    {
        using var ws = new Workspace();
        var message = string.Empty;
        try { Run(ws.Usage.GetContainerUsageAsync("hello")); }
        catch (WslcCliException ex) { message = ex.Message; }
        Check.Equal(CoreText("Usage.NoShell", "hello"), message, "message");
    }

    private static void SlowContainersHideNothing()
    {
        using var ws = new Workspace(ShortLimitMs);
        ws.Disks["Debian"] = ws.In("ext4.vhdx");
        File.WriteAllText(ws.In("sessions.txt"), "Id  Pid  Name\n1   6912  wslc-cli\n");
        File.WriteAllText(ws.In("slowstats.txt"), string.Empty);

        var overview = Run(ws.Usage.GetOverviewAsync());
        Check.Equal("Debian", string.Join(',', overview.Rows.Select(row => row.Name)), "rows");
        Check.Equal(CoreText("Usage.TimedOut"), overview.Error, "error");
        Check.Equal(new VmMemory(1000 * 1024, 4000 * 1024), overview.Containers, "virtual machine of wslc");

        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        var threw = false;
        try { Run(ws.Usage.GetOverviewAsync(cancelled.Token)); }
        catch (OperationCanceledException) { threw = true; }
        Check.True(threw, "a cancellation of the caller is not a failure of one part");
    }

    private static void UnreadableMemoryKeepsTheRows()
    {
        using var ws = new Workspace();
        File.WriteAllText(ws.In("sessions.txt"), "Id  Pid  Name\n1   6912  wslc-cli\n");
        File.WriteAllText(ws.In("meminfo.txt"), "cat: not found\n");

        var overview = Run(ws.Usage.GetOverviewAsync());
        Check.Equal("web", string.Join(',', overview.Rows.Select(row => row.Name)), "rows");
        Check.True(overview.Containers is null, "no memory of the virtual machine");
        Check.Equal(CoreText("Usage.Unreadable"), overview.Error, "error");
    }

    private static void FailedExportLeavesNoEmptyFile()
    {
        using var ws = new Workspace();
        var target = ws.In("copy.tar");

        // The dialog that asks where to save makes the file.
        File.WriteAllText(target, string.Empty);
        var failed = false;
        try { ws.Distros.ExportAsync("Broken", target).GetAwaiter().GetResult(); }
        catch (WslcCliException) { failed = true; }
        Check.True(failed, "the failure reaches the caller");
        Check.Equal(0, Directory.GetFiles(ws.In(), "copy*").Length, "files after an export that failed");

        File.WriteAllText(target, string.Empty);
        File.WriteAllText(ws.In("slow--export.txt"), string.Empty);
        using var cancel = new CancellationTokenSource(ShortLimitMs);
        var cancelled = false;
        try { ws.Distros.ExportAsync("Debian", target, ct: cancel.Token).GetAwaiter().GetResult(); }
        catch (OperationCanceledException) { cancelled = true; }
        Check.True(cancelled, "the cancellation reaches the caller");
        Check.Equal(0, Directory.GetFiles(ws.In(), "copy*").Length, "files after a cancelled export");
    }

    private static void UnreadableDiskPathHasNoSize()
    {
        var disks = new Dictionary<string, string> { ["Debian"] = "D:\\bad\0path\\ext4.vhdx" };
        var distros = WslDistroService.ParseList("  NAME      STATE      VERSION\n* Debian    Running    2\n  Other     Stopped    2\n", disks);
        Check.Equal("Debian:0,Other:0", string.Join(',', distros.Select(distro => $"{distro.Name}:{distro.DiskBytes}")), "distributions");
    }

    private static void FailedListingMeansDefaultSession()
    {
        using var ws = new Workspace();
        // Windows cannot start a text file: that is not a failure that wslc reports.
        var system = new WslcSystemService(new WslcRunner(ws.In("distros.txt")), null!, null!, ws.Audit);
        Check.Equal(null, Run(system.FindSessionAsync("mine")), "session");
    }

    private static string CoreText(string key, params object[] args) => WSLCC.Core.CoreText.Get(key, args);

    private static T Run<T>(Task<T> task) => task.GetAwaiter().GetResult();

    private sealed class Workspace : IDisposable
    {
        private readonly string _folder = Directory.CreateTempSubdirectory("wslcc-usage-").FullName;

        public Workspace(int statsLimitMs = 5000)
        {
            File.WriteAllText(In("wsl.cmd"), Program.ReplaceLineEndings("\r\n"));
            File.WriteAllText(In("distros.txt"), "  NAME      STATE           VERSION\n* Debian    Running         2\n  Old       Stopped         1\n  Gone      Stopped         2\n");
            File.WriteAllText(In("sample.txt"), Sample());
            File.WriteAllText(In("meminfo.txt"), Meminfo);
            File.WriteAllText(In("sessions.txt"), "Id  Pid  Name\n");
            File.WriteAllText(In("stats.txt"), """{"CPUPerc":"1.50%","MemPerc":"1.18%","MemUsage":"186.8MiB / 15.4GiB","Name":"web","PIDs":48}""");

            var program = new WslcRunner(In("wsl.cmd"));
            Distros = new WslDistroService(program, Audit) { ReadDisks = () => Disks };
            Usage = new WslcUsageService(
                program,
                new WslcSystemService(program, program, null!, Audit),
                new WslcContainerService(program, null!, null!, null!) { StatsLimit = TimeSpan.FromMilliseconds(statsLimitMs) },
                Distros);
        }

        public Dictionary<string, string> Disks { get; } = new(StringComparer.OrdinalIgnoreCase);

        public RecordingAudit Audit { get; } = new();

        public WslDistroService Distros { get; }

        public WslcUsageService Usage { get; }

        public string In(params string[] parts) => Path.Combine([_folder, .. parts]);

        public string Calls() => File.Exists(In("calls.txt")) ? string.Join('|', File.ReadAllLines(In("calls.txt")).Select(line => line.Trim())) : string.Empty;

        public void Dispose() => Directory.Delete(_folder, recursive: true);
    }

    private sealed class RecordingAudit : IWslcAuditService
    {
        public List<string> Records { get; } = [];

        public Task RecordAsync(string category, string action, string? detail, bool success, string? message = null, long? durationMs = null)
        {
            Records.Add($"{action}:{success}");
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<AuditLogEntry>> QueryAsync(int limit = 200) => throw new NotSupportedException();

        public Task<long> CountAsync() => throw new NotSupportedException();

        public Task ClearAsync() => throw new NotSupportedException();
    }
}
