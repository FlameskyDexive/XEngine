using System;
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;

namespace XEngine.Ai.Server;

/// <summary>Only the editor's update loop runs queued work. Reload cancels unstarted callbacks.</summary>
public sealed class MainThreadDispatcher
{
    private readonly ConcurrentQueue<(Action Run, Action Cancel)> _queue = new();

    public Task InvokeOnMainThreadAsync(Action action) =>
        InvokeOnMainThreadAsync(() => { action(); return true; });

    public Task<T> InvokeOnMainThreadAsync<T>(Func<T> func) =>
        InvokeOnMainThreadAsync(() => Task.FromResult(func()));

    public Task<T> InvokeOnMainThreadAsync<T>(Func<Task<T>> func)
    {
        var completion = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        _queue.Enqueue((async () =>
        {
            try { completion.TrySetResult(await func().ConfigureAwait(false)); }
            catch (Exception ex) { completion.TrySetException(ex); }
        }, () => completion.TrySetCanceled()));
        Wake();
        return completion.Task;
    }

    private void Wake()
    {
        lock (_queue) Monitor.Pulse(_queue);
    }

    public void RunUntil(Task stopped) => RunUntil(stopped, null);

    /// <summary>Run on the owning thread. A host may advance its simulation and specify the
    /// next wake-up in milliseconds, or return Timeout.Infinite when idle.</summary>
    public void RunUntil(Task stopped, Func<int>? tick)
    {
        _ = stopped.ContinueWith(_ => Wake(), CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        while (!stopped.IsCompleted)
        {
            int delay = tick?.Invoke() ?? Timeout.Infinite;
            // Check under the same lock as Pulse so a request cannot arrive between
            // observing an empty queue and going to sleep. Drain may leave work after 64 calls.
            lock (_queue)
            {
                if (_queue.IsEmpty && !stopped.IsCompleted)
                    Monitor.Wait(_queue, delay);
            }
            if (!stopped.IsCompleted) Drain();
        }
        CancelPending();
        stopped.GetAwaiter().GetResult();
    }

    public void Drain()
    {
        for (int i = 0; i < 64 && _queue.TryDequeue(out var item); i++) item.Run();
    }

    public void CancelPending()
    {
        while (_queue.TryDequeue(out var item)) item.Cancel();
    }

    public int PendingCount => _queue.Count;
}
