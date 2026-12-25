using WSLCC_App;

namespace WSLCC.App.ViewModels;

/// <summary>
/// The words of wslc events and of the audit log (container, network, start, delete) in the language of the app. The
/// database and the command keep the English ones. A word that is in no table, such as exec_start, stays as it is.
/// </summary>
internal static class WordText
{
    private const string KeyPrefix = "Word.";

    // The types that the filter of wslc events knows.
    private static readonly string[] EventTypes = ["container", "image", "volume", "network"];

    public static string Of(string word)
    {
        var key = KeyPrefix + word;
        var text = L.Get(key);
        return text == key ? word : text;
    }

    /// <summary>The type as wslc writes it. The user may have typed the one that the list shows.</summary>
    public static string ToEventType(string text)
        => EventTypes.FirstOrDefault(type => Of(type).Equals(text, StringComparison.CurrentCultureIgnoreCase)) ?? text;
}
