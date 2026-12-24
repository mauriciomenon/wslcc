using System.Globalization;
using System.Text.RegularExpressions;

namespace WSLCC.Core.Cli;

/// <summary>The RFC 3339 time that wslc writes at the start of an event line and of a log line, and the time the lists show.</summary>
public static partial class WslcTimestamp
{
    private const string DisplayFormat = "yyyy-MM-dd HH:mm:ss";

    // .NET keeps 7 digits of a second; wslc writes 9.
    private const int MaxFractionDigits = 7;

    /// <summary>The local time, written the same way in every list.</summary>
    public static string ToDisplay(DateTimeOffset time)
        => time.ToLocalTime().ToString(DisplayFormat, CultureInfo.InvariantCulture);

    internal static bool TryParse(string text, out DateTimeOffset time)
    {
        time = default;
        var match = Pattern().Match(text);
        if (!match.Success) return false;
        var fraction = match.Groups["fraction"].Value;
        if (fraction.Length > MaxFractionDigits) fraction = fraction[..MaxFractionDigits];
        var normalized = fraction.Length == 0
            ? $"{match.Groups["seconds"].Value}{match.Groups["zone"].Value}"
            : $"{match.Groups["seconds"].Value}.{fraction}{match.Groups["zone"].Value}";
        return DateTimeOffset.TryParse(normalized, CultureInfo.InvariantCulture, DateTimeStyles.None, out time);
    }

    [GeneratedRegex(@"^(?<seconds>\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2})(?:\.(?<fraction>\d+))?(?<zone>Z|[+-]\d{2}:\d{2})$")]
    private static partial Regex Pattern();
}
