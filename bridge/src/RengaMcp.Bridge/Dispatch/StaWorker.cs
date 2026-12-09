using System.Collections.Concurrent;
using RengaMcp.Bridge.Errors;
using RengaMcp.Bridge.Logging;

namespace RengaMcp.Bridge.Dispatch;

/// <summary>
/// Single dedicated worker thread that executes ALL Renga calls sequentially.
/// On Windows the thread is a single-threaded apartment (STA), which is required for the
/// COM message filter and keeps every COM proxy on one thread. Sequential execution also
/// guarantees that two model changes never run at the same time.
/// </summary>
public sealed class StaWorker : IDisposable
{
    private readonly BlockingCollection<WorkItem> queue;
    private readonly Thread thread;
    private readonly Action? threadInit;
    private readonly Action? threadExit;
    private long currentStartedTicks;

    public StaWorker(int capacity, Action? threadInit = null, Action? threadExit = null)
    {
        queue = new BlockingCollection<WorkItem>(new ConcurrentQueue<WorkItem>(), capacity);
        this.threadInit = threadInit;
        this.threadExit = threadExit;
        thread = new Thread(Run) { IsBackground = true, Name = "renga-com-worker" };
        if (OperatingSystem.IsWindows())
        {
            thread.SetApartmentState(ApartmentState.STA);
        }

        thread.Start();
    }

    /// <summary>Milliseconds the current item has been running, or 0 when idle.</summary>
    public long CurrentItemRunningMs
    {
        get
        {
            var started = Interlocked.Read(ref currentStartedTicks);
            return started == 0 ? 0 : (long)TimeSpan.FromTicks(DateTime.UtcNow.Ticks - started).TotalMilliseconds;
        }
    }

    public int QueueLength => queue.Count;

    /// <summary>
    /// Queues work with a deadline. The token passed to <paramref name="work"/> is cancelled
    /// when the deadline passes; work must check it between COM calls.
    /// </summary>
    public Task<object?> Enqueue(Func<CancellationToken, object?> work, TimeSpan timeout)
    {
        var item = new WorkItem(work, timeout);
        if (!queue.TryAdd(item))
        {
            item.Dispose();
            throw new BridgeException(ErrorCodes.BridgeBusy,
                $"The bridge already has {queue.BoundedCapacity} queued requests. Retry later.");
        }

        return item.Completion.Task;
    }

    public void CompleteAdding() => queue.CompleteAdding();

    /// <summary>Waits until all queued work has finished or the timeout elapsed.</summary>
    public bool Join(TimeSpan timeout) => thread.Join(timeout);

    public void Dispose()
    {
        if (!queue.IsAddingCompleted)
        {
            queue.CompleteAdding();
        }

        thread.Join(TimeSpan.FromSeconds(2));
        queue.Dispose();
    }

    private void Run()
    {
        try
        {
            threadInit?.Invoke();
        }
        catch (Exception ex)
        {
            Log.Error("Worker initialization failed: " + ex.Message);
        }

        foreach (var item in queue.GetConsumingEnumerable())
        {
            using (item)
            {
                if (item.Cancellation.IsCancellationRequested)
                {
                    item.Completion.TrySetException(new BridgeException(ErrorCodes.Timeout,
                        "The request timed out while waiting in the queue (another request was still running)."));
                    continue;
                }

                Interlocked.Exchange(ref currentStartedTicks, DateTime.UtcNow.Ticks);
                try
                {
                    item.Completion.TrySetResult(item.Work(item.Cancellation.Token));
                }
                catch (OperationCanceledException)
                {
                    item.Completion.TrySetException(new BridgeException(ErrorCodes.Timeout, "The request was cancelled because it exceeded its timeout."));
                }
                catch (Exception ex)
                {
                    item.Completion.TrySetException(ex);
                }
                finally
                {
                    Interlocked.Exchange(ref currentStartedTicks, 0);
                }
            }
        }

        try
        {
            threadExit?.Invoke();
        }
        catch (Exception ex)
        {
            Log.Warn("Worker shutdown hook failed: " + ex.Message);
        }
    }

    private sealed class WorkItem : IDisposable
    {
        public WorkItem(Func<CancellationToken, object?> work, TimeSpan timeout)
        {
            Work = work;
            Cancellation = new CancellationTokenSource(timeout);
        }

        public Func<CancellationToken, object?> Work { get; }

        public CancellationTokenSource Cancellation { get; }

        public TaskCompletionSource<object?> Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void Dispose() => Cancellation.Dispose();
    }
}
