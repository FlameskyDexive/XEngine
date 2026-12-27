// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections;

namespace XEngine.Runtime;

/// <summary>Game-loop operation. Completion, including cancellation, runs on the game thread.</summary>
public abstract class AsyncOperation : IEnumerator
{
    private Action<AsyncOperation>? _completed;
    public bool IsDone { get; protected set; }
    public bool IsCanceled { get; protected set; }
    public Exception? Error { get; protected set; }
    public float Progress { get; protected set; }
    public bool AllowSceneActivation { get; set; } = true;

    // Unity spellings also work in migrated scripts.
    public bool isDone => IsDone;
    public float progress => Progress;
    public bool allowSceneActivation { get => AllowSceneActivation; set => AllowSceneActivation = value; }
    public int priority { get; set; }
    public event Action<AsyncOperation> completed
    {
        add { if (IsDone) value(this); else _completed += value; }
        remove => _completed -= value;
    }

    protected void NotifyCompleted()
    {
        var callbacks = _completed;
        _completed = null;
        if (callbacks == null) return;
        foreach (Action<AsyncOperation> callback in callbacks.GetInvocationList())
        {
            try { callback(this); }
            catch (Exception ex) { Debug.LogError($"Async completion callback failed: {ex}"); }
        }
    }

    object? IEnumerator.Current => null;
    bool IEnumerator.MoveNext() => !IsDone;
    void IEnumerator.Reset() => throw new NotSupportedException();
}
