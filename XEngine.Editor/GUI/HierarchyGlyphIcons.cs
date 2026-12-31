// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;

using XEngine.OrigamiUI;
using XEngine.Runtime;
using XEngine.Vector;

using Color = System.Drawing.Color;

namespace XEngine.Editor.GUI;

/// <summary>Hierarchy row and Inspector component-header glyphs — original vector art (IP-A3.5b,
/// IP-A3.0 style B): the type/object icons are flat duotone (two tones of one accent hue resolved
/// from the editor theme at draw time) and the state glyphs are monochrome lines. Every shape is
/// authored once on the shared 16×16 grid, parsed once and cached in a <c>static readonly</c>
/// field, so warm lookups allocate nothing and stay crisp at any DPI. This replaces the extracted
/// <c>Unity7.Hierarchy.*</c> bitmaps; the glyph keys below are the observable catalog keys the
/// <see cref="EditorHierarchyIcons"/> loader delegate receives.</summary>
internal static class HierarchyGlyphIcons
{
    // ── Catalog keys ────────────────────────────────────────────────────────────────────

    public const string SceneAsset = "HierarchyGlyph.SceneAsset";
    public const string GameObject = "HierarchyGlyph.GameObject";
    public const string Prefab = "HierarchyGlyph.Prefab";
    public const string PrefabVariant = "HierarchyGlyph.PrefabVariant";
    public const string PrefabModel = "HierarchyGlyph.PrefabModel";
    public const string PrefabMissingReference = "HierarchyGlyph.PrefabMissingReference";
    public const string MissingComponent = "HierarchyGlyph.MissingComponent";
    public const string Camera = "HierarchyGlyph.Camera";
    public const string DirectionalLight = "HierarchyGlyph.DirectionalLight";
    public const string PointLight = "HierarchyGlyph.PointLight";
    public const string Spotlight = "HierarchyGlyph.Spotlight";
    public const string Volume = "HierarchyGlyph.Volume";
    public const string SkinnedMeshRenderer = "HierarchyGlyph.SkinnedMeshRenderer";
    public const string MeshRenderer = "HierarchyGlyph.MeshRenderer";
    public const string AudioSource = "HierarchyGlyph.AudioSource";
    public const string Transform = "HierarchyGlyph.Transform";
    public const string RectTransform = "HierarchyGlyph.RectTransform";
    public const string Script = "HierarchyGlyph.Script";
    public const string AddMore = "HierarchyGlyph.AddMore";
    public const string SceneVisVisible = "HierarchyGlyph.SceneVisVisible";
    public const string SceneVisVisibleHover = "HierarchyGlyph.SceneVisVisibleHover";
    public const string SceneVisHidden = "HierarchyGlyph.SceneVisHidden";
    public const string ScenePickingPickable = "HierarchyGlyph.ScenePickingPickable";
    public const string ScenePickingPickableHover = "HierarchyGlyph.ScenePickingPickableHover";
    public const string ScenePickingNotPickable = "HierarchyGlyph.ScenePickingNotPickable";

    /// <summary>The icon for a glyph key, or null for an unknown key. Returns the same cached
    /// instance for every call, so repeated lookups neither allocate nor re-parse.</summary>
    internal static IOrigamiIcon? For(string key) => key switch
    {
        SceneAsset => SceneAssetIcon,
        GameObject => GameObjectIcon,
        Prefab => PrefabIcon,
        PrefabVariant => PrefabVariantIcon,
        PrefabModel => PrefabModelIcon,
        PrefabMissingReference => PrefabMissingReferenceIcon,
        MissingComponent => MissingComponentIcon,
        Camera => CameraIcon,
        DirectionalLight => DirectionalLightIcon,
        PointLight => PointLightIcon,
        Spotlight => SpotlightIcon,
        Volume => VolumeIcon,
        SkinnedMeshRenderer => SkinnedMeshRendererIcon,
        MeshRenderer => MeshRendererIcon,
        AudioSource => AudioSourceIcon,
        Transform => TransformIcon,
        RectTransform => RectTransformIcon,
        Script => ScriptIcon,
        AddMore => AddMoreIcon,
        SceneVisVisible => SceneVisVisibleIcon,
        SceneVisVisibleHover => SceneVisVisibleHoverIcon,
        SceneVisHidden => SceneVisHiddenIcon,
        ScenePickingPickable => ScenePickingPickableIcon,
        ScenePickingPickableHover => ScenePickingPickableHoverIcon,
        ScenePickingNotPickable => ScenePickingNotPickableIcon,
        _ => null,
    };

    /// <summary>The glyph an Inspector component header shows for a component type: the shared
    /// hierarchy type glyph when one exists, the generic script glyph for MonoBehaviours the
    /// component-icon registry does not cover (the pipeline companions ship in Runtime but are
    /// plain scripts), and null when the header should fall back to its registry glyph.</summary>
    internal static IOrigamiIcon? ComponentTitleIcon(Type? type)
    {
        IOrigamiIcon? icon =
            type == typeof(Transform) ? TransformIcon
            : type == typeof(XEngine.Vector.RectTransform) ? RectTransformIcon
            : type == typeof(SkinnedMeshRenderer) ? SkinnedMeshRendererIcon
            : type == typeof(MeshRenderer) ? MeshRendererIcon
            : type == typeof(Camera) ? CameraIcon
            : type == typeof(DirectionalLight) ? DirectionalLightIcon
            : type == typeof(PointLight) ? PointLightIcon
            : type == typeof(SpotLight) ? SpotlightIcon
            : type == typeof(AudioSource) ? AudioSourceIcon
            : type == typeof(Volume) ? VolumeIcon
            : null;
        if (icon == null && type != null && type.Assembly == typeof(Transform).Assembly
            && EditorIconBindings.ForComponent(type.Name) is string key)
            icon = EditorRasterIcon.TryLoad(key);
        // These pipeline companions are MonoBehaviour scripts in Unity, even though XEngine ships
        // them in Runtime. Preserve explicit project/package glyphs for other unmapped components.
        if (icon == null && type != null && typeof(MonoBehaviour).IsAssignableFrom(type)
            && (type == typeof(StandardAdditionalCameraData) || type == typeof(StandardAdditionalLightData)
                || !global::XEngine.Editor.EditorRegistries.TryGetComponentIcon(type, out _)))
            icon = ScriptIcon;
        return icon;
    }

    // ── Type / object glyphs (flat duotone, theme-resolved) ─────────────────────────────

    // SceneAsset: a framed vista — sun disc and two hills inside a rounded frame.
    private const string SceneFrame = "M4.2 2.6 H11.8 A2.4 2.4 0 0 1 14.2 5.0 V11.0 A2.4 2.4 0 0 1 11.8 13.4 " +
        "H4.2 A2.4 2.4 0 0 1 1.8 11.0 V5.0 A2.4 2.4 0 0 1 4.2 2.6 Z";
    private const string SceneBackHill = "M2.9 12.4 L6.7 8.2 L10.5 12.4 Z";
    private const string SceneFrontHill = "M7.4 12.4 L10.3 9.4 L13.2 12.4 Z";
    private const string SceneSun = "M10.15 6.2 A1.15 1.15 0 1 0 12.45 6.2 A1.15 1.15 0 1 0 10.15 6.2 Z";

    private static readonly EditorChromeIcon SceneAssetIcon = EditorChromeIcon.Builder.OfHue(ChromeHue.Amber, mono: false)
        .Fill(SceneBackHill, ChromeSlot.Face)
        .Fill(SceneFrontHill, ChromeSlot.Body)
        .Fill(SceneSun, ChromeSlot.Accent)
        .Stroke(SceneFrame, ChromeSlot.Accent, 1.5f)
        .ToIcon().WithArtwork("Types.SceneAsset");

    // GameObject: a solid isometric cube — the generic object in the scene.
    private const string CubeTop = "M8 2.6 L13.4 5.5 L8 8.4 L2.6 5.5 Z";
    private const string CubeLeft = "M2.6 5.5 L8 8.4 L8 13.4 L2.6 10.6 Z";
    private const string CubeRight = "M13.4 5.5 L8 8.4 L8 13.4 L13.4 10.6 Z";

    private static readonly EditorChromeIcon GameObjectIcon = ChromeGlyph.Duotone(ChromeHue.Blue,
        (CubeTop, ChromeSlot.Face), (CubeLeft, ChromeSlot.Body), (CubeRight, ChromeSlot.Accent)).WithArtwork("Types.GameObject");

    // Prefab: a smaller solid cube with a chain-link ring joined at its lower-right corner.
    private const string PrefabTop = "M6.4 2.0 L10.5 4.4 L6.4 6.8 L2.3 4.4 Z";
    private const string PrefabLeft = "M2.3 4.4 L6.4 6.8 V11.9 L2.3 9.5 Z";
    private const string PrefabRight = "M10.5 4.4 L6.4 6.8 V11.9 L10.5 9.5 Z";
    private const string PrefabLink = "M8.6 11.6 A2.4 2.4 0 1 0 13.4 11.6 A2.4 2.4 0 1 0 8.6 11.6 Z";

    private static readonly EditorChromeIcon PrefabIcon = EditorChromeIcon.Builder.OfHue(ChromeHue.Blue, mono: false)
        .Fill(PrefabTop, ChromeSlot.Face)
        .Fill(PrefabLeft, ChromeSlot.Body)
        .Fill(PrefabRight, ChromeSlot.Accent)
        .Stroke(PrefabLink, ChromeSlot.Accent, 1.6f)
        .ToIcon().WithArtwork("Types.PrefabNormal");

    // PrefabVariant: primary blue cube paired with a bright wireframe child-variant cube badge.
    private const string VariantBadgeOutline = "M11.6 7.8 L14.8 9.6 V13.0 L11.6 14.8 L8.4 13.0 V9.6 Z " +
        "M8.4 9.6 L11.6 11.4 L14.8 9.6 M11.6 11.4 V14.8";

    private static readonly EditorChromeIcon PrefabVariantIcon = EditorChromeIcon.Builder.OfHue(ChromeHue.Blue, mono: false)
        .Fill(PrefabTop, ChromeSlot.Face)
        .Fill(PrefabLeft, ChromeSlot.Body)
        .Fill(PrefabRight, ChromeSlot.Accent)
        .Stroke(VariantBadgeOutline, ChromeSlot.Face, 1.25f)
        .ToIcon().WithArtwork("Types.PrefabVariant");

    // PrefabModel: an imported model file — a page with a folded corner carrying a small mesh.
    private const string ModelPage = "M3.6 1.8 H10.2 L12.4 4.0 V13.0 A1.2 1.2 0 0 1 11.2 14.2 " +
        "H4.8 A1.2 1.2 0 0 1 3.6 13.0 Z";
    private const string ModelFold = "M10.2 1.8 V4.0 H12.4 Z";
    private const string ModelMesh = "M5.7 12.3 L8.0 7.4 L10.3 12.3 Z M8.0 7.4 V12.3";

    private static readonly EditorChromeIcon PrefabModelIcon = EditorChromeIcon.Builder.OfHue(ChromeHue.Purple, mono: false)
        .Fill(ModelPage, ChromeSlot.Body)
        .Fill(ModelFold, ChromeSlot.Face)
        .Stroke(ModelMesh, ChromeSlot.Face, 1.35f)
        .ToIcon().WithArtwork("Types.PrefabModel");

    // PrefabMissingReference: a wireframe cube with a warning badge over its near corner.
    private const string BrokenCube = "M8 1.9 L13.7 5.1 V10.9 L8 14.1 L2.3 10.9 V5.1 Z " +
        "M2.3 5.1 L8 8.3 L13.7 5.1 M8 8.3 V14.1";
    private const string BrokenBadge = "M8.9 12.0 A3.1 3.1 0 1 0 15.1 12.0 A3.1 3.1 0 1 0 8.9 12.0 Z";
    private const string BrokenMark = "M12 10.2 V12.3";

    private static readonly EditorChromeIcon PrefabMissingReferenceIcon =
        EditorChromeIcon.Builder.OfHue(ChromeHue.Red, mono: false)
            .Stroke(BrokenCube, ChromeSlot.Accent, 1.4f)
            .Fill(BrokenBadge, ChromeSlot.Body)
            .Stroke(BrokenMark, ChromeSlot.Face, 1.3f)
            .Fill("M11.25 13.6 A0.75 0.75 0 1 0 12.75 13.6 A0.75 0.75 0 1 0 11.25 13.6 Z", ChromeSlot.Face)
            .ToIcon().WithArtwork("Types.PrefabMissingReference");

    // MissingComponent: a warning triangle alert badge (distinct from a rounded-rect thermometer).
    private const string ComponentChip = "M7.25 2.9 Q8 1.6 8.75 2.9 L13.8 11.8 Q14.6 13.2 13.0 13.2 H3.0 Q1.4 13.2 2.2 11.8 Z";
    private const string ComponentMark = "M7.15 5.8 H8.85 L8.55 9.4 H7.45 Z";
    private const string ComponentMarkDot = "M7.0 11.2 A1.0 1.0 0 1 0 9.0 11.2 A1.0 1.0 0 1 0 7.0 11.2 Z";

    private static readonly EditorChromeIcon MissingComponentIcon =
        EditorChromeIcon.Builder.OfHue(ChromeHue.Red, mono: false)
            .Fill(ComponentChip, ChromeSlot.Body)
            .Fill(ComponentMark, ChromeSlot.Face)
            .Fill(ComponentMarkDot, ChromeSlot.Face)
            .ToIcon().WithArtwork("Types.MissingComponent");

    // Camera: a camera body with a viewfinder bump and a ringed lens knocked out of the body.
    private const string CameraBump = "M5.4 5.6 L6.6 3.3 H9.4 L10.6 5.6 Z";
    private const string CameraBody = "M4.0 5.6 H12.0 A1.8 1.8 0 0 1 13.8 7.4 V10.6 A1.8 1.8 0 0 1 12.0 12.4 " +
        "H4.0 A1.8 1.8 0 0 1 2.2 10.6 V7.4 A1.8 1.8 0 0 1 4.0 5.6 Z " +
        "M5.8 9.0 A2.2 2.2 0 1 0 10.2 9.0 A2.2 2.2 0 1 0 5.8 9.0 Z";

    private static readonly EditorChromeIcon CameraIcon = EditorChromeIcon.Builder.OfHue(ChromeHue.Blue, mono: false)
        .Fill(CameraBump, ChromeSlot.Body)
        .Fill(CameraBody, ChromeSlot.Body)
        .Stroke("M5.8 9.0 A2.2 2.2 0 1 0 10.2 9.0 A2.2 2.2 0 1 0 5.8 9.0 Z", ChromeSlot.Accent, 1.3f)
        .ToIcon().WithArtwork("Types.Camera");

    // DirectionalLight: a sun disc throwing eight rays.
    private const string SunDisc = "M5.3 8.1 A2.7 2.7 0 1 0 10.7 8.1 A2.7 2.7 0 1 0 5.3 8.1 Z";
    private const string SunRays = "M8 1.8 V4.1 M8 12.1 V14.4 M1.7 8.1 H4.0 M12.0 8.1 H14.3 " +
        "M4.96 4.94 L3.47 3.45 M11.04 4.94 L12.53 3.45 M4.96 11.26 L3.47 12.75 M11.04 11.26 L12.53 12.75";

    private static readonly EditorChromeIcon DirectionalLightIcon =
        EditorChromeIcon.Builder.OfHue(ChromeHue.Amber, mono: false)
            .Fill(SunDisc, ChromeSlot.Body)
            .Stroke(SunRays, ChromeSlot.Accent, 1.5f)
            .ToIcon().WithArtwork("Types.DirectionalLight");

    // PointLight: a glowing bulb with a bright core and two base ridges.
    private const string Bulb = "M5.1 6.8 A2.9 2.9 0 1 0 10.9 6.8 A2.9 2.9 0 1 0 5.1 6.8 Z";
    private const string BulbCore = "M6.8 6.8 A1.2 1.2 0 1 0 9.2 6.8 A1.2 1.2 0 1 0 6.8 6.8 Z";
    private const string BulbBase = "M6.4 10.9 H9.6 M7.0 12.5 H9.0";

    private static readonly EditorChromeIcon PointLightIcon =
        EditorChromeIcon.Builder.OfHue(ChromeHue.Amber, mono: false)
            .Fill(Bulb, ChromeSlot.Body)
            .Fill(BulbCore, ChromeSlot.Face)
            .Stroke(BulbBase, ChromeSlot.Accent, 1.4f)
            .ToIcon().WithArtwork("Types.PointLight");

    // Spotlight: a hanging fixture throwing a solid cone of light downward.
    private const string SpotFixture = "M5.2 1.9 H10.8 V3.5 H5.2 Z";
    private const string SpotBeam = "M8 3.6 L12.7 13.8 H3.3 Z";

    private static readonly EditorChromeIcon SpotlightIcon =
        EditorChromeIcon.Builder.OfHue(ChromeHue.Amber, mono: false)
            .Fill(SpotFixture, ChromeSlot.Body)
            .Fill(SpotBeam, ChromeSlot.Accent)
            .ToIcon().WithArtwork("Types.SpotLight");

    // Volume: a glass cube — lit top face over a wireframe body.
    private const string VolumeTop = "M8 2.3 L13.3 5.1 L8 7.9 L2.7 5.1 Z";
    private const string VolumeWire = "M8 2.3 L13.3 5.1 V10.7 L8 13.5 L2.7 10.7 V5.1 Z " +
        "M2.7 5.1 L8 7.9 L13.3 5.1 M8 7.9 V13.5";

    private static readonly EditorChromeIcon VolumeIcon = EditorChromeIcon.Builder.OfHue(ChromeHue.Purple, mono: false)
        .Fill(VolumeTop, ChromeSlot.Face)
        .Stroke(VolumeWire, ChromeSlot.Accent, 1.5f)
        .ToIcon().WithArtwork("Types.Volume");

    // MeshRenderer: a faceted gem — light crown over a deep pavilion (a rendered mesh).
    private const string GemCrown = "M8 1.7 L13.5 8.0 L2.5 8.0 Z";
    private const string GemPavilion = "M2.5 8.0 L13.5 8.0 L8 14.3 Z";

    private static readonly EditorChromeIcon MeshRendererIcon = ChromeGlyph.Duotone(ChromeHue.Purple,
        (GemCrown, ChromeSlot.Face), (GemPavilion, ChromeSlot.Body)).WithArtwork("Types.MeshRenderer");

    // SkinnedMeshRenderer: a mesh surface driven by a two-joint bone.
    private const string SkinSurface = "M8 2.4 L13.8 13.4 H2.2 Z";
    private const string SkinBone = "M5.6 11.8 L9.4 7.4";
    private const string SkinJoints = "M4.55 11.8 A1.05 1.05 0 1 0 6.65 11.8 A1.05 1.05 0 1 0 4.55 11.8 Z " +
        "M8.35 7.4 A1.05 1.05 0 1 0 10.45 7.4 A1.05 1.05 0 1 0 8.35 7.4 Z";

    private static readonly EditorChromeIcon SkinnedMeshRendererIcon =
        EditorChromeIcon.Builder.OfHue(ChromeHue.Purple, mono: false)
            .Fill(SkinSurface, ChromeSlot.Body)
            .Stroke(SkinBone, ChromeSlot.Face, 1.3f)
            .Fill(SkinJoints, ChromeSlot.Face)
            .ToIcon().WithArtwork("Types.SkinnedMeshRenderer");

    // AudioSource: a speaker with two crisp, well-separated sound waves.
    private const string Speaker = "M2.0 6.1 H4.7 L8.0 3.1 V12.9 L4.7 9.9 H2.0 Z";
    private const string SoundWaves = "M10.4 5.9 A2.6 2.6 0 0 1 10.4 10.1 M12.9 4.2 A4.6 4.6 0 0 1 12.9 11.8";

    private static readonly EditorChromeIcon AudioSourceIcon =
        EditorChromeIcon.Builder.OfHue(ChromeHue.Green, mono: false)
            .Fill(Speaker, ChromeSlot.Body)
            .Stroke(SoundWaves, ChromeSlot.Accent, 1.15f)
            .ToIcon().WithArtwork("Types.AudioSource");

    // Transform: the translation gizmo — two arrow axes meeting at an origin dot.
    private const string GizmoStems = "M6.2 8.4 V3.3 M7.6 9.8 H13.2";
    private const string GizmoUpHead = "M6.2 1.8 L4.0 4.4 H8.4 Z";
    private const string GizmoRightHead = "M14.5 9.8 L11.9 7.6 V12.0 Z";
    private const string GizmoOrigin = "M4.9 9.8 A1.3 1.3 0 1 0 7.5 9.8 A1.3 1.3 0 1 0 4.9 9.8 Z";

    private static readonly EditorChromeIcon TransformIcon =
        EditorChromeIcon.Builder.OfHue(ChromeHue.Blue, mono: false)
            .Stroke(GizmoStems, ChromeSlot.Accent, 1.5f)
            .Fill(GizmoUpHead, ChromeSlot.Body)
            .Fill(GizmoRightHead, ChromeSlot.Body)
            .Fill(GizmoOrigin, ChromeSlot.Accent)
            .ToIcon().WithArtwork("Types.Transform");

    // RectTransform: a UI rectangle with a light anchor point on each corner.
    private const string UiRect = "M3.6 4.3 H12.4 A1.7 1.7 0 0 1 14.1 6.0 V10.0 A1.7 1.7 0 0 1 12.4 11.7 " +
        "H3.6 A1.7 1.7 0 0 1 1.9 10.0 V6.0 A1.7 1.7 0 0 1 3.6 4.3 Z";
    private const string UiAnchors = "M2.7 4.3 A0.9 0.9 0 1 0 4.5 4.3 A0.9 0.9 0 1 0 2.7 4.3 Z " +
        "M11.5 4.3 A0.9 0.9 0 1 0 13.3 4.3 A0.9 0.9 0 1 0 11.5 4.3 Z " +
        "M2.7 11.7 A0.9 0.9 0 1 0 4.5 11.7 A0.9 0.9 0 1 0 2.7 11.7 Z " +
        "M11.5 11.7 A0.9 0.9 0 1 0 13.3 11.7 A0.9 0.9 0 1 0 11.5 11.7 Z";

    private static readonly EditorChromeIcon RectTransformIcon =
        EditorChromeIcon.Builder.OfHue(ChromeHue.Blue, mono: false)
            .Stroke(UiRect, ChromeSlot.Accent, 1.5f)
            .Fill(UiAnchors, ChromeSlot.Face)
            .ToIcon().WithArtwork("Types.RectTransform");

    // Script: a code file — a page with a folded corner and angle brackets.
    private const string ScriptPage = "M3.5 1.9 H10.2 L12.5 4.2 V13.0 A1.2 1.2 0 0 1 11.3 14.2 " +
        "H4.7 A1.2 1.2 0 0 1 3.5 13.0 Z";
    private const string ScriptFold = "M10.2 1.9 L12.5 4.2 H10.2 Z";
    private const string ScriptCode = "M7.3 6.7 L5.5 8.7 L7.3 10.7 M8.7 6.7 L10.5 8.7 L8.7 10.7";

    private static readonly EditorChromeIcon ScriptIcon = EditorChromeIcon.Builder.OfHue(ChromeHue.Green, mono: false)
        .Fill(ScriptPage, ChromeSlot.Face)
        .Fill(ScriptFold, ChromeSlot.Body)
        .Stroke(ScriptCode, ChromeSlot.Accent, 1.3f)
        .ToIcon().WithArtwork("Types.Script");

    // ── State glyphs (monochrome lines; the AddMore plus follows the caller's ink) ──────

    /// <summary>The hierarchy toolbar create button's plus. Unlike the theme-resolved glyphs this
    /// one is painted with the caller's colour (the button's label ink) and honours its alpha, so
    /// it follows the button ink and its disabled fade exactly like the button text does.</summary>
    internal static readonly IStableOrigamiIcon AddMoreIcon = (IStableOrigamiIcon?)EditorRasterIcon.TryLoad("Chrome.MorePlus") ?? new EditorSvgIcon(
        "M7.0 2.8 H9.0 V7.0 H13.2 V9.0 H9.0 V13.2 H7.0 V9.0 H2.8 V7.0 H7.0 Z", 16f, 16f);

    // Visibility: an open eye (hover adds weight), the hidden state crosses it out and drops the iris.
    private const string EyeOutline = "M1.9 8 C4.0 5.0 5.9 3.85 8 3.85 C10.1 3.85 12.0 5.0 14.1 8 " +
        "C12.0 11.0 10.1 12.15 8 12.15 C5.9 12.15 4.0 11.0 1.9 8 Z";
    private const string EyeIris = "M6.15 8 A1.85 1.85 0 1 0 9.85 8 A1.85 1.85 0 1 0 6.15 8 Z";
    private const string StateSlash = "M3.1 12.9 L12.9 3.1";

    private static readonly EditorChromeIcon SceneVisVisibleIcon = EditorChromeIcon.Builder.OfHue(ChromeHue.Ink, mono: true)
        .Stroke(EyeOutline, ChromeSlot.Accent, 1.5f)
        .Fill(EyeIris, ChromeSlot.Accent)
        .ToIcon().WithArtwork("Chrome.Eye");

    private static readonly EditorChromeIcon SceneVisVisibleHoverIcon =
        EditorChromeIcon.Builder.OfHue(ChromeHue.InkStrong, mono: true)
            .Stroke(EyeOutline, ChromeSlot.Accent, 1.7f)
            .Fill(EyeIris, ChromeSlot.Accent)
            .ToIcon().WithArtwork("Chrome.Eye");

    private static readonly EditorChromeIcon SceneVisHiddenIcon = EditorChromeIcon.Builder.OfHue(ChromeHue.Ink, mono: true)
        .Stroke(EyeOutline, ChromeSlot.Accent, 1.5f)
        .Stroke(StateSlash, ChromeSlot.Accent, 1.6f)
        .ToIcon().WithArtwork("Chrome.EyeSlash");

    // Picking: a pointer arrow (hover adds weight); not-pickable crosses it out.
    private const string Pointer = "M4.9 2.5 V12.6 L7.4 10.2 L9.2 13.9 L11.0 13.0 L9.2 9.4 L12.3 9.1 Z";

    private static readonly EditorChromeIcon ScenePickingPickableIcon =
        EditorChromeIcon.Builder.OfHue(ChromeHue.Ink, mono: true)
            .Stroke(Pointer, ChromeSlot.Accent, 1.45f)
            .ToIcon().WithArtwork("Chrome.ArrowPointer");

    private static readonly EditorChromeIcon ScenePickingPickableHoverIcon =
        EditorChromeIcon.Builder.OfHue(ChromeHue.InkStrong, mono: true)
            .Stroke(Pointer, ChromeSlot.Accent, 1.65f)
            .ToIcon().WithArtwork("Chrome.ArrowPointer");

    private static readonly EditorChromeIcon ScenePickingNotPickableIcon =
        EditorChromeIcon.Builder.OfHue(ChromeHue.Ink, mono: true)
            .Stroke(Pointer, ChromeSlot.Accent, 1.45f)
            .Stroke(StateSlash, ChromeSlot.Accent, 1.6f)
            .ToIcon().WithArtwork("Chrome.PickingOff");
}
