// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;

using XEngine.Vector;
using XEngine.GAS;
using XEngine.Runtime.SceneManagement;

namespace XEngine.Runtime;

public sealed partial class LevelFlow2D
{
    public int Progress(LevelObjective2D objective) => Data.Objectives.GetValueOrDefault(objective.Key);
    public bool Done(LevelObjective2D objective) => Data.Receipts.Contains(objective.Key);
    public bool RoomCleared => _cleared;
    private void OnDefeat(CombatLife2D enemy)
    {
        _kills++;
        Signal(ObjectiveKind2D.Defeat, enemy.GameObject.Name);
    }

    private void OnEncounter(EncounterState2D state)
    {
        if (!CanPlay) return;
        switch (state)
        {
            case EncounterState2D.Fighting: Set(LevelState2D.Fighting); break;
            case EncounterState2D.Lost: Lose(); break;
            case EncounterState2D.Won:
                Set(LevelState2D.Exploring);
                Signal(ObjectiveKind2D.Clear, Current!.Id);
                break;
            case EncounterState2D.Invalid: Fail(Current?.Encounter?.LastError ?? "Encounter invalid."); break;
            default: Set(LevelState2D.Exploring); break;
        }
    }

    private void Lose()
    {
        if (!CanPlay) return;
        Data.AwaitingRespawn = true;
        if (Data.Deaths < int.MaxValue) Data.Deaths++;
        _retry = MathF.Max(0, RespawnDelay);
        Set(LevelState2D.Defeated);
        if (Current?.Encounter is { State: EncounterState2D.Fighting } arena) arena.Abort();
        foreach (var goal in Current!.Objectives)
            if (!Done(goal) && goal.Kind is ObjectiveKind2D.Protect or ObjectiveKind2D.Survive)
                Data.Objectives.Remove(goal.Key);
        MarkDirty();
    }

    private bool Available(LevelObjective2D goal) => goal.Requires.Length == 0 || Done(_goals[goal.Requires]);

    public void Signal(ObjectiveKind2D kind, string target, int amount = 1)
    {
        if (!CanPlay || amount <= 0 || Current is null) return;
        foreach (var goal in Current.Objectives)
            if (goal.Kind == kind && (goal.Target.Length == 0 || goal.Target == target) && !Done(goal) && Available(goal))
                Advance(goal, (int)Math.Min(goal.Count, (long)Progress(goal) + amount));
    }

    private void Advance(LevelObjective2D goal, int count)
    {
        if (Progress(goal) == count) return;
        Data.Objectives[goal.Key] = count;
        MarkDirty();
        ObjectiveAdvanced?.Invoke(goal);
    }

    private void Evaluate(LevelRoom2D room, float dt)
    {
        if (_cleared && room.Final) return;
        bool ready = room.Encounter is null || room.Encounter.State == EncounterState2D.Won;
        foreach (var goal in room.Objectives)
        {
            if (Done(goal)) continue;
            if (Available(goal))
            {
                switch (goal.Kind)
                {
                    case ObjectiveKind2D.Collect:
                        Advance(goal, Math.Min(Data.Count(goal.Target), goal.Count));
                        break;
                    case ObjectiveKind2D.Protect:
                        if (goal.Protect is not { EnabledInHierarchy: true, Dying: false }) { if (goal.Optional) continue; Lose(); return; }
                        goto case ObjectiveKind2D.Survive;
                    case ObjectiveKind2D.Survive:
                        goal.Timer += dt;
                        if (goal.Timer >= 1) { goal.Timer -= 1; Advance(goal, Math.Min(goal.Count, Progress(goal) + 1)); }
                        break;
                }
                if (Progress(goal) >= goal.Count && Hero.Grant(goal.Reward, goal.Key)) continue;
            }
            if (!goal.Optional) ready = false;
        }
        if (_cleared || !ready || Player!.Dying || !Hero.Grant(room.Reward, room.ClearKey)) return;
        _cleared = true;
        Data.Flags.Add(room.ClearKey);
        if (room.Final) Set(LevelState2D.Completed);
        Cleared?.Invoke(room);
    }

    private void Poll()
    {
        if (_write is { IsCompleted: true } written)
        {
            _write = null;
            string? error = written.Exception?.GetBaseException().Message;
            if (error is not null) LastError = error;
            Saved?.Invoke(error);
        }
        if (_read is { IsCompleted: true } pending)
        {
            _read = null;
            if (!pending.IsCompletedSuccessfully) { Fail(pending.Exception?.GetBaseException().Message ?? "Load cancelled."); return; }
            var result = pending.Result;
            if (result.Data is null && result.Error is not null) { Fail(result.Error); return; }
            RecoveredBackup = result.Backup;
            Bind(result.Data ?? new());
        }
        if (_load is not { IsDone: true } op) return;
        _load = null;
        if (op.Error is not null || op.IsCanceled) { Rollback(op.Error?.Message ?? "Load cancelled."); return; }
        var scene = op.GetAwaiter().GetResult();
        foreach (var room in scene.FindObjectsOfType<LevelRoom2D>())
        {
            if (room is null || room.Id != _destination?.Id) continue;
            if (!Activate(room, scene) && !ReferenceEquals(_remote, scene)) SceneManager.UnloadSceneAsync(scene);
            return;
        }
        SceneManager.UnloadSceneAsync(scene);
        Rollback("Room root not found.");
    }

    [HotPath]
    public override void FixedUpdate()
    {
        Poll();
        if (Current is not { IsDisposed: false } room || GasWorld.Current.IsPaused) return;
        float dt = Time.FixedDeltaTime;
        if (State == LevelState2D.Defeated && AutoRetry && (_retry -= dt) <= 0) Retry();
        else if (CanPlay)
        {
            if (Player is not { EnabledInHierarchy: true, Dying: false }) Lose();
            else
            {
                if (!_cleared && room.Encounter is { State: EncounterState2D.Waiting } encounter &&
                    Float2.Distance(Player.Transform.Position.XY, encounter.Transform.Position.XY) <= encounter.TriggerRadius) encounter.Begin();
                if (CanPlay) Evaluate(room, dt);
            }
        }
        if (!Saving && State != LevelState2D.Loading) FlushDirty();
    }
}
