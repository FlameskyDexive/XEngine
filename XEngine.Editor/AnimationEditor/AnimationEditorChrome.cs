// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using XEngine.Vector;
using XEngine.Editor.Theming;
using XEngine.OrigamiUI;

using Color = System.Drawing.Color;

namespace XEngine.Editor.AnimationEditor;

/// <summary>
/// Shared Unity 7 Professional Dark tokens for Animator / Animation / Timeline windows
/// and the Inspector animation preview bar. Windows must not invent their own FromArgb palettes.
/// </summary>
public static class AnimationEditorChrome
{
    private static OrigamiAnimationChromeStyle Theme => EditorTheme.AnimationChrome;
    private static Color32 ToColor32(Color c) => new((byte)c.R, (byte)c.G, (byte)c.B, (byte)c.A);

    // Surfaces
    public static Color Panel => Theme.Panel;
    public static Color Canvas => Theme.Canvas;
    public static Color Raised => Theme.Raised;
    public static Color TimeAreaHeader => Theme.TimeAreaHeader;
    // Unity7 AnimationMode dark defaults, multiplied by AnimationWindowDark's .5.
    public static Color PreviewModeHeader => Theme.PreviewModeHeader;
    public static Color RecordingHeader => Theme.RecordingHeader;
    // Unity7 Northstar PreToolbar: body22; top/bottom1, no side border.
    public static Color PreviewHeader => Theme.PreviewHeader;
    public static Color PreviewHeaderBorder => Theme.PreviewHeaderBorder;
    public static Color PreviewTitleText => Theme.PreviewTitleText;
    public static Color PreviewEmpty => Theme.PreviewEmpty;
    public static Color ModelPreviewEmpty => Theme.ModelPreviewEmpty;
    public static Color Splitter => Theme.Splitter;
    public static Color Selection => Theme.Selection;
    public static Color Text => Theme.Text;
    public static Color TextBright => Theme.TextBright;
    public static Color TextMuted => Theme.TextMuted;

    public static Color32 Panel32 => ToColor32(Panel);
    public static Color32 Canvas32 => ToColor32(Canvas);
    public static Color32 Raised32 => ToColor32(Raised);
    public static Color32 PreviewEmpty32 => ToColor32(PreviewEmpty);
    public static Color32 Splitter32 => ToColor32(Splitter);
    public static Color32 Selection32 => ToColor32(Selection);
    public static Color32 Text32 => ToColor32(Text);
    public static Color32 TextBright32 => ToColor32(TextBright);
    public static Color32 TextMuted32 => ToColor32(TextMuted);
    public static readonly Color32 GridLine32 = new(255, 255, 255, 18);
    public static readonly Color32 Keyframe32 = new(255, 255, 255, 255);
    public static readonly Color32 Playhead32 = new(255, 210, 0, 255);
    public static readonly Color32 Record32 = new(196, 48, 48, 255);

    // Mecanim node accents (Unity 7.0 Beta Animator graph: Entry green, Any State teal, Exit red, Default orange)
    public static readonly Color StateAccent = Color.FromArgb(88, 88, 88);          // #585858
    public static readonly Color DefaultAccent = Color.FromArgb(184, 101, 27);      // #B8651B
    public static readonly Color EntryAccent = Color.FromArgb(46, 125, 50);         // #2E7D32
    public static readonly Color AnyStateAccent = Color.FromArgb(61, 122, 116);     // #3D7A74
    public static readonly Color ExitAccent = Color.FromArgb(158, 42, 43);          // #9E2A2B
    public static readonly Color StateMachineAccent = Color.FromArgb(70, 110, 160);
    public static readonly Color FlowColor = Color.FromArgb(200, 200, 200);
    public static readonly Color ActiveAccent = Color.FromArgb(255, 180, 0);

    // Animation window channel colors (Unity: P=red, R=green, S=blue)
    public static readonly Color32 ChannelPosition = new(231, 76, 60, 255);
    public static readonly Color32 ChannelRotation = new(46, 204, 113, 255);
    public static readonly Color32 ChannelScale = new(52, 152, 219, 255);

    // Timeline track tints on charcoal
    public static readonly Color32 TrackAnimation = new(70, 110, 170, 255);
    public static readonly Color32 TrackAudio = new(180, 80, 120, 255);
    public static readonly Color32 TrackCamera = new(60, 140, 160, 255);
    public static readonly Color32 TrackActivation = new(80, 140, 70, 255);
    public static readonly Color32 TrackParticle = new(160, 110, 50, 255);
    public static readonly Color32 TrackSignal = new(200, 170, 50, 255);
    public static readonly Color32 TrackUnknown = new(100, 100, 110, 255);
    public static readonly Color32 TrackRow32 = new(44, 44, 44, 255);
    public static readonly Color32 RowEven32 = new(40, 40, 40, 255);                // #282828
    public static readonly Color32 RowOdd32 = new(50, 50, 50, 255);                 // #323232

    public static float ToolbarHeight => Theme.ToolbarHeight;
    public static float RulerHeight => Theme.RulerHeight;
    public static float EventTrackHeight => Theme.EventTrackHeight;
    public static float EventInspectorHeight => Theme.EventInspectorHeight;
    public static float RowHeight => Theme.RowHeight;
    public static float SidebarWidth => Theme.SidebarWidth;
    public static float InspectorHeight => Theme.InspectorHeight;
    public static float FontSize => Theme.FontSize;
    public static float FontSizeSmall => Theme.FontSizeSmall;

    public const string EmptyAnimator = "List is Empty";
    public const string EmptyClip = "Select a .anim asset";
    public const string EmptyClipCreate = "To begin animating {0}, create an Animation Clip";
    public const string EmptyTimeline = "Select a .timeline asset";
    public const string EmptyPreview =
        "No model is available for preview.\nPlease drag a model into this Preview Area.";
}
