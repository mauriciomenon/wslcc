namespace WSLCC.Core.Services;

/// <summary>
/// The full paths of the Windows programs the app starts. An elevated process must not look for a program by its
/// name: a file with that name in the current directory or in PATH would run as administrator.
/// </summary>
public static class SystemPrograms
{
    public static readonly string Explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
    public static readonly string Wsl = Path.Combine(Environment.SystemDirectory, "wsl.exe");
    public static readonly string Dism = Path.Combine(Environment.SystemDirectory, "dism.exe");
    public static readonly string MsiExec = Path.Combine(Environment.SystemDirectory, "msiexec.exe");
    public static readonly string PowerShell =
        Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
}
