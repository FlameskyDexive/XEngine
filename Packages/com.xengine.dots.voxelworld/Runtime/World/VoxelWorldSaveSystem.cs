using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using XEngine.Vector;

namespace XEngine.Dots.VoxelWorld;

/// <summary>
/// Compact delta-compressed Minecraft-style world persistence (<c>.xvw</c> binary GZip format).
/// Tracks only modified voxel cells per chunk column so even a 105M-voxel infinite continent saves in kilobytes
/// and replays edits automatically whenever a column is streamed back in!
/// </summary>
public sealed class VoxelWorldSaveSystem
{
    private const uint MagicHeader = 0x58565733u; // "XVW3"
    private const int FormatVersion = 1;

    private readonly Dictionary<long, Dictionary<int, byte>> _columnDeltas = new(256);

    public int RecordedEditCount { get; private set; }
    public int ModifiedColumnCount => _columnDeltas.Count;

    public void RecordEdit(int wx, int wy, int wz, byte blockId)
    {
        if ((uint)wy >= VoxelCoords.WorldHeight) return;
        int cx = VoxelCoords.FloorDiv16(wx);
        int cz = VoxelCoords.FloorDiv16(wz);
        long colKey = VoxelCoords.PackColumnKey(cx, cz);
        int localKey = ((wy & 0x7F) << 8) | ((wz & 15) << 4) | (wx & 15);

        if (!_columnDeltas.TryGetValue(colKey, out Dictionary<int, byte>? edits))
        {
            edits = new Dictionary<int, byte>(16);
            _columnDeltas[colKey] = edits;
        }
        if (!edits.ContainsKey(localKey)) RecordedEditCount++;
        edits[localKey] = blockId;
    }

    public void Clear()
    {
        _columnDeltas.Clear();
        RecordedEditCount = 0;
    }

    /// <summary>Re-applies any persisted edits belonging to column (cx, cz) right after procedural terrain generation.</summary>
    public int ApplyColumnDeltas(VoxelWorldMap map, int cx, int cz)
    {
        long colKey = VoxelCoords.PackColumnKey(cx, cz);
        if (!_columnDeltas.TryGetValue(colKey, out Dictionary<int, byte>? edits) || edits.Count == 0)
            return 0;

        int baseX = cx << 4;
        int baseZ = cz << 4;
        int applied = 0;
        foreach (var kv in edits)
        {
            int k = kv.Key;
            int lx = k & 15;
            int lz = (k >> 4) & 15;
            int wy = (k >> 8) & 0x7F;
            map.TrySetVoxel(baseX + lx, wy, baseZ + lz, (VoxelId)kv.Value, recordEdit: false);
            applied++;
        }
        return applied;
    }

    public void ApplyAllLoadedDeltas(VoxelWorldMap map)
    {
        foreach (var colKv in _columnDeltas)
        {
            VoxelCoords.UnpackColumnKey(colKv.Key, out int cx, out int cz);
            if (map.ContainsColumn(cx, cz))
                ApplyColumnDeltas(map, cx, cz);
        }
    }

    /// <summary>Saves world deltas, player state, inventory, vitals, time-of-day, weather, and furnace to a compressed <c>.xvw</c> file.</summary>
    public void SaveToFile(
        string filePath,
        int worldSeed,
        float timeOfDay,
        VoxelWeatherKind weather,
        Float3 playerPos,
        float playerYaw,
        float playerPitch,
        VoxelPlayerVitals vitals,
        VoxelInventory inventory,
        VoxelFurnaceState furnace)
    {
        string? dir = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

        using var fs = new FileStream(filePath, FileMode.Create, FileAccess.Write, FileShare.None);
        using var gz = new GZipStream(fs, CompressionLevel.Fastest);
        using var bw = new BinaryWriter(gz);

        bw.Write(MagicHeader);
        bw.Write(FormatVersion);
        bw.Write(worldSeed);
        bw.Write(timeOfDay);
        bw.Write((byte)weather);

        bw.Write(playerPos.X);
        bw.Write(playerPos.Y);
        bw.Write(playerPos.Z);
        bw.Write(playerYaw);
        bw.Write(playerPitch);

        bw.Write(vitals.Health);
        bw.Write(vitals.Hunger);
        bw.Write(vitals.Saturation);
        bw.Write(vitals.XpLevel);
        bw.Write(vitals.XpProgress);

        bw.Write(inventory.CreativeMode);
        bw.Write(inventory.SelectedHotbarIndex);
        bw.Write(VoxelInventory.TotalSlots);
        for (int i = 0; i < VoxelInventory.TotalSlots; i++)
        {
            VoxelItemStack s = inventory.GetSlot(i);
            bw.Write((ushort)s.Item);
            bw.Write(s.Count);
            bw.Write(s.Durability);
            bw.Write(s.MaxDurability);
        }

        bw.Write(furnace.HasWorldFurnace);
        bw.Write(furnace.CellPosition.X);
        bw.Write(furnace.CellPosition.Y);
        bw.Write(furnace.CellPosition.Z);
        bw.Write((ushort)furnace.InputSlot.Item); bw.Write(furnace.InputSlot.Count);
        bw.Write((ushort)furnace.FuelSlot.Item);  bw.Write(furnace.FuelSlot.Count);
        bw.Write((ushort)furnace.OutputSlot.Item); bw.Write(furnace.OutputSlot.Count);
        bw.Write(furnace.BurnTimeRemaining);
        bw.Write(furnace.SmeltProgress);

        bw.Write(_columnDeltas.Count);
        foreach (var colKv in _columnDeltas)
        {
            bw.Write(colKv.Key);
            bw.Write(colKv.Value.Count);
            foreach (var cellKv in colKv.Value)
            {
                bw.Write((ushort)cellKv.Key);
                bw.Write(cellKv.Value);
            }
        }
    }

    public readonly record struct LoadedWorldState(
        int WorldSeed,
        float TimeOfDay,
        VoxelWeatherKind Weather,
        Float3 PlayerPos,
        float PlayerYaw,
        float PlayerPitch);

    public bool LoadFromFile(
        string filePath,
        VoxelWorldMap map,
        VoxelPlayerVitals vitals,
        VoxelInventory inventory,
        VoxelFurnaceState furnace,
        out LoadedWorldState state)
    {
        state = default;
        if (!File.Exists(filePath)) return false;

        using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var gz = new GZipStream(fs, CompressionMode.Decompress);
        using var br = new BinaryReader(gz);

        uint magic = br.ReadUInt32();
        if (magic != MagicHeader) return false;
        int ver = br.ReadInt32();
        if (ver != FormatVersion) return false;

        int seed = br.ReadInt32();
        float tod = br.ReadSingle();
        var weather = (VoxelWeatherKind)br.ReadByte();
        Float3 pos = new(br.ReadSingle(), br.ReadSingle(), br.ReadSingle());
        float yaw = br.ReadSingle();
        float pitch = br.ReadSingle();

        vitals.Health = br.ReadSingle();
        vitals.Hunger = br.ReadSingle();
        vitals.Saturation = br.ReadSingle();
        vitals.XpLevel = br.ReadInt32();
        vitals.XpProgress = br.ReadSingle();

        inventory.CreativeMode = br.ReadBoolean();
        inventory.SelectedHotbarIndex = br.ReadInt32();
        int slotCount = br.ReadInt32();
        for (int i = 0; i < slotCount; i++)
        {
            var stack = new VoxelItemStack
            {
                Item = (VoxelItemId)br.ReadUInt16(),
                Count = br.ReadInt32(),
                Durability = br.ReadInt32(),
                MaxDurability = br.ReadInt32(),
            };
            if (i < VoxelInventory.TotalSlots)
                inventory.SetSlot(i, stack);
        }

        furnace.HasWorldFurnace = br.ReadBoolean();
        furnace.CellPosition = new Int3(br.ReadInt32(), br.ReadInt32(), br.ReadInt32());
        furnace.InputSlot = VoxelItemStack.Create((VoxelItemId)br.ReadUInt16(), br.ReadInt32());
        furnace.FuelSlot = VoxelItemStack.Create((VoxelItemId)br.ReadUInt16(), br.ReadInt32());
        furnace.OutputSlot = VoxelItemStack.Create((VoxelItemId)br.ReadUInt16(), br.ReadInt32());
        furnace.BurnTimeRemaining = br.ReadSingle();
        furnace.SmeltProgress = br.ReadSingle();

        Clear();
        int colCount = br.ReadInt32();
        for (int c = 0; c < colCount; c++)
        {
            long colKey = br.ReadInt64();
            int cellCount = br.ReadInt32();
            var edits = new Dictionary<int, byte>(cellCount);
            for (int e = 0; e < cellCount; e++)
            {
                int localKey = br.ReadUInt16();
                byte block = br.ReadByte();
                edits[localKey] = block;
                RecordedEditCount++;
            }
            _columnDeltas[colKey] = edits;
        }

        ApplyAllLoadedDeltas(map);
        state = new LoadedWorldState(seed, tod, weather, pos, yaw, pitch);
        return true;
    }
}
