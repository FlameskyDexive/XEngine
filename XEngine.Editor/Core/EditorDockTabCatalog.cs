using System;
using XEngine.Editor.GUI.Panels;
using XEngine.Rosetta;

namespace XEngine.Editor.Core;

/// <summary>Ordered catalog of built-in editor panels exposed in the Add Tab menu.</summary>
internal static class EditorDockTabCatalog
{
    internal readonly record struct Entry(Type PanelType, string LabelKey, string Fallback)
    {
        internal string Label => LabelKey.Length == 0 ? Fallback : Loc.Get(LabelKey);
    }

    internal static readonly Entry[] BuiltIns =
    [
        new(typeof(SceneViewPanel), "panel.scene", "Scene"),
        new(typeof(GameViewPanel), "panel.game", "Game"),
        new(typeof(InspectorPanel), "panel.inspector", "Inspector"),
        new(typeof(HierarchyPanel), "panel.hierarchy", "Hierarchy"),
        new(typeof(ProjectPanel), "panel.project", "Project"),
        new(typeof(ProfilerPanel), "", "Profiler"),
        new(typeof(AnimationClipWindow), "", "Animation"),
    ];
}
