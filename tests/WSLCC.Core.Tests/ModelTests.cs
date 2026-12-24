using WSLCC.Core.Cli;
using WSLCC.Core.Models;
using WSLCC.Core.Services;

internal static class ModelTests
{
    public static IEnumerable<(string Name, Action Run)> Tests =>
    [
        ("ports: the web address keeps the brackets of an IPv6 host", WebUrlOfPublishedPort),
        ("environment: a failed wslc info says why", EnvironmentCarriesTheError),
    ];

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
            ("[::1]", null),
            ("", null),
        ];
        foreach (var (ports, url) in cases)
            Check.Equal(url, PublishedPort.WebUrl(ports), $"address of '{ports}'");
    }

    // where.exe stands for wslc: it does not know these arguments, writes to the error stream and exits with a code.
    private static void EnvironmentCarriesTheError()
    {
        var info = new WslcEnvironmentService(new WslcRunner("where.exe")).GetEnvironmentAsync().GetAwaiter().GetResult();
        Check.True(info.Client is null && info.Server is null, "no data after a failure");
        Check.True(!string.IsNullOrWhiteSpace(info.Error), "the error reaches the caller");
    }
}
