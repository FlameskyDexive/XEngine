// This file is part of the FairyGUI package for the XEngine Game Engine.
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using FairyGUI;

using XEngine.Editor.Core;
using XEngine.Editor.GUI;
using XEngine.Editor.Theming;
using XEngine.OrigamiUI;
using XEngine.PaperUI;

namespace XEngine.FairyGUI.Editor;

[CustomEditor(typeof(FairyGuiPackageAsset))]
public sealed class FairyGuiPackageAssetEditor : CustomEditor
{
    public override void OnGUI(Paper paper, string id, object target)
    {
        var asset = (FairyGuiPackageAsset)target;
        if (EditorTheme.DefaultFont != null)
            DrawDefaultInspector(paper, $"{id}_def", target);

        Origami.Label(paper, $"{id}_summary",
            $"Package: {asset.PackageName} (id={asset.PackageId})  |  Atlases: {asset.AtlasFileNames.Count}  |  Exported Components: {asset.ComponentNames.Count}").Show();

        if (asset.ComponentNames.Count > 0)
        {
            int shown = System.Math.Min(12, asset.ComponentNames.Count);
            string list = string.Join(", ", asset.ComponentNames.GetRange(0, shown));
            if (asset.ComponentNames.Count > shown)
                list += $", ... (+{asset.ComponentNames.Count - shown} more)";
            Origami.Label(paper, $"{id}_cmps", $"Components: {list}").Show();
        }
    }
}
