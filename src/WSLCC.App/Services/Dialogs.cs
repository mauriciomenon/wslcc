using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using WSLCC_App;

namespace WSLCC.App.Services;

/// <summary>The dialogs that several pages show in the same way.</summary>
internal static class Dialogs
{
    private const double TextMaxHeight = 420;

    /// <summary>Asks before something that is hard to undo, so closing is the default answer.</summary>
    /// <param name="confirmIsDefault">Only for what loses nothing: Enter confirms.</param>
    public static async Task<bool> ConfirmAsync(
        XamlRoot xamlRoot, string title, object content, string confirmText, bool confirmIsDefault = false)
    {
        var dialog = new ContentDialog
        {
            Title = title,
            Content = content,
            PrimaryButtonText = confirmText,
            CloseButtonText = L.Get("About.Cancel"),
            DefaultButton = confirmIsDefault ? ContentDialogButton.Primary : ContentDialogButton.Close,
            XamlRoot = xamlRoot,
        };
        return await dialog.ShowQueuedAsync() == ContentDialogResult.Primary;
    }

    /// <summary>Asks for data. The button that ends it works only while <paramref name="isComplete"/> is true.</summary>
    public static async Task<bool> FillInAsync(
        XamlRoot xamlRoot, string title, Panel fields, string doneText, Func<bool> isComplete)
    {
        var dialog = new ContentDialog
        {
            Title = title,
            Content = fields,
            PrimaryButtonText = doneText,
            CloseButtonText = L.Get("About.Cancel"),
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = xamlRoot,
        };
        void Check() => dialog.IsPrimaryButtonEnabled = isComplete();
        foreach (var text in fields.Children.OfType<TextBox>()) text.TextChanged += (_, _) => Check();
        foreach (var choice in fields.Children.OfType<ComboBox>()) choice.SelectionChanged += (_, _) => Check();
        Check();
        return await dialog.ShowQueuedAsync() == ContentDialogResult.Primary;
    }

    public static async Task ShowInfoAsync(XamlRoot xamlRoot, string title, object content)
    {
        var dialog = new ContentDialog
        {
            Title = title,
            Content = content,
            CloseButtonText = L.Get("ContainersPage.CloseButton"),
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = xamlRoot,
        };
        await dialog.ShowQueuedAsync();
    }

    /// <summary>Text such as JSON: it keeps its lines and scrolls both ways.</summary>
    public static ScrollViewer TextViewer(string text, double maxHeight = TextMaxHeight) => new()
    {
        HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        MaxHeight = maxHeight,
        Content = new TextBlock
        {
            Text = text,
            FontFamily = new FontFamily("Consolas"),
            FontSize = 12,
            IsTextSelectionEnabled = true,
        },
    };
}
