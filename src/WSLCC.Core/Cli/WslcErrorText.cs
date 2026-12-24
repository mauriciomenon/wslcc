using System.Text.RegularExpressions;

namespace WSLCC.Core.Cli;

/// <summary>
/// What the text of a failure of wslc says. Messages come in the display language of Windows, so each question knows
/// the words of the languages seen so far, and an error code decides wherever there is one: it is never translated.
/// </summary>
public static partial class WslcErrorText
{
    private static readonly string[] FailureWords = ["灾难性故障", "Catastrophic", "错误代码", "Error code"];
    private static readonly string[] MissingWords = ["无法识别的命令", "not recognized", "command not found", "未找到 wslc", "wslc.exe"];
    // "拒绝" alone is also in "access denied".
    private static readonly string[] NetworkWords =
        ["E_UNEXPECTED", "灾难性故障", "catastrophic", "网络", "超时", "timeout", "连接被拒绝", "拒绝连接", "积极拒绝", "refused"];

    // 0x800701C0: Windows does not follow a junction that another user could have made.
    private static readonly string[] JunctionWords = ["800701c0", "不受信任的装入点", "untrusted mount point"];

    /// <summary>For text of the error stream of a command that ended with exit code 0.</summary>
    internal static bool IsFailure(string text)
        => Mentions(text, FailureWords)
            || text.Split('\n').Any(line => line.TrimStart().StartsWith("error:", StringComparison.OrdinalIgnoreCase))
            || WslcCodePattern().IsMatch(text);

    /// <summary>wslc could not be started, or it does not know the command.</summary>
    public static bool IsWslcMissing(string? text) => Mentions(text, MissingWords);

    /// <summary>The network is one of the possible causes.</summary>
    public static bool MayBeNetwork(string? text) => Mentions(text, NetworkWords);

    /// <summary>wslc refused a data folder because it is, or lies below, a junction or symbolic link.</summary>
    public static bool IsJunctionRefused(string? text) => Mentions(text, JunctionWords);

    internal static string? ExtractCode(string text)
    {
        var labelled = LabelledCodePattern().Matches(text).Select(match => match.Groups[1].Value).FirstOrDefault();
        // The label before the code is translated ("Código de erro:"). A code of wslc says more than an HRESULT beside it,
        // and a container named NODE_E_A looks like a code of another component.
        var codes = AnyCodePattern().Matches(text).Select(match => match.Value).ToList();
        if (labelled is not null) codes.Insert(0, labelled);
        return codes.Find(code => code.StartsWith("WSLC_", StringComparison.Ordinal))
            ?? labelled
            ?? codes.Find(code => WslcCodePattern().IsMatch(code))
            ?? codes.FirstOrDefault();
    }

    private static bool Mentions(string? text, string[] words)
        => text is not null && words.Any(word => text.Contains(word, StringComparison.OrdinalIgnoreCase));

    // WSL writes a code in parts: "Wsl/Service/E_FAIL".
    [GeneratedRegex(@"(?:错误代码|Error code)\s*[：:]\s*([A-Za-z0-9_]+(?:/[A-Za-z0-9_]+)*)", RegexOptions.IgnoreCase)]
    private static partial Regex LabelledCodePattern();

    // A letter after E_: NODE_E_1 is the name of a container.
    [GeneratedRegex(@"\b(?:[A-Z]+_)?E_[A-Z][A-Z0-9_]*\b")]
    private static partial Regex AnyCodePattern();

    // WSLC_E_CONTAINER_NOT_FOUND or the name of an HRESULT (E_FAIL, one word). "e_shop" and "E_FOO_BAR" are names.
    [GeneratedRegex(@"\b(?:WSLC_E_[A-Z0-9_]+|E_[A-Z0-9]+)\b")]
    private static partial Regex WslcCodePattern();
}
