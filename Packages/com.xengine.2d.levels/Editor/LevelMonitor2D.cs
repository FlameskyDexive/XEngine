// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;

using XEngine.Vector;
using XEngine.Editor.Core;
using XEngine.Editor.GUI.SceneView;
using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.Runtime;

namespace XEngine.Editor.TwoD;

public sealed class LevelMonitor2D : DockPanel
{
    public override string Title => "2D Level";
    public override Float2 MinimumSize => new(390, 300);
    [MenuItem("Window/2D/Level Monitor", priority: 45)]
    static void Open() => EditorApplication.Instance?.OpenPanel(typeof(LevelMonitor2D));

    public override void OnGUI(Paper paper, float width, float height)
    {
        var node = Selection.ActiveObject as GameObject;
        var flow = node?.GetComponentInParent<LevelFlow2D>() ?? node?.GetComponent<Interactor2D>()?.Flow;
        if (flow is null)
        {
            Origami.Label(paper, "level_help", "Select a Level Flow, Room or Interactor.").Show();
            if (node?.GetComponentInParent<LevelRoom2D>() is { } room) Room(paper, room, null);
            return;
        }
        Origami.Header(paper, "level_title", $"{flow.LevelId}   {flow.State}   Slot {flow.Slot}").Show();
        if (flow.LastError is { } error) Origami.Label(paper, "level_error", error).Show();
        if (!Application.IsPlaying)
        {
            Origami.Label(paper, "level_validate", flow.ConfigurationError() ?? "Room references valid").Show();
            Origami.Button(paper, "level_append", "Add room link", () =>
            {
                Undo.Snapshot(flow);
                flow.Rooms = [.. flow.Rooms ?? [], new()];
                EditorSceneManager.MarkDirty();
            }).Show();
        }
        foreach (var link in flow.Rooms ?? [])
        {
            if (link is null) continue;
            string target = link.Id;
            string neighbours = link.Local is { } local ? string.Join(", ", local.Neighbours) : "additive";
            Origami.Label(paper, "link_" + target, $"{target}  →  {neighbours}").Show();
            if (flow.CanPlay && target != flow.Current?.Id)
                Origami.Button(paper, "travel_" + target, "Travel to " + target, () => flow.Go(target)).Show();
        }
        if (flow.Hero is null) return;
        var data = flow.Data;
        Origami.Label(paper, "level_stats", $"Rank {data.Rank}   XP {data.Experience}   Gold {data.Gold}   Points {data.Points}").Show();
        Origami.Label(paper, "level_save", $"Checkpoint {data.RespawnRoom}/{data.Checkpoint}    Deaths {data.Deaths}").Show();
        Origami.Label(paper, "level_version", $"Revision {data.Revision}    Backup {flow.RecoveredBackup}    Saving {flow.Saving}").Show();
        if (flow.Current is { } current)
        {
            Room(paper, current, flow);
            if (!flow.Saving) Origami.Button(paper, "level_write", "Save current slot", () => flow.SaveAsync()).Show();
        }
        if (flow.State == LevelState2D.Defeated) Origami.Button(paper, "level_retry", "Retry", () => flow.Retry()).Show();
        foreach (var item in data.Items) Origami.Label(paper, "item_" + item.Key, $"{item.Key} × {item.Value}").Show();
        foreach (var item in data.Gear) Origami.Label(paper, "gear_" + item.Key, $"{item.Key}   {item.Value}").Show();
    }

    private static void Room(Paper paper, LevelRoom2D room, LevelFlow2D? flow)
    {
        Origami.Header(paper, "level_room", room.Id).Show();
        if (flow is null && room.ConfigurationError() is { } reason) Origami.Label(paper, "room_issue", reason).Show();
        foreach (var goal in room.Objectives)
        {
            if (goal is null) continue;
            Origami.Label(paper, "goal_" + goal.Id, $"{goal.Id}   {goal.Kind}   {flow?.Progress(goal) ?? 0}/{goal.Count}").Show();
        }
        foreach (var obj in room.Objects)
            if (obj is not null) Origami.Label(paper, "obj_" + obj.Id, $"{obj.Id}   {obj.Kind}   {obj.Destination}   Used {obj.Used}").Show();
    }
}
