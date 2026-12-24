using System.Diagnostics;

namespace WSLCC.App.Services;

internal static class TerminalLauncher
{
    /// <summary>
    /// Opens a terminal window that runs wslc in the given session (null: the default one), in Windows
    /// Terminal when it is installed and in a console window otherwise.
    /// </summary>
    public static void Open(string? session, params string[] arguments)
    {
        string[] command = session is null ? ["wslc", .. arguments] : ["wslc", "--session", session, .. arguments];
        try
        {
            using var terminal = Process.Start(new ProcessStartInfo("wt.exe", ["--", .. command]) { UseShellExecute = false });
        }
        catch (Exception ex)
        {
            global::WSLCC_App.App.WriteLog($"Windows Terminal 启动失败：{ex}");
            try
            {
                // Started through the shell, a console program gets a window of its own.
                var console = new ProcessStartInfo(command[0]) { UseShellExecute = true };
                foreach (var argument in command.Skip(1)) console.ArgumentList.Add(argument);
                using var process = Process.Start(console);
            }
            catch (Exception fallbackEx)
            {
                global::WSLCC_App.App.WriteLog($"wslc 终端启动失败：{fallbackEx}");
            }
        }
    }
}
