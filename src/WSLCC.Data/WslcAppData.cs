namespace WSLCC.Data;

public static class WslcAppData
{
    private const string AppFolderName = "WSLCC";
    private const string PortableFolderName = "data";

    public static string ResolveDirectory()
        => ResolveDirectory(
            Path.GetDirectoryName(Environment.ProcessPath) ?? AppContext.BaseDirectory,
            AppContext.BaseDirectory,
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), AppFolderName));

    /// <summary>
    /// The data folder beside the program, or the one of the user when that folder cannot be written. A one-file build
    /// unpacks its content to another folder: it uses the folder of the user too, so that opening a download does not
    /// leave a folder beside it, unless a data folder is already there.
    /// </summary>
    public static string ResolveDirectory(string programFolder, string contentFolder, string userFolder)
    {
        var portable = Path.Combine(programFolder, PortableFolderName);
        var oneFile = !SameFolder(programFolder, contentFolder);
        return (!oneFile || Directory.Exists(portable)) && CanWrite(portable) ? portable : userFolder;
    }

    private static bool SameFolder(string first, string second)
        => string.Equals(
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(first)),
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(second)),
            StringComparison.OrdinalIgnoreCase);

    private static bool CanWrite(string directory)
    {
        try
        {
            Directory.CreateDirectory(directory);
            var probe = Path.Combine(directory, ".probe");
            File.WriteAllText(probe, "probe");
            File.Delete(probe);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static string LegacyComposeDirectory()
        => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            AppFolderName, "compose");
}
