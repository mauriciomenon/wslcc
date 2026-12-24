using System.Globalization;
using WSLCC.Core;

namespace WSLCC_App;

public static class L
{
    private static IReadOnlyDictionary<string, string> Table = AppStrings.En;

    public static void SetLanguage(string preference)
    {
        var language = preference == "system" ? CultureInfo.CurrentUICulture.TwoLetterISOLanguageName : preference;
        (var tag, Table, CoreText.Table) = language switch
        {
            "zh" or "zh-Hans" => ("zh-Hans", AppStrings.Zh, CoreStrings.Zh),
            "pt" or "pt-BR" => ("pt-BR", AppStrings.PtBr, CoreStrings.PtBr),
            _ => ("en-US", AppStrings.En, CoreStrings.En)
        };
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
            return string.Format(Get(key), args ?? []);
        }
        catch
        {
            return key;
        }
    }
}
