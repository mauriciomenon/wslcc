namespace WSLCC.Core.Models;

public static class PublishedPort
{
    private const string LocalHost = "localhost";

    /// <summary>The address of the first published port of a list like <c>[::1]:8080->80/tcp</c>; null when there is none.</summary>
    public static string? WebUrl(string ports)
    {
        foreach (var part in ports.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var binding = part.Split("->", 2)[0].Split('/')[0].Trim();
            // The port comes after the last colon. The colons of an IPv6 address are inside brackets.
            var colon = binding.LastIndexOf(':');
            if (colon < 0 || colon < binding.LastIndexOf(']')) continue;
            var host = binding[..colon];
            if (host is "" or "0.0.0.0" or "::" or "[::]") host = LocalHost;
            else if (host.Contains(':') && host[0] != '[') host = $"[{host}]";
            if (!ushort.TryParse(binding[(colon + 1)..], out var port)) continue;
            var url = $"http://{host}:{port}";
            // The callers open the address in the browser, so a text that is not one stops here.
            if (Uri.TryCreate(url, UriKind.Absolute, out _)) return url;
        }
        return null;
    }
}
