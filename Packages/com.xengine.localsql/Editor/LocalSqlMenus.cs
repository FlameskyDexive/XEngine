// This file is part of the XEngine Game Engine (com.xengine.localsql package)
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System.IO;
using XEngine.Editor;
using XEngine.Editor.Core;
using XEngine.OrigamiUI;

namespace XEngine.LocalSql.Editor;

/// <summary>Editor menu entries for creating template databases and opening the LocalSql browser.</summary>
public static class LocalSqlMenus
{
    [MenuItem("Window/LocalSql/Database Browser", priority: 40)]
    private static void OpenDatabaseBrowser() => LocalSqlEditorUtil.OpenBrowser();

    [MenuItem("Assets/Create/LocalSql/Empty Database (.bytes)", priority: 50)]
    private static void CreateEmptyDatabase()
    {
        string? created = LocalSqlEditorUtil.CreateEmptyDatabaseAsset("Databases", "LocalDatabase");
        if (created != null)
            Toasts.Success("LocalSql", $"Created {Path.GetFileName(created)}");
        else
            Toasts.Warning("LocalSql", "Open a project before creating a database asset.");
    }
}
