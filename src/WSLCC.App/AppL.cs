using System.Globalization;
using WSLCC.Core;

namespace WSLCC_App;

public static class L
{
    private static IReadOnlyDictionary<string, string> Table = AppStrings.En;

    /// <summary>How numbers and dates are written in the language of the app.</summary>
    internal static CultureInfo Culture { get; private set; } = CultureInfo.CurrentCulture;

    public static void SetLanguage(string preference)
    {
        var language = preference == "system" ? CultureInfo.CurrentUICulture.TwoLetterISOLanguageName : preference;
        (var tag, Table, CoreText.Table) = language switch
        {
            "zh" or "zh-Hans" => ("zh-Hans", AppStrings.Zh, CoreStrings.Zh),
            "pt" or "pt-BR" => ("pt-BR", AppStrings.PtBr, CoreStrings.PtBr),
            _ => ("en-US", AppStrings.En, CoreStrings.En)
        };
        // The regional format of the user stays when it is in the language of the app.
        var culture = CultureInfo.GetCultureInfo(tag);
        Culture = CultureInfo.CurrentCulture.TwoLetterISOLanguageName == culture.TwoLetterISOLanguageName
            ? CultureInfo.CurrentCulture
            : culture;
        Microsoft.Windows.Globalization.ApplicationLanguages.PrimaryLanguageOverride = tag;
    }

    public static string Get(string key)
    {
        return Table.TryGetValue(key, out var value) && value.Length > 0 ? value : key;
    }

    public static string GetFormat(string key, params object?[] args)
    {
        try
        {
            return string.Format(Culture, Get(key), args ?? []);
        }
        catch
        {
            return key;
        }
    }
}
