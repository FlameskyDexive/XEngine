// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;

using XEngine.Runtime;

namespace XEngine.Async;

/// <summary>
/// Routes unobserved XTask exceptions. Sources that capture an exception whose result is never
/// fetched (never awaited, or pooled-and-recycled before observation) publish through here so the
/// exception is not silently swallowed. The default handler logs through <see cref="Debug"/>;
/// a host that wants different routing reassigns <see cref="UnobservedTaskException"/>.
/// </summary>
public static class XTaskScheduler
{
    /// <summary>
    /// Invoked when an XTask exception goes unobserved. The default handler logs it as an
    /// exception; a host that wants different routing reassigns this.
    /// </summary>
    public static Action<Exception>? UnobservedTaskException;

    static XTaskScheduler()
    {
        UnobservedTaskException = DefaultUnobservedTaskException;
    }

    /// <summary>
    /// A fire-and-forget coroutine (<c>async XTaskVoid</c> ... <c>.Forget()</c>) that throws must not
    /// vanish. With no host subscribed, a game's scene transition died right after the scene switch
    /// and the player showed a black screen with nothing in the log.
    /// </summary>
    internal static void DefaultUnobservedTaskException(Exception ex)
    {
        try
        {
            Debug.LogException(ex);
        }
        catch
        {
            // Logging must never be what takes the process down.
        }
    }

    /// <summary>Internal: publish an unobserved exception to <see cref="UnobservedTaskException"/>.</summary>
    internal static void PublishUnobservedTaskException(Exception ex)
    {
        try { UnobservedTaskException?.Invoke(ex); }
        catch { /* swallow handler faults so they never mask the original exception */ }
    }

    /// <summary>
    /// Hot-reload: if the host (or user script) replaced the handler with a delegate bound to the
    /// collectible script context, that delegate pins the whole AssemblyLoadContext. Reset only
    /// collectible-bound handlers; engine/editor handlers survive the reload.
    /// </summary>
    [OnAssemblyUnload]
    internal static void ClearForReload()
    {
        var handler = UnobservedTaskException;
        if (handler != null && IsCollectibleBound(handler))
            UnobservedTaskException = DefaultUnobservedTaskException;
    }

    private static bool IsCollectibleBound(Delegate d)
    {
        if (d.Target != null && d.Target.GetType().Assembly.IsCollectible)
            return true;
        return d.Method.DeclaringType?.Assembly.IsCollectible == true;
    }
}
