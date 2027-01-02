// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using XEngine.Vector;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using XEngine.Runtime.SceneManagement;
using XEngine.Echo;
using XEngine.GAS;
using XEngine.Runtime;
using XEngine.Runtime.Resources;

internal static class LevelProbe
{
    private static void Check(bool ok, string text)
    {
        if (!ok) throw new InvalidOperationException(text);
        Console.WriteLine("PASS " + text);
    }

    public static void Run()
    {
        string root = Path.Combine(Path.GetTempPath(), "level-" + Guid.NewGuid().ToString("N"));
        var store = new ProgressStore(root);
        Slots(store);
        Growth();
        Rooms(store);
        Interactions(store);
        Additive(store);
        Keep(store, false);
        Keep(store, true);
    }

    private sealed class RoomsBackend(EchoObject snapshot, Guid id) : AssetBackendBase
    {
        protected override EngineObject? LoadFresh(Guid assetId) => null;
        protected internal override Task<EchoObject?> ReadSceneAsync(Guid sceneGuid) =>
            Task.FromResult<EchoObject?>(sceneGuid == id ? snapshot : null);
    }

    private static void Additive(ProgressStore store)
    {
        using var template = new Scene();
        var remote = new GameObject("Island");
        remote.AddComponent<LevelRoom2D>().Id = "island";
        template.Add(remote);
        var id = Guid.NewGuid();
        var previous = AssetDatabase.Current;
        int before = SceneManager.SceneCount;
        var home = SceneManager.CreateScene("Main");
        try
        {
            AssetDatabase.Current = new RoomsBackend(Serializer.Serialize(template), id);
            var actor = new GameObject("Traveler");
            actor.AddComponent<AbilitySystemComponent>();
            var life = actor.AddComponent<CombatLife2D>();
            home.Add(actor);
            var root = new GameObject("Dock");
            var dock = root.AddComponent<LevelRoom2D>();
            dock.Id = "dock";
            home.Add(root);
            var node = new GameObject("Flow");
            var flow = node.AddComponent<LevelFlow2D>();
            flow.Player = life;
            flow.Store = store;
            flow.AutoSave = flow.AutoStart = false;
            flow.Rooms = [new() { Id = "dock", Local = dock }, new() { Id = "island", Scene = new(id) }, new() { Id = "missing", Scene = new(Guid.NewGuid()) }];
            home.Add(node);
            Check(flow.Open(new()) && flow.Preload("island"), "preload adjacent additive scene");
            for (int i = 0; i < 10; i++) SceneLoadOperation.Tick();
            Check(SceneManager.SceneCount == before + 1 && ReferenceEquals(flow.Current, dock), "preload does not activate");
            flow.Go("island");
            flow.CancelTransition();
            Check(flow.CanPlay && ReferenceEquals(flow.Current, dock) && ReferenceEquals(actor.Scene, home), "transition cancellation preserves current room");
            void Travel(string target)
            {
                if (!flow.Go(target)) throw new InvalidOperationException("Travel " + target + " " + flow.LastError);
                for (int n = 0; n < 500 && flow.State == LevelState2D.Loading; n++) { SceneLoadOperation.Tick(); flow.FixedUpdate(); }
            }
            Travel("missing");
            Check(flow.CanPlay && ReferenceEquals(flow.Current, dock) && ReferenceEquals(actor.Scene, home), "missing scene rolls back");
            flow.Preload("island");
            Travel("island");
            Check(flow.Current?.Id == "island" && ReferenceEquals(actor.Scene, flow.Current.GameObject.Scene) && SceneManager.SceneCount == before + 2,
                "additive player transfer " + flow.LastError);
            Travel("dock");
            Check(ReferenceEquals(flow.Current, dock) && ReferenceEquals(actor.Scene, home) && SceneManager.SceneCount == before + 1, "unload prior room, retain player");
            flow.Close();
        }
        finally
        {
            SceneManager.UnloadSceneAsync(home);
            AssetDatabase.Current = previous;
        }
    }

    private static void Interactions(ProgressStore store)
    {
        using var scene = new Scene();
        var actor = new GameObject("Traveler");
        actor.AddComponent<AbilitySystemComponent>();
        var life = actor.AddComponent<CombatLife2D>();
        scene.Add(actor);
        var root = new GameObject("Market");
        var room = root.AddComponent<LevelRoom2D>();
        room.Id = "market";
        scene.Add(root);
        var node = new GameObject("Flow");
        var flow = node.AddComponent<LevelFlow2D>();
        flow.AutoStart = flow.AutoSave = false;
        flow.Store = store;
        flow.Player = life;
        flow.Rooms = [new() { Id = room.Id, Local = room }];
        scene.Add(node);
        Interaction2D Make(InteractionKind2D kind, float x)
        {
            var go = new GameObject(kind.ToString());
            go.SetParent(root, false);
            go.Transform.LocalPosition = new(x, 0, 0);
            var obj = go.AddComponent<Interaction2D>();
            obj.Kind = kind;
            obj.Id = kind.ToString();
            obj.Cooldown = 0;
            room.Objects = [.. room.Objects, obj];
            return obj;
        }
        var lever = Make(InteractionKind2D.Lever, 0);
        lever.SetFlag = "power";
        var npc = Make(InteractionKind2D.NPC, 0);
        npc.Price = 2;
        npc.RequiresFlag = "power";
        npc.Reward.Experience = 10;
        var plate = Make(InteractionKind2D.Plate, 5);
        plate.Barrier = new GameObject("Gate");
        plate.Barrier.SetParent(root, false);
        var pickup = Make(InteractionKind2D.Pickup, 12);
        pickup.Magnet = 3;
        pickup.Reward.Gold = 5;
        var box = Make(InteractionKind2D.Breakable, 20);
        box.GameObject.AddComponent<AbilitySystemComponent>();
        var prop = box.GameObject.AddComponent<CombatLife2D>();
        box.Reward.Gold = 8;
        var trigger = Make(InteractionKind2D.Trigger, 30);
        int enters = 0;
        trigger.Activated += _ => enters++;
        scene.Enable();
        Check(flow.Open(new() { Gold = 2 }), "open market");
        var input = actor.GetComponent<Interactor2D>()!;
        Check(!npc.TryUse() && lever.TryUse() && npc.TryUse() && !npc.TryUse() && flow.Data.Experience == 10,
            "NPC conditions and price");
        Check(lever.TryUse() && !flow.Data.Flags.Contains("power"), "lever toggles state");
        actor.Transform.Position = new(5, 0, 0);
        input.FixedUpdate();
        Check(!plate.Barrier.Enabled, "pressure plate opens gate");
        actor.Transform.Position = new(10, 0, 0);
        for (int n = 0; n < 90; n++) input.FixedUpdate();
        Check(plate.Barrier.Enabled && flow.Data.Gold == 5 && pickup.Used, "release plate and attract pickup once");
        prop.Defeat();
        input.FixedUpdate();
        input.FixedUpdate();
        Check(box.Used && flow.Data.Gold == 13, "destructible grants loot once");
        actor.Transform.Position = new(30, 0, 0);
        input.FixedUpdate();
        input.FixedUpdate();
        Check(enters == 1, "trigger uses enter edge");
        flow.Close();
    }

    private static void Keep(ProgressStore store, bool top)
    {
        InputInjector.Reset();
        using var scene = new Scene();
        var eye = new GameObject("Camera");
        eye.AddComponent<Camera>();
        var demo = eye.AddComponent<BeaconKeep2D>();
        demo.AutoPlay = true;
        demo.TopDown = top;
        demo.Slot = top ? 6 : 5;
        demo.SaveDirectory = store.Root;
        scene.Add(eye);
        scene.Enable();
        for (int n = 0; n < 1800; n++)
        {
            InputInjector.NewFrame();
            scene.Update();
            scene.FixedUpdate();
            if (demo.Flow?.State == LevelState2D.Loading) Thread.Sleep(1);
            if (demo.Flow?.State == LevelState2D.Completed) break;
        }
        var flow = demo.Flow!;
        Check(flow.State == LevelState2D.Completed && flow.Data.Gold == 60 && flow.Data.Rank == 2 && flow.Data.Count("sun") == 0 &&
            flow.Data.Flags.Contains("unlocked"), $"Beacon Keep topDown={top} {flow.State} {flow.Current?.Id} {flow.LastError}");
        flow.SaveAsync().GetAwaiter().GetResult();
        flow.Close();
        flow.Open();
        for (int n = 0; n < 3000 && flow.State == LevelState2D.Loading; n++) { Thread.Sleep(1); flow.FixedUpdate(); }
        Check(flow.State == LevelState2D.Completed && flow.Data.Gold == 60 && flow.Current?.Encounter?.Alive == 0,
            "restore cleared boss without farming topDown=" + top);
        flow.Close();
    }

    private static void Slots(ProgressStore store)
    {
        var data = new ProgressData { Room = "A", Gold = 1 };
        Check(store.LoadAsync(0).Result == default, "empty save slot");
        var a = store.SaveAsync(0, data);
        data.Gold = 2;
        var b = new ProgressStore(store.Root).SaveAsync(0, data);
        data.Gold = 3;
        b.GetAwaiter().GetResult();
        Check(a.IsCompletedSuccessfully && store.LoadAsync(0).Result.Data?.Gold == 2, "ordered snapshots across owners");
        File.WriteAllText(store.FileFor(0), "{");
        var recovered = store.LoadAsync(0).Result;
        Check(recovered.Backup && recovered.Data?.Gold == 1, "recover previous slot after truncation");
        store.SaveAsync(0, data).GetAwaiter().GetResult();
        Check(store.LoadAsync(0).Result.Data?.Gold == 3, "replace broken primary");
        var cancel = new CancellationToken(true);
        try { store.SaveAsync(0, new ProgressData(), cancel).GetAwaiter().GetResult(); } catch (OperationCanceledException) { }
        Check(store.LoadAsync(0).Result.Data?.Gold == 3 && Directory.GetFiles(store.Root, "*.tmp").Length == 0, "cancel leaves no partial writes");
        File.WriteAllText(store.FileFor(1), """{"Version":1,"Rank":3,"Room":"town"}""");
        Check(store.LoadAsync(1).Result.Data is { RespawnRoom: "town", Version: 2 }, "migration version one");
        File.WriteAllText(store.FileFor(1), """{"Version":900,"Rank":1,"Room":"town"}""");
        try { store.SaveAsync(1, data).GetAwaiter().GetResult(); } catch (NotSupportedException) { }
        Check(store.LoadAsync(1).Result.Error != null && File.ReadAllText(store.FileFor(1)).Contains("900"), "future format protected");
        File.WriteAllText(store.FileFor(1), """{"Version":2,"Rank":1,"Room":"town","Items":null}""");
        Check(store.LoadAsync(1).Result.Error != null, "reject malformed inventory");
        bool invalid = false;
        try { store.FileFor(-1); } catch (ArgumentOutOfRangeException) { invalid = true; }
        Check(invalid, "bounded slots");
    }

    private static void Growth()
    {
        using var scene = new Scene();
        var actor = new GameObject("Hero");
        var asc = actor.AddComponent<AbilitySystemComponent>();
        var life = actor.AddComponent<CombatLife2D>();
        scene.Add(actor);
        scene.Enable();
        using var skill = new TimelineAbilityAsset { UniqueName = "Blink" };
        using var buff = new GameplayEffectAsset { DurationPolicy = EffectsDurationPolicy.Infinite };
        using var drink = new GameplayEffectAsset();
        using var rules = new ProgressionRules
        {
            Slots = 3,
            NextRank = [10, 20],
            Skills = [new() { Id = "blink", Rank = 2, Ability = skill }],
            Items = [new() { Id="sword", Slot="hand", Effect=buff },new(){ Id="bow", Slot="hand", Effect=buff },
                new(){ Id="potion", Stack=2, Effect=drink },new(){ Id="coin" }]
        };
        using var table = new LootTable { Entries = [new() { Item = "potion", Min = 2, Max = 2 }] };
        var data = new ProgressData();
        using var hero = new Progression(data, rules, asc);
        Check(!hero.Learn("blink") && !hero.Equip("sword"), "locked skills and missing gear");
        var chest = new Reward { Item = "sword", Gold = 4, Experience = 31, Loot = table };
        Check(hero.Grant(chest, "chest", seed: 5) && !hero.Grant(chest, "chest") && data.Rank == 3 && data.Experience == 1 &&
            data.Count("potion") == 2 && data.Points == 2 && asc.Level == 3, "weighted loot, receipt and multi-rank overflow");
        Check(!hero.Grant(new() { Item = "potion" }, "full", "sword", 2) && data.Gold == 4 && data.Count("sword") == 1 &&
            !data.Receipts.Contains("full"), "full stack rolls back key, receipt and currency");
        Check(hero.Learn("blink") && !hero.Learn("blink") && data.Points == 1 && asc.Abilities.FindByName("Blink") != null, "grant skill once");
        Check(hero.Equip("sword") && asc.ActiveEffectCount == 1 && hero.Grant(new() { Item = "bow" }) && hero.Equip("bow") &&
            asc.ActiveEffectCount == 1, "equipment swaps owned effect");
        Check(!hero.Grant(new() { Item = "coin" }) && !hero.Grant(new(), spend: "bow"), "reserved gear and slot capacity");
        life.Revive();
        hero.Refresh();
        hero.Refresh();
        Check(asc.ActiveEffectCount == 1 && asc.GrantedAbilityCount == 1, "effects restored without stacking");
        Check(hero.Unequip("hand") && asc.ActiveEffectCount == 0 && hero.Consume("potion") && data.Count("potion") == 1, "unequip and use item");
        hero.Dispose();
        Check(asc.GrantedAbilityCount == 0, "unbind owned handles");
    }

    private static void Rooms(ProgressStore store)
    {
        using var scene = new Scene();
        var hero = new GameObject("Hero");
        hero.AddComponent<AbilitySystemComponent>();
        var life = hero.AddComponent<CombatLife2D>();
        var group = hero.AddComponent<HitGroup2D>();
        var input = hero.AddComponent<Interactor2D>();
        scene.Add(hero);
        var node = new GameObject("Flow");
        var flow = node.AddComponent<LevelFlow2D>();
        flow.AutoStart = flow.AutoSave = flow.AutoRetry = false;
        flow.Player = life;
        flow.Protection = 0;
        flow.Store = store;
        flow.Slot = 3;
        using var rules = new ProgressionRules { Items = [new() { Id = "key", Stack = 1 }] };
        flow.Rules = rules;
        input.Flow = flow;
        scene.Add(node);
        LevelRoom2D Room(string id, float x)
        {
            var root = new GameObject(id);
            root.Transform.Position = new(x, 0, 0);
            var room = root.AddComponent<LevelRoom2D>();
            room.Id = id;
            scene.Add(root);
            return room;
        }
        Interaction2D Object(LevelRoom2D room, string id, InteractionKind2D kind)
        {
            var child = new GameObject(id);
            child.SetParent(room.GameObject, false);
            child.Transform.LocalPosition = default;
            var obj = child.AddComponent<Interaction2D>();
            obj.Id = id;
            obj.Kind = kind;
            room.Objects = [.. room.Objects, obj];
            return obj;
        }
        var a = Room("town", 0);
        var b = Room("bridge", 5);
        var c = Room("vault", 10);
        var chest = Object(a, "chest", InteractionKind2D.Chest);
        chest.Priority = 2;
        chest.Hold = .03f;
        chest.Reward.Item = "key";
        var door = Object(a, "door", InteractionKind2D.Door);
        door.Key = "key";
        door.ConsumeKey = true;
        door.Barrier = new GameObject("Lock");
        door.Barrier.SetParent(a.GameObject, false);
        var gate = Object(a, "gate", InteractionKind2D.Portal);
        gate.RequireClear = true;
        gate.Destination = b.Id;
        a.Objectives = [new(){Id="get",Kind=ObjectiveKind2D.Collect,Target="key"},
            new(){Id="open",Kind=ObjectiveKind2D.Interact,Target="door",Requires="get"}];
        a.Reward.Gold = 2;
        var save = Object(b, "beacon", InteractionKind2D.Checkpoint);
        save.Transform.LocalPosition = new(.4f, 0, 0);
        var spike = Object(b, "spike", InteractionKind2D.Hazard);
        spike.Damage = 150;
        spike.Transform.LocalPosition = new(2, 0, 0);
        b.Objectives = [new() { Id = "wait", Kind = ObjectiveKind2D.Survive, Count = 1 }];
        c.Final = true;
        c.Objectives = [new() { Id = "end", Kind = ObjectiveKind2D.Reach, Target = "vault" }];
        c.Reward.Gold = 5;
        flow.Rooms = [new() { Id = a.Id, Local = a }, new() { Id = b.Id, Local = b }, new() { Id = c.Id, Local = c }];
        scene.Enable();
        Check(flow.Open(new()) && ReferenceEquals(flow.Current, a) && !b.EnabledInHierarchy && !c.EnabledInHierarchy, "activate only starting room");
        Check(!door.TryUse() && !gate.TryUse(), "key and completion required");
        input.Command(true, true);
        input.FixedUpdate();
        Check(ReferenceEquals(input.Focus, chest) && !chest.Used, "input priority and hold threshold");
        for (int n = 0; n < 6; n++) input.FixedUpdate();
        flow.FixedUpdate();
        Check(chest.Used && flow.Data.Count("key") == 1 && !chest.TryUse() && flow.Done(a.Objectives[0]), "chest, collection and once");
        Check(door.TryUse() && !door.Barrier.Enabled && flow.Data.Count("key") == 0, "door consumes key");
        flow.FixedUpdate();
        Check(flow.RoomCleared && flow.Data.Gold == 2 && !flow.Go("bridge", "bad") && ReferenceEquals(flow.Current, a) && flow.CanPlay,
            "ordered goals and invalid entrance rollback");
        Check(gate.TryUse() && ReferenceEquals(flow.Current, b) && save.TryUse(), "portal and checkpoint");
        GasWorld.Current.Pause();
        try { for (int n = 0; n < 120; n++) flow.FixedUpdate(); }
        finally { GasWorld.Current.Resume(); }
        Check(!flow.RoomCleared, "pause stops survival timer");
        for (int n = 0; n < 120; n++) flow.FixedUpdate();
        Check(flow.RoomCleared, "survival timer");
        hero.Transform.Position = spike.Transform.Position;
        input.FixedUpdate();
        life.FixedUpdate();
        flow.FixedUpdate();
        Check(flow.State == LevelState2D.Defeated && flow.Data.Deaths == 1 && life.Dead, "hazard and defeat");
        flow.Protection = .75f;
        Check(flow.Retry() && group.Invulnerable && !life.Dead && hero.Transform.Position == save.Transform.Position, "checkpoint restore and protection");
        for (int n = 0; n < 100; n++) if (!flow.Go("town") || !flow.Go("bridge")) throw new InvalidOperationException("room cycle");
        Check(!door.Barrier.Enabled && flow.Data.Gold == 2, "100 room cycles preserve unlocks and reward count");
        flow.SaveAsync().GetAwaiter().GetResult();
        flow.Close();
        Check(flow.Open(), "start async continue");
        for (int n = 0; n < 3000 && flow.State == LevelState2D.Loading; n++) { Thread.Sleep(1); flow.FixedUpdate(); }
        Check(ReferenceEquals(flow.Current, b) && flow.Data.Deaths == 1 && flow.Data.Gold == 2 && hero.Transform.Position == save.Transform.Position, "restore checkpoint and world");
        input.FixedUpdate();
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int n = 0; n < 108000; n++) { input.FixedUpdate(); flow.FixedUpdate(); }
        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        Check(bytes == 0, "idle level 108000 fixed steps bytes=" + bytes);
        Check(flow.Go("town"), "return to different room");
        life.Defeat();
        flow.FixedUpdate();
        flow.SaveAsync().GetAwaiter().GetResult();
        flow.Close();
        flow.Open();
        for (int n = 0; n < 3000 && flow.State == LevelState2D.Loading; n++) { Thread.Sleep(1); flow.FixedUpdate(); }
        Check(ReferenceEquals(flow.Current, b) && !flow.Data.AwaitingRespawn && flow.Data.Deaths == 2, "save on death resumes at checkpoint");
        Check(flow.Go("vault"), "reach vault");
        flow.FixedUpdate();
        Check(flow.State == LevelState2D.Completed && flow.Data.Gold == 7, "final settlement");
        flow.Close();
        b.Id = a.Id;
        Check(flow.ConfigurationError() != null, "duplicate room IDs diagnosed");
    }
}
