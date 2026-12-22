using XEngine.Editor.AnimationEditor;
using XEngine.Editor.GUI;
using XEngine.Editor.Theming;
using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.Runtime;

namespace XEngine.Editor.Inspector;

internal static class PhysicsMaterialInspectorGui
{
    internal static void Header(Paper paper, string id, string title, string path)
    {
        Origami.Header(paper, $"{id}_h", $"{EditorIcons.Cubes}  {title}").Show();
        Origami.Label(paper, $"{id}_path", $"Path: {path}").Show();
    }

    internal static void Save(Paper paper, string id, bool dirty, System.Action save)
    {
        if (!dirty) return;
        Origami.Separator(paper, $"{id}_save_sep").Show();
        Origami.Button(paper, $"{id}_save", $"{EditorIcons.FloppyDisk}  Save Asset", save).Show();
    }
}

[CustomAssetEditor(typeof(PhysicsMaterial))]
public sealed class PhysicsMaterialAssetEditor : AssetImporterEditor
{
    private System.Guid _currentGuid;
    private bool _dirty;

    public override AssetInspectorCapabilities Capabilities => new(
        CanEdit: true, HasImporterSettings: false, SupportsSubAssets: false,
        SupportsMultiEdit: false, SupportsPreview: false,
        PreviewKind: AssetPreviewKind.None, ThumbnailKind: AssetPreviewKind.None);

    public override void OnGUI(Paper paper, string id, AssetEntry entry, EngineObject? asset)
    {
        if (_currentGuid != entry.Guid) { _currentGuid = entry.Guid; _dirty = false; }
        id = $"{id}_{entry.Guid:N}";
        PhysicsMaterialInspectorGui.Header(paper, id, "Physics Material", entry.Path);
        if (asset is not PhysicsMaterial material)
        {
            Origami.Label(paper, $"{id}_none", "PhysicsMaterial failed to load.").Show();
            return;
        }

        EditorGUI.Row(paper, $"{id}_friction", "Friction", () =>
            Origami.NumericField(paper, $"{id}_friction_v", material.Friction, v => { material.Friction = v; _dirty = true; }).Show());
        EditorGUI.Row(paper, $"{id}_bounce", "Bounciness", () =>
            Origami.NumericField(paper, $"{id}_bounce_v", material.Bounciness, v => { material.Bounciness = v; _dirty = true; }).Min(0).Max(1).Show());
        EditorGUI.Row(paper, $"{id}_friction_combine", "Friction Combine", () =>
            Origami.EnumDropdown(paper, $"{id}_friction_combine_v", material.FrictionCombine, v => { material.FrictionCombine = v; _dirty = true; }).Show());
        EditorGUI.Row(paper, $"{id}_bounce_combine", "Bounce Combine", () =>
            Origami.EnumDropdown(paper, $"{id}_bounce_combine_v", material.BounceCombine, v => { material.BounceCombine = v; _dirty = true; }).Show());
        PhysicsMaterialInspectorGui.Save(paper, id, _dirty, () => { if (AnimationAssetEditorUtil.Save(material, entry)) _dirty = false; });
    }
}

[CustomAssetEditor(typeof(PhysicsMaterial2D))]
public sealed class PhysicsMaterial2DAssetEditor : AssetImporterEditor
{
    private System.Guid _currentGuid;
    private bool _dirty;

    public override AssetInspectorCapabilities Capabilities => new(
        CanEdit: true, HasImporterSettings: false, SupportsSubAssets: false,
        SupportsMultiEdit: false, SupportsPreview: false,
        PreviewKind: AssetPreviewKind.None, ThumbnailKind: AssetPreviewKind.None);

    public override void OnGUI(Paper paper, string id, AssetEntry entry, EngineObject? asset)
    {
        if (_currentGuid != entry.Guid) { _currentGuid = entry.Guid; _dirty = false; }
        id = $"{id}_{entry.Guid:N}";
        PhysicsMaterialInspectorGui.Header(paper, id, "Physics Material 2D", entry.Path);
        if (asset is not PhysicsMaterial2D material)
        {
            Origami.Label(paper, $"{id}_none", "PhysicsMaterial2D failed to load.").Show();
            return;
        }

        EditorGUI.Row(paper, $"{id}_friction", "Friction", () =>
            Origami.NumericField(paper, $"{id}_friction_v", material.Friction, v => { material.Friction = v; _dirty = true; }).Show());
        EditorGUI.Row(paper, $"{id}_restitution", "Restitution", () =>
            Origami.NumericField(paper, $"{id}_restitution_v", material.Restitution, v => { material.Restitution = v; _dirty = true; }).Min(0).Max(1).Show());
        PhysicsMaterialInspectorGui.Save(paper, id, _dirty, () => { if (AnimationAssetEditorUtil.Save(material, entry)) _dirty = false; });
    }
}
