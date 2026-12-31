// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using XEngine.Async;
using XEngine.Runtime.Resources;

namespace XEngine.Runtime.SceneManagement;

/// <summary>
/// Async operation returned by <see cref="SceneManager.UnloadSceneAsync(Scene)"/>.
/// Supports both polling via <see cref="AsyncOperation"/> and <c>await</c> via <see cref="XTaskAwaiter"/>.
/// </summary>
public sealed class SceneUnloadOperation : AsyncOperation
{
    private readonly XTaskCompletionSource _completion = new();

    /// <summary>The scene targeted by this unload operation.</summary>
    public Scene? Scene { get; }

    internal SceneUnloadOperation(Scene? scene)
    {
        Scene = scene;
    }

    /// <summary>Await completion on the game thread.</summary>
    public XTaskAwaiter GetAwaiter() => _completion.Task.GetAwaiter();

    internal void CompleteSuccess()
    {
        Progress = 1f;
        IsDone = true;
        _completion.TrySetResult();
        NotifyCompleted();
    }

    internal void CompleteFailure(Exception error)
    {
        Error = error;
        Progress = 1f;
        IsDone = true;
        _completion.TrySetException(error);
        NotifyCompleted();
    }
}
