using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace WSLCC.Core.Cli;

public sealed partial class WslcRunner
{
    public sealed record RunOptions(bool ThrowOnWslcError = true, bool CheckOutputForErrors = true);

    private const int SuccessExitCode = 0;

    private string? _session;

    private static string? _executablePath;

    public string? Session
    {
        get => Volatile.Read(ref _session);
        set => Volatile.Write(ref _session, string.IsNullOrWhiteSpace(value) ? null : value.Trim());
    }

    public async Task<string> RunAsync(IReadOnlyList<string> args, RunOptions? options = null, CancellationToken ct = default)
    {
        using var process = StartProcess(args);

        var stdoutTask = process.StandardOutput.ReadToEndAsync(ct);
        var stderrTask = process.StandardError.ReadToEndAsync(ct);
        try
        {
            await process.WaitForExitAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            KillProcessTree(process);
            throw;
        }

        var stdout = await stdoutTask.ConfigureAwait(false);
        var stderr = await stderrTask.ConfigureAwait(false);
        var combined = (stderr + "\n" + stdout).Trim();

        if (options?.CheckOutputForErrors != false && IsFailure(process.ExitCode, combined))
        {
            if (options?.ThrowOnWslcError == false) return stdout;
            throw CreateFailure(process.ExitCode, combined);
        }
        return stdout;
    }

    public async Task RunStreamingAsync(
        IReadOnlyList<string> args, RunOptions? options, IProgress<string>? progress, CancellationToken ct = default)
    {
        // The output is kept only to look for an error at the end, so a caller that skips the check stores nothing.
        var checkErrors = options?.CheckOutputForErrors != false;
        var stdout = new StringBuilder();
        var stderr = new StringBuilder();

        var exitCode = await StreamLinesAsync(
            args,
            line =>
            {
                if (checkErrors) stdout.AppendLine(line);
                progress?.Report(line);
            },
            line =>
            {
                if (checkErrors) stderr.AppendLine(line);
                progress?.Report(line);
            },
            ct).ConfigureAwait(false);

        if (!checkErrors) return;
        var combined = string.Concat(stderr, stdout);
        if (IsFailure(exitCode, combined))
            throw CreateFailure(exitCode, combined);
    }

    /// <summary>
    /// Hands each line to the caller as wslc writes it and returns the exit code. Nothing is stored,
    /// so a stream that never ends (<c>wslc events</c>) uses constant memory. The callbacks run on
    /// thread-pool threads: the lines of one stream arrive in order, the two streams may interleave.
    /// </summary>
    public async Task<int> StreamLinesAsync(
        IReadOnlyList<string> args, Action<string> onOutputLine, Action<string> onErrorLine, CancellationToken ct = default)
    {
        using var process = StartProcess(args);

        process.OutputDataReceived += (_, e) =>
        {
            if (e.Data is not null) onOutputLine(e.Data);
        };
        process.ErrorDataReceived += (_, e) =>
        {
            if (e.Data is not null) onErrorLine(e.Data);
        };

        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        try
        {
            await process.WaitForExitAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            KillProcessTree(process);
            throw;
        }

        process.WaitForExit();
        return process.ExitCode;
    }

    public async Task<IReadOnlyList<JsonElement>> RunJsonLinesAsync(IReadOnlyList<string> args, CancellationToken ct = default)
    {
        var output = await RunAsync(args, ct: ct).ConfigureAwait(false);
        return ParseJsonLines(output);
    }

    private Process StartProcess(IReadOnlyList<string> args)
    {
        var psi = new ProcessStartInfo(ResolveExecutable())
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = Environment.CurrentDirectory,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };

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
                ?? throw new WslcCliException("无法启动 wslc.exe。");
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 2)
        {
            throw new WslcCliException(
                "未找到 wslc.exe。请先安装 WSL 容器 CLI 并确保其位于 PATH 中，"
                + "或在管理员终端执行 wsl --update 后重启应用。"
                + $"（搜索路径：{psi.FileName}）");
        }
    }

    private static string ResolveExecutable()
    {
        var cached = Volatile.Read(ref _executablePath);
        if (cached is not null) return cached;

        var resolved = FindOnPath("wslc.exe") ?? FindInKnownLocations() ?? "wslc.exe";
        Volatile.Write(ref _executablePath, resolved);
        return resolved;
    }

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

    private static void KillProcessTree(Process process)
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
                $"wslc 输出无法解析为 JSON（{failed} 行非 JSON）：{Truncate(output)}");
        return results;
    }

    private static string Truncate(string text, int max = 300)
    {
        text = text.Trim();
        return text.Length <= max ? text : text[..max] + "…";
    }

    /// <summary>
    /// wslc translates its messages to the Windows display language, so the exit code is the only
    /// signal that works in every language. The text check stays for output that reports an error
    /// and still exits with 0.
    /// </summary>
    internal static bool IsFailure(int exitCode, string combined)
        => exitCode != SuccessExitCode || IsWslcError(combined);

    internal static WslcCliException CreateFailure(int exitCode, string combined)
    {
        var message = string.IsNullOrWhiteSpace(combined) ? $"wslc exit code {exitCode}" : combined;
        return WslcCliException.FromOutput(message, ExtractErrorCode(combined));
    }

    private static bool IsWslcError(string combined)
    {
        if (string.IsNullOrWhiteSpace(combined)) return false;
        if (combined.Contains("灾难性故障", StringComparison.Ordinal)) return true;
        if (combined.Contains("Catastrophic", StringComparison.OrdinalIgnoreCase)) return true;
        if (combined.Contains("错误代码", StringComparison.Ordinal)) return true;
        if (combined.Contains("Error code", StringComparison.OrdinalIgnoreCase)) return true;
        foreach (var line in combined.Split('\n'))
        {
            if (line.TrimStart().StartsWith("error:", StringComparison.OrdinalIgnoreCase)) return true;
        }
        if (HresultPattern().IsMatch(combined)) return true;
        return false;
    }

    internal static string? ExtractErrorCode(string combined)
    {
        var match = ErrorCodePattern().Match(combined);
        if (match.Success) return match.Groups[1].Value;
        // The label before the code is translated ("Código de erro:"); the code itself is not.
        var token = ErrorCodeTokenPattern().Match(combined);
        return token.Success ? token.Value : null;
    }

    [GeneratedRegex(@"(?:错误代码|Error code)\s*[：:]\s*([A-Za-z0-9_]+)", RegexOptions.IgnoreCase)]
    private static partial Regex ErrorCodePattern();

    [GeneratedRegex(@"\b(?:[A-Z]+_)?E_[A-Z0-9_]+\b")]
    private static partial Regex ErrorCodeTokenPattern();

    [GeneratedRegex(@"\bE_[A-Z0-9]+\b", RegexOptions.IgnoreCase)]
    private static partial Regex HresultPattern();
}