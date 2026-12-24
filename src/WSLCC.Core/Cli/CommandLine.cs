using System.Text;

namespace WSLCC.Core.Cli;

/// <summary>
/// Splits a command written as one line, in the create dialog or in the <c>command:</c> of a compose
/// file, into the arguments the container receives.
/// </summary>
public static class CommandLine
{
    private const char NoQuote = '\0';

    /// <returns>The arguments, or null when the text has none.</returns>
    public static IReadOnlyList<string>? Split(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var parts = new List<string>();
        var current = new StringBuilder();
        // shortcut: no backslash escape and no empty argument (""); a command that needs one is written as a YAML list.
        var quote = NoQuote;
        foreach (var ch in text.Trim())
        {
            if (ch == quote)
            {
                quote = NoQuote;
            }
            else if (quote == NoQuote && (ch is '"' or '\''))
            {
                // Inside one kind of quote the other kind is text: sh -c 'echo "a b"'.
                quote = ch;
            }
            else if (quote == NoQuote && char.IsWhiteSpace(ch))
            {
                if (current.Length > 0)
                {
                    parts.Add(current.ToString());
                    current.Clear();
                }
            }
            else
            {
                current.Append(ch);
            }
        }
        if (current.Length > 0) parts.Add(current.ToString());
        return parts.Count > 0 ? parts : null;
    }
}
