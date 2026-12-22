// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.IO;
using System.Linq;

using XEngine.Editor.Projects;
using XEngine.Editor.Projects.Scripting;
using XEngine.Editor.Theming;
using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.Runtime;

using XEngine.Editor.GUI;
namespace XEngine.Editor.Inspector;

/// <summary>
/// Inspector for assembly definition (.asmdef) files. Edits the definition stored in the file itself
/// (the source of truth) and triggers a recompile on save.
/// </summary>
[CustomAssetEditor(typeof(AssemblyDefinitionAsset))]
public class AssemblyDefinitionAssetEditor : AssetImporterEditor
{
    public override AssetInspectorCapabilities Capabilities => new(
        CanEdit: true,
        HasImporterSettings: false,
        SupportsSubAssets: false,
        SupportsMultiEdit: false,
        SupportsPreview: false,
        PreviewKind: AssetPreviewKind.None,
        ThumbnailKind: AssetPreviewKind.None);

    private AssemblyDefinition? _def;
    private Guid _forGuid;

    public override void OnGUI(Paper paper, string id, AssetEntry entry, EngineObject? asset)
    {
        if (Project.Current == null) return;

        string absPath = Path.Combine(Project.Current.AssetsPath, entry.Path);
        if (!File.Exists(absPath)) return;

        if (_def == null || _forGuid != entry.Guid)
        {
            try { _def = AssemblyDefinition.ReadFromFile(absPath); }
            catch { _def = new AssemblyDefinition { Name = Path.GetFileNameWithoutExtension(absPath) }; }
            _forGuid = entry.Guid;
        }
        var def = _def;

        Origami.Header(paper, $"{id}_hdr", $"{EditorIcons.FileLines}  Assembly Definition").Show();

        EditorGUI.Row(paper, $"{id}_name", "Name", () =>
            Origami.TextField(paper, $"{id}_name_v", def.Name, v => def.Name = v).Show());

        Origami.Checkbox(paper, $"{id}_unsafe", def.AllowUnsafeCode, v => def.AllowUnsafeCode = v)
            .LabelRight("Allow Unsafe Code").Show();
        Origami.Checkbox(paper, $"{id}_auto", def.AutoReferenced, v => def.AutoReferenced = v)
            .LabelRight("Auto Referenced").Show();
        Origami.Checkbox(paper, $"{id}_noeng", def.NoEngineReferences, v => def.NoEngineReferences = v)
            .LabelRight("No Engine References").Show();

        // Interpreted-assembly classification (com.xengine.ilinterpreter). The flag is
        // serialized regardless so the file is portable; the compile plan only honors the
        // VM path when the interpreter package is installed.
        Origami.Checkbox(paper, $"{id}_interp", def.IsInterpreted, v => def.IsInterpreted = v)
            .LabelRight("Interpreted Assembly (IL VM)").Show();
        if (def.IsInterpreted)
            Origami.Label(paper, $"{id}_interp_note",
                "Compiled to Library/ILInterpreter/Modules as VM data. Not CLR-loaded, not auto-referenced, not shipped as a managed assembly. Host assemblies must not reference it.").Show();

        // References to other assembly definitions (checkbox per discovered asmdef).
        paper.Box($"{id}_sp1").Height(6);
        Origami.Header(paper, $"{id}_refs_hdr", "Assembly References").Show();

        var others = AssemblyDefinitionDatabase.LoadAll(Project.Current)
            .Select(a => a.Name)
            .Where(n => !n.Equals(def.Name, StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(n => n)
            .ToList();

        if (others.Count == 0)
            Origami.Label(paper, $"{id}_refs_none", "No other assembly definitions in project.").Show();

        foreach (var name in others)
        {
            bool referenced = def.References.Any(r => r.Equals(name, StringComparison.OrdinalIgnoreCase));
            Origami.Checkbox(paper, $"{id}_ref_{name}", referenced, v =>
                {
                    def.References.RemoveAll(r => r.Equals(name, StringComparison.OrdinalIgnoreCase));
                    if (v) def.References.Add(name);
                })
                .LabelRight(name).Show();
        }

        // Platform inclusion. "Any Platform" = no include/exclude lists; otherwise the checked set
        // becomes the include list.
        paper.Box($"{id}_sp2").Height(6);
        Origami.Header(paper, $"{id}_plat_hdr", "Platforms").Show();

        bool anyPlatform = def.IncludePlatforms.Count == 0 && def.ExcludePlatforms.Count == 0;
        Origami.Checkbox(paper, $"{id}_any", anyPlatform, v =>
            {
                def.ExcludePlatforms.Clear();
                if (v) def.IncludePlatforms.Clear();
                else if (def.IncludePlatforms.Count == 0) def.IncludePlatforms.AddRange(BuildPlatforms.All);
            })
            .LabelRight("Any Platform").Show();

        if (!anyPlatform)
        {
            foreach (var platform in BuildPlatforms.All)
                IncludeToggle(paper, $"{id}_inc_{platform}", platform, def);
        }

        paper.Box($"{id}_sp3").Height(8);
        Origami.Button(paper, $"{id}_save", $"{EditorIcons.FloppyDisk}  Save & Recompile", () =>
        {
            def.WriteToFile(absPath);
            _def = null;
            EditorAssetBackend.Instance?.Reimport(entry.Guid);
            ScriptAssemblyManager.RequestRecompile();
        }).Width(170).Show();
    }

    private static void IncludeToggle(Paper paper, string id, string platform, AssemblyDefinition def)
    {
        bool included = def.IncludePlatforms.Any(p => p.Equals(platform, StringComparison.OrdinalIgnoreCase));
        Origami.Checkbox(paper, id, included, v =>
            {
                def.IncludePlatforms.RemoveAll(p => p.Equals(platform, StringComparison.OrdinalIgnoreCase));
                if (v) def.IncludePlatforms.Add(platform);
            })
            .LabelRight(platform).Show();
    }
}
