using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using WSLCC.Core.Cli;
using WSLCC.Core.Services;

/// <summary>The elevated path without elevation: the same PowerShell line runs with the rights of the test.</summary>
internal static class ElevationTests
{
    private const int ExitCode = 7;

    // The apostrophe and the space are on purpose: a user name can have both.
    private static readonly string Folder = Path.Combine(Path.GetTempPath(), $"wslcc test's {Guid.NewGuid():N}");

    public static IEnumerable<(string Name, Action Run)> Tests =>
    [
        ("elevation: every argument reaches the program unchanged", ArgumentsArriveUnchanged),
        ("elevation: a window program is waited for and its exit code read", WaitsForWindowProgram),
        ("elevation: an argument PowerShell would break is refused", RefusesArgumentThatWouldBreak),
        ("elevation: a refused prompt is told apart from a failure", TellsRefusedPrompt),
        ("provisioning: a refused prompt opens no second prompt", RefusedPromptEndsTheChain),
        ("provisioning: the installer runs only for a file signed by Microsoft", InstallsOnlySignedFile),
        ("provisioning: the stage of each combination of probes", StageOfEachCombination),
        ("provisioning: the installer has the name of the architecture", InstallerNameHasArchitecture),
    ];

    // Same start, without the UAC verb.
    private static ElevatedRunner NotElevated() => new()
    {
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
        string[] values = ["{A-1}", "it's", "it\u2019s", "a;b", "a&b", "$HOME", "(x)", "a,b", "two words"];
        var echo = Script("echo.vbs", "For Each a In WScript.Arguments: WScript.Echo \"[\" & a & \"]\": Next: WScript.Quit " + ExitCode);
        var result = NotElevated().RunAsync("cscript.exe", ["//Nologo", echo, .. values]).GetAwaiter().GetResult();
        Check.Equal(ExitCode, result.ExitCode, "exit code");
        var lines = result.Output.Split('\n').Select(line => line.Trim('\r', '\uFEFF')).Where(line => line.Length > 0);
        Check.Equal(string.Join('|', values.Select(v => $"[{v}]")), string.Join('|', lines), "arguments");
    });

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
