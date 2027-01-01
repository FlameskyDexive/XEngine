// This file is part of the XEngine Game Engine (com.xengine.savesystem package)
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

using XEngine.LocalSql;
using XEngine.Runtime;
using XEngine.Runtime.Resources;
using XEngine.SaveSystem.LocalSql;
using Xunit;

namespace XEngine.SaveSystem.Tests;

public sealed class SaveSystemTests : IDisposable
{
    private readonly string _tempDir;

    public SaveSystemTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "xengine-save-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
                Directory.Delete(_tempDir, recursive: true);
        }
        catch { }
    }

    private sealed class ChestState : MonoBehaviour, ISaveable
    {
        public bool Opened { get; set; }
        public int GoldRemaining { get; set; }
        public string SaveKey => "ChestState";

        public void CaptureState(SaveDocument state)
        {
            state.SetBool("opened", Opened);
            state.SetInt("goldRemaining", GoldRemaining);
        }

        public void RestoreState(SaveDocument state)
        {
            if (state.TryGetBool("opened", out bool opened))
                Opened = opened;
            if (state.TryGetInt("goldRemaining", out int gold))
                GoldRemaining = gold;
        }
    }

    [Fact]
    public void MultiSlot_CreateListOverwriteLoadDelete_AreIsolated()
    {
        var storage = new FileSaveStorage(Path.Combine(_tempDir, "slots"));
        var manager = new SaveSlotManager(storage, currentFormatVersion: 1);

        var p1 = BuildSamplePayload("Hero One", level: 5, gold: 100);
        var p2 = BuildSamplePayload("Hero Two", level: 12, gold: 999);

        Assert.True(manager.Create("slot1", p1, SaveFormat.Json).IsOk);
        Assert.Equal(SaveStatus.InvalidSlot, manager.Create("slot1", p2, SaveFormat.Json).Status);
        Assert.True(manager.Create("slot2", p2, SaveFormat.Binary).IsOk);

        IReadOnlyList<SaveSlotInfo> listed = manager.ListSlots();
        Assert.Equal(2, listed.Count);
        Assert.Equal("slot1", listed[0].SlotId);
        Assert.Equal(SaveFormat.Json, listed[0].Format);
        Assert.Equal("slot2", listed[1].SlotId);
        Assert.Equal(SaveFormat.Binary, listed[1].Format);

        // Overwrite slot1; slot2 must remain untouched.
        var p1Updated = BuildSamplePayload("Hero One Revised", level: 6, gold: 250);
        Assert.True(manager.Save("slot1", p1Updated, SaveFormat.Json).IsOk);

        SaveResult<SavePayload> load1 = manager.Load("slot1");
        SaveResult<SavePayload> load2 = manager.Load("slot2");
        Assert.True(load1.IsOk && load2.IsOk);
        Assert.Equal("Hero One Revised", load1.Value!.DisplayName);
        Assert.True(load1.Value.PlayerData.TryGetInt("gold", out int g1));
        Assert.Equal(250, g1);
        Assert.Equal("Hero Two", load2.Value!.DisplayName);
        Assert.True(load2.Value.PlayerData.TryGetInt("gold", out int g2));
        Assert.Equal(999, g2);

        // Delete slot1; slot2 survives.
        Assert.Equal(SaveStatus.Ok, manager.Delete("slot1"));
        Assert.False(manager.Exists("slot1"));
        Assert.True(manager.Exists("slot2"));
        Assert.Single(manager.ListSlots());
    }

    [Fact]
    public void SamePayload_RoundTripsIdenticallyInJsonAndBinary_WithFormatVersion()
    {
        var storage = new FileSaveStorage(Path.Combine(_tempDir, "formats"));
        var manager = new SaveSlotManager(storage, currentFormatVersion: 2, minSupportedFormatVersion: 1);

        SavePayload original = BuildSamplePayload("双格式存档", level: 23, gold: 4567);
        original.PlayerData.SetBytes("thumb", [1, 2, 3, 255]);
        original.PlayerData.SetDouble("elapsed", 123.456789);
        original.PlayerData.SetLong("xp", 987654321012L);
        original.PlayerData.SetObject("stats", new SaveDocument().SetInt("hp", 100).SetFloat("speed", 4.5f));

        SaveResult<SaveSlotInfo> jsonSave = manager.Save("json_slot", original, SaveFormat.Json);
        SaveResult<SaveSlotInfo> binSave = manager.Save("bin_slot", original, SaveFormat.Binary);
        Assert.True(jsonSave.IsOk && binSave.IsOk);
        Assert.Equal(2, jsonSave.Value!.FormatVersion);
        Assert.Equal(2, binSave.Value!.FormatVersion);

        SaveResult<SavePayload> jsonLoaded = manager.Load("json_slot");
        SaveResult<SavePayload> binLoaded = manager.Load("bin_slot");
        Assert.True(jsonLoaded.IsOk && binLoaded.IsOk);
        Assert.Equal(2, jsonLoaded.DetectedVersion);
        Assert.Equal(2, binLoaded.DetectedVersion);

        AssertPayloadMatches(jsonLoaded.Value!);
        AssertPayloadMatches(binLoaded.Value!);

        static void AssertPayloadMatches(SavePayload p)
        {
            Assert.Equal("双格式存档", p.DisplayName);
            Assert.True(p.PlayerData.TryGetInt("level", out int lvl) && lvl == 23);
            Assert.True(p.PlayerData.TryGetInt("gold", out int gold) && gold == 4567);
            Assert.True(p.PlayerData.TryGetLong("xp", out long xp) && xp == 987654321012L);
            Assert.True(p.PlayerData.TryGetDouble("elapsed", out double el) && Math.Abs(el - 123.456789) < 1e-9);
            Assert.True(p.PlayerData.TryGetBytes("thumb", out byte[] tb) && tb.Length == 4 && tb[3] == 255);
            Assert.True(p.PlayerData.TryGetIntArray("items", out int[] items) && items.Length == 2 && items[1] == 1002);
            Assert.True(p.PlayerData.TryGetStringArray("flags", out string[] flags) && flags.Length == 2 && flags[0] == "met_npc");
            Assert.True(p.PlayerData.TryGetObject("stats", out SaveDocument stats));
            Assert.True(stats.TryGetInt("hp", out int hp) && hp == 100);
            Assert.True(stats.TryGetFloat("speed", out float spd) && Math.Abs(spd - 4.5f) < 1e-5f);
        }
    }

    [Fact]
    public void SceneReload_RestoresChestStateByStableEntityId()
    {
        string saveDir = Path.Combine(_tempDir, "scene_restore");
        var storage = new FileSaveStorage(saveDir);
        var writer = new SaveSlotManager(storage, currentFormatVersion: 1);

        var payload = new SavePayload { DisplayName = "After Chest" };
        using (var sceneA = new Scene())
        {
            var chestGo = new GameObject("TreasureChest");
            sceneA.Add(chestGo);
            var entity = chestGo.AddComponent<SaveableEntity>();
            entity.EntityId = "world_chest_001";
            var chest = chestGo.AddComponent<ChestState>();
            chest.Opened = true;
            chest.GoldRemaining = 0;

            int captured = SaveSceneCoordinator.CaptureScene(sceneA, payload);
            Assert.Equal(1, captured);
        }

        Assert.True(writer.Save("auto", payload, SaveFormat.Binary).IsOk);

        // Simulate restart: new manager, brand new scene with default closed chest.
        var reader = new SaveSlotManager(new FileSaveStorage(saveDir), currentFormatVersion: 1);
        SaveResult<SavePayload> loaded = reader.Load("auto");
        Assert.True(loaded.IsOk);

        using (var sceneB = new Scene())
        {
            var chestGo = new GameObject("TreasureChest");
            sceneB.Add(chestGo);
            var entity = chestGo.AddComponent<SaveableEntity>();
            entity.EntityId = "world_chest_001";
            var chest = chestGo.AddComponent<ChestState>();
            chest.Opened = false;
            chest.GoldRemaining = 500;

            int restored = SaveSceneCoordinator.RestoreScene(sceneB, loaded.Value!);
            Assert.Equal(1, restored);
            Assert.True(chest.Opened);
            Assert.Equal(0, chest.GoldRemaining);
        }
    }

    [Fact]
    public void MissingCorruptedAndIncompatibleVersion_ReturnDistinctStatusesAndPreserveOriginal()
    {
        var storage = new FileSaveStorage(Path.Combine(_tempDir, "errors"));
        var manager = new SaveSlotManager(storage, currentFormatVersion: 2, minSupportedFormatVersion: 1);

        // Missing
        Assert.Equal(SaveStatus.NotFound, manager.Load("does_not_exist").Status);
        Assert.Equal(SaveStatus.InvalidSlot, manager.Load("../escape").Status);

        // Corrupted JSON (checksum mismatch) preserves original bytes
        Assert.True(manager.Save("bad_json", BuildSamplePayload("Bad", 1, 1), SaveFormat.Json).IsOk);
        string badJsonPath = storage.GetSlotPath("bad_json");
        string tamperedJson = File.ReadAllText(badJsonPath).Replace("met_npc", "xet_npc");
        File.WriteAllText(badJsonPath, tamperedJson);
        byte[] badJsonSnapshot = File.ReadAllBytes(badJsonPath);
        Assert.Equal(SaveStatus.Corrupted, manager.Load("bad_json").Status);
        Assert.Equal(badJsonSnapshot, File.ReadAllBytes(badJsonPath));

        // Corrupted Binary (flipped byte) preserves original bytes
        Assert.True(manager.Save("bad_bin", BuildSamplePayload("Bin", 2, 2), SaveFormat.Binary).IsOk);
        string badBinPath = storage.GetSlotPath("bad_bin");
        byte[] rawBin = File.ReadAllBytes(badBinPath);
        rawBin[^1] ^= 0xFF;
        File.WriteAllBytes(badBinPath, rawBin);
        Assert.Equal(SaveStatus.Corrupted, manager.Load("bad_bin").Status);
        Assert.Equal(rawBin, File.ReadAllBytes(badBinPath));

        // Incompatible version preserves original bytes and reports DetectedVersion
        var futureManager = new SaveSlotManager(storage, currentFormatVersion: 99, minSupportedFormatVersion: 1);
        Assert.True(futureManager.Save("future", BuildSamplePayload("Future", 99, 99), SaveFormat.Json).IsOk);
        string futurePath = storage.GetSlotPath("future");
        byte[] futureSnapshot = File.ReadAllBytes(futurePath);

        SaveResult<SavePayload> incompat = manager.Load("future");
        Assert.Equal(SaveStatus.IncompatibleVersion, incompat.Status);
        Assert.Equal(99, incompat.DetectedVersion);
        Assert.Equal(futureSnapshot, File.ReadAllBytes(futurePath));
    }

    [Fact]
    public void LocalSqlBackend_EncryptedMultiSlotJsonAndBinary_AndFailurePreservation()
    {
        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            return;

        string dbPath = Path.Combine(_tempDir, "saves.db");
        var enc = SqlEncryptionOptions.ChaCha20("test-passphrase-save-65");

        using (var db = LocalDatabase.Open(dbPath, new LocalDatabaseOptions { Encryption = enc }))
        {
            var sqlStorage = new LocalSqlSaveStorage(db);
            var manager = new SaveSlotManager(sqlStorage, currentFormatVersion: 1);

            Assert.True(manager.Create("s1", BuildSamplePayload("SQL JSON", 7, 777), SaveFormat.Json).IsOk);
            Assert.True(manager.Create("s2", BuildSamplePayload("SQL BIN", 9, 999), SaveFormat.Binary).IsOk);
            Assert.Equal(2, manager.ListSlots().Count);
        }

        // Reopen encrypted database cleanly (simulates game restart).
        using (var db2 = LocalDatabase.Open(dbPath, new LocalDatabaseOptions { Encryption = enc }))
        {
            var sqlStorage2 = new LocalSqlSaveStorage(db2);
            var manager2 = new SaveSlotManager(sqlStorage2, currentFormatVersion: 1);

            SaveResult<SavePayload> r1 = manager2.Load("s1");
            SaveResult<SavePayload> r2 = manager2.Load("s2");
            Assert.True(r1.IsOk && r2.IsOk);
            Assert.Equal("SQL JSON", r1.Value!.DisplayName);
            Assert.Equal("SQL BIN", r2.Value!.DisplayName);
            Assert.Equal(SaveStatus.NotFound, manager2.Load("missing").Status);

            // Corrupt slot s1 row in SQLite; verify Corrupted status and original row still present.
            byte[] originalBlob = sqlStorage2.Read("s1").Data!;
            var tampered = (byte[])originalBlob.Clone();
            tampered[^3] ^= 0x01;
            db2.Execute("UPDATE \"save_slots\" SET data = ? WHERE slot_id = ?;", tampered, "s1");

            Assert.Equal(SaveStatus.Corrupted, manager2.Load("s1").Status);
            Assert.True(sqlStorage2.Exists("s1"));
            Assert.Equal(SaveStatus.Ok, manager2.Delete("s1"));
            Assert.False(sqlStorage2.Exists("s1"));
            Assert.True(sqlStorage2.Exists("s2"));
        }
    }

    [Fact]
    public void PackageManifest_HasExpectedVersionAndMarkerAlignment()
    {
        string pkgRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "Packages", "com.xengine.savesystem"));
        if (!Directory.Exists(pkgRoot))
            pkgRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "Packages", "com.xengine.savesystem"));

        string manifestPath = Path.Combine(pkgRoot, "package.json");
        Assert.True(File.Exists(manifestPath));
        using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(manifestPath));
        JsonElement root = doc.RootElement;

        Assert.Equal(SaveSystemRuntime.PackageName, root.GetProperty("name").GetString());
        Assert.Equal(SaveSystemRuntime.Version, root.GetProperty("version").GetString());
        Assert.Equal("MIT", root.GetProperty("license").GetString());
        bool hasXengineKeyword = false;
        foreach (JsonElement kw in root.GetProperty("keywords").EnumerateArray())
        {
            if (kw.GetString() == "xengine")
                hasXengineKeyword = true;
        }
        Assert.True(hasXengineKeyword);
    }

    private static SavePayload BuildSamplePayload(string displayName, int level, int gold)
    {
        var payload = new SavePayload { DisplayName = displayName };
        payload.PlayerData
            .SetInt("level", level)
            .SetInt("gold", gold)
            .SetIntArray("items", [1001, 1002])
            .SetStringArray("flags", ["met_npc", "tutorial_done"]);
        return payload;
    }
}
