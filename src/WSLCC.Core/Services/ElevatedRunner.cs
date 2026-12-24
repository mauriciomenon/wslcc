using System.Diagnostics;
using System.Text;

namespace WSLCC.Core.Services;

/// <summary>Why an elevated run ended without an exit code of the program.</summary>
public enum ElevatedFailure
{
    None,
    Declined,
    TimedOut,
    Failed,
}

public sealed record ElevatedResult(int ExitCode, string Output, ElevatedFailure Failure = ElevatedFailure.None)
{
    public bool Success => ExitCode == 0;

    public static ElevatedResult Failed(string message, ElevatedFailure failure = ElevatedFailure.Failed)
        => new(-1, message, failure);
}

public interface IElevatedRunner
{
    Task<ElevatedResult> RunAsync(string fileName, IReadOnlyList<string> arguments, CancellationToken ct = default);

    Task<ElevatedResult> RunScriptAsync(string script, CancellationToken ct = default);
}

public sealed class ElevatedRunner : IElevatedRunner
{
    // ERROR_CANCELLED: the user refused the UAC prompt.
    internal const int UacDeclinedError = 1223;

    // PowerShell ends a quoted string at any of these, not only at the ASCII apostrophe.
    private const string SingleQuotes = "'\u2018\u2019\u201A\u201B";

    private static readonly string[] EncodedCommandSwitches =
        ["-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-EncodedCommand"];

    private static readonly TimeSpan DefaultTimeout = TimeSpan.FromMinutes(10);

    // Tests replace these two to run the same code with no UAC prompt and no ten-minute wait.
    internal Func<ProcessStartInfo, Process?> StartProcess { get; init; } = Process.Start;

    internal TimeSpan Timeout { get; init; } = DefaultTimeout;

    public Task<ElevatedResult> RunScriptAsync(string script, CancellationToken ct = default)
        => RunAsync(SystemPrograms.PowerShell, [.. EncodedCommandSwitches, Encode(script)], ct);

    public async Task<ElevatedResult> RunAsync(string fileName, IReadOnlyList<string> arguments, CancellationToken ct = default)
    {
        var outputPath = Path.Combine(Path.GetTempPath(), $"wslcc-elevated-{Guid.NewGuid():N}.log");
        var exitPath = Path.Combine(Path.GetTempPath(), $"wslcc-elevated-{Guid.NewGuid():N}.exit");

        var inner = BuildCommand(fileName, arguments, outputPath, exitPath);

        var psi = new ProcessStartInfo
        {
            FileName = SystemPrograms.PowerShell,
            Arguments = $"{string.Join(' ', EncodedCommandSwitches)} {Encode(inner)}",
            UseShellExecute = true,
            Verb = "runas",
            WindowStyle = ProcessWindowStyle.Hidden,
            WorkingDirectory = Environment.SystemDirectory,
        };

        try
        {
            // The start returns only when the UAC prompt is answered: on the caller's thread it would freeze the window.
            using var process = await Task.Run(() => StartProcess(psi), ct).ConfigureAwait(false);
            if (process is null)
                return ElevatedResult.Failed(CoreText.Get("Elevated.StartFailed"));

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(Timeout);
            try
            {
                await process.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                try { process.Kill(entireProcessTree: true); } catch { }
                if (ct.IsCancellationRequested) throw;
                return ElevatedResult.Failed(CoreText.Get("Elevated.TimedOut", Timeout.TotalMinutes), ElevatedFailure.TimedOut);
            }

            var output = await ReadTextAsync(outputPath).ConfigureAwait(false);
            var exitCode = await ReadExitCodeAsync(exitPath).ConfigureAwait(false);
            if (exitCode is null)
                return ElevatedResult.Failed(string.IsNullOrWhiteSpace(output)
                    ? CoreText.Get("Elevated.NoExitCode")
                    : output);

            return new ElevatedResult(exitCode.Value, output);
        }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == UacDeclinedError)
        {
            return ElevatedResult.Failed(CoreText.Get("Elevated.Declined"), ElevatedFailure.Declined);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return ElevatedResult.Failed(CoreText.Get("Elevated.Failed", ex.Message));
        }
        finally
        {
            TryDelete(outputPath);
            TryDelete(exitPath);
        }
    }

    private static async Task<string> ReadTextAsync(string path)
    {
        try
        {
            if (!File.Exists(path)) return string.Empty;
            // A program that writes UTF-16 whatever WSL_UTF8 says leaves a NUL after each character.
            return (await File.ReadAllTextAsync(path).ConfigureAwait(false)).Replace("\0", string.Empty);
        }
        catch
        {
            return string.Empty;
        }
    }

    private static async Task<int?> ReadExitCodeAsync(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            var text = (await File.ReadAllTextAsync(path).ConfigureAwait(false)).Trim();
            return int.TryParse(text, out var value) ? value : null;
        }
        catch
        {
            return null;
        }
    }

    internal static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch
        {
        }
    }

    /// <summary>
    /// The PowerShell line that runs one program and leaves its output and its exit code in two files.
    /// Each value is a quoted literal, so no character of it is read as PowerShell syntax. The pipeline
    /// makes PowerShell wait for a window program such as msiexec. UTF-8 is set on both sides because
    /// wsl.exe writes UTF-16 by default. The files are written by .NET: Out-File cuts long lines, and it lives in
    /// a module that PowerShell would look for in the folders of the user first, with administrator rights.
    /// </summary>
    internal static string BuildCommand(
        string fileName, IReadOnlyList<string> arguments, string outputPath, string exitPath)
    {
        var command = new StringBuilder("[Console]::OutputEncoding = [Text.Encoding]::UTF8; $env:WSL_UTF8 = '1'; $out = [IO.StreamWriter]::new(");
        command.Append(Quote(outputPath)).Append("); & ").Append(Quote(fileName));
        foreach (var argument in arguments)
        {
            if (!ArrivesIntact(argument))
                throw new ArgumentException(
                    $"Windows PowerShell cannot pass this argument to a program unchanged: {argument}", nameof(arguments));
            command.Append(' ').Append(Quote(argument));
        }
        command.Append(" 2>&1 | ForEach-Object { $out.WriteLine(\"$_\") }; $out.Dispose(); [IO.File]::WriteAllText(").Append(Quote(exitPath));
        return command.Append(", \"$LASTEXITCODE\")").ToString();
    }

    // Windows PowerShell 5.1 does not escape what it hands to a program: it drops an empty argument, and a
    // double quote, or a backslash before the closing quote it adds, merges the argument with the next ones.
    private static bool ArrivesIntact(string argument)
        => argument.Length > 0
            && !argument.Contains('"')
            && !(argument.EndsWith('\\') && argument.Any(char.IsWhiteSpace));

    internal static string Quote(string value)
    {
        var quoted = new StringBuilder("'", value.Length + 2);
        foreach (var c in value)
        {
            quoted.Append(c);
            if (SingleQuotes.Contains(c)) quoted.Append(c);
        }
        return quoted.Append('\'').ToString();
    }

    private static string Encode(string script) => Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
}
