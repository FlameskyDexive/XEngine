using System;
using System.Collections.Concurrent;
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
        return completion.Task;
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
