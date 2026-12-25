using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using WSLCC.Core;
using WSLCC.Core.Cli;
using WSLCC.Core.Services;

/// <summary>The elevated path without elevation: the same PowerShell line runs with the rights of the test.</summary>
internal static class ElevationTests
{
    private const int ExitCode = 7;

    // cscript turns some characters into others when it writes, so each one outside ASCII is written as its code.
    private const string EchoScript = """
        For Each a In WScript.Arguments
            text = ""
            For i = 1 To Len(a)
                code = AscW(Mid(a, i, 1))
                If code < 0 Or code > 126 Then text = text & "<" & Hex(code) & ">" Else text = text & Mid(a, i, 1)
            Next
            WScript.Echo "[" & text & "]"
        Next
        """;

    // The apostrophe and the space are on purpose: a user name can have both.
    private static readonly string Folder = Path.Combine(Path.GetTempPath(), $"wslcc test's {Guid.NewGuid():N}");

    public static IEnumerable<(string Name, Action Run)> Tests =>
    [
        ("elevation: every argument reaches the program unchanged", ArgumentsArriveUnchanged),
        ("elevation: a window program is waited for and its exit code read", WaitsForWindowProgram),
        ("elevation: an argument PowerShell would break is refused", RefusesArgumentThatWouldBreak),
        ("elevation: a refused prompt is told apart from a failure", TellsRefusedPrompt),
        ("elevation: a run that does not end stops at the time limit", TimeLimitEndsTheRun),
        ("provisioning: a refused prompt opens no second prompt", RefusedPromptEndsTheChain),
        ("provisioning: a program that did not start opens no second prompt", FailedStartEndsTheChain),
        ("provisioning: an uninstall that needs a restart says so", UninstallAsksForRestart),
        ("provisioning: an installer that asks for a restart has done its work", RestartAfterInstallIsDone),
        ("provisioning: wsl --uninstall that asks for a restart is not sent to msiexec", RestartAfterUninstallIsDone),
        ("provisioning: only Microsoft Corporation itself is accepted as the signer", SignerNameIsWhole),
        ("provisioning: the installer runs only for a file signed by Microsoft", InstallsOnlySignedFile),
        ("provisioning: the stage of each combination of probes", StageOfEachCombination),
        ("provisioning: the installer has the name of the architecture", InstallerNameHasArchitecture),
    ];

    // Same start, without the UAC verb.
    private static ElevatedRunner NotElevated(TimeSpan? limit = null) => new()
    {
        Timeout = limit ?? TimeSpan.FromMinutes(2),
        StartProcess = info =>
        {
            info.Verb = string.Empty;
            return Process.Start(info);
        },
    };

    private static void InFolder(Action run)
    {
        Directory.CreateDirectory(Folder);
        try { run(); }
        finally { Directory.Delete(Folder, recursive: true); }
    }

    private static string Script(string name, string text)
    {
        var path = Path.Combine(Folder, name);
        File.WriteAllText(path, text);
        return path;
    }

    private static void ArgumentsArriveUnchanged() => InFolder(() =>
    {
        // The last one is longer than a line of the console: the output must not be cut there.
        string[] values = ["{A-1}", "it's", "it\u2019s", "a;b", "a&b", "$HOME", "(x)", "a,b", "two words", new string('x', 300)];
        var echo = Script("echo.vbs", $"{EchoScript}\r\nWScript.Quit {ExitCode}");
        var result = NotElevated().RunAsync("cscript.exe", ["//Nologo", echo, .. values]).GetAwaiter().GetResult();
        Check.Equal(ExitCode, result.ExitCode, "exit code");
        var lines = result.Output.Split('\n').Select(line => line.Trim('\r', '\uFEFF')).Where(line => line.Length > 0);
        Check.Equal(string.Join('|', values.Select(v => $"[{InAscii(v)}]")), string.Join('|', lines), "arguments");

        static string InAscii(string value) => string.Concat(value.Select(c => c > 126 ? $"<{(int)c:X}>" : c.ToString()));
    });

    private static void TimeLimitEndsTheRun()
    {
        var watch = Stopwatch.StartNew();
        // ping would run for a minute.
        var result = NotElevated(TimeSpan.FromSeconds(1)).RunAsync("ping.exe", ["-n", "60", "127.0.0.1"]).GetAwaiter().GetResult();
        Check.Equal(ElevatedFailure.TimedOut, result.Failure, "reason");
        Check.True(!result.Success, "a run that did not end is not a success");
        Check.True(watch.Elapsed < TimeSpan.FromSeconds(30), $"ended after {watch.Elapsed.TotalSeconds:F1} s");
    }

    private static void WaitsForWindowProgram() => InFolder(() =>
    {
        var quit = Script("quit.vbs", "WScript.Sleep 500: WScript.Quit " + ExitCode);
        var result = NotElevated().RunAsync("wscript.exe", ["//B", quit]).GetAwaiter().GetResult();
        Check.Equal(ExitCode, result.ExitCode, "exit code of a window program");
    });

    private static void RefusesArgumentThatWouldBreak()
    {
        foreach (var argument in new[] { string.Empty, "a\"b", "C:\\two words\\" })
        {
            var threw = false;
            try { ElevatedRunner.BuildCommand("x.exe", [argument], "o", "e"); }
            catch (ArgumentException) { threw = true; }
            Check.True(threw, $"argument '{argument}' is refused");
        }
    }

    private static ElevatedRunner Refusing(Action onPrompt) => new()
    {
        StartProcess = _ =>
        {
            onPrompt();
            // ERROR_CANCELLED, written out: the constant under test must not check itself.
            throw new Win32Exception(1223);
        },
    };

    private static void TellsRefusedPrompt()
    {
        var result = Refusing(() => { }).RunAsync("x.exe", []).GetAwaiter().GetResult();
        Check.Equal(ElevatedFailure.Declined, result.Failure, "reason");
    }

    private static void RefusedPromptEndsTheChain()
    {
        var prompts = 0;
        var runner = new WslcRunner();
        var service = new WslcProvisioningService(
            runner, Refusing(() => prompts++), new WslcInstallService(runner), new WslcSettingsFileService(), new WslcCapabilities(runner));
        Check.True(!service.UpgradeAsync().GetAwaiter().GetResult().Success, "the upgrade failed");
        Check.Equal(1, prompts, "prompts of the upgrade");
        Check.True(!service.InstallAsync(enableComponents: false).GetAwaiter().GetResult().Success, "the install failed");
        Check.Equal(2, prompts, "prompts after the install");
    }

    // No network, no wslc and no UAC: what each of them would answer is given here.
    private static WslcProvisioningService Service(IElevatedRunner elevated)
    {
        // where.exe stands for wslc: it knows none of its commands.
        var runner = new WslcRunner("where.exe");
        return new WslcProvisioningService(
            runner, elevated, new NoReleases(), new WslcSettingsFileService(Path.Combine(Folder, "settings.yaml")), new WslcCapabilities(runner))
        {
            FindProductCode = () => "{A-1}",
        };
    }

    private static void FailedStartEndsTheChain()
    {
        var prompts = 0;
        var service = Service(new ElevatedRunner
        {
            StartProcess = _ =>
            {
                prompts++;
                return null;
            },
        });
        Check.True(!service.UpgradeAsync().GetAwaiter().GetResult().Success, "the upgrade failed");
        Check.True(!service.InstallAsync(enableComponents: false).GetAwaiter().GetResult().Success, "the install failed");
        Check.Equal(2, prompts, "one prompt for each");
    }

    private static void UninstallAsksForRestart()
    {
        // wsl --uninstall does not know an MSI installation; msiexec then ends with 3010, "restart required".
        var elevated = new Answers(program => program.EndsWith("msiexec.exe", StringComparison.OrdinalIgnoreCase) ? 3010 : 1);
        var result = Service(elevated).UninstallAsync(removeData: false).GetAwaiter().GetResult();
        Check.True(result.Success, result.Message);
        Check.True(result.RebootRequired, "the caller knows that a restart is missing");
        Check.True(result.Message.Contains("Restart"), $"message: {result.Message}");

        var failed = Service(new Answers(_ => 1603)).UninstallAsync(removeData: false).GetAwaiter().GetResult();
        Check.True(!failed.Success && failed.Message.Contains("1603"), $"message: {failed.Message}");
    }

    private static void RestartAfterUninstallIsDone()
    {
        // 3010 from wsl.exe itself: the package is gone, and msiexec would only say that there is nothing to remove.
        var programs = new List<string>();
        var elevated = new Answers(program =>
        {
            programs.Add(Path.GetFileName(program).ToLowerInvariant());
            return 3010;
        });

        var result = Service(elevated).UninstallAsync(removeData: false).GetAwaiter().GetResult();
        Check.True(result is { Success: true, RebootRequired: true }, $"uninstall: {result.Message}");
        Check.Equal("wsl.exe", string.Join(',', programs), "programs that ran");
    }

    private static void RestartAfterInstallIsDone()
    {
        // 3010: wsl.exe did what was asked, and Windows wants a restart before it works.
        var runs = 0;
        var elevated = new Answers(_ =>
        {
            runs++;
            return 3010;
        });

        var installed = Service(elevated).InstallAsync(enableComponents: false).GetAwaiter().GetResult();
        Check.True(installed is { Success: true, RebootRequired: true }, $"install: {installed.Message}");
        Check.True(installed.Message.Contains("Restart"), $"message of the install: {installed.Message}");
        Check.Equal(1, runs, "installers that ran for the install");
        Check.Equal("wsl.exe|--install|--no-distribution|--no-launch", string.Join("; ", elevated.Calls), "what the install ran");

        var updated = Service(elevated).UpgradeAsync().GetAwaiter().GetResult();
        Check.True(updated is { Success: true, RebootRequired: true }, $"update: {updated.Message}");
        Check.Equal(2, runs, "installers that ran after the update");
        Check.Equal("wsl.exe|--update", elevated.Calls[^1], "what the update ran");
    }

    private static void SignerNameIsWhole()
    {
        Check.True(IsMicrosoft("CN=Microsoft Corporation, O=Microsoft Corporation, L=Redmond, S=Washington, C=US"), "Microsoft");
        Check.True(IsMicrosoft("O=Microsoft Corporation"), "the organization alone");
        Check.True(!IsMicrosoft("CN=x, O=Microsoft Corporation Ltd, C=US"), "a longer name");
        Check.True(!IsMicrosoft("CN=Microsoft Corporation, O=Someone Else, C=US"), "another organization");

        static bool IsMicrosoft(string subject) => Regex.IsMatch(subject, WslcProvisioningService.MsiSignerPattern);
    }

    private sealed class Answers(Func<string, int> exitCode) : IElevatedRunner
    {
        // Each call: the name of the program and its arguments, with a bar between them so that two arguments
        // given as one do not read the same.
        public List<string> Calls { get; } = [];

        public Task<ElevatedResult> RunAsync(string fileName, IReadOnlyList<string> arguments, CancellationToken ct = default)
        {
            Calls.Add(string.Join('|', [Path.GetFileName(fileName).ToLowerInvariant(), .. arguments]));
            return Task.FromResult(new ElevatedResult(exitCode(fileName), "output"));
        }

        public Task<ElevatedResult> RunScriptAsync(string script, CancellationToken ct = default)
            => throw new InvalidOperationException("no script is expected");
    }

    private sealed class NoReleases : IWslcInstallService
    {
        public Task<WslcInstallInfo> GetStatusAsync(CancellationToken ct = default) => throw new NotSupportedException();

        public Task<(string? Version, string? Error)> GetLatestVersionAsync(CancellationToken ct = default)
            => Task.FromResult<(string?, string?)>((null, "no network in the tests"));

        public Task<string> RunInstallOrUpgradeAsync() => throw new NotSupportedException();
    }

    private static void InstallsOnlySignedFile() => InFolder(() =>
    {
        // A harmless program in the place of msiexec: it leaves a mark and ends with a known code.
        var mark = Path.Combine(Folder, "ran.txt");
        var installer = Script("installer.cmd", $"@echo ran> \"{mark}\"\r\n@exit /b {ExitCode}\r\n");

        var unsigned = Script("unsigned.msi", "not an installer");
        var refused = Install(unsigned);
        Check.Equal(1, refused.ExitCode, "exit code for the unsigned file");
        Check.True(refused.Output.Contains("not signed by Microsoft"), $"message: {refused.Output}");
        Check.True(!File.Exists(mark), "the installer did not run for the unsigned file");

        // The message goes into the script and comes back through two Windows PowerShell processes: the letters
        // outside ASCII of each language have to arrive as they left.
        var table = CoreText.Table;
        try
        {
            foreach (var translated in new[] { CoreStrings.PtBr, CoreStrings.Zh })
            {
                CoreText.Table = translated;
                var output = Install(unsigned).Output;
                Check.True(translated["Provision.MsiNotSigned"].Split("{0}").All(output.Contains), $"translated message: {output}");
            }
        }
        finally
        {
            CoreText.Table = table;
        }

        // PowerShell 7 and the .NET host carry an embedded Microsoft signature, as the WSL installer does.
        var signed = Process.GetCurrentProcess().MainModule!.FileName is { } self && Path.GetFileName(self) == "dotnet.exe"
            ? self
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "dotnet", "dotnet.exe");
        var accepted = Install(signed);
        Check.Equal(ExitCode, accepted.ExitCode, $"exit code for the signed file ({accepted.Output})");
        Check.True(File.Exists(mark), "the installer ran for the signed file");
        Check.Equal(0, Directory.GetFiles(Folder, "wslcc-*.msi").Length, "copies left behind");

        ElevatedResult Install(string msi) => NotElevated()
            .RunScriptAsync(WslcProvisioningService.BuildMsiInstallScript(msi, Folder, installer)).GetAwaiter().GetResult();
    });

    private static void StageOfEachCombination()
    {
        Expect(WslcLifecycleStage.NotInstalled, package: false);
        Expect(WslcLifecycleStage.Running);
        Expect(WslcLifecycleStage.Running, reboot: true);
        Expect(WslcLifecycleStage.RebootRequired, data: false, reboot: true);
        Expect(WslcLifecycleStage.Installed, session: false, data: false);
        Expect(WslcLifecycleStage.Degraded, data: false);
        Expect(WslcLifecycleStage.Degraded, components: false);

        static void Expect(
            WslcLifecycleStage stage, bool package = true, bool components = true, bool session = true, bool data = true, bool reboot = false)
            => Check.Equal(
                stage,
                WslcProvisioningService.DetermineStage(new WslcHealthReport(package, components, session, data, ""), reboot, "2.6.1"),
                $"package={package} components={components} session={session} data={data} reboot={reboot}");
    }

    private static void InstallerNameHasArchitecture()
    {
        Check.Equal("wsl.2.6.1.0.x64.msi", WslcProvisioningService.MsiFileName("2.6.1", Architecture.X64), "x64");
        Check.Equal("wsl.2.6.1.0.arm64.msi", WslcProvisioningService.MsiFileName("2.6.1", Architecture.Arm64), "arm64");
    }
}
