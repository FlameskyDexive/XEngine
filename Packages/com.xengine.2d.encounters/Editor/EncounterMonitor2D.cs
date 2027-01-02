// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;

using XEngine.Editor.Core;
using XEngine.Editor.GUI.SceneView;
using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.Runtime;
using XEngine.Vector;

namespace XEngine.Editor.TwoD;

/// <summary>Inspect AI decisions and single-step a selected manual brain in play mode.</summary>
public sealed class EncounterMonitor2D : DockPanel
{
    public override string Title => "2D Encounter";
    public override Float2 MinimumSize => new(385, 260);
    [MenuItem("Window/2D/Encounter Monitor", priority: 44)]
    static void Open() => EditorApplication.Instance?.OpenPanel(typeof(EncounterMonitor2D));

    public override void OnGUI(Paper paper, float width, float height)
    {
        var selected = Selection.ActiveObject as GameObject;
        if (selected?.GetComponentInParent<Encounter2D>() is { } arena)
        {
            Origami.Header(paper, "enc_state", $"{arena.State}  Wave {arena.Wave + 1}/{arena.Waves?.Length ?? 0}").Show();
            Origami.Label(paper, "enc_alive", $"Live {arena.Alive}   Attack admissions {arena.Admissions}").Show();
            if (!Application.IsPlaying || arena.State == EncounterState2D.Invalid)
            {
                var issue = arena.ConfigurationError();
                if (issue != null || arena.State == EncounterState2D.Invalid)
                    Origami.Label(paper, "enc_error", issue ?? arena.LastError ?? "Check enabled actors and GAS health bindings.").Show();
            }
            if (Application.IsPlaying)
            {
                Origami.Label(paper, "enc_load_spawn", $"Loading {arena.Loading}   Pool hits {arena.PoolHits}   Scan queue {arena.WaitingScans}").Show();
                Origami.Button(paper, "enc_restart", "Restart", arena.Restart).Show();
                Origami.Button(paper, "enc_abort", "Abort", arena.Abort).Show();
            }
            else
            {
                var waves = arena.Waves ?? [];
                void Edit(EncounterWave2D[] data)
                {
                    Undo.Snapshot(arena);
                    arena.Waves = data;
                    EditorSceneManager.MarkDirty();
                }
                Origami.Button(paper, "enc_append", "Add wave", () => Edit([.. waves, new() { Spawns = [new()] }])).Show();
                for (int n = 0; n < waves.Length; n++)
                {
                    int at = n;
                    if (waves[n] is not { Spawns: { } spawns } wave) continue;
                    Origami.Label(paper, $"wave_{at}", $"Wave {at + 1}   {spawns.Length} enemies   {wave.Delay:F2}s").Show();
                    Origami.Button(paper, $"clone_{at}", "Duplicate", () => Edit([..waves,new() {
                        Delay = wave.Delay, Spawns = Array.ConvertAll(spawns,s=>s == null ? new EncounterSpawn2D() : new() {
                            Actor=s.Actor, Prefab=s.Prefab, Point=s.Point, Delay=s.Delay, Prewarm=s.Prewarm, Pooled=s.Pooled,
                            Alternatives=[..s.Alternatives ?? []] }) }])).Show();
                    if (n > 0) Origami.Button(paper, $"up_{at}", "Move up", () =>
                    {
                        var copy = (EncounterWave2D[])waves.Clone();
                        (copy[at], copy[at - 1]) = (copy[at - 1], copy[at]);
                        Edit(copy);
                    }).Show();
                    Origami.Button(paper, $"remove_{at}", "Remove wave", () => Edit([.. waves[..at], .. waves[(at + 1)..]])).Show();
                }
            }
        }
        if (selected?.GetComponentInParent<CombatBrain2D>() is not { } b || b.Senses is null)
        {
            Origami.Label(paper, "enc_hint", "Select an active enemy in Play Mode").Show();
            return;
        }
        var s = b.Senses;
        Origami.Header(paper, "enc_brain", $"{b.Tactic}   {b.Decision}   Phase {(b.Phase > 0 ? b.Phase + 1 : b.PhaseTwo ? 2 : 1)}").Show();
        Origami.Label(paper, "enc_focus", $"Target {s.Target?.GameObject.Name ?? "none"}   Visible {s.Visible}").Show();
        if (s.Target is not null) Origami.Label(paper, "enc_threat", $"Threat {s.Threat(s.Target):F2}   Memory {s.Remaining:F2}s").Show();
        Origami.Label(paper, "enc_skill", $"{b.LastSkill}   {b.LastCheck}   Fallback {b.RejectedSkill}   Recovery {b.Cooldown:F2}s").Show();
        Origami.Label(paper, "enc_load", $"Scans {s.Scans}   Tracked {s.Tracked}   Rays {s.Rays}   Routes {b.Routes}").Show();
        if (s.Saturated) Origami.Label(paper, "enc_full", "Sight buffer full. Narrow actor layers.").Show();
        if (Application.IsPlaying && b.Manual)
            Origami.Button(paper, "enc_step", "Step decision clock", () => b.Step(Time.FixedDeltaTime)).Show();
    }
}
