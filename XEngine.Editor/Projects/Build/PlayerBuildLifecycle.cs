using System;
using System.Threading;

namespace XEngine.Editor.Build;

/// <summary>Tracks editor-driven player builds across synchronous and background execution paths.</summary>
internal static class PlayerBuildLifecycle
{
    private static int s_activeBuildCount;

    internal static bool IsPlayerBuildInProgress => Volatile.Read(ref s_activeBuildCount) > 0;

    internal static IDisposable Begin()
    {
        Interlocked.Increment(ref s_activeBuildCount);
        return new BuildScope();
    }

    private sealed class BuildScope : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            Interlocked.Decrement(ref s_activeBuildCount);
        }
    }
}
