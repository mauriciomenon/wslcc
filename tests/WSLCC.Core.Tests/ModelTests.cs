using WSLCC.Core;
using WSLCC.Core.Cli;
using WSLCC.Core.Models;
using WSLCC.Core.Services;
using WSLCC.Data;

internal static class ModelTests
{
    public static IEnumerable<(string Name, Action Run)> Tests =>
    [
        ("ports: the web address keeps the brackets of an IPv6 host", WebUrlOfPublishedPort),
        ("environment: a failed wslc info says why", EnvironmentCarriesTheError),
        ("app data: a one-file build leaves no folder beside the program", OneFileBuildUsesTheUserFolder),
        ("phrases: the states and ages of wslc are read in the three languages", PhrasesAreTranslated),
        ("update: the updater of the app asks nothing and runs nothing while it is off", UpdaterIsOff),
    ];

    private static void UpdaterIsOff()
    {
        var service = new WslcUpdateService();
        var found = service.CheckAsync().GetAwaiter().GetResult();
        Check.True(!found.HasUpdate && found.LatestVersion is null && found.Error is null, "the check found nothing and failed at nothing");
        // A port that nothing listens on: a download would come back as an error.
        var installed = service.DownloadAndInstallAsync("http://127.0.0.1:9/setup.exe").GetAwaiter().GetResult();
        Check.True(installed.Error is null, $"nothing was downloaded: {installed.Error}");
        Check.Equal(CoreText.Get("Update.Disabled"), installed.Notice, "what the page can say");
    }

    private static void WebUrlOfPublishedPort()
    {
        (string Ports, string? Url)[] cases =
        [
            ("[::1]:8080->80/tcp", "http://[::1]:8080"),
            ("[::]:8080->80/tcp", "http://localhost:8080"),
            ("0.0.0.0:8080->80/tcp", "http://localhost:8080"),
            ("127.0.0.1:3000->3000/tcp, 0.0.0.0:9->9/tcp", "http://127.0.0.1:3000"),
            (":::8080->80/tcp", "http://localhost:8080"),
            ("80/tcp, 192.168.0.5:81->80/tcp", "http://192.168.0.5:81"),
            ("0.0.0.0:70000->80/tcp", null),
            ("::1:8080->80/tcp", "http://[::1]:8080"),
            ("[::1]", null),
            ("", null),
        ];
        foreach (var (ports, url) in cases)
            Check.Equal(url, PublishedPort.WebUrl(ports), $"address of '{ports}'");
    }

    private static void OneFileBuildUsesTheUserFolder()
    {
        var program = Directory.CreateTempSubdirectory("wslcc-app-data-").FullName;
        try
        {
            var portable = Path.Combine(program, "data");
            Check.Equal("user", WslcAppData.ResolveDirectory(program, Path.GetTempPath(), "user"), "one-file build");
            Check.True(!Directory.Exists(portable), "no folder beside the program");
            Check.Equal(portable, WslcAppData.ResolveDirectory(program, program + Path.DirectorySeparatorChar, "user"), "folder build");
            Check.Equal(portable, WslcAppData.ResolveDirectory(program, Path.GetTempPath(), "user"), "one-file build with a data folder");
        }
        finally
        {
            Directory.Delete(program, recursive: true);
        }
    }

    private static void PhrasesAreTranslated()
    {
        (string English, string Portuguese, string Chinese)[] cases =
        [
            ("4 weeks ago", "Ha 4 semanas", "4 周前"),
            ("About an hour ago", "Ha cerca de uma hora", "大约一小时前"),
            ("Less than a second ago", "Ha menos de um segundo", "不到一秒前"),
            ("1 second ago", "Ha 1 segundo", "1 秒前"),
            ("Up 23 hours", "Ativo ha 23 horas", "已运行 23 小时"),
            ("Up 5 minutes (healthy)", "Ativo ha 5 minutos (saudavel)", "已运行 5 分钟 (健康)"),
            ("Up 2 days (health: starting)", "Ativo ha 2 dias (verificacao de saude iniciando)", "已运行 2 天 (健康检查启动中)"),
            ("Exited (137) 3 months ago", "Encerrado (137) ha 3 meses", "已退出 (137) 3 个月前"),
            ("Exited (0)", "Encerrado (0)", "已退出 (0)"),
            ("Created", "Criado", "已创建"),
            ("running", "em execucao", "运行中"),
            // What wslc never wrote in these forms stays as it came.
            ("", "", ""),
            ("2026-11-24 21:02:52 -0300 BRT", "2026-11-24 21:02:52 -0300 BRT", "2026-11-24 21:02:52 -0300 BRT"),
            ("Up and away", "Up and away", "Up and away"),
        ];
        var before = CoreText.Table;
        try
        {
            foreach (var (english, portuguese, chinese) in cases)
            {
                CoreText.Table = CoreStrings.En;
                Check.Equal(english, WslcPhrase.Translate(english), $"'{english}' in English");
                CoreText.Table = CoreStrings.PtBr;
                Check.Equal(portuguese, WslcPhrase.Translate(english), $"'{english}' in Portuguese");
                CoreText.Table = CoreStrings.Zh;
                Check.Equal(chinese, WslcPhrase.Translate(english), $"'{english}' in Chinese");
            }
        }
        finally
        {
            CoreText.Table = before;
        }
    }

    // where.exe stands for wslc: it does not know these arguments, writes to the error stream and exits with a code.
    private static void EnvironmentCarriesTheError()
    {
        var info = new WslcEnvironmentService(new WslcRunner("where.exe")).GetEnvironmentAsync().GetAwaiter().GetResult();
        Check.True(info.Client is null && info.Server is null, "no data after a failure");
        Check.True(!string.IsNullOrWhiteSpace(info.Error), "the error reaches the caller");
    }
}
