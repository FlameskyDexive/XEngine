// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace XEngine.Runtime.Profiling;

/// <summary>Interned marker entry stored inside a <c>.xprof</c> capture file.</summary>
public readonly record struct ProfilerCapturedMarker(int Id, string Name, byte CategoryId);

/// <summary>Captured frame payload serialized inside a <c>.xprof</c> archive.</summary>
public sealed class ProfilerCapturedFrame
{
    public long FrameIndex;
    public long StartTicks;
    public long EndTicks;
    public float CpuFrameMs;
    public float GpuFrameMs;
    public long MainThreadAllocBytes;
    public long WorkingSetBytes;
    public long ManagedHeapBytes;
    public long RhiMemoryBytes;
    public int Gen0Collections;
    public int Gen1Collections;
    public int Gen2Collections;

    // Rendering & subsystem snapshots
    public int DrawCalls;
    public int Batches;
    public long Triangles;
    public long Vertices;
    public int ShadowDrawCalls;
    public int UIDrawCalls;
    public int ActiveBodies3D;
    public int ActiveBodies2D;
    public int ActiveAudioVoices;

    public float[] CategoryMs = new float[ProfilerCategory.MaxCategories];
    public ProfilerFrames.Entry[] Scopes = Array.Empty<ProfilerFrames.Entry>();
    public ProfilerGpuPassTiming[] GpuPasses = Array.Empty<ProfilerGpuPassTiming>();
}

/// <summary>Self-contained profiler recording suitable for saving/loading as <c>.xprof</c>.</summary>
public sealed class ProfilerCaptureSession
{
    public string TargetName { get; set; } = "Local Editor";
    public long StopwatchFrequency { get; set; } = System.Diagnostics.Stopwatch.Frequency;
    public long CapturedUtcUnixMs { get; set; } = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    public List<ProfilerCapturedMarker> Markers { get; } = new();
    public List<ProfilerThreadInfo> Threads { get; } = new();
    public List<ProfilerCapturedFrame> Frames { get; } = new();
}

/// <summary>
/// Versioned binary reader/writer for <c>.xprof</c> profiler captures.
/// Layout: Magic ("XPRF") | Version (u16) | Flags (u16) | StopwatchFrequency (i64) |
/// CapturedUtcUnixMs (i64) | TargetName | MarkerTable | ThreadTable | FrameList.
/// </summary>
public static class ProfilerCaptureArchive
{
    private const uint Magic = 0x46525058u; // "XPRF" little-endian
    public const ushort CurrentVersion = 1;

    public static void Save(string path, ProfilerCaptureSession session)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(session);
        string? dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);
        using var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 65536);
        Save(fs, session);
    }

    public static void Save(Stream stream, ProfilerCaptureSession session)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(session);
        using var w = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);

        w.Write(Magic);
        w.Write(CurrentVersion);
        w.Write((ushort)0);
        w.Write(session.StopwatchFrequency);
        w.Write(session.CapturedUtcUnixMs);
        w.Write(session.TargetName ?? string.Empty);

        // Marker table
        w.Write(session.Markers.Count);
        for (int i = 0; i < session.Markers.Count; i++)
        {
            ProfilerCapturedMarker m = session.Markers[i];
            w.Write(m.Id);
            w.Write(m.CategoryId);
            w.Write(m.Name ?? string.Empty);
        }

        // Thread table
        w.Write(session.Threads.Count);
        for (int i = 0; i < session.Threads.Count; i++)
        {
            ProfilerThreadInfo t = session.Threads[i];
            w.Write(t.ThreadId);
            w.Write(t.IsMainThread);
            w.Write(t.Name ?? string.Empty);
        }

        // Frames
        w.Write(session.Frames.Count);
        for (int f = 0; f < session.Frames.Count; f++)
        {
            ProfilerCapturedFrame frame = session.Frames[f];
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

            int scopeCount = frame.Scopes?.Length ?? 0;
            w.Write(scopeCount);
            for (int s = 0; s < scopeCount; s++)
            {
                ref readonly ProfilerFrames.Entry e = ref frame.Scopes![s];
                w.Write(e.Id);
                w.Write(e.StartTicks);
                w.Write(e.EndTicks);
                w.Write(e.GcAllocBytes);
                w.Write(e.ThreadId);
                w.Write(e.Depth);
                w.Write(e.CategoryId);
            }

            int gpuCount = frame.GpuPasses?.Length ?? 0;
            w.Write(gpuCount);
            for (int g = 0; g < gpuCount; g++)
            {
                ProfilerGpuPassTiming p = frame.GpuPasses![g];
                w.Write(p.Name ?? string.Empty);
                w.Write(p.DurationMs);
                w.Write(p.FrameId);
            }
        }
        w.Flush();
    }

    public static ProfilerCaptureSession Load(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 65536);
        return Load(fs);
    }

    public static ProfilerCaptureSession Load(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        using var r = new BinaryReader(stream, Encoding.UTF8, leaveOpen: true);

        uint magic = r.ReadUInt32();
        if (magic != Magic)
            throw new InvalidDataException($"Invalid profiler capture header (0x{magic:X8}).");
        ushort version = r.ReadUInt16();
        if (version != CurrentVersion)
            throw new InvalidDataException($"Unsupported profiler capture version {version}.");
        _ = r.ReadUInt16(); // reserved flags

        var session = new ProfilerCaptureSession
        {
            StopwatchFrequency = r.ReadInt64(),
            CapturedUtcUnixMs = r.ReadInt64(),
            TargetName = r.ReadString(),
        };

        int markerCount = r.ReadInt32();
        if (markerCount < 0 || markerCount > 1_000_000)
            throw new InvalidDataException("Invalid marker table size.");
        session.Markers.Capacity = markerCount;
        for (int i = 0; i < markerCount; i++)
        {
            int id = r.ReadInt32();
            byte cat = r.ReadByte();
            string name = r.ReadString();
            session.Markers.Add(new ProfilerCapturedMarker(id, name, cat));
        }

        int threadCount = r.ReadInt32();
        if (threadCount < 0 || threadCount > 10_000)
            throw new InvalidDataException("Invalid thread table size.");
        session.Threads.Capacity = threadCount;
        for (int i = 0; i < threadCount; i++)
        {
            int tid = r.ReadInt32();
            bool isMain = r.ReadBoolean();
            string name = r.ReadString();
            session.Threads.Add(new ProfilerThreadInfo(tid, name, isMain));
        }

        int frameCount = r.ReadInt32();
        if (frameCount < 0 || frameCount > 1_000_000)
            throw new InvalidDataException("Invalid frame count.");
        session.Frames.Capacity = frameCount;
        for (int f = 0; f < frameCount; f++)
        {
            var frame = new ProfilerCapturedFrame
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

            int scopeCount = r.ReadInt32();
            if (scopeCount < 0 || scopeCount > 1_000_000)
                throw new InvalidDataException("Invalid scope count.");
            frame.Scopes = scopeCount > 0 ? new ProfilerFrames.Entry[scopeCount] : Array.Empty<ProfilerFrames.Entry>();
            for (int s = 0; s < scopeCount; s++)
            {
                frame.Scopes[s] = new ProfilerFrames.Entry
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

            int gpuCount = r.ReadInt32();
            if (gpuCount < 0 || gpuCount > 10_000)
                throw new InvalidDataException("Invalid GPU pass count.");
            frame.GpuPasses = gpuCount > 0 ? new ProfilerGpuPassTiming[gpuCount] : Array.Empty<ProfilerGpuPassTiming>();
            for (int g = 0; g < gpuCount; g++)
            {
                string passName = r.ReadString();
                float durMs = r.ReadSingle();
                ulong frameId = r.ReadUInt64();
                frame.GpuPasses[g] = new ProfilerGpuPassTiming(passName, durMs, frameId);
            }

            session.Frames.Add(frame);
        }
        return session;
    }
}
