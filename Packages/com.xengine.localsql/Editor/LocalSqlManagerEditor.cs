// This file is part of the XEngine Game Engine (com.xengine.localsql package)
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Diagnostics;
using System.IO;
using XEngine.Editor;
using XEngine.Editor.Core;
using XEngine.Editor.GUI;
using XEngine.OrigamiUI;
using XEngine.PaperUI;

namespace XEngine.LocalSql.Editor;

/// <summary>Custom inspector for <see cref="LocalSqlManager"/> with path preview and maintenance actions.</summary>
[CustomEditor(typeof(LocalSqlManager))]
public sealed class LocalSqlManagerEditor : CustomEditor
{
    public override void OnGUI(Paper paper, string id, object target)
    {
        var manager = (LocalSqlManager)target;
        if (EditorApplication.PropertyGridConfig != null)
            DrawDefaultInspector(paper, id, manager);

        Origami.Header(paper, id + "_lsql_hdr", "Local SQL Diagnostics").Underline().Show();

        string workingPath;
        try { workingPath = manager.ResolveWorkingPath(); }
        catch (Exception ex) { workingPath = "(invalid path: " + ex.Message + ")"; }

        bool exists = File.Exists(workingPath);
        int templateBytes = manager.DatabaseAsset is not null && !manager.DatabaseAsset.IsDisposed
            ? manager.DatabaseAsset.ByteLength
            : 0;

        Origami.Label(paper, id + "_lsql_tpl",
            manager.DatabaseAsset is not null
                ? $"Template: {manager.DatabaseAsset.Name} ({templateBytes:N0} bytes)"
                : "Template: (none — opens working file directly)").Show();
        Origami.Label(paper, id + "_lsql_path", $"Working Path: {workingPath}").Show();
        Origami.Label(paper, id + "_lsql_state",
            $"File Exists: {(exists ? "Yes" : "No")}   |   Connection: {(manager.IsDatabaseOpen ? "Open" : "Closed")}").Show();

        if (manager.OverwriteIfExists)
            Origami.Label(paper, id + "_lsql_warn", "Warning: OverwriteIfExists replaces runtime changes on open (static config DBs only).").Show();

        using (paper.Row(id + "_lsql_btns").Height(32).ColBetween(6).Enter())
        {
            Origami.Button(paper, id + "_lsql_open", "Open in Browser", () =>
                LocalSqlEditorUtil.OpenBrowser(workingPath)).Show();

            Origami.Button(paper, id + "_lsql_folder", "Open Folder", () =>
            {
                string? dir = Path.GetDirectoryName(workingPath);
                if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
                {
                    try { Process.Start(new ProcessStartInfo { FileName = dir, UseShellExecute = true }); }
                    catch (Exception ex) { Toasts.Error("LocalSql", ex.Message); }
                }
                else
                {
                    Toasts.Warning("LocalSql", "Working directory does not exist yet.");
                }
            }).Show();

            Origami.Button(paper, id + "_lsql_reset", "Delete Working Copy", () =>
            {
                manager.Close();
                if (File.Exists(workingPath))
                {
                    File.Delete(workingPath);
                    TryDelete(workingPath + "-wal");
                    TryDelete(workingPath + "-shm");
                    Toasts.Success("LocalSql", "Deleted working database copy.");
                }
                else
                {
                    Toasts.Info("LocalSql", "Working copy does not exist.");
                }
            }).Show();
        }
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }
}
