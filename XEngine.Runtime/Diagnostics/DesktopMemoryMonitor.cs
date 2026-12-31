// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace XEngine.Runtime.Diagnostics;

/// <summary>
/// Low-frequency, zero-steady-state-allocation desktop memory pressure monitor.
/// <list type="bullet">
/// <item>On Windows, watches the OS low-memory kernel notification object
/// (<c>CreateMemoryResourceNotification(LowMemoryResourceNotification)</c>) and fires
/// <see cref="Application.NotifyLowMemory"/> on rising edges.</item>
/// <item>Across desktop OSes, samples <see cref="GC.GetGCMemoryInfo"/> load ratio with hysteresis
/// to report <see cref="ApplicationMemoryUsage"/> transitions via
/// <see cref="Application.NotifyMemoryUsageChanged"/>.</item>
/// </list>
/// </summary>
internal static class DesktopMemoryMonitor
{
    private const double PollIntervalSeconds = 1.0;
    private static readonly long s_pollIntervalTicks = (long)(Stopwatch.Frequency * PollIntervalSeconds);

    private static long s_lastPollTicks;
    private static nint s_winLowMemHandle;
    private static bool s_winHandleAttempted;
    private static bool s_wasWinLowMemory;

    /// <summary>
    /// Fast-path frame hook safe to call from <see cref="HotPathAttribute"/> loops.
    /// Does a single timestamp check on normal frames (0 B allocation) and samples once per second.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void Poll()
    {
        long now = Stopwatch.GetTimestamp();
        if (now - s_lastPollTicks < s_pollIntervalTicks)
            return;
        PollSlow(now);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void PollSlow(long now)
    {
        s_lastPollTicks = now;

        if (OperatingSystem.IsWindows())
            PollWindowsLowMemoryNotification();

        ApplicationMemoryUsage nextUsage = ComputeUsageFromGcInfo(GC.GetGCMemoryInfo(), Application.MemoryUsage);
        if (nextUsage != ApplicationMemoryUsage.Unknown && nextUsage != Application.MemoryUsage)
            Application.NotifyMemoryUsageChanged(nextUsage);
    }

    internal static ApplicationMemoryUsage ComputeUsageFromGcInfo(
        GCMemoryInfo info, ApplicationMemoryUsage current)
    {
        long threshold = info.HighMemoryLoadThresholdBytes;
        if (threshold <= 0)
            return ApplicationMemoryUsage.Unknown;

        double ratio = (double)info.MemoryLoadBytes / threshold;
        // Hysteresis avoids rapid oscillation right at tier boundaries.
        const double hyst = 0.03;

        if (ratio >= 0.95 || (current == ApplicationMemoryUsage.Critical && ratio >= 0.95 - hyst))
            return ApplicationMemoryUsage.Critical;
        if (ratio >= 0.80 || (current == ApplicationMemoryUsage.High && ratio >= 0.80 - hyst))
            return ApplicationMemoryUsage.High;
        if (ratio >= 0.55 || (current == ApplicationMemoryUsage.Medium && ratio >= 0.55 - hyst))
            return ApplicationMemoryUsage.Medium;
        return ApplicationMemoryUsage.Low;
    }

    private static void PollWindowsLowMemoryNotification()
    {
        if (!s_winHandleAttempted)
        {
            s_winHandleAttempted = true;
            try
            {
                s_winLowMemHandle = CreateMemoryResourceNotification(0 /* LowMemoryResourceNotification */);
            }
            catch
            {
                s_winLowMemHandle = 0;
            }
        }

        if (s_winLowMemHandle == 0)
            return;

        try
        {
            if (QueryMemoryResourceNotification(s_winLowMemHandle, out bool lowMemory))
            {
                if (lowMemory && !s_wasWinLowMemory)
                {
                    s_wasWinLowMemory = true;
                    Application.NotifyLowMemory();
                }
                else if (!lowMemory)
                {
                    s_wasWinLowMemory = false;
                }
            }
        }
        catch
        {
            // Advisory OS check; never interrupt the simulation loop.
        }
    }

    internal static void Shutdown()
    {
        if (s_winLowMemHandle != 0)
        {
            try { CloseHandle(s_winLowMemHandle); } catch { }
            s_winLowMemHandle = 0;
        }
        s_winHandleAttempted = false;
        s_wasWinLowMemory = false;
        s_lastPollTicks = 0;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern nint CreateMemoryResourceNotification(int notificationType);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryMemoryResourceNotification(nint resourceNotificationHandle, [MarshalAs(UnmanagedType.Bool)] out bool resourceState);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(nint handle);
}
