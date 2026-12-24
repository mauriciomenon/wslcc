using System.Reflection;
using WSLCC.Core.Cli;
using WSLCC.Core.Services;

// Each test throws when its contract is broken. The process exits with 1 when any test fails.
// With --live the run adds the tests that call the wslc installed on this machine (read-only commands,
// but they start the WSL container session when it is stopped). CI has no wslc and never passes --live.
const string LiveSwitch = "--live";

List<(string Name, Action Run)> tests =
[
    ("events: a JSON line becomes type, action, target, time and attributes", EventTests.ParsesJsonLine),
    ("events: a table line keeps a value that holds commas and parentheses", EventTests.ParsesTableLineWithListValue),
    ("events: both formats give the same instant", EventTests.BothFormatsGiveTheSameInstant),
    ("events: the row shows the name and hides labels", EventTests.RowShowsNameAndHidesLabels),
    ("events: text that is not an event is ignored", EventTests.IgnoresTextThatIsNotAnEvent),
    ("runner: a non-zero exit code is a failure in any language", RunnerTests.NonZeroExitCodeIsFailure),
    ("runner: the error code is found without the translated label", RunnerTests.FindsErrorCodeWithoutLabel),
    ("logs: the two streams merge in the order of their timestamps", LogTests.MergesStreamsByTime),
    ("logs: the timestamps stay only when they were asked for", LogTests.KeepsTimestampsOnlyWhenAsked),
    ("batch: a burst costs one delivery and keeps the order", BatchTests.BurstCostsOneDelivery),
    ("batch: a closed batch drops what arrives late", BatchTests.ClosedBatchDropsLateItems),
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
}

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
        Check.Equal("WSLC_E_CONTAINER_NOT_FOUND", WslcRunner.ExtractErrorCode(PortugueseFailure), "translated label");
        Check.Equal("WSLC_E_IMAGE_NOT_FOUND", WslcRunner.ExtractErrorCode("Error code: WSLC_E_IMAGE_NOT_FOUND"), "English label");
        Check.True(WslcRunner.ExtractErrorCode("no code here") is null, "text without a code");
        Check.Equal("wslc exit code 3", WslcRunner.CreateFailure(3, " ").Message, "message when wslc printed nothing");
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
        var progress = new BatchedProgress<int>(action => { posted.Enqueue(action); return true; }, batches.Add);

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
        var progress = new BatchedProgress<int>(action => { posted.Enqueue(action); return true; }, batches.Add);

        progress.Report(1);
        progress.Close();
        posted.Dequeue()();
        progress.Report(2);
        progress.Deliver();
        Check.Equal(0, batches.Count, "batches after Close");
    }
}
