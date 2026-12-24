using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using WSLCC.Core.Cli;

namespace WSLCC.Core.Services;

public sealed record WslcEventFilter(string Key, IReadOnlyList<string> Values);

public sealed record WslcEventOptions(
    string? Since = null,
    string? Until = null,
    IReadOnlyList<WslcEventFilter>? Filters = null);

public readonly record struct WslcEventAttribute(string Key, string Value);

/// <summary>One record of <c>wslc events</c>, split into its fields.</summary>
public sealed partial record WslcEventEntry(
    DateTimeOffset? Time,
    string Type,
    string Action,
    string Target,
    IReadOnlyList<WslcEventAttribute> Attributes)
{
    private const string NameKey = "name";
    private const string TimeTextFormat = "yyyy-MM-dd HH:mm:ss";
    private const int FullIdLength = 64;
    private const int ShortIdLength = 12;
    private const long NanosecondsPerTick = 100;

    // .NET keeps 7 digits of a second; wslc prints 9.
    private const int MaxFractionDigits = 7;

    // A key with a dot is an image or container label (org.opencontainers.image.title).
    private const char LabelKeyMarker = '.';

    public string TimeText => Time is { } time
        ? time.ToLocalTime().ToString(TimeTextFormat, CultureInfo.InvariantCulture)
        : string.Empty;

    /// <summary>The name the user gave the object, or its shortened ID.</summary>
    public string Subject => GetAttribute(NameKey) is { Length: > 0 } name ? name : ShortenId(Target);

    /// <summary>The attributes worth a glance: no name (it is the subject), no labels, IDs shortened.</summary>
    public string Details => string.Join(", ", Attributes
        .Where(attribute => attribute.Key != NameKey && !attribute.Key.Contains(LabelKeyMarker))
        .Select(attribute => $"{attribute.Key}={ShortenId(attribute.Value)}"));

    /// <summary>The whole record on one line, for a tooltip or the clipboard.</summary>
    public string Summary => Attributes.Count == 0
        ? $"{Type} {Action} {Target}"
        : $"{Type} {Action} {Target} ({string.Join(", ", Attributes.Select(attribute => $"{attribute.Key}={attribute.Value}"))})";

    public string? GetAttribute(string key)
    {
        foreach (var attribute in Attributes)
        {
            if (attribute.Key == key) return attribute.Value;
        }
        return null;
    }

    /// <summary>Reads one output line, in the JSON format (wslc 3.0.2 and later) or in the table format.</summary>
    public static WslcEventEntry? TryParse(string line)
    {
        var trimmed = line.Trim();
        if (trimmed.Length == 0) return null;
        return trimmed[0] == '{' ? TryParseJson(trimmed) : TryParseText(trimmed);
    }

    private static WslcEventEntry? TryParseJson(string line)
    {
        try
        {
            using var document = JsonDocument.Parse(line);
            var root = document.RootElement;
            var type = ReadString(root, "Type");
            var action = ReadString(root, "Action");
            if (type.Length == 0 || action.Length == 0) return null;

            var target = string.Empty;
            var attributes = new List<WslcEventAttribute>();
            if (root.TryGetProperty("Actor", out var actor) && actor.ValueKind == JsonValueKind.Object)
            {
                target = ReadString(actor, "ID");
                if (actor.TryGetProperty("Attributes", out var map) && map.ValueKind == JsonValueKind.Object)
                {
                    foreach (var property in map.EnumerateObject())
                        attributes.Add(new WslcEventAttribute(property.Name, ReadText(property.Value)));
                }
            }
            return new WslcEventEntry(ReadJsonTime(root), type, action, target, attributes);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string ReadString(JsonElement element, string name)
        => element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value)
            ? ReadText(value)
            : string.Empty;

    private static string ReadText(JsonElement value)
        => value.ValueKind == JsonValueKind.String ? value.GetString() ?? string.Empty : value.GetRawText();

    private static DateTimeOffset? ReadJsonTime(JsonElement root)
    {
        if (root.TryGetProperty("timeNano", out var nano) && nano.TryGetInt64(out var nanoseconds))
            return DateTimeOffset.UnixEpoch.AddTicks(nanoseconds / NanosecondsPerTick);
        if (root.TryGetProperty("time", out var seconds) && seconds.TryGetInt64(out var unixSeconds))
            return DateTimeOffset.FromUnixTimeSeconds(unixSeconds);
        return null;
    }

    // Table format: <RFC 3339 time> <type> <action> [<target>] [(<key>=<value>, ...)]
    private static WslcEventEntry? TryParseText(string line)
    {
        var space = line.IndexOf(' ');
        if (space <= 0) return null;
        // A line that does not start with a time is usage or error text, not an event.
        if (!TryParseTimestamp(line[..space], out var time)) return null;

        var rest = line[(space + 1)..].Trim();
        IReadOnlyList<WslcEventAttribute> attributes = [];
        var open = rest.IndexOf(" (", StringComparison.Ordinal);
        if (open >= 0 && rest.EndsWith(')'))
        {
            attributes = SplitAttributes(rest[(open + 2)..^1]);
            rest = rest[..open];
        }

        var parts = rest.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2) return null;
        return new WslcEventEntry(time, parts[0], parts[1], parts.Length > 2 ? parts[2] : string.Empty, attributes);
    }

    private static bool TryParseTimestamp(string text, out DateTimeOffset time)
    {
        time = default;
        var match = TimestampPattern().Match(text);
        if (!match.Success) return false;
        var fraction = match.Groups["fraction"].Value;
        if (fraction.Length > MaxFractionDigits) fraction = fraction[..MaxFractionDigits];
        var normalized = fraction.Length == 0
            ? $"{match.Groups["seconds"].Value}{match.Groups["zone"].Value}"
            : $"{match.Groups["seconds"].Value}.{fraction}{match.Groups["zone"].Value}";
        return DateTimeOffset.TryParse(normalized, CultureInfo.InvariantCulture, DateTimeStyles.None, out time);
    }

    private static List<WslcEventAttribute> SplitAttributes(string text)
    {
        var attributes = new List<WslcEventAttribute>();
        foreach (var pair in AttributeSeparatorPattern().Split(text))
        {
            var equals = pair.IndexOf('=');
            if (equals <= 0) continue;
            attributes.Add(new WslcEventAttribute(pair[..equals], pair[(equals + 1)..]));
        }
        return attributes;
    }

    private static string ShortenId(string value)
        => value.Length == FullIdLength && value.All(char.IsAsciiHexDigit) ? value[..ShortIdLength] : value;

    [GeneratedRegex(@"^(?<seconds>\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2})(?:\.(?<fraction>\d+))?(?<zone>Z|[+-]\d{2}:\d{2})$")]
    private static partial Regex TimestampPattern();

    // A value may hold ", " itself (a list of authors), so a pair starts only where a key follows.
    [GeneratedRegex(@", (?=[\w.\-/]+=)")]
    private static partial Regex AttributeSeparatorPattern();
}

public interface IWslcEventService
{
    Task<bool> IsSupportedAsync(CancellationToken ct = default);

    Task<IReadOnlyList<WslcEventEntry>> QueryAsync(WslcEventOptions? options = null, CancellationToken ct = default);

    /// <summary>
    /// Reports each event as it arrives, on a thread-pool thread and one at a time.
    /// Without <see cref="WslcEventOptions.Until"/> the stream ends only when <paramref name="ct"/> is cancelled.
    /// </summary>
    Task StreamAsync(
        WslcEventOptions? options, IProgress<WslcEventEntry> progress, CancellationToken ct = default);
}

public sealed class WslcEventService : IWslcEventService
{
    // Room for the message and the usage text that wslc prints for a bad option.
    private const int ErrorTextLimit = 4096;
    private const int SuccessExitCode = 0;

    private readonly WslcRunner _runner;
    private readonly IWslcCapabilities _capabilities;

    public WslcEventService(WslcRunner runner, IWslcCapabilities capabilities)
    {
        _runner = runner;
        _capabilities = capabilities;
    }

    public Task<bool> IsSupportedAsync(CancellationToken ct = default)
        => _capabilities.SupportsAsync(WslcFeature.Events, ct);

    public async Task<IReadOnlyList<WslcEventEntry>> QueryAsync(
        WslcEventOptions? options = null, CancellationToken ct = default)
    {
        var entries = new List<WslcEventEntry>();
        await ReadAsync(options, boundUntil: true, entries.Add, ct).ConfigureAwait(false);
        return entries;
    }

    public Task StreamAsync(
        WslcEventOptions? options, IProgress<WslcEventEntry> progress, CancellationToken ct = default)
        => ReadAsync(options, boundUntil: false, progress.Report, ct);

    // One reader for both calls: each line is parsed where it is read and nothing else is kept.
    private async Task ReadAsync(
        WslcEventOptions? options, bool boundUntil, Action<WslcEventEntry> onEntry, CancellationToken ct)
    {
        var asJson = await _capabilities.SupportsAsync(WslcFeature.EventsJson, ct).ConfigureAwait(false);
        var errorText = new StringBuilder();

        var exitCode = await _runner.StreamLinesAsync(
            BuildArgs(options, boundUntil, asJson),
            line =>
            {
                if (WslcEventEntry.TryParse(line) is { } entry) onEntry(entry);
            },
            line =>
            {
                if (errorText.Length < ErrorTextLimit) errorText.AppendLine(line);
            },
            ct).ConfigureAwait(false);

        if (exitCode != SuccessExitCode)
            throw WslcRunner.CreateFailure(exitCode, errorText.ToString());
    }

    private static List<string> BuildArgs(WslcEventOptions? options, bool boundUntil, bool asJson)
    {
        var args = new List<string> { "events" };
        var since = options?.Since;
        var until = options?.Until;
        if (!string.IsNullOrWhiteSpace(since)) { args.Add("--since"); args.Add(since.Trim()); }
        if (!string.IsNullOrWhiteSpace(until))
        {
            args.Add("--until");
            args.Add(until.Trim());
        }
        else if (boundUntil)
        {
            args.Add("--until");
            args.Add((DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 1).ToString(CultureInfo.InvariantCulture));
        }
        if (options?.Filters is not null)
        {
            foreach (var filter in options.Filters)
            {
                foreach (var value in filter.Values)
                {
                    args.Add("--filter");
                    args.Add($"{filter.Key}={value}");
                }
            }
        }
        if (asJson)
        {
            args.Add("--format");
            args.Add("json");
        }
        return args;
    }
}
