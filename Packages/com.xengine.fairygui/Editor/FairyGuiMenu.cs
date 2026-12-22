// This file is part of the FairyGUI package for the XEngine Game Engine.
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using FairyGUI;

using XEngine.Editor;
using XEngine.Editor.Core;
using XEngine.Editor.GUI.Panels;
using XEngine.Editor.Theming;
using XEngine.Runtime;

namespace XEngine.FairyGUI.Editor;

/// <summary>
/// Editor creation menus under <c>GameObject/FairyGUI/*</c> and <c>Window/FairyGUI/*</c>.
/// </summary>
public static class FairyGuiMenu
{
    [MenuItem("GameObject/FairyGUI/UI Panel", priority: 50, Icon = EditorIcons.WindowMaximize)]
    public static void CreateUIPanel() => CreateUIPanelObject();

    [MenuItem("GameObject/FairyGUI/UI Painter", priority: 51, Icon = EditorIcons.Paintbrush)]
    public static void CreateUIPainter() => CreateUIPainterObject();

    [MenuItem("GameObject/FairyGUI/Stage Camera", priority: 52, Icon = EditorIcons.Video)]
    public static void CreateStageCamera() => CreateStageCameraObject();

    [MenuItem("GameObject/FairyGUI/UI Content Scaler", priority: 53, Icon = EditorIcons.Expand)]
    public static void CreateUIContentScaler() => CreateUIContentScalerObject();

    [MenuItem("GameObject/FairyGUI/UI Config", priority: 54, Icon = EditorIcons.Sliders)]
    public static void CreateUIConfig() => CreateUIConfigObject();

    [MenuItem("Window/FairyGUI/Packages", priority: 10)]
    public static void OpenPackagesWindow()
        => EditorApplication.Instance?.OpenPanel(typeof(PackagesWindow));

    public static GameObject CreateUIPanelObject()
    {
        GameObject go = HierarchyPanel.CreateGameObject("UIPanel", MenuContext.ActiveGameObject);
        go.AddComponent<UIPanel>();
        return go;
    }

    public static GameObject CreateUIPainterObject()
    {
        GameObject go = HierarchyPanel.CreateGameObject("UIPainter", MenuContext.ActiveGameObject);
        go.AddComponent<MeshRenderer>();
        go.AddComponent<UIPainter>();
        return go;
    }

    public static GameObject CreateStageCameraObject()
    {
        GameObject go = HierarchyPanel.CreateGameObject(StageCamera.Name, MenuContext.ActiveGameObject);
        Camera cam = go.AddComponent<Camera>();
        cam.ProjectionMode = Camera.ProjectionType.Orthographic;
        cam.OrthographicSize = StageCamera.DefaultCameraSize;
        cam.ClearFlags = CameraClearFlags.Depth;
        cam.Depth = 1;
        cam.NearClipPlane = -30f;
        cam.FarClipPlane = 30f;
        go.AddComponent<StageCamera>();
        return go;
    }

    public static GameObject CreateUIContentScalerObject()
    {
        GameObject go = HierarchyPanel.CreateGameObject("UIContentScaler", MenuContext.ActiveGameObject);
        go.AddComponent<UIContentScaler>();
        return go;
    }

    public static GameObject CreateUIConfigObject()
    {
        GameObject go = HierarchyPanel.CreateGameObject("UIConfig", MenuContext.ActiveGameObject);
        go.AddComponent<UIConfig>();
        return go;
    }
}
