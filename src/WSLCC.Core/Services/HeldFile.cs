using System.Diagnostics;

namespace WSLCC.Core.Services;

/// <summary>
/// An antivirus or the search indexer opens a file for a moment right after it was written. An operation that Windows
/// refuses for that reason works a moment later, so it is tried again for a short time before it counts as a failure.
/// </summary>
internal static class HeldFile
{
    // ERROR_ACCESS_DENIED: also the answer for a file that another program has open and that is about to be replaced.
    private const int AccessDenied = 5;
    private const int SharingViolation = 32;
    private const int LockViolation = 33;

    private static readonly TimeSpan Pause = TimeSpan.FromMilliseconds(50);

    // Tests shorten it: some of them hold a file for as long as the operation takes.
    internal static TimeSpan Patience { get; set; } = TimeSpan.FromSeconds(2);

    // Tests put here what another program does in the meantime, so that none of them waits for a clock.
    internal static Action Wait { get; set; } = () => Thread.Sleep(Pause);

    /// <summary>Puts a complete file in the place of the target, which may exist.</summary>
    public static void Replace(string source, string target)
        => Retry(() =>
        {
            File.Move(source, target, overwrite: true);
            return true;
        });

    public static T Retry<T>(Func<T> action)
    {
        var clock = Stopwatch.StartNew();
        while (true)
        {
            try
            {
                return action();
            }
            catch (Exception ex) when (clock.Elapsed < Patience && MayBeHeld(ex))
            {
                Wait();
            }
        }
    }

    public static bool IsInUse(IOException ex) => ErrorCode(ex) is SharingViolation or LockViolation;

    private static bool MayBeHeld(Exception ex)
        => ex is IOException or UnauthorizedAccessException && ErrorCode(ex) is AccessDenied or SharingViolation or LockViolation;

    // The Windows error is in the low word of the HRESULT.
    private static int ErrorCode(Exception ex) => ex.HResult & 0xFFFF;
}
