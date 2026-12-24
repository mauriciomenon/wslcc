using System.Diagnostics;
using WSLCC.Core.Cli;
using WSLCC.Core.Services;

namespace WSLCC.App.Services;

internal static class TerminalLauncher
{
    /// <summary>Opens a terminal window that runs wslc in the given session (null: the default one).</summary>
    public static void Open(string? session, params string[] arguments)
        => Run(WslcRunner.FindExecutable() ?? "wslc", session is null ? arguments : ["--session", session, .. arguments]);

    /// <summary>Opens the shell of a distribution in the home folder of its user. One that is stopped starts.</summary>
    public static void OpenDistro(string name) => Run(SystemPrograms.Wsl, ["--distribution", name, "--cd", "~"]);

    // In Windows Terminal when it is installed, and in a console window otherwise.
    private static void Run(string program, IReadOnlyList<string> arguments)
    {
        try
        {
            using var terminal = Process.Start(new ProcessStartInfo("wt.exe", ["--", program, .. arguments]) { UseShellExecute = false });
        }
        catch (Exception ex)
        {
            global::WSLCC_App.App.WriteLog($"Windows Terminal 启动失败：{ex}");
            try
            {
                // Started through the shell, a console program gets a window of its own.
                using var process = Process.Start(new ProcessStartInfo(program, arguments) { UseShellExecute = true });
            }
            catch (Exception fallbackEx)
            {
                global::WSLCC_App.App.WriteLog($"{program} 终端启动失败：{fallbackEx}");
            }
        }
    }
}
