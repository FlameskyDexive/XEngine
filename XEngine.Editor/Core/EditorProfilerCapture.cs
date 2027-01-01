// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using XEngine.Runtime.Profiling;

namespace XEngine.Editor.Core;

/// <summary>
/// Bounded Editor-side receiver for remote player profiler streams. Supports both legacy fixed-size
/// UDP telemetry packets (<see cref="TryStart"/>) and full framed TCP v2 sessions
/// (<see cref="TryConnectTcp"/>) carrying multi-thread scopes and per-pass GPU timings.
/// </summary>
public sealed class EditorProfilerCapture : IDisposable
{
    private const int MaximumFramesPerPoll = 16;

    private ProfilerTelemetryReceiver? _receiver;
    private ProfilerTcpClient? _tcpClient;
    private readonly Dictionary<int, ProfilerCapturedMarker> _remoteMarkers = new();
    private readonly Dictionary<int, ProfilerThreadInfo> _remoteThreads = new();

    public bool IsListening => _receiver != null || (_tcpClient?.IsConnected == true);
    public bool IsTcpConnected => _tcpClient?.IsConnected == true;
    public int Port => _receiver?.LocalEndpoint.Port ?? _tcpPort;
    private int _tcpPort;
    public bool HasFrame { get; private set; }
    public ProfilerTelemetryFrame LastFrame { get; private set; }
    public string RemoteTargetName { get; private set; } = string.Empty;
    public long RemoteStopwatchFrequency { get; private set; } = Stopwatch.Frequency;

    public string ResolveRemoteMarkerName(int id) =>
        _remoteMarkers.TryGetValue(id, out var m) ? m.Name : ProfilerFrames.NameOf(id);

    public string ResolveRemoteThreadName(int threadId) =>
        _remoteThreads.TryGetValue(threadId, out var t) ? t.Name : ProfilerFrames.GetThreadName(threadId);

    /// <summary>Starts a new IPv4 UDP listener. A zero port is allowed for test/local host allocation.</summary>
    public bool TryStart(int port)
    {
        if (port is < 0 or > 65535)
            return false;

        Stop();
        try
        {
            _receiver = new ProfilerTelemetryReceiver(new IPEndPoint(IPAddress.Any, port));
            HasFrame = false;
            LastFrame = default;
            return true;
        }
        catch (SocketException)
        {
            return false;
        }
    }

    /// <summary>Connects to a player hosting <see cref="ProfilerTcpServer"/> over LAN or <c>adb forward</c>.</summary>
    public bool TryConnectTcp(string host, int port, int timeoutMs = 1500)
    {
        if (string.IsNullOrWhiteSpace(host) || port is <= 0 or > 65535)
            return false;

        Stop();
        var client = new ProfilerTcpClient();
        if (!client.TryConnect(host, port, timeoutMs))
        {
            client.Dispose();
            return false;
        }

        _tcpClient = client;
        _tcpPort = port;
        _remoteMarkers.Clear();
        _remoteThreads.Clear();
        RemoteTargetName = $"{host}:{port}";
        return true;
    }

    /// <summary>Configures <c>adb forward tcp:localPort tcp:remotePort</c> for USB Android profiling.</summary>
    public static bool TrySetupAdbForward(int localPort, int remotePort, out string statusMessage)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "adb",
                Arguments = $"forward tcp:{localPort} tcp:{remotePort}",
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            using Process? p = Process.Start(psi);
            if (p == null)
            {
                statusMessage = "Failed to launch adb";
                return false;
            }
            if (!p.WaitForExit(3000))
            {
                try { p.Kill(); } catch { }
                statusMessage = "adb forward timed out";
                return false;
            }
            if (p.ExitCode == 0)
            {
                statusMessage = $"ADB forwarded tcp:{localPort}";
                return true;
            }
            string err = p.StandardError.ReadToEnd().Trim();
            statusMessage = string.IsNullOrEmpty(err) ? $"adb exited {p.ExitCode}" : err;
            return false;
        }
        catch (Exception ex)
        {
            statusMessage = $"adb unavailable: {ex.Message}";
            return false;
        }
    }

    /// <summary>Drains at most a fixed number of received UDP frames and retains the newest valid sample.</summary>
    public bool Poll()
    {
        bool received = false;
        for (int i = 0; i < MaximumFramesPerPoll; i++)
        {
            if (_receiver == null || !_receiver.TryReceive(out ProfilerTelemetryFrame frame))
                break;
            LastFrame = frame;
            HasFrame = true;
            received = true;
        }
        return received;
    }

    /// <summary>Dequeues the next full v2 TCP frame if available, updating remote marker &amp; thread tables.</summary>
    public bool TryPollTcpFrame(out ProfilerCapturedFrame frame)
    {
        frame = null!;
        if (_tcpClient == null)
            return false;

        if (!_tcpClient.TryDequeueFrame(out ProfilerTcpClient.ReceivedFrame received))
            return false;

        for (int i = 0; i < received.Markers.Count; i++)
        {
            ProfilerCapturedMarker m = received.Markers[i];
            _remoteMarkers[m.Id] = m;
        }
        for (int i = 0; i < received.Threads.Count; i++)
        {
            ProfilerThreadInfo t = received.Threads[i];
            _remoteThreads[t.ThreadId] = t;
        }
        if (!string.IsNullOrEmpty(received.TargetName))
            RemoteTargetName = received.TargetName;
        if (received.StopwatchFrequency > 0)
            RemoteStopwatchFrequency = received.StopwatchFrequency;

        frame = received.Frame;
        return true;
    }

    public void Stop()
    {
        _receiver?.Dispose();
        _receiver = null;
        _tcpClient?.Dispose();
        _tcpClient = null;
        _tcpPort = 0;
        HasFrame = false;
        LastFrame = default;
        RemoteTargetName = string.Empty;
        _remoteMarkers.Clear();
        _remoteThreads.Clear();
    }

    public void Dispose() => Stop();
}
