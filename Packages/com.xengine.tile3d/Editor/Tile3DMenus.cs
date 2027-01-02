// This file is part of the XEngine Game Engine (com.xengine.tile3d package)
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using XEngine.Editor;
using XEngine.Editor.Core;
using XEngine.Editor.GUI.Panels;
using XEngine.Runtime;

namespace XEngine.Tile3D.Editor;

internal static class Tile3DMenus
{
    [MenuItem("GameObject/3D Object/Tile3D World", priority: 45)]
    private static void CreateTile3DWorld()
    {
        GameObject go = HierarchyPanel.CreateGameObject("Tile3D World", MenuContext.ActiveGameObject);
        Tile3DWorldBuilder builder = go.AddComponent<Tile3DWorldBuilder>();
        builder.Rebuild();
        EditorSceneManager.MarkDirty();
    }
}
