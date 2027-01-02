// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using XEngine.Editor.Core;
using XEngine.GAS;
using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.Runtime;
using XEngine.Vector;

namespace XEngine.Editor.TwoD;

/// <summary>Read-only action and physics diagnostics for the selected actor or a child hurtbox.</summary>
public sealed class CombatMonitor2D : DockPanel
{
    public override string Title => "2D Combat";
    public override Float2 MinimumSize => new(366, 270);

    [MenuItem("Window/2D/Combat Monitor", priority: 43)]
    static void Open() => EditorApplication.Instance?.OpenPanel(typeof(CombatMonitor2D));

    public override void OnGUI(Paper paper, float width, float height)
    {
        if (Selection.ActiveObject is not GameObject { IsDisposed: false } go)
        {
            Origami.Label(paper, "cmb_hint", "Select a combatant, weapon or hurtbox.").Show();
            return;
        }
        var local = go.GetComponentInParent<Hitbox2D>();
        var group = go.GetComponentInParent<Hurtbox2D>()?.Owner ?? local?.Group ?? go.GetComponentInParent<HitGroup2D>();
        var owner = group?.GameObject ?? go;
        var actor = owner.GetComponent<Combatant2D>();
        var box = local ?? actor?.Weapon ?? owner.GetComponentInChildren<Hitbox2D>();
        var asc = owner.GetComponent<AbilitySystemComponent>();
        Origami.Header(paper, "cmb_owner", owner.Name).Underline().Show();
        if (group is null)
            Origami.Label(paper, "cmb_group", "Add a Hit Group to the actor.").Show();
        else
        {
            Origami.Label(paper, "cmb_team", $"Team {group.Team}    Guard {(group.Invulnerable ? Guard2D.Invulnerable : group.Guard)}").Show();
            Origami.Label(paper, "cmb_stop", $"Stop {asc?.HitStopRemaining ?? 0:F3}s    Stun {group.StunRemaining:F3}s    Recovery {group.RecoveryRemaining:F3}s").Show();
        }
        if (actor is not null)
        {
            Origami.Label(paper, "cmb_frame", $"Local frame {actor.Frame}    Chain {actor.CanChain}    Cancel {actor.CanCancel}").Show();
            if (asc is not null)
            {
                Origami.Label(paper, "cmb_clock", $"GAS {asc.UpdateMode}").Show();
                if (Application.IsPlaying && asc.Abilities.HasBufferedInput)
                    Origami.Label(paper, "cmb_input", $"Buffered input {asc.Abilities.BufferedInputId}").Show();
            }
        }
        if (box is null) return;
        Origami.Header(paper, "cmb_shape", $"{box.Shape}    #{box.AttackId}    {(box.Active ? "Active" : "Closed")}").Underline().Show();
        Origami.Label(paper, "cmb_queries", $"Queries {box.Queries}    Unique hits {box.Hits}    Rejected {box.Rejected}").Show();
        if (box.Saturated)
            Origami.Label(paper, "cmb_limit", "Overlap buffer full. Narrow the layer mask or attack area.").Show();
        if (box.Shape == AttackShape2D.Polygon && box.Points.Length is < 3 or > 8)
            Origami.Label(paper, "cmb_polygon", "A convex polygon needs 3 to 8 points.").Show();
        if (box.LastHit is { } last && !last.Target.IsDisposed)
        {
            Origami.Label(paper, "cmb_last", $"Frame {last.Frame}    {last.Target.GameObject.Name}    {last.Guard}").Show();
            Origami.Label(paper, "cmb_point", $"Contact {last.Point.X:F2}, {last.Point.Y:F2}    Normal {last.Normal.X:F2}, {last.Normal.Y:F2}").Show();
        }
    }
}
