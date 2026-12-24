using Microsoft.UI.Xaml.Controls;

namespace WSLCC.App.Services;

/// <summary>
/// WinUI allows one open ContentDialog per window and throws when a second one opens. Most callers are
/// event handlers, where that exception ends the app, so a second dialog waits for the first to close.
/// </summary>
internal static class DialogQueue
{
    private static readonly SemaphoreSlim Gate = new(1, 1);

    public static async Task<ContentDialogResult> ShowQueuedAsync(this ContentDialog dialog)
    {
        await Gate.WaitAsync();
        try
        {
            // A dialog lives outside the page, so it would keep the Windows theme when the app uses another one.
            dialog.RequestedTheme = WSLCC_App.MainWindow.ToElementTheme(WSLCC_App.App.CurrentTheme);
            return await dialog.ShowAsync();
        }
        finally
        {
            Gate.Release();
        }
    }
}
