using System.Text;
using System.Text.RegularExpressions;

namespace WSLCC.Core.Cli;

/// <summary>Puts the states and ages that wslc writes in English in the language of the app: "Up 23 hours", "4 weeks ago".</summary>
public static partial class WslcPhrase
{
    [GeneratedRegex(
        @"^(?:(?<state>up|running|exited|restarting|created|dead|paused|removal in progress|removing|missing)(?: \((?<code>-?\d+)\))?)?"
        + @"(?:(?:^| )(?:(?<fixed>less than a second|1 second|about a minute|about an hour)|(?<count>\d+) (?<unit>seconds|minutes|hours|days|weeks|months|years))(?<ago> ago)?)?"
        + @"(?: \((?<note>healthy|unhealthy|health: starting|paused)\))?$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture)]
    private static partial Regex Pattern();

    /// <summary>The text in the language of the app, or the text itself when wslc wrote something else.</summary>
    public static string Translate(string text)
    {
        var match = Pattern().Match(text);
        if (text.Length == 0 || !match.Success) return text;

        var state = match.Groups["state"].Value.ToLowerInvariant();
        var age = ReadAge(match);
        if (match.Groups["ago"].Success) age = CoreText.Get("Phrase.Ago", age);

        var result = new StringBuilder();
        if (state == "up" && age.Length > 0)
        {
            result.Append(CoreText.Get("Phrase.UpFor", age));
        }
        else
        {
            result.Append(ReadState(state));
            if (match.Groups["code"] is { Success: true, Value: var code }) result.Append($" ({code})");
            if (result.Length > 0 && age.Length > 0) result.Append(' ');
            result.Append(age);
        }
        if (match.Groups["note"] is { Success: true, Value: var note }) result.Append($" ({ReadState(note.ToLowerInvariant())})");

        // The tables hold lower-case words. wslc starts a sentence with a capital or a number and writes a bare state in lower case.
        if (!char.IsLower(text[0])) result[0] = char.ToUpperInvariant(result[0]);
        return result.ToString();
    }

    private static string ReadAge(Match match)
    {
        if (match.Groups["count"] is { Success: true, Value: var count })
        {
            return match.Groups["unit"].Value.ToLowerInvariant() switch
            {
                "seconds" => CoreText.Get("Phrase.Seconds", count),
                "minutes" => CoreText.Get("Phrase.Minutes", count),
                "hours" => CoreText.Get("Phrase.Hours", count),
                "days" => CoreText.Get("Phrase.Days", count),
                "weeks" => CoreText.Get("Phrase.Weeks", count),
                "months" => CoreText.Get("Phrase.Months", count),
                _ => CoreText.Get("Phrase.Years", count),
            };
        }
        return match.Groups["fixed"].Value.ToLowerInvariant() switch
        {
            "less than a second" => CoreText.Get("Phrase.LessThanASecond"),
            "1 second" => CoreText.Get("Phrase.OneSecond"),
            "about a minute" => CoreText.Get("Phrase.AboutAMinute"),
            "about an hour" => CoreText.Get("Phrase.AboutAnHour"),
            _ => string.Empty,
        };
    }

    private static string ReadState(string state) => state switch
    {
        "up" => CoreText.Get("Phrase.Up"),
        "running" => CoreText.Get("Phrase.Running"),
        "exited" => CoreText.Get("Phrase.Exited"),
        "restarting" => CoreText.Get("Phrase.Restarting"),
        "created" => CoreText.Get("Phrase.Created"),
        "dead" => CoreText.Get("Phrase.Dead"),
        "paused" => CoreText.Get("Phrase.Paused"),
        "removal in progress" or "removing" => CoreText.Get("Phrase.Removing"),
        "missing" => CoreText.Get("Phrase.Missing"),
        "healthy" => CoreText.Get("Phrase.Healthy"),
        "unhealthy" => CoreText.Get("Phrase.Unhealthy"),
        "health: starting" => CoreText.Get("Phrase.HealthStarting"),
        _ => string.Empty,
    };
}
