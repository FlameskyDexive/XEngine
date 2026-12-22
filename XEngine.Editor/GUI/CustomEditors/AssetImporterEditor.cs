using System;
using System.Collections.Generic;

using XEngine.Editor.GUI;
using XEngine.Editor.GUI.Panels;
using XEngine.Editor.GUI.Registries;
using XEngine.Editor.Projects;

using XEngine.PaperUI;
using XEngine.Runtime;

namespace XEngine.Editor.Inspector;

/// <summary>
/// Attribute to register a custom asset editor for a specific EngineObject type.
/// </summary>
[AttributeUsage(AttributeTargets.Class)]
public class CustomAssetEditorAttribute : Attribute
{
    public Type TargetType { get; }
    public CustomAssetEditorAttribute(Type targetType) => TargetType = targetType;
}

/// <summary>Where the Inspector shows an asset's labels around its editor.</summary>
public enum AssetLabelsPlacement
{
    /// <summary>The strip along the Inspector's bottom edge, the way Unity shows labels. The default.</summary>
    Strip,
    /// <summary>A "Labels (n)" disclosure under the editor's content.</summary>
    Footer,
}

/// <summary>A one-line header the Inspector shows for a sub-asset in place of its generic icon / name /
/// type one, as Unity's Inspector names a mesh inside a model.</summary>
public readonly record struct AssetSubAssetHeader(string Title, AssetTypeStyle Style, Guid ThumbnailGuid);

/// <summary>Preview subject used by an asset Inspector and by Project thumbnails.</summary>
public enum AssetPreviewKind
{
    None,
    Animation,
    Prefab,
    Scene,
    Script,
    Texture2D,
    Texture3D,
    Cubemap,
    RenderTexture,
    Mesh,
    Material,
    Sprite,
    AudioWaveform,
    Font,
    Video,
    DefaultMaterial,
}

/// <summary>
/// Capabilities advertised by an asset editor. Keeping this description beside the registered
/// editor lets Inspector, Project and future context menus make the same decision without adding
/// asset-type branches to <c>InspectorPanel</c>.
/// </summary>
public readonly record struct AssetInspectorCapabilities(
    bool CanEdit,
    bool HasImporterSettings,
    bool SupportsSubAssets,
    bool SupportsMultiEdit,
    bool SupportsPreview,
    AssetPreviewKind PreviewKind,
    AssetPreviewKind ThumbnailKind)
{
    public static AssetInspectorCapabilities Default => new(
        CanEdit: false,
        HasImporterSettings: false,
        SupportsSubAssets: false,
        SupportsMultiEdit: false,
        SupportsPreview: false,
        PreviewKind: AssetPreviewKind.None,
        ThumbnailKind: AssetPreviewKind.None);
}

/// <summary>What the Inspector knows about the selection an asset editor is drawn for.</summary>
public readonly struct AssetInspectorContext
{
    internal AssetInspectorContext(ContentItem item, bool debug, Func<Project?, AssetEntry, string?>? unitCaption,
        Func<Paper, AssetEntry, bool>? sourceOwner)
    {
        Item = item;
        Debug = debug;
        UnitCaption = unitCaption;
        SourceOwner = sourceOwner;
    }

    /// <summary>The selected item the editor is drawn for.</summary>
    public ContentItem Item { get; }
    /// <summary>The Inspector's Debug mode is on.</summary>
    public bool Debug { get; }
    /// <summary>Current panel width in logical pixels, zero outside a panel draw.</summary>
    public float Width => InspectorFileUnitRow.CurrentWidth;
    /// <summary>The caption that displays a model's source unit for its import fields; null when the
    /// editor is not drawn for the main asset.</summary>
    public Func<Project?, AssetEntry, string?>? UnitCaption { get; }
    /// <summary>For an editor that keeps a reference to the asset it was drawn for, such as a shader's
    /// source editor: true while the Inspector still shows that same selection, so a late callback can
    /// be refused.</summary>
    public Func<Paper, AssetEntry, bool>? SourceOwner { get; }
}

/// <summary>
/// Base class for custom asset editors shown in the inspector when an asset is selected. The editor draws
/// its content; the members below tell the Inspector what to draw around it — the header, the labels and
/// the preview — so that the Inspector asks the editor instead of knowing asset types.
/// </summary>
public abstract class AssetImporterEditor
{
    /// <summary>Describes the editor's edit, import, sub-asset and preview surface.</summary>
    public virtual AssetInspectorCapabilities Capabilities => AssetInspectorCapabilities.Default;

    /// <summary>Both Normal and Debug can be drawn from the database entry alone.
    /// Selecting this asset must not deserialize it to probe for a preview or raw grid.</summary>
    internal virtual bool InspectFromMetadata => false;

    /// <summary>Draw the asset editor UI.</summary>
    public abstract void OnGUI(Paper paper, string id, AssetEntry entry, EngineObject? asset);

    // ── Header and labels ────────────────────────────────────────────────────────────────────────────

    /// <summary>True when the editor draws the Inspector's header for the selected asset itself — in
    /// place of the generic icon / name / type header — as the first thing in its content: a model's
    /// import-settings title, a material's own header. The Inspector then draws neither its header nor
    /// the separator below it. With <paramref name="requireStyle"/> false the answer also covers the
    /// default (non-Unity 7) Inspector style.</summary>
    public virtual bool DrawsOwnHeader(ContentItem item, bool requireStyle = true) => false;

    /// <summary>A one-line header with a thumbnail for a sub-asset this editor shows inside another
    /// asset. Null keeps the Inspector's generic header.</summary>
    public virtual AssetSubAssetHeader? SubAssetHeader(ContentItem item) => null;

    /// <summary>Where the Inspector shows the asset's labels around this editor.</summary>
    public virtual AssetLabelsPlacement LabelsPlacement => AssetLabelsPlacement.Strip;

    // ── Content ──────────────────────────────────────────────────────────────────────────────────────

    /// <summary>The editor's content in the Inspector for a selected asset. The default is <see cref="OnGUI"/>.</summary>
    public virtual void OnInspectorGUI(Paper paper, string id, AssetEntry entry, EngineObject? asset, in AssetInspectorContext context)
        => OnGUI(paper, id, entry, asset);

    /// <summary>The content for a sub-asset of another asset, such as a mesh or a material inside a
    /// model. The Inspector draws it inside a read-only scope. The default is <see cref="OnGUI"/> for
    /// the asset that holds it.</summary>
    public virtual void OnSubAssetGUI(Paper paper, string id, AssetEntry parent, SubAssetEntry? sub, EngineObject asset,
        in AssetInspectorContext context)
        => OnGUI(paper, id, parent, asset);

    /// <summary>True when several selected assets of the editor's kind are edited together in one
    /// Inspector, as Unity's <c>CanEditMultipleObjects</c> editors are.</summary>
    public virtual bool EditsTogether(IReadOnlyList<ContentItem> items, IReadOnlyList<EngineObject> assets) => false;

    /// <summary>The Inspector's content for assets selected together (<see cref="EditsTogether"/>).</summary>
    public virtual void OnMultiInspectorGUI(Paper paper, string id, AssetEntry entry, IReadOnlyList<EngineObject> assets,
        in AssetInspectorContext context) { }

    // ── Preview ──────────────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Whether this editor draws its own content in the inspector's docked bottom preview bar.
    /// Lets optional packages (Spine, VFX) join the universal preview without the engine
    /// switch in <c>InspectorPanel.SetupAndDrawPreview</c> knowing their types.
    /// </summary>
    public virtual bool HasPreview(EngineObject? asset) => false;

    /// <summary>The height the preview's body takes for this asset unless the user dragged it; null keeps
    /// the Inspector's default.</summary>
    public virtual float? PreviewBodyHeight(EngineObject asset) => null;

    /// <summary>The width of the buttons the editor adds to the preview's header, before the Inspector's
    /// own settings button. <paramref name="current"/> is the renderer the preview shows at the moment,
    /// null before the first frame.</summary>
    public virtual float PreviewHeaderActionsWidth(EngineObject asset, PreviewRenderer? current) => 0f;

    /// <summary>Draws the editor's buttons into the preview's header, in the width
    /// <see cref="PreviewHeaderActionsWidth"/> reserved.</summary>
    public virtual void OnPreviewHeaderGUI(Paper paper, string id, EngineObject asset, PreviewRenderer? current, float height) { }

    /// <summary>Draw the docked preview content for <paramref name="asset"/> into a
    /// <paramref name="width"/> x <paramref name="height"/> area.</summary>
    public virtual void OnPreviewGUI(Paper paper, string id, EngineObject asset, float width, float height) { }

    /// <summary>Release preview resources (render targets, preview scenes). Called on script
    /// reload and when the inspector drops the preview.</summary>
    public virtual void OnPreviewCleanup() { }
}
