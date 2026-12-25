using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Windows.UI;
using Windows.UI.ViewManagement;

namespace WSLCC.App.Services;

/// <summary>
/// WinUI writes on the accent colour in black in the dark theme and in white in the light one: the palette of Windows
/// normally has a light shade for the dark theme. A dark accent colour has none, and the text of the main buttons was
/// hard to read. This picks for each theme whichever of the two stands out more. For text in the accent colour, as in a
/// link, it moves the shade of Windows away from the card behind it until it can be read.
/// </summary>
internal static class AccentContrast
{
    private static readonly string[] TextBrushes = ["TextOnAccentFillColorPrimaryBrush", "TextOnAccentFillColorSecondaryBrush"];

    private static readonly string[] AccentTextBrushes = ["AccentTextFillColorPrimaryBrush", "AccentTextFillColorSecondaryBrush"];

    // The least that the WCAG asks for text of this size.
    private const double MinimumContrast = 4.5;

    private const double BlendStep = 0.01;

    // What the cards of each theme look like on the screen.
    private static readonly Color DarkCard = Color.FromArgb(byte.MaxValue, 0x2B, 0x2B, 0x2B);
    private static readonly Color LightCard = Color.FromArgb(byte.MaxValue, 0xFB, 0xFB, 0xFB);

    public static void Apply(ResourceDictionary resources)
    {
        var palette = new UISettings();
        foreach (var dictionary in resources.MergedDictionaries)
        {
            Apply(dictionary, "Default", palette.GetColorValue(UIColorType.AccentLight2));
            Apply(dictionary, "Light", palette.GetColorValue(UIColorType.AccentDark1));
            SetColor(dictionary, "Default", AccentTextBrushes, Readable(palette.GetColorValue(UIColorType.AccentLight3), DarkCard, byte.MaxValue));
            SetColor(dictionary, "Light", AccentTextBrushes, Readable(palette.GetColorValue(UIColorType.AccentDark2), LightCard, byte.MinValue));
        }
    }

    private static void Apply(ResourceDictionary dictionary, string theme, Color accent)
    {
        var level = Contrast(accent, Colors.White) >= Contrast(accent, Colors.Black) ? byte.MaxValue : byte.MinValue;
        SetColor(dictionary, theme, TextBrushes, Color.FromArgb(byte.MaxValue, level, level, level));
    }

    private static void SetColor(ResourceDictionary dictionary, string theme, string[] keys, Color color)
    {
        if (!dictionary.ThemeDictionaries.TryGetValue(theme, out var found) || found is not ResourceDictionary brushes) return;
        foreach (var key in keys)
        {
            // The controls hold this same brush, so its colour changes in all of them.
            if (brushes.TryGetValue(key, out var value) && value is SolidColorBrush brush)
                brush.Color = Color.FromArgb(brush.Color.A, color.R, color.G, color.B);
        }
    }

    /// <summary>The colour itself, or with the least white (or black) that makes it readable on <paramref name="card"/>.</summary>
    private static Color Readable(Color color, Color card, byte level)
    {
        for (var amount = 0.0; amount < 1; amount += BlendStep)
        {
            var mixed = Color.FromArgb(byte.MaxValue, Mix(color.R), Mix(color.G), Mix(color.B));
            if (Contrast(mixed, card) >= MinimumContrast) return mixed;
            byte Mix(byte channel) => (byte)Math.Round(channel + (level - channel) * amount);
        }
        return Color.FromArgb(byte.MaxValue, level, level, level);
    }

    // Contrast of the WCAG: (lighter + 0.05) / (darker + 0.05).
    private static double Contrast(Color one, Color other)
    {
        var (a, b) = (Luminance(one) + 0.05, Luminance(other) + 0.05);
        return Math.Max(a, b) / Math.Min(a, b);
    }

    private static double Luminance(Color color)
        => 0.2126 * Linear(color.R) + 0.7152 * Linear(color.G) + 0.0722 * Linear(color.B);

    private static double Linear(byte channel)
    {
        var value = channel / 255.0;
        return value <= 0.04045 ? value / 12.92 : Math.Pow((value + 0.055) / 1.055, 2.4);
    }
}
