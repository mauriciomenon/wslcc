using System.Text;

namespace WSLCC.Core.Cli;

/// <summary>
/// Splits a command written as one line, in the create dialog or in the <c>command:</c> of a compose
/// file, into the arguments the container receives. The rules are those of a POSIX shell, as in Docker
/// Compose; variables are not expanded.
/// </summary>
public static class CommandLine
{
    private const char NoQuote = '\0';
    private const char Escape = '\\';

    // Between double quotes a backslash is text, except before one of these.
    private const string EscapedInQuotes = "\"\\$`";

    /// <returns>The arguments, or null when the text has none.</returns>
    /// <exception cref="InvalidDataException">A quote is not closed.</exception>
    public static IReadOnlyList<string>? Split(string? text)
    {
        text ??= string.Empty;
        var parts = new List<string>();
        // Null between two arguments: "" is an argument with no text.
        StringBuilder? current = null;
        var quote = NoQuote;
        for (var i = 0; i < text.Length; i++)
        {
            var ch = text[i];
            if (ch == quote)
            {
                quote = NoQuote;
            }
            else if (ch == Escape && quote != '\'' && LineBreakAt(text, i + 1) is > 0 and var length)
            {
                // A line that ends in a backslash goes on in the next one.
                i += length;
            }
            else if (ch == Escape && quote != '\'' && i + 1 < text.Length
                && (quote == NoQuote || EscapedInQuotes.Contains(text[i + 1])))
            {
                (current ??= new StringBuilder()).Append(text[++i]);
            }
            else if (quote == NoQuote && ch is '"' or '\'')
            {
                // Inside one kind of quote the other kind is text: sh -c 'echo "a b"'.
                quote = ch;
                current ??= new StringBuilder();
            }
            else if (quote == NoQuote && char.IsWhiteSpace(ch))
            {
                if (current is null) continue;
                parts.Add(current.ToString());
                current = null;
            }
            else
            {
                (current ??= new StringBuilder()).Append(ch);
            }
        }

        if (quote != NoQuote) throw new InvalidDataException(CoreText.Get("CommandLine.OpenQuote", text.Trim()));
        if (current is not null) parts.Add(current.ToString());
        return parts.Count > 0 ? parts : null;
    }

    private static int LineBreakAt(string text, int index)
        => text.AsSpan(index) switch
        {
            ['\r', '\n', ..] => 2,
            ['\n', ..] => 1,
            _ => 0,
        };
}
