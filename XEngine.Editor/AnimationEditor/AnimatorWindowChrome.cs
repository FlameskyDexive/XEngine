using System;

namespace XEngine.Editor.AnimationEditor;

/// <summary>Unity 7 Animator's two-pane shell, independent of the Animation window.</summary>
internal static class AnimatorWindowChrome
{
    internal const float ToolbarHeight = 21, BottomHeight = 18, MinSidebar = 153, Splitter = 1;
    internal readonly record struct Layout(float Sidebar, float Split, float Graph, float Toolbar, float Canvas, float Bottom);

    internal static Layout Fit(float width, float height, float sidebar, bool collapsed)
    {
        width = float.IsFinite(width) ? Math.Max(0, width) : 0;
        height = float.IsFinite(height) ? Math.Max(0, height) : 0;
        sidebar = float.IsFinite(sidebar) ? Math.Clamp(sidebar, MinSidebar, 420) : MinSidebar;
        bool mini = collapsed || width < MinSidebar + Splitter + 180;
        float left = mini ? 0 : Math.Min(sidebar, width - Splitter - 180);
        float split = mini ? 0 : Splitter;
        float toolbar = Math.Min(ToolbarHeight, height);
        float bottom = Math.Min(BottomHeight, Math.Max(0, height - toolbar));
        return new(left, split, Math.Max(0, width - left - split), toolbar,
            Math.Max(0, height - toolbar - bottom), bottom);
    }
}
