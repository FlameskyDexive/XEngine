// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;

using XEngine.Vector;
using XEngine.Runtime.Resources;

namespace XEngine.Runtime;

public sealed partial class Encounter2D
{
    private readonly Dictionary<AssetRef<PrefabAsset>, Stack<CombatLife2D>> _pools = new();
    private GameObject? _staging;
    private AsyncInstantiateOperation<GameObject>? _job;
    private int _pendingEpoch;
    public int PoolHits { get; private set; }
    internal AsyncInstantiateOperation<GameObject>? PendingSpawn => _job;
    public bool Loading => _job != null;

    private void CancelSpawn()
    {
        if (_job is not { } job) return;
        _job = null;
        if (!job.IsDone) job.Cancel();
        else if (job.Result is { } objects)
            foreach (var go in objects) if (go is { IsDisposed: false }) Destroy(go);
    }

    private void DisposePools()
    {
        foreach (var pool in _pools.Values)
            foreach (var actor in pool)
                if (!actor.IsDisposed) Destroy(actor.GameObject);
        _pools.Clear();
        if (_staging is { IsDisposed: false }) Destroy(_staging);
        _staging = null;
    }

    private void Release(EncounterSpawn2D entry)
    {
        var actor = entry.Instance;
        entry.Instance = null;
        if (actor is not { IsDisposed: false }) return;
        actor.Park();
        if (entry.Prefab.IsExplicitNull) return;
        if (entry.Pooled && _pools.TryGetValue(entry.Prefab, out var pool) && pool.Count < 128)
        {
            pool.Push(actor);
            entry.Status = SpawnState2D.Recycled;
        }
        else Destroy(actor.GameObject);
    }

    public bool Despawn(CombatLife2D actor, bool advance)
    {
        if (State != EncounterState2D.Fighting) return false;
        var entries = Waves[Wave].Spawns;
        for (int n = 0; n < _next; n++)
        {
            var entry = entries[n];
            if (!ReferenceEquals(actor, entry.Instance) || entry.Status != SpawnState2D.Active) continue;
            if (!advance) { Abort(); return true; }
            Release(entry);
            entry.Status = SpawnState2D.Despawned;
            Alive--;
            return true;
        }
        return false;
    }

    // Instantiate under an inactive parent. Never activate at the prefab's original coordinates.
    private bool PreparePrefab(EncounterSpawn2D entry)
    {
        var key = entry.Prefab;
        if (!_pools.TryGetValue(key, out var pool)) _pools.Add(key, pool = new());
        while (pool.TryPeek(out var top) && top.IsDisposed) pool.Pop();
        if (_job is { } job)
        {
            if (!job.IsDone) return false;
            if (_pendingEpoch != _epoch || job.Error != null || job.IsCanceled || job.Result is not { Length: > 0 } batch)
            { Fail(job.Error?.Message ?? "Spawn cancelled"); return false; }
            foreach (var go in batch)
                if (go.GetComponent<CombatLife2D>() is null) { Fail("Prefab needs CombatLife2D at its root."); return false; }
            _job = null;
            foreach (var go in batch)
            {
                go.Enabled = false;
                go.SetParent(GameObject);
                pool.Push(go.GetComponent<CombatLife2D>()!);
            }
        }
        if (pool.Count > 0) return true;
        if (_staging is null)
        {
            _staging = new GameObject("Spawn staging") { Enabled = false };
            _staging.SetParent(GameObject);
        }
        _pendingEpoch = _epoch;
        try
        {
            int count = entry.Pooled ? Math.Clamp(entry.Prewarm, 1, 128) : 1;
            _job = EngineObject.InstantiateAsync(key, count, new InstantiateParameters { parent = _staging.Transform });
        }
        catch (Exception error) { Fail(error.Message); }
        return false;
    }

    private bool TrySpawn(EncounterSpawn2D spawn, int count, int epoch)
    {
        var actor = spawn.Actor;
        if (!spawn.Prefab.IsExplicitNull)
        {
            if (!PreparePrefab(spawn)) return false;
            actor = _pools[spawn.Prefab].Pop();
            if (spawn.Pooled && actor.Bound) PoolHits++;
        }
        if (actor is not { IsDisposed: false }) { Fail("Missing enemy."); return false; }
        spawn.Instance = actor;
        var position = spawn.Point is { IsDisposed: false } marker ? marker.Transform.Position :
            _positions.TryGetValue(actor, out var original) ? original : Transform.Position;
        if (spawn.Alternatives is { Length: > 0 } points)
        {
            int start = System.Random.Shared.Next(points.Length);
            for (int n = 0; n < points.Length; n++)
                if (points[(start + n) % points.Length] is { IsDisposed: false } point && !Blocked(point.Transform.Position))
                { position = point.Transform.Position; break; }
        }
        if (Blocked(position)) { Fail("Spawn blocked."); return false; }
        actor.Transform.Position = position;
        actor.GameObject.Enabled = true;
        if (epoch != _epoch) return false;
        actor.Revive();
        if (epoch != _epoch) return false;
        if (!actor.Bound || !actor.EnabledInHierarchy) { Fail("Missing health binding or disabled parent."); return false; }
        actor.GetComponent<CombatBrain2D>()?.Assign(this, _next, count);
        spawn.Status = SpawnState2D.Active;
        return true;
    }
}
