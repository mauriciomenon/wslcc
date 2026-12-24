using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Windows.UI;
using Windows.UI.ViewManagement;

namespace WSLCC.App.Services;

/// <summary>
/// WinUI writes on the accent colour in black in the dark theme and in white in the light one: the palette of Windows
/// normally has a light shade for the dark theme. A dark accent colour has none, and the text of the main buttons was
/// hard to read. This picks for each theme whichever of the two stands out more.
/// </summary>
internal static class AccentContrast
{
    private static readonly string[] TextBrushes = ["TextOnAccentFillColorPrimaryBrush", "TextOnAccentFillColorSecondaryBrush"];

    public static void Apply(ResourceDictionary resources)
    {
        var palette = new UISettings();
        foreach (var dictionary in resources.MergedDictionaries)
        {
            Apply(dictionary, "Default", palette.GetColorValue(UIColorType.AccentLight2));
            Apply(dictionary, "Light", palette.GetColorValue(UIColorType.AccentDark1));
        }
    }

    private static void Apply(ResourceDictionary dictionary, string theme, Color accent)
    {
        if (!dictionary.ThemeDictionaries.TryGetValue(theme, out var found) || found is not ResourceDictionary brushes) return;
        // Contrast of the WCAG, (lighter + 0.05) / (darker + 0.05): white wins when it is above that of black.
        var luminance = Luminance(accent);
        var level = 1.05 / (luminance + 0.05) >= (luminance + 0.05) / 0.05 ? byte.MaxValue : byte.MinValue;
        foreach (var key in TextBrushes)
        {
            // The controls hold this same brush, so its colour changes in all of them.
            if (brushes.TryGetValue(key, out var value) && value is SolidColorBrush brush)
                brush.Color = Color.FromArgb(brush.Color.A, level, level, level);
        }
    }

    private static double Luminance(Color color)
        => 0.2126 * Linear(color.R) + 0.7152 * Linear(color.G) + 0.0722 * Linear(color.B);

    private static double Linear(byte channel)
    {
        var value = channel / 255.0;
        return value <= 0.04045 ? value / 12.92 : Math.Pow((value + 0.055) / 1.055, 2.4);
    }
}
