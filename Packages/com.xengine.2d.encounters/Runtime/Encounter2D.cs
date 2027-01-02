// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;

using XEngine.GAS;
using XEngine.Runtime.Resources;
using XEngine.Vector;

namespace XEngine.Runtime;

/// <summary>One entry in an ordered scene pool. Actors may be reused in subsequent waves.</summary>
[Serializable]
public sealed class EncounterSpawn2D
{
    /// <summary>Scene instance to reactivate.</summary>
    public CombatLife2D? Actor;
    public AssetRef<PrefabAsset> Prefab;
    public bool Pooled = true;
    public int Prewarm;
    public GameObject[] Alternatives = [];
    public SpawnState2D Status { get; internal set; }
    public CombatLife2D? Instance { get; internal set; }
    /// <summary>Optional spawn marker.</summary>
    public GameObject? Point;
    /// <summary>Delay relative to the previous entry.</summary>
    public float Delay;
}

/// <summary>Clear every spawned enemy to advance.</summary>
[Serializable]
public sealed class EncounterWave2D
{
    /// <summary>Spawn entries in order.</summary>
    public EncounterSpawn2D[] Spawns = [];
    /// <summary>Countdown before first entry.</summary>
    public float Delay = .5f;
}

/// <summary>Encounter state including a recoverable invalid configuration.</summary>
public enum EncounterState2D { Waiting, Fighting, Won, Lost, Invalid, Aborted }
public enum SpawnState2D { Pending, Active, Defeated, Despawned, Recycled, Invalid }

/// <summary>Bounded waves, attacker slots, arena locks and replay. Does not own global simulation ticks.</summary>
[ExecutionOrder(300), AddComponentMenu("2D/AI/Encounter")]
public sealed partial class Encounter2D : MonoBehaviour
{
    /// <summary>Player health and arena trigger subject.</summary>
    public CombatLife2D? Player;
    /// <summary>Ordered waves of preplaced actors.</summary>
    public EncounterWave2D[] Waves = [];
    /// <summary>Scene barriers enabled during combat.</summary>
    public GameObject[] Gates = [];
    /// <summary>Zero starts immediately. Positive values wait for the player to enter this radius.</summary>
    public float TriggerRadius;
    /// <summary>Limit active enemies.</summary>
    public int MaxAlive = 8;
    public GameObject? RetryPoint;
    public int SpawnBudget = 8;
    public int ScanBudget = 32;
    public LayerMask SpawnBlockers;
    public float Clearance = .25f;
    public bool ManualStart;
    public event Action<CombatLife2D>? Defeated;
    public string? LastError { get; private set; }
    private int _epoch, _usedScans;
    private readonly Dictionary<GameObject, bool> _gates = new();
    /// <summary>Maximum simultaneous attacks against one target. Zero disables the limit.</summary>
    public int AttackSlots = 2;
    /// <summary>Current encounter state.</summary>
    public EncounterState2D State { get; private set; }
    /// <summary>Zero-based wave index.</summary>
    public int Wave { get; private set; }
    /// <summary>Remaining live actors in the wave.</summary>
    public int Alive { get; private set; }
    /// <summary>Number of admitted attacks, useful for profiling.</summary>
    public int Admissions { get; private set; }
    /// <summary>Transition notification, including victory and failure.</summary>
    public event Action<EncounterState2D>? Changed;
    private int _next;
    private float _delay;
    private Float3 _origin;
    private readonly Dictionary<CombatLife2D, Float3> _positions = new();
    private bool _prepared, _started;

    public override void Start() { _started = true; Prepare(); }
    public override void OnEnable() { if (_started) Prepare(); }

    private void Prepare()
    {
        if (_prepared) return;
        _prepared = true;
        _positions.Clear();
        _gates.Clear();
        foreach (var gate in Gates ?? Array.Empty<GameObject>())
            if (gate is { IsDisposed: false } && SafeToToggle(gate)) _gates[gate] = gate.Enabled;
        if (Player is { IsDisposed: false }) _origin = Player.Transform.Position;
        Park();
        LastError = ConfigurationError();
        Set(LastError is null ? EncounterState2D.Waiting : EncounterState2D.Invalid);
    }

    private bool SafeToToggle(GameObject node) =>
        !GameObject.IsChildOrSameTransform(GameObject, node) &&
        (Player is not { IsDisposed: false } || !GameObject.IsChildOrSameTransform(Player.GameObject, node));

    /// <summary>Check scene authoring before play. Returns the first actionable error.</summary>
    public string? ConfigurationError()
    {
        if (Player is not { IsDisposed: false }) return "Assign a player with Combat Life.";
        if (Waves is not { Length: > 0 }) return "Add at least one wave.";
        if (!float.IsFinite(TriggerRadius) || TriggerRadius < 0) return "Trigger radius must be finite and non-negative.";
        foreach (var gate in Gates ?? Array.Empty<GameObject>())
            if (gate is { IsDisposed: false } && !SafeToToggle(gate)) return "A gate contains the player or director.";
        for (int i = 0; i < Waves.Length; i++)
        {
            if (Waves[i] is not { Spawns.Length: > 0 } wave) return $"Wave {i + 1} has no actors.";
            if (!float.IsFinite(wave.Delay) || wave.Delay < 0) return $"Check delay on wave {i + 1}.";
            for (int j = 0; j < wave.Spawns.Length; j++)
            {
                var entry = wave.Spawns[j];
                if (entry is not null && !entry.Prefab.IsExplicitNull)
                {
                    if (entry.Actor is not null || !float.IsFinite(entry.Delay) || entry.Delay < 0)
                        return $"Invalid prefab entry {j + 1} in wave {i + 1}.";
                    continue;
                }
                if (entry?.Actor is not { IsDisposed: false } actor || !SafeToToggle(actor.GameObject))
                    return $"Check enemy {j + 1} of wave {i + 1}.";
                foreach (var gate in Gates ?? Array.Empty<GameObject>())
                    if (gate is { IsDisposed: false } && GameObject.IsChildOrSameTransform(actor.GameObject, gate))
                        return $"Gate contains enemy {j + 1} of wave {i + 1}.";
                if (!float.IsFinite(entry.Delay) || entry.Delay < 0)
                    return $"Check spawn delay {j + 1} of wave {i + 1}.";
                for (int n = 0; n < j; n++)
                    if (ReferenceEquals(wave.Spawns[n].Actor, actor)) return $"Repeated enemy in wave {i + 1}.";
            }
        }
        return null;
    }

    private void Park()
    {
        _epoch++;
        CancelSpawn();
        _tickets.Clear();
        while (_waiting.TryDequeue(out var queued)) queued.Queued = false;
        DeferredScans = 0;
        _usedScans = 0;
        foreach (var wave in Waves ?? Array.Empty<EncounterWave2D>())
        {
            if (wave?.Spawns is null) continue;
            foreach (var spawn in wave.Spawns)
            {
                if (spawn is null) continue;
                Release(spawn);
                spawn.Status = SpawnState2D.Pending;
                if (spawn.Actor is { IsDisposed: false } actor && SafeToToggle(actor.GameObject))
                {
                    _positions.TryAdd(actor, actor.Transform.Position);
                    actor.Park();
                }
            }
        }
        Alive = 0;
    }

    private void Set(EncounterState2D state)
    {
        State = state;
        foreach (var gate in Gates ?? Array.Empty<GameObject>())
            if (gate is { IsDisposed: false } && SafeToToggle(gate)) gate.Enabled = state == EncounterState2D.Fighting ||
                    (state == EncounterState2D.Aborted && _gates.TryGetValue(gate, out bool initial) && initial);
        Changed?.Invoke(state);
    }

    public void Abort()
    {
        Prepare();
        Park();
        Set(EncounterState2D.Aborted);
    }

    public void ResetEncounter()
    {
        Prepare();
        Park();
        Wave = Admissions = 0;
        LastError = ConfigurationError();
        Set(LastError is null ? EncounterState2D.Waiting : EncounterState2D.Invalid);
    }

    public void Restart() => Retry(null);
    public void RetryFromCheckpoint(Float3 point) => Retry(point);

    private void Retry(Float3? checkpoint)
    {
        Prepare();
        ResetEncounter();
        if (State != EncounterState2D.Waiting || Player is null) return;
        var pos = checkpoint ?? (RetryPoint is { IsDisposed: false } ? RetryPoint.Transform.Position :
            TriggerRadius > 0 ? Transform.Position : _origin);
        if (!float.IsFinite(pos.X) || !float.IsFinite(pos.Y) || Blocked(pos))
        { Fail("Invalid or blocked player start."); return; }
        Player.Transform.Position = pos;
        Player.GameObject.Enabled = true;
        int generation = _epoch;
        Player.Revive();
        if (generation == _epoch && !checkpoint.HasValue &&
            (TriggerRadius <= 0 || Float2.Distance(pos.XY, Transform.Position.XY) <= TriggerRadius)) Begin();
    }

    private bool Blocked(Float3 p) => SpawnBlockers.Mask != 0 && GameObject.Scene!.Physics2D.OverlapCircle(
        p.XY, MathF.Max(.01f, Clearance), SpawnBlockers, QueryTriggerInteraction.Ignore) is not null;

    private void Fail(string reason)
    {
        Park();
        LastError = reason;
        Set(EncounterState2D.Invalid);
    }

    /// <summary>Start the first wave manually, ignoring the region test.</summary>
    public void Begin()
    {
        Prepare();
        if (State != EncounterState2D.Waiting) return;
        LastError = ConfigurationError();
        if (LastError is not null || Player is not { EnabledInHierarchy: true, Bound: true })
        {
            Fail(LastError ?? "Player must be active with a GAS health binding.");
            return;
        }
        Wave = 0;
        LastError = null;
        NextWave();
        Set(EncounterState2D.Fighting);
    }

    private void NextWave()
    {
        _next = 0;
        _delay = Waves[Wave].Delay + Waves[Wave].Spawns[0].Delay;
    }

    private readonly List<CombatBrain2D> _tickets = new();
    private readonly Queue<CombatBrain2D> _waiting = new();
    private int _scanTick;
    public int DeferredScans { get; private set; }
    public int WaitingScans => _waiting.Count;
    internal bool AllowScan(CombatBrain2D actor)
    {
        while (_waiting.TryPeek(out var first) && (first.IsDisposed || !first.EnabledInHierarchy || !first.Queued ||
            _scanTick - first.LastRequest > 1 || ScanBudget <= 0))
            _waiting.Dequeue().Queued = false;
        if (ScanBudget <= 0) return true;
        actor.LastRequest = _scanTick;
        if (_usedScans >= ScanBudget || _waiting.Count > 0 && !ReferenceEquals(_waiting.Peek(), actor))
        {
            if (!actor.Queued)
            {
                actor.Queued = true;
                _waiting.Enqueue(actor);
                DeferredScans++;
            }
            return false;
        }
        if (actor.Queued) { _waiting.Dequeue(); actor.Queued = false; }
        _usedScans++;
        return true;
    }
    internal void Withdraw(CombatBrain2D brain) => _tickets.Remove(brain);

    internal bool Admit(CombatBrain2D requester, HitGroup2D target)
    {
        if (State != EncounterState2D.Fighting) return false;
        if (AttackSlots <= 0) return true;
        if (!_tickets.Contains(requester)) _tickets.Add(requester);
        requester.Requested = target;
        requester.Lease = 1;
        int busy = 0;
        bool ahead = true;
        for (int i = 0; i < _tickets.Count; i++)
        {
            var b = _tickets[i];
            if (ReferenceEquals(b, requester)) { ahead = false; continue; }
            if (b.Busy ? ReferenceEquals(b.Engaged, target) : ahead && ReferenceEquals(b.Requested, target))
                busy++;
        }
        return busy < AttackSlots;
    }

    internal void RecordAttack() => Admissions++;

    /// <summary>Broadcast a sound only within this encounter.</summary>
    public void Noise(HitGroup2D source, float intensity = 1)
    {
        if (State != EncounterState2D.Fighting) return;
        var entries = Waves[Wave].Spawns;
        for (int i = 0; i < _next; i++)
            entries[i].Instance?.GetComponent<Perception2D>()?.Hear(source, source.Transform.Position.XY, intensity);
    }

    [HotPath]
    public override void FixedUpdate()
    {
        if (GasWorld.Current.IsPaused) return;
        _usedScans = 0;
        _scanTick++;
        if (!ManualStart && State == EncounterState2D.Waiting && Player is { IsDisposed: false } &&
            (TriggerRadius <= 0 || Float2.Distance(Player.Transform.Position.XY, Transform.Position.XY) <= TriggerRadius)) Begin();
        if (State != EncounterState2D.Fighting) return;
        if (Player is not { EnabledInHierarchy: true, Dying: false })
        {
            Park();
            Set(EncounterState2D.Lost);
            return;
        }
        for (int n = _tickets.Count - 1; n >= 0; n--)
        {
            var b = _tickets[n];
            if (b.IsDisposed || !b.EnabledInHierarchy ||
                (!b.Busy && (b.Engaged is not null || (b.Lease -= Time.FixedDeltaTime) <= 0 ||
                !ReferenceEquals(b.Requested, b.Senses.Target)))) _tickets.RemoveAt(n);
        }
        var entries = Waves[Wave].Spawns;
        int generation = _epoch;
        for (int i = 0; i < _next; i++)
        {
            var entry = entries[i];
            if (entry.Status != SpawnState2D.Active) continue;
            if (entry.Instance is not { IsDisposed: false } actor || (!actor.Dead && !actor.EnabledInHierarchy))
            {
                Fail("Enemy removed without defeat. Repair or reset the encounter.");
                entry.Status = SpawnState2D.Invalid;
                return;
            }
            if (!actor.Dead) continue;
            entry.Status = SpawnState2D.Defeated;
            Alive--;
            Defeated?.Invoke(actor);
            if (_epoch != generation) return;
            Release(entry);
            if (_epoch != generation) return;
        }
        if (_delay > 0) _delay -= Time.FixedDeltaTime;
        if (_delay > 0 && _next < entries.Length && !entries[_next].Prefab.IsExplicitNull)
            PreparePrefab(entries[_next]);
        if (generation != _epoch) return;
        int budget = Math.Max(1, SpawnBudget);
        while (_next < entries.Length && Alive < Math.Max(1, MaxAlive) && _delay <= 0 && budget-- > 0)
        {
            var spawn = entries[_next];
            if (!TrySpawn(spawn, entries.Length, generation)) return;
            _next++;
            Alive++;
            if (_next < entries.Length) _delay += entries[_next].Delay;
        }
        if (_next < entries.Length || Alive != 0) return;
        if (Wave + 1 < Waves.Length) { Wave++; NextWave(); }
        else Set(EncounterState2D.Won);
    }

    public override void OnDisable()
    {
        if (!_prepared) return;
        Park();
        _positions.Clear();
        _prepared = false;
        DisposePools();
        Set(EncounterState2D.Aborted);
    }

    public override void DrawGizmosSelected()
    {
        Debug.DrawWireCircle(Transform.Position, Float3.UnitZ, MathF.Max(0, TriggerRadius), Color.Yellow);
        foreach (var wave in Waves ?? [])
            foreach (var spawn in wave?.Spawns ?? [])
                if (spawn?.Point is { IsDisposed: false } point)
                    Debug.DrawWireCircle(point.Transform.Position, Float3.UnitZ, MathF.Max(.05f, Clearance), Color.Red);
    }
}
