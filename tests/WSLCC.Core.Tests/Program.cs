using System.Reflection;
using WSLCC.Core.Cli;
using WSLCC.Core.Models;
using WSLCC.Core.Services;
using WSLCC.Data;

// Each test throws when its contract is broken. The process exits with 1 when any test fails.
// With --live the run adds the tests that call the wslc installed on this machine (read-only commands,
// but they start the WSL container session when it is stopped). CI has no wslc and never passes --live.
const string LiveSwitch = "--live";

// With --live-distro the run adds one test that installs a small distribution of WSL under a name of its own, uses every
// operation of the WSL page on it and removes it. It downloads from Microsoft and takes some minutes.
const string LiveDistroSwitch = "--live-distro";

if (args.Contains(ProcessTests.HoldSwitch)) return ProcessTests.HoldHandles();

// Several tests hold a file for as long as the operation takes: it must give up soon.
HeldFile.Patience = TimeSpan.FromMilliseconds(300);

List<(string Name, Action Run)> tests =
[
    ("events: a JSON line becomes type, action, target, time and attributes", EventTests.ParsesJsonLine),
    ("events: a table line keeps a value that holds commas and parentheses", EventTests.ParsesTableLineWithListValue),
    ("events: both formats give the same instant", EventTests.BothFormatsGiveTheSameInstant),
    ("events: the row shows the name and hides labels", EventTests.RowShowsNameAndHidesLabels),
    ("events: text that is not an event is ignored", EventTests.IgnoresTextThatIsNotAnEvent),
    ("events: a time that is not a number leaves the event without a time", EventTests.KeepsEventWhenTimeIsNotANumber),
    ("events: an action with its own text ends where the target starts", EventTests.ParsesTableActionWithText),
    ("runner: a non-zero exit code is a failure in any language", RunnerTests.NonZeroExitCodeIsFailure),
    ("runner: the error code is found without the translated label", RunnerTests.FindsErrorCodeWithoutLabel),
    ("runner: a lower-case name on the error stream is not an error code", RunnerTests.LowerCaseNameIsNotAnErrorCode),
    ("runner: access denied is not the network, and a missing container is not a missing wslc", RunnerTests.TellsCausesApart),
    ("runner: a code in parts is read whole, and a code of wslc wins over the labelled one", RunnerTests.ReadsLabelledCodes),
    ("runner: a name with a number after E_ is not an error code", RunnerTests.NameWithNumberIsNotAnErrorCode),
    ("process: a non-zero exit code throws, also with nothing on the error stream", ProcessTests.NonZeroExitCodeThrows),
    ("process: a probe returns the output whatever the exit code", ProcessTests.ProbeReturnsOutput),
    ("process: the lines of both streams and the exit code reach the caller", ProcessTests.StreamsLinesAndExitCode),
    ("process: an exception of a line callback reaches the caller", ProcessTests.CallbackExceptionReachesCaller),
    ("process: a cancelled stream stops the program", ProcessTests.CancelStopsTheProgram),
    ("process: a cancelled program has ended when its caller is back", ProcessTests.CancelWaitsForTheEnd),
    ("process: a program in a folder that does not exist is not found", ProcessTests.MissingFolderIsNotFound),
    ("process: an error at the start of a long stream is a failure", ProcessTests.EarlyErrorIsKept),
    ("history: only the last listing says which containers were running", HistoryTests.OnlyTheLastListingCounts),
    ("images: an image without a repository is named by its ID", ImageTests.ImageWithoutRepositoryIsNamedByItsId),
    ("logs: the two streams merge in the order of their timestamps", LogTests.MergesStreamsByTime),
    ("logs: the timestamps stay only when they were asked for", LogTests.KeepsTimestampsOnlyWhenAsked),
    ("batch: a burst costs one delivery and keeps the order", BatchTests.BurstCostsOneDelivery),
    ("batch: a closed batch drops what arrives late", BatchTests.ClosedBatchDropsLateItems),
    ("batch: the batch is delivered on the context of its creator", BatchTests.DeliversOnTheContextOfItsCreator),
    ("batch: items reported from several threads arrive once and in order", BatchTests.KeepsEveryItemFromSeveralThreads),
];

// A test class in another file of this project adds its tests by declaring
// public static IEnumerable<(string Name, Action Run)> Tests.
foreach (var type in typeof(Check).Assembly.GetTypes())
{
    var declared = type.GetProperty("Tests", BindingFlags.Public | BindingFlags.Static)?.GetValue(null);
    if (declared is IEnumerable<(string Name, Action Run)> group) tests.AddRange(group);
}

if (args.Contains(LiveSwitch))
{
    tests.Add(("live: a failed command throws, with the wslc error code", LiveTests.FailedCommandThrows));
    tests.Add(("live: the events of the last week are read", LiveTests.ReadsEvents));
    tests.Add(("live: a bad time filter reports the wslc message", LiveTests.BadTimeFilterThrows));
    tests.Add(("live: the logs of a missing container throw", LiveTests.LogsOfMissingContainerThrow));
    tests.Add(("live: what runs now is measured, and nothing is started", LiveTests.MeasuresWhatRuns));
}

if (args.Contains(LiveDistroSwitch))
    tests.Add(("live: a distribution is installed, measured, stopped, exported, imported, compacted and removed", LiveTests.DistroLifecycle));

var failed = 0;
foreach (var (name, run) in tests)
{
    try
    {
        run();
        Console.WriteLine($"ok    {name}");
    }
    catch (Exception ex)
    {
        failed++;
        Console.WriteLine($"FAIL  {name}: {ex.Message}");
    }
}

Console.WriteLine($"{tests.Count - failed} passed, {failed} failed");
return failed == 0 ? 0 : 1;

internal static class Check
{
    public static void Equal<T>(T expected, T actual, string what)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new InvalidOperationException($"{what}: expected '{expected}', got '{actual}'");
    }

    public static void True(bool condition, string what)
    {
        if (!condition) throw new InvalidOperationException(what);
    }
}

internal static class EventTests
{
    private const string ContainerId = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";
    private const string NetworkId = "fedcba9876543210fedcba9876543210fedcba9876543210fedcba9876543210";

    // 2026-12-23T18:12:06.254666818Z
    private const string StartJson =
        "{\"Action\":\"start\",\"Actor\":{\"Attributes\":{\"image\":\"web:latest\",\"name\":\"web-1\","
        + "\"org.opencontainers.image.title\":\"Web\"},\"ID\":\"" + ContainerId + "\"},\"Type\":\"container\","
        + "\"scope\":\"local\",\"time\":1798049526,\"timeNano\":1798049526254666818}";

    private const string StartTable =
        "2026-12-23T15:12:06.254666818-03:00 container start " + ContainerId
        + " (image=web:latest, name=web-1, org.opencontainers.image.authors=Jane Doe <jane@example.org> (@jane),"
        + " John Roe <john@example.org> (@john), org.opencontainers.image.title=Web)";

    private const string ConnectTable =
        "2026-12-23T15:11:45.878589847-03:00 network connect " + NetworkId
        + " (container=" + ContainerId + ", name=bridge, type=bridge)";

    public static void ParsesJsonLine()
    {
        var entry = WslcEventEntry.TryParse(StartJson) ?? throw new InvalidOperationException("line not parsed");
        Check.Equal("container", entry.Type, "type");
        Check.Equal("start", entry.Action, "action");
        Check.Equal(ContainerId, entry.Target, "target");
        Check.Equal(3, entry.Attributes.Count, "attribute count");
        Check.Equal("web:latest", entry.GetAttribute("image"), "image");
        Check.Equal(new DateTimeOffset(2026, 12, 23, 18, 12, 6, TimeSpan.Zero).AddTicks(2546668), entry.Time, "time");
    }

    public static void ParsesTableLineWithListValue()
    {
        var entry = WslcEventEntry.TryParse(StartTable) ?? throw new InvalidOperationException("line not parsed");
        Check.Equal("container", entry.Type, "type");
        Check.Equal("start", entry.Action, "action");
        Check.Equal(ContainerId, entry.Target, "target");
        Check.Equal(4, entry.Attributes.Count, "attribute count");
        Check.Equal(
            "Jane Doe <jane@example.org> (@jane), John Roe <john@example.org> (@john)",
            entry.GetAttribute("org.opencontainers.image.authors"),
            "authors");
        Check.Equal("Web", entry.GetAttribute("org.opencontainers.image.title"), "title");
    }

    public static void BothFormatsGiveTheSameInstant()
    {
        var fromJson = WslcEventEntry.TryParse(StartJson)!.Time;
        var fromTable = WslcEventEntry.TryParse(StartTable)!.Time;
        Check.True(fromJson.HasValue && fromTable.HasValue, "both lines have a time");
        Check.Equal(fromJson!.Value.UtcTicks, fromTable!.Value.UtcTicks, "instant");
    }

    public static void RowShowsNameAndHidesLabels()
    {
        var start = WslcEventEntry.TryParse(StartTable)!;
        Check.Equal("web-1", start.Subject, "subject of a named container");
        Check.Equal("image=web:latest", start.Details, "details without name and labels");

        var connect = WslcEventEntry.TryParse(ConnectTable)!;
        Check.Equal("bridge", connect.Subject, "subject of a network");
        Check.Equal($"container={ContainerId[..12]}, type=bridge", connect.Details, "details with a short ID");

        var unnamed = new WslcEventEntry(null, "container", "die", ContainerId, []);
        Check.Equal(ContainerId[..12], unnamed.Subject, "subject without a name");
        Check.Equal(string.Empty, unnamed.TimeText, "time text without a time");
    }

    public static void IgnoresTextThatIsNotAnEvent()
    {
        Check.True(WslcEventEntry.TryParse(string.Empty) is null, "empty line");
        Check.True(WslcEventEntry.TryParse("Uso:  wslc events [opcoes]") is null, "usage text");
        Check.True(WslcEventEntry.TryParse("Valor de opcao since invalido: 'x'.") is null, "error text");
        Check.True(WslcEventEntry.TryParse("{\"not\":\"an event\"}") is null, "JSON without type and action");
        Check.True(WslcEventEntry.TryParse("{broken") is null, "broken JSON");
    }

    public static void KeepsEventWhenTimeIsNotANumber()
    {
        var entry = WslcEventEntry.TryParse("{\"Type\":\"container\",\"Action\":\"die\",\"time\":\"x\",\"timeNano\":\"y\"}")
            ?? throw new InvalidOperationException("line not parsed");
        Check.Equal("die", entry.Action, "action");
        Check.True(entry.Time is null, "no time");

        var outOfRange = WslcEventEntry.TryParse("{\"Type\":\"container\",\"Action\":\"die\",\"time\":9223372036854775807}")
            ?? throw new InvalidOperationException("line with a time out of range not parsed");
        Check.True(outOfRange.Time is null, "no time for seconds out of range");
    }

    public static void ParsesTableActionWithText()
    {
        var entry = WslcEventEntry.TryParse(
            "2026-12-23T15:12:06.254666818-03:00 container exec_create: sh -c ls " + ContainerId + " (name=web-1)")
            ?? throw new InvalidOperationException("line not parsed");
        Check.Equal("container", entry.Type, "type");
        Check.Equal("exec_create: sh -c ls", entry.Action, "action");
        Check.Equal(ContainerId, entry.Target, "target");
        Check.Equal("web-1", entry.GetAttribute("name"), "name");
    }
}

internal static class RunnerTests
{
    // wslc on a Portuguese Windows: no "error:", no "Error code".
    private const string PortugueseFailure =
        "Conteiner 'web-1' nao encontrado.\nCodigo de erro: WSLC_E_CONTAINER_NOT_FOUND";

    public static void NonZeroExitCodeIsFailure()
    {
        Check.True(WslcRunner.IsFailure(1, PortugueseFailure), "exit code 1 with translated text");
        Check.True(WslcRunner.IsFailure(1, string.Empty), "exit code 1 without text");
        Check.True(!WslcRunner.IsFailure(0, string.Empty), "exit code 0 and nothing on the error stream");
        Check.True(WslcRunner.IsFailure(0, "Error code: Wsl/Service/E_FAIL"), "exit code 0 with an error on the error stream");
    }

    public static void FindsErrorCodeWithoutLabel()
    {
        Check.Equal("WSLC_E_CONTAINER_NOT_FOUND", WslcErrorText.ExtractCode(PortugueseFailure), "translated label");
        Check.Equal("WSLC_E_IMAGE_NOT_FOUND", WslcErrorText.ExtractCode("Error code: WSLC_E_IMAGE_NOT_FOUND"), "English label");
        Check.True(WslcErrorText.ExtractCode("no code here") is null, "text without a code");
        Check.Equal("wslc exit code 3", WslcRunner.CreateFailure(3, " ").Message, "message when wslc printed nothing");
    }

    public static void LowerCaseNameIsNotAnErrorCode()
    {
        Check.True(!WslcRunner.IsFailure(0, "pulling acme/e_shop"), "a progress line with the name e_shop");
        Check.True(WslcRunner.IsFailure(0, "E_FAIL"), "an HRESULT name alone on the error stream");
        Check.True(!WslcRunner.IsFailure(0, "stopping NODE_E_1"), "a container named NODE_E_1");
        Check.True(!WslcRunner.IsFailure(0, "stopping E_FOO_BAR"), "a container named E_FOO_BAR");
        Check.Equal("WSLC_E_X", WslcErrorText.ExtractCode("E_FAIL: WSLC_E_X"), "the code of wslc beside an HRESULT");
        Check.True(WslcRunner.IsFailure(0, "Codigo de erro: WSLC_E_IMAGE_NOT_FOUND"), "a wslc code after a translated label");
        Check.Equal(
            "WSLC_E_CONTAINER_NOT_FOUND",
            WslcErrorText.ExtractCode("NODE_E_1 nao encontrado. WSLC_E_CONTAINER_NOT_FOUND"),
            "code of a message that also has the name NODE_E_1");
    }

    public static void TellsCausesApart()
    {
        Check.True(!WslcErrorText.MayBeNetwork("拒绝访问。"), "access denied is not the network");
        foreach (var refused in new[] { "由于目标计算机积极拒绝，无法连接。", "连接被拒绝", "服务器拒绝连接", "connection refused" })
            Check.True(WslcErrorText.MayBeNetwork(refused), $"a refused connection: {refused}");

        Check.True(!WslcErrorText.IsWslcMissing("Container 'web-1' not found."), "a container that is missing");
        Check.True(WslcErrorText.IsWslcMissing("bash: wslc: command not found"), "a command that is missing");
        foreach (var table in new[] { WSLCC.Core.CoreStrings.Zh, WSLCC.Core.CoreStrings.En, WSLCC.Core.CoreStrings.PtBr })
            Check.True(WslcErrorText.IsWslcMissing(table["Runner.NotFound"]), $"the text of this app: {table["Runner.NotFound"]}");
    }

    public static void ReadsLabelledCodes()
    {
        Check.Equal("Wsl/Service/E_FAIL", WslcErrorText.ExtractCode("Error code: Wsl/Service/E_FAIL"), "a code in parts");
        Check.Equal(
            "WSLC_E_CONTAINER_NOT_FOUND",
            WslcErrorText.ExtractCode("Error code: Wsl/E_FAIL\nWSLC_E_CONTAINER_NOT_FOUND"),
            "the code of wslc after another labelled one");
        Check.Equal(
            "WSLC_E_IMAGE_NOT_FOUND",
            WslcErrorText.ExtractCode("WSLC_E_NAME not found. Error code: WSLC_E_IMAGE_NOT_FOUND"),
            "of two codes of wslc, the labelled one");
    }

    public static void NameWithNumberIsNotAnErrorCode()
        => Check.Equal(null, WslcErrorText.ExtractCode("NODE_E_1 nao encontrado."), "a message whose only candidate is a name");
}

/// <summary>The process code of the runner, with cmd.exe and ping.exe in the place of wslc: CI has no wslc.</summary>
internal static class ProcessTests
{
    private const string Ping = "ping.exe";
    private const int ExitCode = 3;
    private static readonly TimeSpan CancelAfter = TimeSpan.FromMilliseconds(300);
    private static readonly TimeSpan StopLimit = TimeSpan.FromSeconds(10);

    // ping would run for 60 seconds; the test passes only when the cancellation stops it.
    private static readonly string[] LongPing = ["-n", "60", "127.0.0.1"];

    public const string HoldSwitch = "--hold-handles";
    private const int HeldHandles = 400_000;

    private static WslcRunner Shell() => new(Environment.GetEnvironmentVariable("ComSpec") ?? "cmd.exe");

    public static void NonZeroExitCodeThrows()
    {
        try
        {
            Shell().RunAsync(["/c", $"exit {ExitCode}"]).GetAwaiter().GetResult();
        }
        catch (WslcCliException ex)
        {
            Check.Equal($"wslc exit code {ExitCode}", ex.Message, "message");
            return;
        }
        throw new InvalidOperationException("exit code 3 did not throw");
    }

    public static void ProbeReturnsOutput()
    {
        var output = Shell().RunAsync(
            ["/c", $"echo probed& exit {ExitCode}"], new WslcRunner.RunOptions(CheckOutputForErrors: false))
            .GetAwaiter().GetResult();
        Check.Equal("probed", output.Trim(), "output of the probe");
    }

    public static void StreamsLinesAndExitCode()
    {
        var output = new List<string>();
        var error = new List<string>();
        var exitCode = Shell().StreamLinesAsync(
            ["/c", $"echo one& echo two& echo bad 1>&2& exit {ExitCode}"],
            line => { lock (output) output.Add(line.Trim()); },
            line => { lock (error) error.Add(line.Trim()); })
            .GetAwaiter().GetResult();
        Check.Equal(ExitCode, exitCode, "exit code");
        Check.Equal("one,two", string.Join(',', output), "lines of the standard output");
        Check.Equal("bad", string.Join(',', error), "lines of the error stream");
    }

    public static void CallbackExceptionReachesCaller()
    {
        var thrown = new InvalidOperationException("from the callback");
        try
        {
            Shell().StreamLinesAsync(["/c", "echo one"], _ => throw thrown, _ => { }).GetAwaiter().GetResult();
        }
        catch (InvalidOperationException ex)
        {
            Check.True(ReferenceEquals(thrown, ex), "the caller gets the exception of the callback");
            return;
        }
        throw new InvalidOperationException("the exception of the callback was lost");
    }

    public static void CancelStopsTheProgram()
    {
        var before = RunningPings();
        using var cancel = new CancellationTokenSource(CancelAfter);
        var started = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            new WslcRunner(Ping).StreamLinesAsync(LongPing, _ => { }, _ => { }, cancel.Token).GetAwaiter().GetResult();
        }
        catch (OperationCanceledException)
        {
            Check.True(started.Elapsed < StopLimit, $"stopped after {started.Elapsed.TotalSeconds:F1} s");
            // The caller is back; the program itself must end too, and not run on without anyone reading it.
            while (RunningPings().Except(before).Any())
            {
                Check.True(started.Elapsed < StopLimit, "ping still runs after the cancellation");
                Thread.Sleep(50);
            }
            return;
        }
        throw new InvalidOperationException("the cancelled stream ended without an OperationCanceledException");
    }

    /// <summary>This program in the place of one that Windows needs a moment to end, because of all it has open.</summary>
    public static int HoldHandles()
    {
        var handles = Enumerable.Range(0, HeldHandles).Select(_ => new EventWaitHandle(false, EventResetMode.ManualReset)).ToList();
        Thread.Sleep(StopLimit);
        GC.KeepAlive(handles);
        return 0;
    }

    public static void CancelWaitsForTheEnd()
    {
        WaitsForTheEnd((runner, ct) => runner.RunAsync([HoldSwitch], ct: ct));
        WaitsForTheEnd((runner, ct) => runner.StreamLinesAsync([HoldSwitch], _ => { }, _ => { }, ct));

        static void WaitsForTheEnd(Func<WslcRunner, CancellationToken, Task> run)
        {
            var program = Environment.ProcessPath!;
            using var cancel = new CancellationTokenSource();
            var running = run(new WslcRunner(program), cancel.Token);
            var started = System.Diagnostics.Stopwatch.StartNew();
            System.Diagnostics.Process? holder;
            while ((holder = Array.Find(
                System.Diagnostics.Process.GetProcessesByName(Path.GetFileNameWithoutExtension(program)),
                process => process.HandleCount > HeldHandles)) is null)
                Check.True(started.Elapsed < StopLimit, "the program did not start");

            cancel.Cancel();
            var cancelled = false;
            try { running.GetAwaiter().GetResult(); }
            catch (OperationCanceledException) { cancelled = true; }
            // Not HasExited: that is true as soon as Windows accepts the kill.
            Check.True(cancelled && holder.WaitForExit(0), "the program has ended when the caller gets the cancellation");
        }
    }

    public static void MissingFolderIsNotFound()
    {
        var missing = Path.Combine(Path.GetTempPath(), "wslcc-no-such-folder", "wslc.exe");
        IsNotFound(missing);

        // Windows says "file not found" for the path itself, and "path not found" for a link that leads to it.
        var link = Path.Combine(Path.GetTempPath(), $"wslcc-link-{Guid.NewGuid():N}.exe");
        try
        {
            File.CreateSymbolicLink(link, missing);
        }
        catch (IOException ex)
        {
            Console.WriteLine($"      the case of the link did not run: {ex.Message}");
            return;
        }

        try { IsNotFound(link); }
        finally { File.Delete(link); }

        static void IsNotFound(string program)
        {
            var message = string.Empty;
            try { new WslcRunner(program).RunAsync([]).GetAwaiter().GetResult(); }
            catch (WslcCliException ex) { message = ex.Message; }
            Check.Equal(WSLCC.Core.CoreText.Get("Runner.NotFound", program), message, "message");
        }
    }

    private static HashSet<int> RunningPings()
        => [.. System.Diagnostics.Process.GetProcessesByName(Path.GetFileNameWithoutExtension(Ping)).Select(process => process.Id)];

    public static void EarlyErrorIsKept()
    {
        // More text than the runner keeps of a stream, all on the error stream, and exit code 0.
        const string Noise = "for /L %i in (1,1,2000) do @echo line %i of the progress of a long pull 1>&2";
        var lines = 0;
        try
        {
            Shell().RunStreamingAsync(["/c", $"echo WSLC_E_IMAGE_NOT_FOUND 1>&2& {Noise}"], new Counter(() => Interlocked.Increment(ref lines)))
                .GetAwaiter().GetResult();
        }
        catch (WslcCliException ex)
        {
            Check.Equal("WSLC_E_IMAGE_NOT_FOUND", ex.WslcErrorCode, "error code");
            Check.Equal(2001, lines, "lines reported");
            return;
        }
        throw new InvalidOperationException("the error at the start of the stream was lost");
    }

    private sealed class Counter(Action count) : IProgress<string>
    {
        public void Report(string value) => count();
    }
}

internal static class HistoryTests
{
    public static void OnlyTheLastListingCounts()
    {
        var older = new DateTimeOffset(2026, 12, 23, 10, 0, 0, TimeSpan.Zero);
        var newer = older.AddMinutes(5);
        ContainerSnapshotEntry[] newestFirst =
        [
            new("web", "nginx", "running", null, null, newer),
            new("db", "postgres", "exited", null, null, newer),
            new("cache", "redis", "Running", null, null, newer),
            new("db", "postgres", "running", null, null, older),
        ];

        Check.Equal("web,cache", string.Join(',', WslcHistoryService.RunningInLastListing(newestFirst)), "running containers");
        Check.Equal(0, WslcHistoryService.RunningInLastListing([]).Count, "containers without any listing");
    }
}

internal static class ImageTests
{
    private const string Id = "sha256:0123456789ab";

    public static void ImageWithoutRepositoryIsNamedByItsId()
    {
        Check.Equal(Id, new ImageItem("<none>", "<none>", Id, "1MB", null).Reference, "image without repository");
        Check.Equal(Id, new ImageItem(string.Empty, string.Empty, Id, "1MB", null).Reference, "image with empty fields");
        Check.Equal("nginx:1.29", new ImageItem("nginx", "1.29", Id, "1MB", null).Reference, "tagged image");
        Check.Equal("nginx", new ImageItem("nginx", "<none>", Id, "1MB", null).Reference, "image without a tag");
        Check.Equal(true, new ImageItem("<none>", "<none>", Id, "1MB", null).IsDangling, "an image without a name is dangling");
        Check.Equal(false, new ImageItem("nginx", "1.29", Id, "1MB", null).IsDangling, "an image with a name is not dangling");
        Check.Equal(false, new ImageItem("nginx:1.29", string.Empty, Id, "1MB", null).IsDangling, "a name with the tag in it is not dangling");
    }
}

internal static class LogTests
{
    // The fractions have different lengths on purpose: text order would put ".5Z" after ".51Z".
    private static readonly string[] Output =
    [
        "2026-01-01T10:00:00.5Z out-1",
        "2026-01-01T10:00:02.000000001Z out-2",
    ];

    private static readonly string[] Error =
    [
        "2026-01-01T10:00:00.51Z err-1",
        "a line without a time of its own",
        "2026-01-01T10:00:03Z err-2",
    ];

    public static void MergesStreamsByTime()
    {
        Check.Equal(
            "out-1\nerr-1\na line without a time of its own\nout-2\nerr-2\n",
            WslcLogService.MergeByTime(Output, Error, keepTimestamps: false),
            "merged text");
        Check.Equal("only\n", WslcLogService.MergeByTime([], ["2026-01-01T10:00:00Z only"], false), "one stream");
        Check.Equal(string.Empty, WslcLogService.MergeByTime([], [], false), "no lines");
    }

    public static void KeepsTimestampsOnlyWhenAsked()
    {
        Check.Equal(
            "2026-01-01T10:00:00.5Z out-1\n2026-01-01T10:00:00.51Z err-1\n",
            WslcLogService.MergeByTime([Output[0]], [Error[0]], keepTimestamps: true),
            "text with timestamps");
        Check.Equal("\n", WslcLogService.MergeByTime(["2026-01-01T10:00:00Z"], [], false), "an empty log line");
    }
}

internal static class LiveTests
{
    private const string MissingContainer = "wslcc-test-container-that-does-not-exist";
    private static readonly TimeSpan Week = TimeSpan.FromDays(7);

    public static void LogsOfMissingContainerThrow()
    {
        try
        {
            new WslcLogService(new WslcRunner()).GetLogsAsync(MissingContainer).GetAwaiter().GetResult();
        }
        catch (WslcCliException)
        {
            return;
        }
        throw new InvalidOperationException("the logs of a missing container did not throw");
    }

    public static void FailedCommandThrows()
    {
        var runner = new WslcRunner();
        try
        {
            runner.RunAsync(["start", MissingContainer]).GetAwaiter().GetResult();
        }
        catch (WslcCliException ex)
        {
            Check.Equal("WSLC_E_CONTAINER_NOT_FOUND", ex.WslcErrorCode, "error code");
            return;
        }
        throw new InvalidOperationException("starting a missing container did not throw");
    }

    public static void ReadsEvents()
    {
        var since = DateTimeOffset.UtcNow.Subtract(Week).ToUnixTimeSeconds().ToString();
        var runner = new WslcRunner();
        var capabilities = new WslcCapabilities(runner);
        var asJson = capabilities.SupportsAsync(WslcFeature.EventsJson).GetAwaiter().GetResult();
        var entries = new WslcEventService(runner, capabilities)
            .QueryAsync(new WslcEventOptions(since)).GetAwaiter().GetResult();
        Console.WriteLine($"      {entries.Count} event(s) in the last week, read as {(asJson ? "JSON" : "table")}");
        foreach (var entry in entries)
        {
            Check.True(entry.Type.Length > 0 && entry.Action.Length > 0, "every event has a type and an action");
            Check.True(entry.Time.HasValue, "every event has a time");
        }
    }

    public static void BadTimeFilterThrows()
    {
        try
        {
            CreateService().QueryAsync(new WslcEventOptions("not-a-time")).GetAwaiter().GetResult();
        }
        catch (WslcCliException ex)
        {
            Check.True(ex.Message.Contains("not-a-time", StringComparison.Ordinal), "the message names the bad value");
            return;
        }
        throw new InvalidOperationException("a bad time filter did not throw");
    }

    public static void MeasuresWhatRuns()
    {
        var runner = new WslcRunner();
        var wsl = new WslcRunner(SystemPrograms.Wsl);
        var distros = new WslDistroService(wsl, null!);
        var before = distros.ListAsync().GetAwaiter().GetResult();
        var overview = new WslcUsageService(
            runner, new WslcSystemService(runner, wsl, null!, null!), new WslcContainerService(runner, null!, null!, null!), distros)
            .GetOverviewAsync().GetAwaiter().GetResult();
        foreach (var row in overview.Rows)
            Console.WriteLine($"      {(row.IsContainer ? "container" : "distribution")} {row.Name}: {row.CpuPercent:F1}% {WslcDataInventory.FormatBytes(row.MemoryBytes)}");
        Console.WriteLine($"      WSL {overview.Distros}, wslc {overview.Containers}");
        Check.Equal(null, overview.Error, "error");
        Check.Equal(before.Count(distro => distro.IsRunning && distro.Version > 1), overview.Rows.Count(row => !row.IsContainer), "distributions measured");
        Check.True(overview.Rows.All(row => row.MemoryBytes > 0), "everything that runs uses memory");
        var after = distros.ListAsync().GetAwaiter().GetResult();
        Check.Equal(string.Join(',', before.Select(d => d.State)), string.Join(',', after.Select(d => d.State)), "states after the measure");
    }

    // Names that no distribution of a person has. The test removes these two and no other.
    private const string TestDistro = "wslcc-test-distro";
    private const string TestDistroCopy = "wslcc-test-distro-copy";

    // In the list of Microsoft itself, under a name without a version: a download of 59 MB in December 2026.
    private const string SmallDistro = "openSUSE-Tumbleweed";

    // A download that hangs must not hold the run. This is a cap, not what the operations should take.
    private static readonly TimeSpan LifecycleCap = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan CleanupCap = TimeSpan.FromMinutes(2);

    public static void DistroLifecycle()
    {
        var distros = new WslDistroService(new WslcRunner(SystemPrograms.Wsl), new UsageTests.RecordingAudit());
        using var cap = new CancellationTokenSource(LifecycleCap);
        var before = List();
        foreach (var name in new[] { TestDistro, TestDistroCopy })
            Check.True(!before.Any(distro => distro.Name == name), $"a distribution named {name} is there: remove it by hand first");

        var folder = Directory.CreateTempSubdirectory("wslcc-live-distro-").FullName;
        var notCleaned = new List<string>();
        try
        {
            var online = distros.ListOnlineAsync(cap.Token).GetAwaiter().GetResult();
            var small = online.FirstOrDefault(distro => distro.Name.Equals(SmallDistro, StringComparison.OrdinalIgnoreCase))
                ?? throw new InvalidOperationException($"no {SmallDistro} among: {string.Join(", ", online.Select(distro => distro.Name))}");
            Step($"install {small.Name}", distros.InstallAsync(small.Name, TestDistro, ct: cap.Token));
            var installed = Find(TestDistro);
            Check.True(installed is { Version: 2, DiskBytes: > 0 }, $"the installed distribution: {installed}");

            // The measure starts a stopped distribution, as the page says.
            var usage = distros.GetUsageAsync(TestDistro, cap.Token).GetAwaiter().GetResult();
            Console.WriteLine($"      {usage.Processes.Count} processes, {WslcDataInventory.FormatBytes(usage.MemoryBytes)}, virtual machine {usage.Vm}");
            Check.True(usage.Processes.Count > 0 && usage.Vm.TotalBytes > 0, "processes and memory of the virtual machine");
            Check.Equal("Running", Find(TestDistro).State, "state after the measure");

            Step("terminate", distros.TerminateAsync(TestDistro, cap.Token));
            Check.Equal("Stopped", Find(TestDistro).State, "state after terminate");

            var copy = Path.Combine(folder, "export.tar");
            Step("export", distros.ExportAsync(TestDistro, copy, ct: cap.Token));
            Check.True(new FileInfo(copy).Length > 0, "the exported file has content");
            Step("import", distros.ImportAsync(TestDistroCopy, Path.Combine(folder, "copy"), copy, ct: cap.Token));
            Check.True(Find(TestDistroCopy) is { Version: 2, DiskBytes: > 0 }, "the imported distribution has a disk");
            Step("compact", distros.CompactAsync(TestDistro, ct: cap.Token));

            // Only with the one that is the default at this moment: nothing changes for the person.
            if (List().FirstOrDefault(distro => distro.IsDefault) is { } current)
                Step($"set-default {current.Name}", distros.SetDefaultAsync(current.Name, cap.Token));
        }
        finally
        {
            // With a limit of its own: what the test installed goes away also when the cap ended the test, and a
            // wsl.exe that hangs does not hold the run. Each step on its own: one that fails does not keep the next.
            foreach (var name in new[] { TestDistroCopy, TestDistro })
            {
                Clean($"unregister {name}", () =>
                {
                    // One limit for each: a slow first one does not take the time of the second.
                    using var limit = new CancellationTokenSource(CleanupCap);
                    if (List(limit.Token).Any(distro => distro.Name == name)) Step($"unregister {name}", distros.UnregisterAsync(name, limit.Token));
                });
            }

            Clean("delete the folder of the export", () => Directory.Delete(folder, recursive: true));
        }

        Check.True(notCleaned.Count == 0, $"left behind: {string.Join("; ", notCleaned)}");
        var after = List();
        Check.Equal(Describe(before), Describe(after), "the distributions of before, with the same default");
        Console.WriteLine($"      states before: {States(before)}; after: {States(after)}");

        IReadOnlyList<WslDistro> List(CancellationToken ct = default) => distros.ListAsync(ct).GetAwaiter().GetResult();

        // Said at once too: when the test itself failed, the line after the cleanup is not reached.
        void Clean(string step, Action action)
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                notCleaned.Add($"{step}: {ex.Message}");
                Console.WriteLine($"      not cleaned, {step}: {ex.Message}");
            }
        }

        WslDistro Find(string name) => List().Single(distro => distro.Name == name);

        static string Describe(IEnumerable<WslDistro> list)
            => string.Join(',', list.Select(distro => distro.IsDefault ? $"{distro.Name}*" : distro.Name).Order(StringComparer.Ordinal));

        static string States(IEnumerable<WslDistro> list) => string.Join(',', list.Select(distro => $"{distro.Name}={distro.State}"));

        static void Step(string name, Task operation)
        {
            var started = System.Diagnostics.Stopwatch.StartNew();
            operation.GetAwaiter().GetResult();
            Console.WriteLine($"      {name}: {started.Elapsed.TotalSeconds:F1} s");
        }
    }

    private static WslcEventService CreateService()
    {
        var runner = new WslcRunner();
        return new WslcEventService(runner, new WslcCapabilities(runner));
    }
}

internal static class BatchTests
{
    public static void BurstCostsOneDelivery()
    {
        var posted = new Queue<Action>();
        var batches = new List<IReadOnlyList<int>>();
        var progress = new BatchedProgress<int>(posted.Enqueue, batches.Add);

        progress.Report(1);
        progress.Report(2);
        progress.Report(3);
        Check.Equal(1, posted.Count, "deliveries queued for three items");

        posted.Dequeue()();
        Check.Equal(1, batches.Count, "batches after the first delivery");
        Check.Equal("1,2,3", string.Join(',', batches[0]), "order inside the batch");

        progress.Report(4);
        Check.Equal(1, posted.Count, "deliveries queued for the next item");
        posted.Dequeue()();
        Check.Equal("4", string.Join(',', batches[1]), "second batch");
    }

    public static void ClosedBatchDropsLateItems()
    {
        var posted = new Queue<Action>();
        var batches = new List<IReadOnlyList<int>>();
        var progress = new BatchedProgress<int>(posted.Enqueue, batches.Add);

        progress.Report(1);
        progress.Close();
        posted.Dequeue()();
        progress.Report(2);
        progress.Deliver();
        Check.Equal(0, batches.Count, "batches after Close");
    }

    public static void DeliversOnTheContextOfItsCreator()
    {
        var previous = SynchronizationContext.Current;
        var context = new QueueContext();
        try
        {
            SynchronizationContext.SetSynchronizationContext(null);
            var threw = false;
            try
            {
                BatchedProgress<int>.ForCurrentContext(_ => { });
            }
            catch (InvalidOperationException)
            {
                threw = true;
            }
            Check.True(threw, "a thread without a context is refused");

            SynchronizationContext.SetSynchronizationContext(context);
            var batches = new List<IReadOnlyList<int>>();
            var progress = BatchedProgress<int>.ForCurrentContext(batches.Add);
            progress.Report(1);
            progress.Report(2);
            Check.Equal(0, batches.Count, "nothing is delivered before the context runs");
            Check.Equal(1, context.Posted.Count, "posts for two items");
            context.Posted.Dequeue()();
            Check.Equal("1,2", string.Join(',', batches[0]), "batch delivered through the context");
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
        }
    }

    public static void KeepsEveryItemFromSeveralThreads()
    {
        const int Producers = 4;
        const int ItemsPerProducer = 20_000;

        var posted = new System.Collections.Concurrent.BlockingCollection<Action>();
        var received = new List<(int Producer, int Item)>();
        var progress = new BatchedProgress<(int Producer, int Item)>(posted.Add, received.AddRange);

        // One thread plays the UI thread: it runs the deliveries while the producers still report.
        var receiver = Task.Run(() =>
        {
            foreach (var deliver in posted.GetConsumingEnumerable()) deliver();
        });
        Parallel.For(0, Producers, producer =>
        {
            for (var item = 0; item < ItemsPerProducer; item++) progress.Report((producer, item));
        });
        posted.CompleteAdding();
        receiver.GetAwaiter().GetResult();

        Check.Equal(Producers * ItemsPerProducer, received.Count, "items received");
        for (var producer = 0; producer < Producers; producer++)
        {
            var items = received.Where(entry => entry.Producer == producer).Select(entry => entry.Item);
            Check.True(items.SequenceEqual(Enumerable.Range(0, ItemsPerProducer)), $"order of producer {producer}");
        }
    }

    private sealed class QueueContext : SynchronizationContext
    {
        public Queue<Action> Posted { get; } = new();

        public override void Post(SendOrPostCallback callback, object? state) => Posted.Enqueue(() => callback(state));
    }
}
