using Windows.Storage.Pickers;

namespace WSLCC.App.Services;

/// <summary>The file dialogs of Windows, owned by the main window. Each returns null when the user closed it.</summary>
internal static class FilePickers
{
    public static Task<string?> OpenComposeAsync() => OpenAsync(".yml", ".yaml");

    public static async Task<string?> OpenAsync(params string[] extensions)
    {
        var picker = new FileOpenPicker();
        foreach (var extension in extensions) picker.FileTypeFilter.Add(extension);
        return (await Own(picker).PickSingleFileAsync())?.Path;
    }

    /// <summary>Windows creates the chosen file, empty, when it did not exist.</summary>
    public static async Task<string?> SaveAsync(string name, params (string Label, string Extension)[] types)
    {
        var picker = new FileSavePicker { SuggestedFileName = name };
        foreach (var (label, extension) in types) picker.FileTypeChoices.Add(label, [extension]);
        return (await Own(picker).PickSaveFileAsync())?.Path;
    }

    public static async Task<string?> FolderAsync()
    {
        var picker = new FolderPicker { SuggestedStartLocation = PickerLocationId.ComputerFolder };
        picker.FileTypeFilter.Add("*");
        return (await Own(picker).PickSingleFolderAsync())?.Path;
    }

    // Without an owner window a picker of WinRT refuses to open in a program that is not packaged.
    private static T Own<T>(T picker)
    {
        WinRT.Interop.InitializeWithWindow.Initialize(
            picker, WinRT.Interop.WindowNative.GetWindowHandle(global::WSLCC_App.App.Main!));
        return picker;
    }
}
