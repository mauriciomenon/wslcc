using System.Text.Json;

namespace WSLCC.Core.Services;

/// <summary>What the services that wrap wslc commands share. Each of them had its own copy.</summary>
internal static class ServiceSupport
{
    /// <summary>Writes an audit record. Its failure must not replace the result of the command it describes.</summary>
    public static async Task SafeRecordAsync(Func<Task> record)
    {
        try
        {
            await record().ConfigureAwait(false);
        }
        catch
        {
        }
    }

    public static long ElapsedMs(DateTimeOffset started)
        => (long)(DateTimeOffset.Now - started).TotalMilliseconds;

    /// <summary>The text of the first of these fields that holds a string or a boolean.</summary>
    public static string? JsonGet(JsonElement element, params string[] names)
    {
        foreach (var name in names)
        {
            if (!element.TryGetProperty(name, out var v)) continue;
            if (v.ValueKind == JsonValueKind.String) return v.GetString();
            if (v.ValueKind is JsonValueKind.True or JsonValueKind.False) return v.GetBoolean().ToString();
        }
        return null;
    }
}
