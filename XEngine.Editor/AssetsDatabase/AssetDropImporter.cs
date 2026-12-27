// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.IO;

using XEngine.Editor.Core;
using XEngine.Editor.GUI.Panels;
using XEngine.Editor.Projects;
using XEngine.Editor.Utils;
using XEngine.Runtime;

namespace XEngine.Editor;

/// <summary>
/// Bridges OS-level file drops (dragging a file from the OS file explorer onto the editor window)
/// into the asset import pipeline. Files released while the pointer is over the Project panel are
/// copied into the project's <c>Assets/</c> folder under the panel's current location; the
/// <see cref="AssetWatcher"/> then detects and imports them automatically.
/// <para/>
/// Mirrors Unity: external files dropped on the Project view are imported, while Hierarchy objects
/// dropped on the Project view become prefabs (handled separately by the in-editor Origami drag
/// system in <see cref="ProjectPanel.DispatchProjectDrop"/>).
/// </summary>
public static class AssetDropImporter
{
    /// <summary>
    /// Handle files dropped onto the editor window (forwarded from Silk.NET via
    /// <see cref="Window.FileDrop"/> as absolute paths). Only imports when the pointer is over the
    /// Project panel; drops elsewhere on the window are ignored.
    /// </summary>
    public static void HandleFileDrop(string[] files)
    {
        if (files == null || files.Length == 0) return;
        Project? project = Project.Current;
        if (project == null || EditorAssetBackend.Instance == null) return;

        // Gate on the pointer being over the Project panel so drops on Scene/Hierarchy/empty space
        // do nothing, matching the expectation of "drag into the Project view to import".
        if (EditorApplication.Instance?.FindPanelAtPointer(typeof(ProjectPanel)) is not ProjectPanel targetPanel) return;

        // Resolve the target folder from the Project panel's current location (empty = Assets root).
        string relativeTarget = targetPanel.CurrentFolder;
        int imported = 0;
        string? packageToOpen = null;
        foreach (string source in files)
        {
            if (File.Exists(source) && source.EndsWith(Packaging.PackageFormatConstants.DefaultExtension, StringComparison.OrdinalIgnoreCase))
            {
                packageToOpen ??= source;
                continue;
            }
            if (TryImport(project, relativeTarget, source, importImmediately: false) != null)
                imported++;
        }

        if (imported > 0)
        {
            string where = string.IsNullOrEmpty(relativeTarget) ? "" : "/" + relativeTarget;
            Debug.Log($"Imported {imported} file(s) into Assets{where}.");
        }

        if (packageToOpen != null)
            GUI.Popups.PackageImportDialog.Open(packageToOpen);
    }

    // The file picker may return after a project switch. Drops use the watcher for batched
    // imports, while the picker needs the new asset to be available for selection immediately.
    internal static string? TryImport(Project project, string folder, string source, bool importImmediately)
    {
        if (!ReferenceEquals(project, Project.Current) || EditorAssetBackend.Instance is not { } db
            || !db.IsForProject(project) || string.IsNullOrWhiteSpace(source)) return null;
        try
        {
            string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(project.AssetsPath));
            string target = root;
            if (Path.IsPathRooted(folder) || folder.Contains('\\') || ProjectPanel.IsPackagesTreePath(folder)
                || IsLink(root)) return null;
            if (folder.Length != 0)
            {
                foreach (string part in folder.Split('/'))
                {
                    if (part is "" or "." or ".." || Path.IsPathRooted(part)) return null;
                    target = Path.Combine(target, part);
                    if (!Directory.Exists(target) || IsLink(target)) return null;
                }
            }

            string full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(source));
            string name = Path.GetFileName(full);
            if (name.Length == 0 || name.EndsWith(".meta", StringComparison.OrdinalIgnoreCase)
                || IsSameOrBelow(full, root) || !Path.Exists(full) || IsLink(full)) return null;
            bool directory = Directory.Exists(full);
            if (directory && (importImmediately || IsSameOrBelow(root, full))) return null;

            string ext = directory ? "" : Path.GetExtension(name);
            string stem = name[..(name.Length - ext.Length)];
            string unique = UniqueNames.MakeUnique(stem, candidate =>
            {
                string path = Path.Combine(target, candidate + ext);
                return Path.Exists(path) || Path.Exists(path + ".meta");
            }, openSeparator: " ", closeSeparator: "", stripExistingSuffix: false) + ext;

            string destination = Path.Combine(target, unique);
            if (directory) CopyDirectory(full, destination);
            else File.Copy(full, destination, overwrite: false);
            db.InvalidateFolderIndex();
            string relative = folder.Length == 0 ? unique : folder + "/" + unique;
            if (importImmediately && db.ImportFile(relative) == Guid.Empty)
            {
                Debug.LogWarning($"Copied '{relative}' but could not register it in the asset database.");
                return null;
            }
            return relative;
        }
        catch (Exception ex)
        {
            Debug.LogError($"Failed to import '{source}': {ex.Message}");
            return null;
        }
    }

    private static bool IsLink(string path) => (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;

    private static bool IsSameOrBelow(string path, string root)
        => path.Equals(root, StringComparison.OrdinalIgnoreCase)
            || path.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    private static void CopyDirectory(string sourceDir, string destDir)
    {
        Directory.CreateDirectory(destDir);
        foreach (string entry in Directory.EnumerateFileSystemEntries(sourceDir))
        {
            if (entry.EndsWith(".meta", StringComparison.OrdinalIgnoreCase) || IsLink(entry)) continue;
            string destination = Path.Combine(destDir, Path.GetFileName(entry));
            if (Directory.Exists(entry)) CopyDirectory(entry, destination);
            else File.Copy(entry, destination, overwrite: false);
        }
    }
}
