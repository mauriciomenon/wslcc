using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.ExceptionServices;
using System.Text;
using System.Text.Json;

namespace WSLCC.Core.Cli;

public sealed class WslcRunner
{
    /// <param name="CheckOutputForErrors">False: the call is a probe. Neither the exit code nor the
    /// error text is checked and the caller reads whatever wslc wrote.</param>
    public sealed record RunOptions(bool CheckOutputForErrors = true);

    public const int SuccessExitCode = 0;

    private const string ExecutableName = "wslc.exe";

    private const string WslUtf8Variable = "WSL_UTF8";

    // Characters kept from the end of each stream of a streamed command.
    private const int StreamTailLimit = 8192;

    // Windows errors of a program that is not there.
    private const int FileNotFoundError = 2;
    private const int PathNotFoundError = 3;

    // The most that a cancellation waits for the program to end.
    private static readonly TimeSpan KillLimit = TimeSpan.FromSeconds(5);

    private readonly string? _executable;

    private string? _session;

    private static string? _executablePath;

    public WslcRunner()
    {
    }

    /// <summary>Runs another program in the same way: wsl.exe, or one that stands in for wslc in the tests.</summary>
    internal WslcRunner(string executable) => _executable = executable;

    public string? Session
    {
        get => Volatile.Read(ref _session);
        set => Volatile.Write(ref _session, string.IsNullOrWhiteSpace(value) ? null : value.Trim());
    }

    public async Task<string> RunAsync(IReadOnlyList<string> args, RunOptions? options = null, CancellationToken ct = default)
    {
        using var process = await StartProcessAsync(args, ct).ConfigureAwait(false);

        var stdoutTask = process.StandardOutput.ReadToEndAsync(ct);
        var stderrTask = process.StandardError.ReadToEndAsync(ct);
        try
        {
            await process.WaitForExitAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            KillAndWait(process);
            throw;
        }

        var stdout = await stdoutTask.ConfigureAwait(false);
        var stderr = await stderrTask.ConfigureAwait(false);

        if (options?.CheckOutputForErrors != false && IsFailure(process.ExitCode, stderr))
            throw CreateFailure(process.ExitCode, (stderr + "\n" + stdout).Trim());
        return stdout;
    }

    public async Task RunStreamingAsync(
        IReadOnlyList<string> args, IProgress<string>? progress, CancellationToken ct = default)
    {
        // The caller receives every line through progress. Only the end of each stream is kept here,
        // for the failure message, so a long pull or run uses constant memory. The first line that reports
        // an error is kept apart: the end of a long stream may no longer have it.
        var stdoutTail = new StringBuilder();
        var stderrTail = new StringBuilder();
        var firstError = string.Empty;

        var exitCode = await StreamLinesAsync(
            args,
            line =>
            {
                AppendTail(stdoutTail, line);
                progress?.Report(line);
            },
            line =>
            {
                AppendTail(stderrTail, line);
                if (firstError.Length == 0 && WslcErrorText.IsFailure(line)) firstError = line;
                progress?.Report(line);
            },
            ct).ConfigureAwait(false);

        if (!IsFailure(exitCode, firstError)) return;
        var errorText = stderrTail.ToString();
        if (!errorText.Contains(firstError, StringComparison.Ordinal)) errorText = firstError + Environment.NewLine + errorText;
        throw CreateFailure(exitCode, string.Concat(errorText, stdoutTail));
    }

    private static void AppendTail(StringBuilder tail, string line)
    {
        tail.AppendLine(line);
        // Cut at twice the limit, so the text moves once per StreamTailLimit characters and not once per line.
        if (tail.Length > StreamTailLimit * 2)
            tail.Remove(0, tail.Length - StreamTailLimit);
    }

    /// <summary>
    /// Hands each line to the caller as wslc writes it and returns the exit code. Nothing is stored,
    /// so a stream that never ends (<c>wslc events</c>) uses constant memory. The callbacks run on
    /// thread-pool threads: the lines of one stream arrive in order, the two streams may interleave.
    /// </summary>
    public async Task<int> StreamLinesAsync(
        IReadOnlyList<string> args, Action<string> onOutputLine, Action<string> onErrorLine, CancellationToken ct = default)
    {
        using var process = await StartProcessAsync(args, ct).ConfigureAwait(false);

        // .NET raises an exception of these handlers on a thread-pool thread, which ends the whole app.
        // The first one stops wslc and goes to the caller instead.
        ExceptionDispatchInfo? callbackFailure = null;
        void Handle(Action<string> callback, string? line)
        {
            if (line is null || callbackFailure is not null) return;
            try
            {
                callback(line);
            }
            catch (Exception ex)
            {
                Interlocked.CompareExchange(ref callbackFailure, ExceptionDispatchInfo.Capture(ex), null);
                KillProcessTree(process);
            }
        }

        process.OutputDataReceived += (_, e) => Handle(onOutputLine, e.Data);
        process.ErrorDataReceived += (_, e) => Handle(onErrorLine, e.Data);

        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        try
        {
            await process.WaitForExitAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            KillAndWait(process);
            throw;
        }

        process.WaitForExit();
        callbackFailure?.Throw();
        return process.ExitCode;
    }

    public async Task<IReadOnlyList<JsonElement>> RunJsonLinesAsync(IReadOnlyList<string> args, CancellationToken ct = default)
    {
        var output = await RunAsync(args, ct: ct).ConfigureAwait(false);
        return ParseJsonLines(output);
    }

    // Creating a process blocks for a while, and the callers are on the UI thread (one of them every 3 seconds).
    private Task<Process> StartProcessAsync(IReadOnlyList<string> args, CancellationToken ct)
        => Task.Run(() => StartProcess(args), ct);

    private Process StartProcess(IReadOnlyList<string> args)
    {
        var psi = new ProcessStartInfo(_executable ?? ResolveExecutable())
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = Environment.CurrentDirectory,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        // Without this variable wsl.exe writes UTF-16 to a pipe, and a message with an accent arrives broken.
        psi.Environment[WslUtf8Variable] = "1";

        var session = Session;
        if (session is not null)
        {
            psi.ArgumentList.Add("--session");
            psi.ArgumentList.Add(session);
        }

        foreach (var arg in args)
            psi.ArgumentList.Add(arg);

        try
        {
            return Process.Start(psi)
                ?? throw new WslcCliException(CoreText.Get("Runner.StartFailed"));
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode is FileNotFoundError or PathNotFoundError)
        {
            throw new WslcCliException(CoreText.Get("Runner.NotFound", psi.FileName));
        }
    }

    private static string ResolveExecutable()
    {
        var cached = Volatile.Read(ref _executablePath);
        if (cached is not null) return cached;

        // Only a path that exists is kept: after wslc is installed from the app, the next call must find it.
        var found = FindExecutable();
        if (found is null) return ExecutableName;
        Volatile.Write(ref _executablePath, found);
        return found;
    }

    /// <summary>The full path of wslc.exe, or null when it is not installed.</summary>
    public static string? FindExecutable() => FindOnPath(ExecutableName) ?? FindInKnownLocations();

    private static string? FindOnPath(string fileName)
    {
        var path = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrEmpty(path)) return null;
        foreach (var dir in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            try
            {
                var candidate = Path.Combine(dir.Trim('"'), fileName);
                if (File.Exists(candidate)) return candidate;
            }
            catch
            {
            }
        }
        return null;
    }

    private static string? FindInKnownLocations()
    {
        var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var candidates = new[]
        {
            Path.Combine(programFiles, "WSL", "wslc.exe"),
            Path.Combine(localAppData, "Microsoft", "WindowsApps", "wslc.exe"),
        };
        foreach (var candidate in candidates)
        {
            if (File.Exists(candidate)) return candidate;
        }
        return null;
    }

    // Whoever cancels may delete the files of the program next. Not WaitForExitAsync: it is content as soon as Windows
    // accepts the kill, while the program still has its files open.
    private static void KillAndWait(Process process)
    {
        KillProcessTree(process);
        process.WaitForExit(KillLimit);
    }

    internal static void KillProcessTree(Process process)
    {
        try
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
        }
        catch
        {
        }
    }

    private static IReadOnlyList<JsonElement> ParseJsonLines(string output)
    {
        var results = new List<JsonElement>();
        var failed = 0;
        foreach (var line in output.Split('\n'))
        {
            var trimmed = line.Trim();
            if (trimmed.Length == 0) continue;
            if (trimmed[0] != '{') { failed++; continue; }
            try
            {
                using var doc = JsonDocument.Parse(trimmed);
                results.Add(doc.RootElement.Clone());
            }
            catch (JsonException)
            {
                failed++;
            }
        }
        if (results.Count == 0 && failed > 0)
            throw new WslcCliException(
                CoreText.Get("Runner.NotJson", failed, Truncate(output)));
        return results;
    }

    private static string Truncate(string text, int max = 300)
    {
        text = text.Trim();
        return text.Length <= max ? text : text[..max] + "…";
    }

    /// <summary>
    /// wslc translates its messages to the Windows display language, so the exit code is the only
    /// signal that works in every language. The text check is the reserve for an error reported with
    /// exit code 0. It reads only what wslc wrote to the error stream: the standard output is data
    /// (a container named "e_shop", a label with "error:") and never decides a failure.
    /// </summary>
    internal static bool IsFailure(int exitCode, string errorText)
        => exitCode != SuccessExitCode || WslcErrorText.IsFailure(errorText);

    internal static WslcCliException CreateFailure(int exitCode, string combined)
    {
        var message = string.IsNullOrWhiteSpace(combined) ? $"wslc exit code {exitCode}" : combined;
        return WslcCliException.FromOutput(message, WslcErrorText.ExtractCode(combined));
    }
}