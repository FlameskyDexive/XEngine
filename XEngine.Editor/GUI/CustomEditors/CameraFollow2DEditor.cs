// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using XEngine.Editor.Core;
using XEngine.Editor.GUI.Panels;
using XEngine.Editor.GUI.SceneView;
using XEngine.Editor.Theming;
using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.Runtime;
using XEngine.Vector;

namespace XEngine.Editor.GUI.CustomEditors;

[CustomEditor(typeof(CameraFollow2D))]
public sealed class CameraFollow2DEditor : CustomEditor
{
    private static string Ui(string zh, string en) =>
        EditorSettings.Instance.Locale.StartsWith("zh", StringComparison.OrdinalIgnoreCase) ? zh : en;

    internal static (int Width, int Height) OutputSize(Camera camera)
    {
        var output = camera.Target ?? GameViewPanel.ActiveInstance?.RenderTarget;
        return output is { IsDisposed: false, Width: > 0, Height: > 0 }
            ? (output.Width, output.Height) : (Screen.Width, Screen.Height);
    }

    public override void OnGUI(Paper paper, string id, object target)
    {
        var follow = (CameraFollow2D)target;
        if (follow.GetComponent<Camera>() is not { } camera) return;
        Undo.SnapshotIfInteracting(follow, paper);
        Origami.Label(paper, id + "_guide", Ui("拖入 Follow。场景中拖动中心、蓝点、橙点。",
            "Assign Follow. Drag the center, blue zone or orange limits.")).Show();
        Origami.Button(paper, id + "_side", Ui("横版预设", "Platformer"), () => Preset(follow, camera, true)).Show();
        Origami.Button(paper, id + "_top", Ui("俯视预设", "Top Down"), () => Preset(follow, camera, false)).Show();
        DrawDefaultInspector(paper, id, target);

        var (width, height) = OutputSize(camera);
        Float2 size = follow.GetViewSize(width, height);
        Origami.Label(paper, id + "_size", Ui("可见范围 ", "Visible area ") + $"{size.X:0.##} × {size.Y:0.##}").Show();
        if (follow.BoundsSource is { } source)
        {
            bool valid = source.GetComponent<GridLayer2D>() is { } layer && layer.TryGetWorldBounds(out _, out _);
            Origami.Label(paper, id + "_source", valid ? Ui("边界来自网格层，手动范围已暂停。", "Grid bounds override manual limits.")
                : Ui("未找到有效网格，使用手动设置。", "No occupied grid. Using manual settings.")).Show();
        }
        if (follow.TryGetLimits(out var min, out var max) && (max.X - min.X < size.X || max.Y - min.Y < size.Y))
            Origami.Label(paper, id + "_small", Ui("房间较小，对应轴居中并留白。", "Small room. Short axes center with margins.")).Show();
        if (follow.Follow != null && !ReferenceEquals(follow.Follow, follow.GameObject))
            Origami.Button(paper, id + "_snap", Ui("立即对准角色", "Snap to Target"), () =>
            {
                Undo.Snapshot(camera);
                Undo.Snapshot(camera.Transform);
                follow.UpdateCamera(0, width, height, snap: true);
                EditorSceneManager.MarkDirty();
            }).Show();
        foreach (var component in camera.GameObject.GetComponents())
            if (component.Enabled && component.GetType().Name == "CameraRigBrain")
                Origami.Label(paper, id + "_rig", Ui("Camera Rig 也在控制此相机，请停用其中一个组件。",
                    "Camera Rig also controls this camera. Disable one driver.")).Show();
    }

    internal static void Preset(CameraFollow2D follow, Camera camera, bool platformer)
    {
        Undo.Snapshot(follow);
        if (platformer) follow.UsePlatformerPreset();
        else follow.UseTopDownPreset();
        if (!camera.IsOrthographic)
        {
            Undo.Snapshot(camera);
            camera.OrthographicSize = CameraFollow2D.DefaultHeight(camera);
            camera.ProjectionMode = Camera.ProjectionType.Orthographic;
        }
        EditorSceneManager.MarkDirty();
    }
}
