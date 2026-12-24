namespace WSLCC.App.Services;

internal static class ComposeFilePicker
{
    /// <returns>The path of the chosen compose file, or null when the user closed the picker.</returns>
    public static async Task<string?> PickAsync()
    {
        var picker = new Windows.Storage.Pickers.FileOpenPicker();
        picker.FileTypeFilter.Add(".yml");
        picker.FileTypeFilter.Add(".yaml");
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(global::WSLCC_App.App.Main!);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);
        var file = await picker.PickSingleFileAsync();
        return file?.Path;
    }
}
