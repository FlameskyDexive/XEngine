// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using XEngine.Vector;
using System.Threading.Tasks;
using XEngine.GAS;
using XEngine.Runtime.Resources;
using XEngine.Runtime.SceneManagement;

namespace XEngine.Runtime;

public enum LevelState2D { Idle, Loading, Exploring, Fighting, Defeated, Completed, Invalid }

[ExecutionOrder(400), AddComponentMenu("2D/Levels/Level Flow")]
public sealed partial class LevelFlow2D : MonoBehaviour
{
    public string LevelId = "main", FirstRoom = "";
    public RoomLink2D[] Rooms = [];
    public CombatLife2D? Player;
    public CameraFollow2D? Camera;
    public AssetRef<ProgressionRules> Rules;
    public LayerMask SpawnBlockers;
    public float RespawnDelay = 1, Protection = 1, SpawnRadius = .25f;
    public bool AutoStart = true, Continue = true, AutoSave = true, AutoRetry = true;
    public int Slot;
    public LevelRoom2D? Current { get; private set; }
    public LevelState2D State { get; private set; }
    public string? LastError { get; private set; }
    public Progression Hero { get; private set; } = null!;
    public ProgressData Data => Hero.Data;
    public ProgressStore? Store { get; set; }
    public bool RecoveredBackup { get; private set; }
    public bool CanPlay => State is LevelState2D.Exploring or LevelState2D.Fighting;
    public float LoadingProgress => _load?.Progress ?? (State == LevelState2D.Loading ? 0 : 1);
    public bool Saving => _write is { IsCompleted: false };
    public event Action<LevelState2D>? Changed;
    public event Action<LevelRoom2D>? Entered, Cleared;
    public event Action<LevelObjective2D>? ObjectiveAdvanced;
    public event Action<string?>? Saved;
    private readonly Dictionary<string, RoomLink2D> _rooms = new();
    private ProgressionRules? _fallback;
    private Task<LoadResult>? _read;
    private Task? _write;
    private SceneLoadOperation? _load, _warm;
    private RoomLink2D? _warming;
    public float PreloadProgress => _warm?.Progress ?? 0;
    public bool PreloadNeighbour;
    public bool AutoBindInteractor = true;
    private Interactor2D? _controller;
    public int DefeatedEnemies => _kills;
    private Scene? _remote;
    private RoomLink2D? _destination;
    private string _entry = "";
    private LevelState2D _previous;
    private float _retry;
    private bool _dirty, _revive, _notifying, _startCalled, _cleared;
    private int _kills;
    private CombatPlayer2D? _input;
    private bool _resumeInput;
    private readonly Dictionary<string, LevelObjective2D> _goals = new();

    public override void Start()
    {
        _startCalled = true;
        if (AutoStart && State == LevelState2D.Idle) Open();
    }

    public override void OnEnable()
    {
        if (_startCalled && AutoStart && State == LevelState2D.Idle) Open();
    }

    public string? ConfigurationError()
    {
        if (Player is not { IsDisposed: false } || string.IsNullOrWhiteSpace(LevelId) || Slot is < 0 or > 9) return "Check player, level ID and slot 0-9.";
        if (Rooms is not { Length: > 0 }) return "Add a room.";
        var ids = new HashSet<string>();
        foreach (var link in Rooms)
        {
            if (link is null || string.IsNullOrWhiteSpace(link.Id) || !ids.Add(link.Id) || (link.Local is null) == link.Scene.IsExplicitNull)
                return "Give every room a unique ID and either one local root or one scene.";
            if (link.Local is not { } local)
            {
                if (Player.GameObject.Parent is not null || GameObject.IsChildOrSameTransform(GameObject, Player.GameObject))
                    return "Additive rooms require a root player separate from the flow.";
                continue;
            }
            if (local.Id != link.Id || local.IsDisposed || GameObject.IsChildOrSameTransform(GameObject, local.GameObject) ||
                GameObject.IsChildOrSameTransform(Player.GameObject, local.GameObject)) return "Keep player and flow outside room " + link.Id;
            if (local.ConfigurationError() is { } issue) return issue;
        }
        if (FirstRoom.Length > 0 && !ids.Contains(FirstRoom)) return "Unknown entrance " + FirstRoom;
        foreach (var link in Rooms)
        {
            if (link.Local is not { } local) continue;
            foreach (string neighbour in local.Neighbours)
                if (!ids.Contains(neighbour)) return "Unknown neighbour " + neighbour;
            foreach (var obj in local.Objects)
                if (obj.Destination.Length > 0 && !ids.Contains(obj.Destination)) return "Unknown destination " + obj.Destination;
        }
        return Rules.Res?.ValidateRules();
    }

    private void Set(LevelState2D state)
    {
        if (state == State) return;
        State = state;
        if (_input is { IsDisposed: false })
        {
            if (!CanPlay && _input.Enabled) { _resumeInput = true; _input.Enabled = false; }
            else if (CanPlay && _resumeInput) { _resumeInput = false; _input.Enabled = true; }
        }
        Changed?.Invoke(state);
    }

    private bool Fail(string error)
    {
        LastError = error;
        Set(LevelState2D.Invalid);
        return false;
    }

    public bool Open(ProgressData? provided = null)
    {
        if (State != LevelState2D.Idle && State != LevelState2D.Invalid) return false;
        if (ConfigurationError() is { } issue) return Fail(issue);
        Close();
        LastError = null;
        RecoveredBackup = false;
        _input = Player!.GetComponent<CombatPlayer2D>();
        if (AutoBindInteractor)
        {
            _controller = Player.GetComponent<Interactor2D>() ?? Player.GameObject.AddComponent<Interactor2D>();
            _controller.Flow = this;
        }
        Store ??= new ProgressStore();
        foreach (var link in Rooms)
        {
            _rooms.Add(link.Id, link);
            if (link.Local is { } room) room.GameObject.Enabled = false;
        }
        if (provided is not null || !Continue) return Bind(provided ?? new());
        Set(LevelState2D.Loading);
        _read = Store.LoadAsync(Slot);
        return true;
    }

    private bool Bind(ProgressData data)
    {
        if (data.Level.Length > 0 && data.Level != LevelId) return Fail("Slot belongs to a different level.");
        data.Level = LevelId;
        try { Hero = new Progression(data, Rules.Res ?? (_fallback ??= new ProgressionRules()), Player!.GetComponent<AbilitySystemComponent>()); }
        catch (Exception error) { return Fail(error.Message); }
        Hero.Changed += MarkDirty;
        Player!.Revived += Refresh;
        string start = data.Room.Length > 0 ? data.Room : FirstRoom.Length > 0 ? FirstRoom : Rooms[0].Id;
        if (data.AwaitingRespawn && data.RespawnRoom.Length > 0) start = data.RespawnRoom;
        if (!_rooms.ContainsKey(start)) return Fail("Saved room is unavailable: " + start);
        return Travel(start, data.RespawnRoom == start ? data.Checkpoint : "", true);
    }

    private void Refresh(CombatLife2D life) => Hero.Refresh();
    private void MarkDirty() => _dirty = true;

    public Task SaveAsync()
    {
        if (Hero is null || Current is null) throw new InvalidOperationException("No active room.");
        Data.Revision++;
        _dirty = false;
        return _write = Store!.SaveAsync(Slot, Data);
    }

    public override void OnApplicationQuit()
    {
        try
        {
            FlushDirty();
            _write?.GetAwaiter().GetResult();
        }
        catch (Exception error) { LastError = error.Message; Debug.LogWarning(error.Message); }
    }

    private void FlushDirty()
    {
        if (!AutoSave || !_dirty || Hero is null || Current is null || State == LevelState2D.Invalid) return;
        try { SaveAsync(); }
        catch (Exception error) { _dirty = false; LastError = error.Message; Saved?.Invoke(LastError); }
    }

    public void Close()
    {
        FlushDirty();
        if (_controller is { IsDisposed: false } && ReferenceEquals(_controller.Flow, this)) _controller.Flow = null;
        _controller = null;
        CancelPreload();
        _read = null;
        CancelTransition();
        Detach();
        if (Hero is not null)
        {
            Hero.Changed -= MarkDirty;
            if (Player is { IsDisposed: false }) Player.Revived -= Refresh;
            Hero.Dispose();
            Hero = null!;
        }
        if (_remote is not null && Player is { IsDisposed: false } && GameObject.Scene is { IsDisposed: false } home && ReferenceEquals(Player.GameObject.Scene, _remote))
            SceneManager.MoveGameObjectToScene(Player.GameObject, home);
        if (_remote is { IsLoaded: true, IsDisposed: false }) SceneManager.UnloadSceneAsync(_remote);
        _remote = null;
        _rooms.Clear();
        _dirty = false;
        Set(LevelState2D.Idle);
        if (_resumeInput && _input is { IsDisposed: false }) _input.Enabled = true;
        _resumeInput = false;
    }

    public override void OnDisable()
    {
        Close();
        _fallback?.Dispose();
        _fallback = null;
    }

    /// <summary>Warm at most one adjacent scene. Construction runs under the engine's scene load budget.</summary>
    public bool Preload(string id)
    {
        if (!CanPlay || Current?.Id == id || !_rooms.TryGetValue(id, out var link) || link.Scene.IsExplicitNull) return false;
        if (_warming == link && _warm is { IsDone: false }) return true;
        CancelPreload();
        try
        {
            _warm = SceneManager.LoadSceneAsync(link.Scene.AssetID, LoadSceneMode.Additive);
            _warm.AllowSceneActivation = false;
            _warming = link;
            return true;
        }
        catch (Exception error) { LastError = error.Message; return false; }
    }

    public void CancelPreload()
    {
        _warm?.Cancel();
        _warm = null;
        _warming = null;
    }

    public bool Go(string id, string entry = "")
    {
        if (!CanPlay || _notifying || Current is null || Current.Id == id || !_rooms.ContainsKey(id) ||
            State == LevelState2D.Fighting && Current.LockDuringFight ||
            Current.Neighbours.Length > 0 && Array.IndexOf(Current.Neighbours, id) < 0) return false;
        return Travel(id, entry, false);
    }

    private bool Travel(string id, string entry, bool revive)
    {
        if (!_rooms.TryGetValue(id, out var link)) return Fail("Unknown room " + id);
        LastError = null;
        _destination = link;
        _previous = State;
        _entry = entry;
        _revive = revive;
        Set(LevelState2D.Loading);
        if (_warming == link && _warm is { IsDone: false })
        {
            _load = _warm;
            _warm = null;
            _warming = null;
            _load.AllowSceneActivation = true;
            return true;
        }
        CancelPreload();
        if (link.Local is { } room) return Activate(room, null);
        if (Current?.Id == id && _remote is not null) return Activate(Current, _remote);
        try { _load = SceneManager.LoadSceneAsync(link.Scene.AssetID, LoadSceneMode.Additive); }
        catch (Exception error) { return Rollback(error.Message); }
        return true;
    }

    private bool Rollback(string error)
    {
        _destination = null;
        LastError = error;
        Set(Current is null || _previous == LevelState2D.Defeated ? LevelState2D.Invalid : _previous);
        return false;
    }

    public void CancelTransition()
    {
        if (_load is null) return;
        if (!_load.IsDone) _load.Cancel();
        else if (_load.Error is null && !_load.IsCanceled) SceneManager.UnloadSceneAsync(_load.GetAwaiter().GetResult());
        _load = null;
        Rollback("Room load cancelled.");
    }

    private void Detach()
    {
        if (Current is { IsDisposed: false } old)
        {
            if (old.Encounter is { IsDisposed: false } arena)
            {
                arena.Defeated -= OnDefeat;
                arena.Changed -= OnEncounter;
                arena.Abort();
            }
            foreach (var obj in old.Objects) if (obj is { IsDisposed: false }) obj.Unbind();
            old.GameObject.Enabled = false;
        }
        Current = null;
        _goals.Clear();
    }

    private bool Activate(LevelRoom2D room, Scene? scene)
    {
        if (room.Id != _destination?.Id || room.ConfigurationError() is not null) return Rollback("Invalid room " + room.Id);
        if (room.Encounter is { } check)
        {
            check.Player = Player;
            if (check.ConfigurationError() is { } issue) return Rollback(issue);
        }
        var point = _entry.Length > 0 ? room.Find(_entry)?.Transform : room.Spawn?.Transform ?? room.Transform;
        if (point is null) return Rollback("Missing entrance " + _entry);
        bool enabled = room.GameObject.Enabled;
        room.GameObject.Enabled = true;
        var pos = point.Position;
        if (!float.IsFinite(pos.X) || !float.IsFinite(pos.Y) || SpawnBlockers.Mask != 0 &&
            room.GameObject.Scene!.Physics2D.OverlapCircle(pos.XY, MathF.Max(.01f, SpawnRadius), SpawnBlockers, QueryTriggerInteraction.Ignore) is not null)
        {
            room.GameObject.Enabled = enabled;
            return Rollback("Blocked room entrance " + room.Id);
        }
        Detach();
        if (!ReferenceEquals(Player!.GameObject.Scene, room.GameObject.Scene))
            SceneManager.MoveGameObjectToScene(Player.GameObject, room.GameObject.Scene!);
        if (_remote is { IsDisposed: false, IsLoaded: true } && !ReferenceEquals(_remote, scene)) SceneManager.UnloadSceneAsync(_remote);
        _remote = scene;
        _destination = null;
        Current = room;
        _notifying = true;
        try
        {
            room.GameObject.Enabled = true;
            Data.Room = room.Id;
            Data.AwaitingRespawn = false;
            _cleared = Data.Flags.Contains(room.ClearKey);
            _kills = 0;
            Player!.Transform.Position = pos;
            if (_revive)
            {
                Player.GameObject.Enabled = true;
                Player.Revive();
                Player.GetComponent<HitGroup2D>()?.GrantProtection(Protection);
            }
            else Player.GetComponent<CombatMotor2D>()?.ResetCommands();
            if (Camera is { IsDisposed: false })
            {
                Camera.Follow = Player.GameObject;
                Camera.BoundsSource = room.CameraBounds;
                Camera.ResetSmoothing();
            }
            foreach (var goal in room.Objectives)
            {
                goal.Key = "objective/" + room.Id + "/" + goal.Id;
                goal.Timer = 0;
                _goals.Add(goal.Id, goal);
            }
            foreach (var obj in room.Objects) obj.Bind(this, room.Id);
            Set(LevelState2D.Exploring);
            if (room.Encounter is { } arena)
            {
                arena.Player = Player;
                arena.ManualStart = true;
                arena.ResetEncounter();
                arena.Defeated += OnDefeat;
                arena.Changed += OnEncounter;
                if (arena.State == EncounterState2D.Invalid) return Fail(arena.LastError ?? "Invalid encounter.");
                if (!_cleared && arena.TriggerRadius <= 0) arena.Begin();
            }
            if (_cleared && room.Final) Set(LevelState2D.Completed);
            MarkDirty();
            Entered?.Invoke(room);
            Signal(ObjectiveKind2D.Reach, room.Id);
            if (PreloadNeighbour) foreach (string next in room.Neighbours) if (Preload(next)) break;
            return true;
        }
        finally { _notifying = false; }
    }

    public bool Checkpoint(Interaction2D marker)
    {
        if (!CanPlay || Current is null || !ReferenceEquals(Current.Find(marker.Id), marker) || marker.Kind != InteractionKind2D.Checkpoint) return false;
        Data.RespawnRoom = Current.Id;
        Data.Checkpoint = marker.Id;
        MarkDirty();
        return true;
    }

    public bool Retry()
    {
        if (State != LevelState2D.Defeated || _notifying) return false;
        return Data.RespawnRoom.Length > 0 ? Travel(Data.RespawnRoom, Data.Checkpoint, true) : Travel(Current!.Id, "", true);
    }
}
