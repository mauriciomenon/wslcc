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

    /// <summary>
    /// Asks a program that may not answer. Past the limit the question is stopped, and the error has the text of the
    /// key. A cancellation of the caller stays a cancellation.
    /// </summary>
    public static async Task<T> WithinAsync<T>(
        TimeSpan limit, string timedOutKey, Func<CancellationToken, Task<T>> ask, CancellationToken ct)
    {
        using var limitCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limitCts.CancelAfter(limit);
        try
        {
            return await ask(limitCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TimeoutException(CoreText.Get(timedOutKey));
        }
    }

    /// <summary>
    /// Runs an operation and writes to the audit log how it ended and how long it took. A cancelled one leaves no record.
    /// </summary>
    public static async Task<T> AuditedAsync<T>(
        IWslcAuditService audit, string category, string action, string? target, Func<Task<T>> operation)
    {
        var started = DateTimeOffset.Now;
        T result;
        try
        {
            result = await operation().ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            await SafeRecordAsync(() => audit.RecordAsync(category, action, target, false, ex.Message, ElapsedMs(started))).ConfigureAwait(false);
            throw;
        }
        await SafeRecordAsync(() => audit.RecordAsync(category, action, target, true, durationMs: ElapsedMs(started))).ConfigureAwait(false);
        return result;
    }

    public static Task AuditedAsync(IWslcAuditService audit, string category, string action, string? target, Func<Task> operation)
        => AuditedAsync(audit, category, action, target, async () =>
        {
            await operation().ConfigureAwait(false);
            return true;
        });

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
