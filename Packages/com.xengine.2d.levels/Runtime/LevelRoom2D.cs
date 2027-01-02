// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;

using XEngine.Vector;
using XEngine.Runtime.Resources;

namespace XEngine.Runtime;

[Serializable]
public sealed class RoomLink2D
{
    public string Id = "";
    public LevelRoom2D? Local;
    public AssetRef<Scene> Scene;
}

public enum ObjectiveKind2D { Reach, Defeat, Collect, Interact, Survive, Protect, Clear }

[Serializable]
public sealed class LevelObjective2D
{
    public string Id = "", Title = "", Target = "", Requires = "";
    public ObjectiveKind2D Kind;
    public int Count = 1;
    public bool Optional;
    public CombatLife2D? Protect;
    public Reward Reward = new();
    internal string Key = "";
    internal float Timer;
}

[AddComponentMenu("2D/Levels/Room")]
public sealed class LevelRoom2D : MonoBehaviour
{
    public string Id = "";
    public GameObject? Spawn, CameraBounds;
    public Encounter2D? Encounter;
    public Interaction2D[] Objects = [];
    public LevelObjective2D[] Objectives = [];
    public bool LockDuringFight = true, Final;
    public Reward Reward = new();
    public string[] Neighbours = [];
    public string ClearKey => "room/" + Id;
    public string? ConfigurationError()
    {
        if (string.IsNullOrWhiteSpace(Id) || Id.Contains('/')) return "Room needs a stable ID without '/'.";
        var ids = new HashSet<string>();
        foreach (var obj in Objects)
            if (obj is not { IsDisposed: false } || string.IsNullOrWhiteSpace(obj.Id) || obj.Id.Contains('/') || !ids.Add(obj.Id))
                return "Invalid or duplicate interaction ID in " + Id;
        ids.Clear();
        foreach (var goal in Objectives)
        {
            if (goal == null || string.IsNullOrWhiteSpace(goal.Id) || goal.Id.Contains('/') || goal.Count < 1 ||
                goal.Requires.Length > 0 && !ids.Contains(goal.Requires) || !ids.Add(goal.Id))
                return "Check objective IDs, counts and prerequisite order in " + Id;
            if (goal.Kind == ObjectiveKind2D.Protect && goal.Protect is null) return "Missing protected actor in " + Id;
            if (goal.Kind == ObjectiveKind2D.Clear && Encounter is null) return "Clear requires an encounter in " + Id;
        }
        return null;
    }

    public Interaction2D? Find(string id)
    {
        foreach (var obj in Objects) if (obj.Id == id) return obj;
        return null;
    }
}
