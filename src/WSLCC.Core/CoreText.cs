namespace WSLCC.Core;

/// <summary>The texts of the Core in the language of the app. The app chooses the table when it starts.</summary>
public static class CoreText
{
    public static IReadOnlyDictionary<string, string> Table { get; set; } = CoreStrings.En;

    internal static string Get(string key) => Table[key];

    internal static string Get(string key, params object?[] args) => string.Format(Table[key], args);
}
