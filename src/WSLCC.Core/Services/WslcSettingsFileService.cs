using System.Text;
using YamlDotNet.Core;
using YamlDotNet.RepresentationModel;

namespace WSLCC.Core.Services;

public sealed record WslcSessionFileSettings(
    string? CpuCount,
    string? MemorySize,
    string? MaxStorageSize,
    string? StoragePath,
    string? DefaultBindingAddress,
    string? HostLoopback,
    string? IdleTimeout,
    string? CredentialStore)
{
    public static WslcSessionFileSettings Empty { get; } = new(null, null, null, null, null, null, null, null);
}

public interface IWslcSettingsFileService
{
    string FilePath { get; }

    WslcSessionFileSettings Read();

    void Write(WslcSessionFileSettings settings);
}

public sealed class WslcSettingsFileService : IWslcSettingsFileService
{
    public const string DefaultSentinel = "default";

    public const string FileName = "settings.yaml";

    private static readonly string[] SessionKeys =
    [
        "cpuCount",
        "memorySize",
        "maxStorageSize",
        "storagePath",
        "defaultBindingAddress",
        "hostLoopback",
        "idleTimeout",
    ];

    public string FilePath { get; }

    public WslcSettingsFileService(string? filePath = null)
        => FilePath = filePath ?? Path.Combine(WslcPathDiagnostics.SettingsDirectory, FileName);

    public WslcSessionFileSettings Read()
    {
        if (!File.Exists(FilePath)) return WslcSessionFileSettings.Empty;
        try
        {
            return Parse(File.ReadAllText(FilePath));
        }
        catch
        {
            return WslcSessionFileSettings.Empty;
        }
    }

    /// <summary>Throws YamlException on a syntax error and InvalidDataException when the text is not a list of keys.</summary>
    internal static WslcSessionFileSettings Parse(string text)
    {
        var yaml = new YamlStream();
        yaml.Load(new StringReader(text));
        if (yaml.Documents.Count == 0) return WslcSessionFileSettings.Empty;
        if (yaml.Documents[0].RootNode is not YamlMappingNode root)
            throw new InvalidDataException(CoreText.Get("SettingsFile.NotAListOfKeys"));

        var session = GetMap(root, "session");
        return new WslcSessionFileSettings(
            session is null ? null : GetScalar(session, "cpuCount"),
            session is null ? null : GetScalar(session, "memorySize"),
            session is null ? null : GetScalar(session, "maxStorageSize"),
            session is null ? null : GetScalar(session, "storagePath"),
            session is null ? null : GetScalar(session, "defaultBindingAddress"),
            session is null ? null : GetScalar(session, "hostLoopback"),
            session is null ? null : GetScalar(session, "idleTimeout"),
            GetScalar(root, "credentialStore"));
    }

    /// <summary>Null when Write can give the file this storagePath; otherwise why it would refuse. Nothing is written.</summary>
    internal string? StoragePathRefusal(string? storagePath)
        => Edit(ReadLines(), Read() with { StoragePath = storagePath });

    private List<string> ReadLines() => File.Exists(FilePath) ? [.. File.ReadAllLines(FilePath)] : [];

    // Changes the lines in place. Null when they now hold the settings; otherwise why this file cannot take them.
    private static string? Edit(List<string> lines, WslcSessionFileSettings settings)
    {
        // Read() shows a file that does not parse as empty: saving over it would comment out its keys.
        if (ParseError(lines, out _) is { } invalid) return CoreText.Get("SettingsFile.InvalidYaml", invalid);

        if (lines.Count == 0)
        {
            lines.Add("# wslc user settings");
            lines.Add("# https://aka.ms/wslc-settings");
            lines.Add("# All settings support string value \"default\" which uses built-in defaults.");
            lines.Add(string.Empty);
            lines.Add("session:");
        }

        var values = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["cpuCount"] = settings.CpuCount,
            ["memorySize"] = settings.MemorySize,
            ["maxStorageSize"] = settings.MaxStorageSize,
            ["storagePath"] = settings.StoragePath,
            ["defaultBindingAddress"] = settings.DefaultBindingAddress,
            ["hostLoopback"] = settings.HostLoopback,
            ["idleTimeout"] = settings.IdleTimeout,
        };

        foreach (var key in SessionKeys)
            ApplySessionKey(lines, key, values[key]);

        ApplyTopLevelKey(lines, "credentialStore", settings.CredentialStore);

        // The lines are edited as text: what replaces the file must read back as exactly what was asked.
        var unreadable = ParseError(lines, out var written);
        return unreadable is null && written == settings
            ? null
            : CoreText.Get("SettingsFile.LayoutNotEditable", unreadable ?? CoreText.Get("SettingsFile.WouldNotReadBack"));
    }

    public void Write(WslcSessionFileSettings settings)
    {
        var lines = ReadLines();
        if (Edit(lines, settings) is { } refusal)
            throw new InvalidDataException(CoreText.Get("SettingsFile.NotSaved", FilePath, refusal));

        var directory = Path.GetDirectoryName(FilePath);
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);

        // Written beside the file and moved over it: a failed save never leaves settings.yaml half written.
        var partial = FilePath + WslcStorageLocations.PartialSuffix;
        try
        {
            using (var writer = new StreamWriter(File.Create(partial), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false)))
            {
                lines.ForEach(writer.WriteLine);
                writer.Flush();
                // On the disk before the rename: after a power cut the file is the old one or the whole new one.
                ((FileStream)writer.BaseStream).Flush(flushToDisk: true);
            }
            File.Move(partial, FilePath, overwrite: true);
        }
        catch
        {
            WslcStorageLocations.DeleteIncomplete(partial);
            throw;
        }
    }

    // Null when the lines parse; otherwise what the reader refused, with the line.
    internal static string? ParseError(IEnumerable<string> lines, out WslcSessionFileSettings settings)
    {
        try
        {
            settings = Parse(string.Join('\n', lines));
            return null;
        }
        catch (Exception ex) when (ex is YamlException or InvalidDataException)
        {
            settings = WslcSessionFileSettings.Empty;
            return ex is YamlException yaml ? $"line {yaml.Start.Line}: {ex.Message}" : ex.Message;
        }
    }

    // Plain when the reader gives the value back unchanged; otherwise in single quotes, where only ' is special.
    // Plain YAML would refuse "%VAR%\x", cut "a #b" at the comment and read "x: y" as a key.
    internal static string FormatScalar(string value)
    {
        try
        {
            if (Parse($"credentialStore: {value}").CredentialStore == value) return value;
        }
        catch (YamlException)
        {
        }

        return $"'{value.Replace("'", "''")}'";
    }

    private static void ApplySessionKey(List<string> lines, string key, string? value)
    {
        var sessionIndex = FindSectionHeader(lines, "session", 0);
        if (sessionIndex < 0)
        {
            lines.Add(string.Empty);
            lines.Add("session:");
            sessionIndex = lines.Count - 1;
        }

        var end = sessionIndex + 1;
        while (end < lines.Count)
        {
            var line = lines[end];
            if (line.Trim().Length == 0) { end++; continue; }
            if (CountIndent(line) == 0) break;
            end++;
        }

        var indent = DetectChildIndent(lines, sessionIndex, end);
        var activeIndex = FindKey(lines, sessionIndex + 1, end, key, indent, commented: false);
        var commentedIndex = activeIndex >= 0 ? -1 : FindKey(lines, sessionIndex + 1, end, key, indent, commented: true);
        var target = activeIndex >= 0 ? activeIndex : commentedIndex;

        if (value is null)
        {
            if (activeIndex >= 0)
                lines[activeIndex] = $"{indent}# {key}: {DefaultSentinel}";
            return;
        }

        var formatted = $"{indent}{key}: {FormatScalar(value)}";
        if (target >= 0) lines[target] = formatted;
        else lines.Insert(end, formatted);
    }

    private static void ApplyTopLevelKey(List<string> lines, string key, string? value)
    {
        var activeIndex = FindKey(lines, 0, lines.Count, key, string.Empty, commented: false);
        var commentedIndex = activeIndex >= 0 ? -1 : FindKey(lines, 0, lines.Count, key, string.Empty, commented: true);

        if (value is null)
        {
            if (activeIndex >= 0)
                lines[activeIndex] = $"# {key}: {DefaultSentinel}";
            return;
        }

        var formatted = $"{key}: {FormatScalar(value)}";
        if (activeIndex >= 0) lines[activeIndex] = formatted;
        else if (commentedIndex >= 0) lines[commentedIndex] = formatted;
        else lines.Add(formatted);
    }

    private static int FindSectionHeader(List<string> lines, string name, int indent)
    {
        var prefix = new string(' ', indent) + name + ":";
        for (var i = 0; i < lines.Count; i++)
        {
            if (!lines[i].StartsWith(prefix, StringComparison.Ordinal)) continue;

            // "session:   # note" is still the header; "session: x" and "session:#x" are not.
            var rest = lines[i][prefix.Length..];
            if (rest.Trim().Length == 0 || (char.IsWhiteSpace(rest[0]) && rest.TrimStart().StartsWith('#'))) return i;
        }
        return -1;
    }

    private static int FindKey(
        List<string> lines, int start, int end, string key, string indent, bool commented)
    {
        var active = indent + key + ":";
        var comment = indent + "# " + key + ":";
        for (var i = start; i < end && i < lines.Count; i++)
        {
            var line = lines[i];
            if (commented)
            {
                if (line.StartsWith(comment, StringComparison.Ordinal)) return i;
                if (line.StartsWith(indent + "#" + key + ":", StringComparison.Ordinal)) return i;
            }
            else if (line.StartsWith(active, StringComparison.Ordinal))
            {
                var after = line[(indent.Length + key.Length + 1)..];
                if (after.Length == 0 || after[0] is ' ' or '\t' or ':') return i;
            }
        }
        return -1;
    }

    private static string DetectChildIndent(List<string> lines, int headerIndex, int end)
    {
        for (var i = headerIndex + 1; i < end && i < lines.Count; i++)
        {
            if (lines[i].Trim().Length == 0) continue;
            var indent = CountIndent(lines[i]);
            if (indent > 0) return new string(' ', indent);
        }
        return "  ";
    }

    private static int CountIndent(string line)
    {
        var count = 0;
        while (count < line.Length && line[count] == ' ') count++;
        return count;
    }

    private static YamlMappingNode? GetMap(YamlMappingNode map, string key)
        => map.Children.TryGetValue(new YamlScalarNode(key), out var node) && node is YamlMappingNode child
            ? child
            : null;

    private static string? GetScalar(YamlMappingNode map, string key)
    {
        if (!map.Children.TryGetValue(new YamlScalarNode(key), out var node)) return null;
        return node is YamlScalarNode scalar ? scalar.Value : null;
    }
}
