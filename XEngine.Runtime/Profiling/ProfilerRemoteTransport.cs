// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace XEngine.Runtime.Profiling;

/// <summary>
/// Framed TCP transport v2 for streaming full profiler frames (multi-thread scopes, category
/// breakdown, per-pass GPU timings, and incremental marker/thread tables) from a live player
/// (desktop, Android via <c>adb forward</c>, or LAN) into the Editor Profiler.
/// </summary>
public static class ProfilerRemoteProtocolV2
{
    public const uint Magic = 0x32525058u; // "XPR2"
    public const ushort Version = 2;
    public const int MaxPayloadBytes = 4 * 1024 * 1024;

    public static byte[] SerializeFramePacket(
        ProfilerCapturedFrame frame,
        IReadOnlyList<ProfilerCapturedMarker> newMarkers,
        IReadOnlyList<ProfilerThreadInfo> threads,
        string targetName,
        long stopwatchFrequency)
    {
        using var ms = new MemoryStream(4096);
        // Reserve 4-byte length prefix
        ms.Write(stackalloc byte[4]);
        using (var w = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true))
        {
            w.Write(Magic);
            w.Write(Version);
            w.Write((ushort)0);
            w.Write(stopwatchFrequency);
            w.Write(targetName ?? string.Empty);

            w.Write(newMarkers.Count);
            for (int i = 0; i < newMarkers.Count; i++)
            {
                ProfilerCapturedMarker m = newMarkers[i];
                w.Write(m.Id);
                w.Write(m.CategoryId);
                w.Write(m.Name ?? string.Empty);
            }

            w.Write(threads.Count);
            for (int i = 0; i < threads.Count; i++)
            {
                ProfilerThreadInfo t = threads[i];
                w.Write(t.ThreadId);
                w.Write(t.IsMainThread);
                w.Write(t.Name ?? string.Empty);
            }

            w.Write(frame.FrameIndex);
            w.Write(frame.StartTicks);
            w.Write(frame.EndTicks);
            w.Write(frame.CpuFrameMs);
            w.Write(frame.GpuFrameMs);
            w.Write(frame.MainThreadAllocBytes);
            w.Write(frame.WorkingSetBytes);
            w.Write(frame.ManagedHeapBytes);
            w.Write(frame.RhiMemoryBytes);
            w.Write(frame.Gen0Collections);
            w.Write(frame.Gen1Collections);
            w.Write(frame.Gen2Collections);
            w.Write(frame.DrawCalls);
            w.Write(frame.Batches);
            w.Write(frame.Triangles);
            w.Write(frame.Vertices);
            w.Write(frame.ShadowDrawCalls);
            w.Write(frame.UIDrawCalls);
            w.Write(frame.ActiveBodies3D);
            w.Write(frame.ActiveBodies2D);
            w.Write(frame.ActiveAudioVoices);

            for (int c = 0; c < ProfilerCategory.MaxCategories; c++)
                w.Write(c < frame.CategoryMs.Length ? frame.CategoryMs[c] : 0f);

            int sc = frame.Scopes?.Length ?? 0;
            w.Write(sc);
            for (int i = 0; i < sc; i++)
            {
                ref readonly ProfilerFrames.Entry e = ref frame.Scopes![i];
                w.Write(e.Id);
                w.Write(e.StartTicks);
                w.Write(e.EndTicks);
                w.Write(e.GcAllocBytes);
                w.Write(e.ThreadId);
                w.Write(e.Depth);
                w.Write(e.CategoryId);
            }

            int gc = frame.GpuPasses?.Length ?? 0;
            w.Write(gc);
            for (int i = 0; i < gc; i++)
            {
                ProfilerGpuPassTiming g = frame.GpuPasses![i];
                w.Write(g.Name ?? string.Empty);
                w.Write(g.DurationMs);
                w.Write(g.FrameId);
            }
            w.Flush();
        }

        byte[] packet = ms.ToArray();
        int payloadLen = packet.Length - 4;
        BinaryPrimitives.WriteInt32LittleEndian(packet.AsSpan(0, 4), payloadLen);
        return packet;
    }

    public static bool TryDeserializePayload(
        ReadOnlySpan<byte> payload,
        out ProfilerCapturedFrame frame,
        List<ProfilerCapturedMarker> outMarkers,
        List<ProfilerThreadInfo> outThreads,
        out string targetName,
        out long stopwatchFrequency)
    {
        frame = null!;
        targetName = string.Empty;
        stopwatchFrequency = System.Diagnostics.Stopwatch.Frequency;
        outMarkers.Clear();
        outThreads.Clear();

        if (payload.Length < 16 || payload.Length > MaxPayloadBytes)
            return false;

        try
        {
            using var ms = new MemoryStream(payload.ToArray(), writable: false);
            using var r = new BinaryReader(ms, Encoding.UTF8);

            if (r.ReadUInt32() != Magic) return false;
            if (r.ReadUInt16() != Version) return false;
            _ = r.ReadUInt16();
            stopwatchFrequency = r.ReadInt64();
            targetName = r.ReadString();

            int mc = r.ReadInt32();
            if (mc < 0 || mc > 200_000) return false;
            for (int i = 0; i < mc; i++)
            {
                int id = r.ReadInt32();
                byte cat = r.ReadByte();
                string name = r.ReadString();
                outMarkers.Add(new ProfilerCapturedMarker(id, name, cat));
            }

            int tc = r.ReadInt32();
            if (tc < 0 || tc > 1024) return false;
            for (int i = 0; i < tc; i++)
            {
                int tid = r.ReadInt32();
                bool isMain = r.ReadBoolean();
                string name = r.ReadString();
                outThreads.Add(new ProfilerThreadInfo(tid, name, isMain));
            }

            frame = new ProfilerCapturedFrame
            {
                FrameIndex = r.ReadInt64(),
                StartTicks = r.ReadInt64(),
                EndTicks = r.ReadInt64(),
                CpuFrameMs = r.ReadSingle(),
                GpuFrameMs = r.ReadSingle(),
                MainThreadAllocBytes = r.ReadInt64(),
                WorkingSetBytes = r.ReadInt64(),
                ManagedHeapBytes = r.ReadInt64(),
                RhiMemoryBytes = r.ReadInt64(),
                Gen0Collections = r.ReadInt32(),
                Gen1Collections = r.ReadInt32(),
                Gen2Collections = r.ReadInt32(),
                DrawCalls = r.ReadInt32(),
                Batches = r.ReadInt32(),
                Triangles = r.ReadInt64(),
                Vertices = r.ReadInt64(),
                ShadowDrawCalls = r.ReadInt32(),
                UIDrawCalls = r.ReadInt32(),
                ActiveBodies3D = r.ReadInt32(),
                ActiveBodies2D = r.ReadInt32(),
                ActiveAudioVoices = r.ReadInt32(),
            };
            for (int c = 0; c < ProfilerCategory.MaxCategories; c++)
                frame.CategoryMs[c] = r.ReadSingle();

            int sc = r.ReadInt32();
            if (sc < 0 || sc > 200_000) return false;
            frame.Scopes = sc > 0 ? new ProfilerFrames.Entry[sc] : Array.Empty<ProfilerFrames.Entry>();
            for (int i = 0; i < sc; i++)
            {
                frame.Scopes[i] = new ProfilerFrames.Entry
                {
                    Id = r.ReadInt32(),
                    StartTicks = r.ReadInt64(),
                    EndTicks = r.ReadInt64(),
                    GcAllocBytes = r.ReadInt32(),
                    ThreadId = r.ReadInt32(),
                    Depth = r.ReadByte(),
                    CategoryId = r.ReadByte(),
                };
            }

            int gc = r.ReadInt32();
            if (gc < 0 || gc > 1024) return false;
            frame.GpuPasses = gc > 0 ? new ProfilerGpuPassTiming[gc] : Array.Empty<ProfilerGpuPassTiming>();
            for (int i = 0; i < gc; i++)
            {
                string name = r.ReadString();
                float dur = r.ReadSingle();
                ulong fid = r.ReadUInt64();
                frame.GpuPasses[i] = new ProfilerGpuPassTiming(name, dur, fid);
            }

            return true;
        }
        catch
        {
            return false;
        }
    }
}

/// <summary>
/// Non-blocking TCP server hosted by a player build. Accepts one profiler client at a time
/// and streams bounded queued frames without ever stalling the game simulation thread.
/// </summary>
public sealed class ProfilerTcpServer : IDisposable
{
    public const int DefaultPort = 49495;
    private const int MaxQueuedPackets = 16;

    private readonly TcpListener _listener;
    private readonly ConcurrentQueue<byte[]> _outbound = new();
    private readonly CancellationTokenSource _cts = new();
    private readonly Thread _ioThread;
    private volatile bool _hasClient;
    private int _sentMarkerCount;

    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;
    public bool HasClient => _hasClient;

    public ProfilerTcpServer(IPAddress bindAddress, int port = DefaultPort)
    {
        _listener = new TcpListener(bindAddress, port);
        _listener.Start(backlog: 1);
        _ioThread = new Thread(RunLoop)
        {
            IsBackground = true,
            Name = "XEngine Profiler TCP Server",
        };
        _ioThread.Start();
    }

    /// <summary>Enqueues one frame for asynchronous TCP delivery. Drops oldest if queue is full.</summary>
    public bool TryEnqueueFrame(
        ProfilerCapturedFrame frame,
        IReadOnlyList<ProfilerCapturedMarker> newMarkers,
        IReadOnlyList<ProfilerThreadInfo> threads,
        string targetName,
        long stopwatchFrequency)
    {
        if (!_hasClient) return false;
        while (_outbound.Count >= MaxQueuedPackets)
            _outbound.TryDequeue(out _);
        byte[] packet = ProfilerRemoteProtocolV2.SerializeFramePacket(frame, newMarkers, threads, targetName, stopwatchFrequency);
        _outbound.Enqueue(packet);
        return true;
    }

    /// <summary>Captures the latest completed <see cref="ProfilerFrames"/> frame and enqueues it if a client is attached.</summary>
    public bool TryPublishLiveCompletedFrame(string targetName)
    {
        if (!_hasClient) return false;
        var summary = ProfilerFrames.CompletedSummary;
        int totalMarkers = ProfilerFrames.InternedCount;
        var newMarkers = new List<ProfilerCapturedMarker>();
        for (int id = _sentMarkerCount; id < totalMarkers; id++)
            newMarkers.Add(new ProfilerCapturedMarker(id, ProfilerFrames.NameOf(id), ProfilerFrames.CategoryOf(id)));
        _sentMarkerCount = totalMarkers;

        var threads = new List<ProfilerThreadInfo>();
        ProfilerFrames.CopyThreads(threads);

        var scopeScratch = new ProfilerFrames.Entry[Math.Max(1, summary.TotalScopeCount)];
        int sc = ProfilerFrames.CopyCompletedFrameAllThreads(scopeScratch, out long frameIdx, out _);
        var scopes = sc == scopeScratch.Length ? scopeScratch : scopeScratch[..sc];

        var gpuScratch = new ProfilerGpuPassTiming[Math.Max(1, summary.GpuPassCount)];
        int gc = ProfilerFrames.CopyCompletedGpuTimings(gpuScratch);
        var gpuPasses = gc == gpuScratch.Length ? gpuScratch : gpuScratch[..gc];

        var frame = new ProfilerCapturedFrame
        {
            FrameIndex = frameIdx,
            StartTicks = summary.StartTicks,
            EndTicks = summary.EndTicks,
            CpuFrameMs = (float)((summary.EndTicks - summary.StartTicks) * ProfilerFrames.MsPerTick),
            GpuFrameMs = summary.GpuFrameTimeMs,
            MainThreadAllocBytes = summary.MainThreadAllocBytes,
            ManagedHeapBytes = GC.GetTotalMemory(false),
            Gen0Collections = summary.Gen0Collections,
            Gen1Collections = summary.Gen1Collections,
            Gen2Collections = summary.Gen2Collections,
            DrawCalls = Rendering.RenderStats.Last.DrawCalls,
            Batches = Rendering.RenderStats.Last.Batches,
            Triangles = Rendering.RenderStats.Last.Triangles,
            Vertices = Rendering.RenderStats.Last.Vertices,
            ShadowDrawCalls = Rendering.RenderStats.Last.ShadowDrawCalls,
            UIDrawCalls = Rendering.RenderStats.Last.UIDrawCalls,
            Scopes = scopes,
            GpuPasses = gpuPasses,
        };
        ProfilerFrames.CopyCompletedCategoryMs(frame.CategoryMs);
        return TryEnqueueFrame(frame, newMarkers, threads, targetName, System.Diagnostics.Stopwatch.Frequency);
    }

    private void RunLoop()
    {
        CancellationToken ct = _cts.Token;
        while (!ct.IsCancellationRequested)
        {
            TcpClient? client = null;
            try
            {
                if (!_listener.Pending())
                {
                    Thread.Sleep(10);
                    continue;
                }
                client = _listener.AcceptTcpClient();
                client.NoDelay = true;
                _sentMarkerCount = 0;
                while (_outbound.TryDequeue(out _)) { }
                _hasClient = true;

                using NetworkStream stream = client.GetStream();
                while (!ct.IsCancellationRequested && client.Connected)
                {
                    if (_outbound.TryDequeue(out byte[]? packet))
                    {
                        stream.Write(packet, 0, packet.Length);
                    }
                    else
                    {
                        Thread.Sleep(2);
                    }
                }
            }
            catch
            {
                // Client disconnected or socket closed during shutdown.
            }
            finally
            {
                _hasClient = false;
                client?.Dispose();
            }
        }
    }

    public void Dispose()
    {
        _cts.Cancel();
        try { _listener.Stop(); } catch { }
        _ioThread.Join(1000);
        _cts.Dispose();
    }
}

/// <summary>
/// Non-blocking TCP client used by the Editor Profiler to receive full v2 framed profiler
/// captures from a remote desktop or Android (<c>adb forward</c>) player.
/// </summary>
public sealed class ProfilerTcpClient : IDisposable
{
    private readonly ConcurrentQueue<ReceivedFrame> _inbound = new();
    private readonly CancellationTokenSource _cts = new();
    private TcpClient? _client;
    private Thread? _readerThread;
    private volatile bool _connected;

    public readonly record struct ReceivedFrame(
        ProfilerCapturedFrame Frame,
        List<ProfilerCapturedMarker> Markers,
        List<ProfilerThreadInfo> Threads,
        string TargetName,
        long StopwatchFrequency);

    public bool IsConnected => _connected;

    public bool TryConnect(string host, int port, int timeoutMs = 1500)
    {
        try
        {
            var client = new TcpClient { NoDelay = true };
            var ar = client.BeginConnect(host, port, null, null);
            if (!ar.AsyncWaitHandle.WaitOne(timeoutMs))
            {
                client.Dispose();
                return false;
            }
            client.EndConnect(ar);
            _client = client;
            _connected = true;
            _readerThread = new Thread(ReadLoop)
            {
                IsBackground = true,
                Name = "XEngine Profiler TCP Client",
            };
            _readerThread.Start();
            return true;
        }
        catch
        {
            return false;
        }
    }

    public bool TryDequeueFrame(out ReceivedFrame received) => _inbound.TryDequeue(out received);

    private void ReadLoop()
    {
        CancellationToken ct = _cts.Token;
        byte[] lenBuf = new byte[4];
        try
        {
            using NetworkStream stream = _client!.GetStream();
            while (!ct.IsCancellationRequested && _client.Connected)
            {
                if (!ReadExact(stream, lenBuf, 4)) break;
                int payloadLen = BinaryPrimitives.ReadInt32LittleEndian(lenBuf);
                if (payloadLen <= 0 || payloadLen > ProfilerRemoteProtocolV2.MaxPayloadBytes)
                    break;
                byte[] payload = new byte[payloadLen];
                if (!ReadExact(stream, payload, payloadLen)) break;

                var markers = new List<ProfilerCapturedMarker>();
                var threads = new List<ProfilerThreadInfo>();
                if (ProfilerRemoteProtocolV2.TryDeserializePayload(
                    payload, out ProfilerCapturedFrame frame, markers, threads, out string target, out long freq))
                {
                    while (_inbound.Count >= 64)
                        _inbound.TryDequeue(out _);
                    _inbound.Enqueue(new ReceivedFrame(frame, markers, threads, target, freq));
                }
            }
        }
        catch
        {
            // Disconnected.
        }
        finally
        {
            _connected = false;
        }
    }

    private static bool ReadExact(Stream stream, byte[] buffer, int count)
    {
        int read = 0;
        while (read < count)
        {
            int n = stream.Read(buffer, read, count - read);
            if (n <= 0) return false;
            read += n;
        }
        return true;
    }

    public void Dispose()
    {
        _cts.Cancel();
        _connected = false;
        try { _client?.Close(); } catch { }
        _client?.Dispose();
        _readerThread?.Join(1000);
        _cts.Dispose();
    }
}
