// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using XEngine.Vector;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace XEngine.Runtime;

/// <summary>Data only. Stable content keys survive scene reloads and do not retain runtime objects.</summary>
public sealed class ProgressData
{
    public const int CurrentVersion = 2;
    public int Version { get; set; } = CurrentVersion;
    public long Revision { get; set; }
    public string Level { get; set; } = "";
    public string Room { get; set; } = "";
    public string Checkpoint { get; set; } = "";
    public bool AwaitingRespawn { get; set; }
    public string RespawnRoom { get; set; } = "";
    public int Rank { get; set; } = 1;
    public int Experience { get; set; }
    public int Gold { get; set; }
    public int Points { get; set; }
    public int Deaths { get; set; }
    public Dictionary<string, int> Items { get; set; } = new();
    public Dictionary<string, string> Gear { get; set; } = new();
    public Dictionary<string, int> Objectives { get; set; } = new();
    public HashSet<string> Skills { get; set; } = new();
    public HashSet<string> Flags { get; set; } = new();
    public HashSet<string> Receipts { get; set; } = new();

    public int Count(string item) => Items.GetValueOrDefault(item);

    internal void Validate()
    {
        if (Version is < 1 or > CurrentVersion || Revision < 0 || Room == null || Level == null ||
            Checkpoint == null || RespawnRoom == null || Rank < 1 || Experience < 0 || Points < 0 || Gold < 0 || Deaths < 0 ||
            Items == null || Gear == null || Objectives == null || Skills == null || Flags == null || Receipts == null)
            throw new InvalidDataException("Invalid progression data.");
        foreach (var pair in Items)
            if (string.IsNullOrWhiteSpace(pair.Key) || pair.Value <= 0) throw new InvalidDataException("Invalid stack.");
        foreach (var pair in Gear)
            if (string.IsNullOrWhiteSpace(pair.Key) || string.IsNullOrEmpty(pair.Value) || Count(pair.Value) < 1)
                throw new InvalidDataException("Invalid equipment.");
        foreach (var n in Objectives.Values) if (n < 0) throw new InvalidDataException("Invalid objective progress.");
        if (Version == 1) { RespawnRoom = Room; Version = CurrentVersion; }
    }
}

public readonly record struct LoadResult(ProgressData? Data, bool Backup, string? Error);

/// <summary>Serializes slot operations in submission order, even across successive scenes.</summary>
public sealed class ProgressStore
{
    private const int Limit = 8 * 1024 * 1024;
    private static readonly Task[] Queues = new Task[10];
    public string Root { get; }
    public ProgressStore(string? root = null) =>
        Root = Path.GetFullPath(root ?? Path.Combine(Application.PersistentDataPath, "Progress"));

    public string FileFor(int slot)
    {
        if ((uint)slot >= Queues.Length) throw new ArgumentOutOfRangeException(nameof(slot));
        return Path.Combine(Root, $"slot-{slot}.json");
    }

    private static Task<T> Enqueue<T>(int slot, Func<T> body)
    {
        lock (Queues)
        {
            var task = (Queues[slot] ?? Task.CompletedTask).ContinueWith(_ => body(), CancellationToken.None,
                TaskContinuationOptions.None, TaskScheduler.Default);
            Queues[slot] = task;
            return task;
        }
    }

    private static ProgressData Read(string file)
    {
        if (new FileInfo(file).Length > Limit) throw new InvalidDataException("Save too large.");
        using var doc = JsonDocument.Parse(File.ReadAllBytes(file));
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("Version", out var value) ||
            value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out var version) ||
            !root.TryGetProperty("Rank", out _) || !root.TryGetProperty("Room", out _))
            throw new InvalidDataException("Incomplete save.");
        if (version > ProgressData.CurrentVersion) throw new NotSupportedException("Newer save format. Update the game.");
        if (version == 2 && (!root.TryGetProperty("Items", out _) || !root.TryGetProperty("Receipts", out _) ||
            !root.TryGetProperty("Flags", out _) || !root.TryGetProperty("Gear", out _) || !root.TryGetProperty("Objectives", out _) ||
            !root.TryGetProperty("Level", out _) || !root.TryGetProperty("Skills", out _) || !root.TryGetProperty("Gold", out _)))
            throw new InvalidDataException("Incomplete profile.");
        var data = root.Deserialize<ProgressData>()!;
        data.Validate();
        return data;
    }

    private static bool Corrupt(Exception error) => error is JsonException or InvalidDataException;

    public Task<LoadResult> LoadAsync(int slot)
    {
        string file = FileFor(slot);
        return Enqueue(slot, () =>
        {
            string? error = null;
            foreach (string path in new[] { file, file + ".bak" })
            {
                if (!File.Exists(path)) continue;
                try { return new LoadResult(Read(path), path != file, error); }
                catch (Exception ex) when (Corrupt(ex)) { error = ex.Message; }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
                { return new LoadResult(null, false, ex.Message); }
            }
            return new LoadResult(null, false, error);
        });
    }

    public Task SaveAsync(int slot, ProgressData data, CancellationToken cancellation = default)
    {
        string file = FileFor(slot);
        data.Validate();
        // Snapshot before yielding. No scene object, mutable collection or pooled handle crosses threads.
        byte[] snapshot = JsonSerializer.SerializeToUtf8Bytes(data);
        if (snapshot.Length > Limit) throw new InvalidDataException("Save too large.");
        return Enqueue(slot, () =>
        {
            cancellation.ThrowIfCancellationRequested();
            Directory.CreateDirectory(Root);
            string temp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    stream.Write(snapshot);
                    stream.Flush(true);
                }
                bool valid = false;
                if (File.Exists(file))
                {
                    try { Read(file); valid = true; }
                    catch (Exception ex) when (Corrupt(ex)) { }
                }
                cancellation.ThrowIfCancellationRequested();
                if (valid) File.Replace(temp, file, file + ".bak");
                else File.Move(temp, file, true);
                return true;
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        });
    }
}
