using System.Diagnostics;
using WSLCC.Core.Services;

namespace WSLCC.App.Services;

/// <summary>Shows folders and files in Explorer. A start that fails reaches the caller.</summary>
internal static class ExplorerLauncher
{
    public static void Open(string folder) => Start($"\"{folder}\"");

    /// <summary>Opens the folder of a file with the file selected, or only the folder when the file does not exist yet.</summary>
    public static void Show(string file)
    {
        if (File.Exists(file)) Start($"/select,\"{file}\"");
        else if (Path.GetDirectoryName(file) is { } folder && Directory.Exists(folder)) Open(folder);
    }

    // One text and not a list of arguments: Explorer reads /select,"path" by a rule of its own.
    private static void Start(string arguments)
    {
        using var explorer = Process.Start(new ProcessStartInfo(SystemPrograms.Explorer, arguments) { UseShellExecute = true });
    }
}
