// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using XEngine.Editor.Core;
using XEngine.Editor.GUI.Panels;
using XEngine.Editor.GUI.SceneView.Editors;
using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.Runtime;
using XEngine.Vector;

namespace XEngine.Editor.GUI.CustomEditors;

[CustomEditor(typeof(Joint2D))]
public sealed class Joint2DEditor : CustomEditor
{
    public override void OnGUI(Paper paper, string id, object target)
    {
        var joint = (Joint2D)target;
        Undo.SnapshotIfInteracting(joint, paper);
        DrawDefaultInspector(paper, id, joint);
        if (joint.ConnectedBody is { } other && (other.IsDisposed || other.GameObject == joint.GameObject))
        {
            Origami.Label(paper, id + "_invalid", "Choose another Rigidbody2D, or clear the field for a world anchor.").Show();
            return;
        }
        if (Application.IsPlaying)
        {
            string state = joint.IsBroken ? "Broken" : joint.IsBound ? "Active" : "Waiting for bodies";
            Origami.Label(paper, id + "_status", $"{state} · {Float2.Length(joint.ReactionForce):F2} N · {joint.ReactionTorque:F2} N m").Show();
            if (joint.IsBroken) Origami.Button(paper, id + "_repair", "Repair Joint", joint.Repair).Show();
            return;
        }
        bool editing = SceneViewPanel.ActiveSceneViewEditor is Joint2DSceneEditor edit && edit.Target == joint;
        Origami.Button(paper, id + "_anchor", editing ? "Finish Editing" : "Edit Anchors",
            () => SceneViewPanel.ToggleJointEditor(joint)).Show();
        if (editing) Origami.Label(paper, id + "_tip", "Blue: owner. Orange: connected. Shift-drag to separate. Esc cancels.").Show();
        if (joint is DistanceJoint2D distance)
            Origami.Button(paper, id + "_fit", "Use Current Distance", () =>
            {
                Undo.Snapshot(joint);
                distance.Distance = MathF.Max(.005f, Float2.Length(joint.WorldAnchor - joint.WorldConnectedAnchor));
            }).Show();
    }
}
