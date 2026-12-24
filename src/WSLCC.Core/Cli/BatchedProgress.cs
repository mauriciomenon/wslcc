using System.Collections.Concurrent;

namespace WSLCC.Core.Cli;

/// <summary>
/// Takes items from any thread and delivers them in batches through <c>post</c> (in the app, the
/// queue of the UI thread). Only one delivery is pending at a time, so a burst of lines costs one
/// callback on the receiving thread instead of one per line.
/// </summary>
public sealed class BatchedProgress<T> : IProgress<T>
{
    private const int Idle = 0;
    private const int Scheduled = 1;

    private readonly Action<Action> _post;
    private readonly Action<IReadOnlyList<T>> _onBatch;
    private readonly ConcurrentQueue<T> _pending = new();
    private int _delivery = Idle;
    private volatile bool _closed;

    /// <param name="post">Queues an action on the receiving thread.</param>
    /// <param name="onBatch">Receives the items in the order they were reported.</param>
    public BatchedProgress(Action<Action> post, Action<IReadOnlyList<T>> onBatch)
    {
        _post = post;
        _onBatch = onBatch;
    }

    /// <summary>
    /// A batch that delivers on the thread that calls this method. That thread must have a
    /// <see cref="SynchronizationContext"/>, as the UI thread has.
    /// </summary>
    public static BatchedProgress<T> ForCurrentContext(Action<IReadOnlyList<T>> onBatch)
    {
        var context = SynchronizationContext.Current
            ?? throw new InvalidOperationException("This thread has no SynchronizationContext to deliver on.");
        return new BatchedProgress<T>(
            deliver => context.Post(static state => ((Action)state!)(), deliver),
            onBatch);
    }

    public void Report(T value)
    {
        if (_closed) return;
        _pending.Enqueue(value);
        if (Interlocked.Exchange(ref _delivery, Scheduled) == Idle) _post(Deliver);
    }

    /// <summary>Delivers what is queued now. Call it on the receiving thread.</summary>
    public void Deliver()
    {
        // Idle first: an item reported while this batch is built schedules the next delivery.
        Volatile.Write(ref _delivery, Idle);
        if (_closed) return;

        var batch = new List<T>();
        while (_pending.TryDequeue(out var item))
            batch.Add(item);
        if (batch.Count > 0) _onBatch(batch);
    }

    /// <summary>Drops what is queued and ignores later items: a stopped stream may still report a few lines.</summary>
    public void Close()
    {
        _closed = true;
        _pending.Clear();
    }
}
