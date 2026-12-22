// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.IO;

using XEngine.Echo;
using XEngine.Editor.GUI.Popups;
using XEngine.Runtime;
using XEngine.Editor.GUI.Panels;
using XEngine.Editor.Theming;

namespace XEngine.Editor.Core.Tasks;

// TODO: This uses hardcoded asset types? Maybe we should rewrite Creating assets to be a more embedded feature into the Project panel? Rather then an EditorTask

public class CreateAssetTask : EditorTask
{

    public enum AssetType
    {
        Asset,
        Folder,
        Script,
        Shader,
    }

    public AssetType TaskType = AssetType.Asset;

    public void StartRename(ContentItem item, bool inTree = false, Action<string>? onConfirm = null, Action? onCancel = null)
    {
        string id = inTree ? $"proj_folder_{item.RelativePath}" : $"proj_asset_{item.RelativePath}";
        string editName = item.IsFolder ? item.Name : Path.GetFileNameWithoutExtension(item.Name);

        RenameOverlay.Begin(id, editName, newText =>
        {
            string newName = newText;
            if (onConfirm != null)
                onConfirm(newName);
        }, onCancel);
    }

    public void BeginCreateTask(AssetMenuEntry entry, string relativeFolder)
    {
        var panel = ProjectPanel.Instance;
        var project = Projects.Project.Current;
        if (panel != null && project != null && !ProjectPanel.IsPackagesTreePath(relativeFolder))
        {
            panel.CancelPendingAssetCreation?.Invoke();
            RenameOverlay.Cancel();
            panel.NavigateTo(relativeFolder);
            string newName = entry.Name;
            bool finished = false;
            var item = new ContentItem()
            {
                Name = newName,
                RelativePath = (relativeFolder.Length > 0 ? relativeFolder + "/" : "") + "__creating_" + Guid.NewGuid().ToString("N"),
                IsFolder = TaskType == AssetType.Folder,
                Icon = TaskType switch
                {
                    AssetType.Asset => EditorRegistries.GetFileIconForExtension(".asset"),
                    AssetType.Shader => EditorRegistries.GetFileIconForExtension(".shader"),
                    AssetType.Folder => EditorIcons.Folder,
                    _ => null
                }
            };
            panel.VirtualContentItems.Add(item);
            panel.AssetCreationVersion++;
            panel.RevealPendingCreation(item);
            // The rename callbacks already run on the editor thread. Capture the
            // requested destination rather than polling and reading a later view.
            void Finish(string? name)
            {
                if (finished) return;
                finished = true;
                panel.VirtualContentItems.Remove(item);
                panel.AssetCreationVersion++;
                panel.CancelPendingAssetCreation = null;
                if (string.IsNullOrWhiteSpace(name) || !ReferenceEquals(project, Projects.Project.Current)) return;
                _ = TaskType switch
                {
                    AssetType.Asset => CreateAsset(entry, relativeFolder, name),
                    AssetType.Shader => CreateShader(name, relativeFolder),
                    AssetType.Folder => CreateFolder(name, relativeFolder),
                    _ => null
                };
            }
            panel.CancelPendingAssetCreation = () =>
            {
                if (RenameOverlay.IsRenaming("proj_asset_" + item.RelativePath)) RenameOverlay.Cancel();
                Finish(null);
            };
            StartRename(item, false, Finish, () => Finish(null));
        }
    }

    public static string? CreateShader(string shaderName, string relativeFolder)
    {
        string absFolder = AssetCreateMenu.GetAbsoluteFolder(relativeFolder);
        if (!Directory.Exists(absFolder)) return null;

        string name = AssetCreateMenu.FindUniqueName(absFolder, shaderName, ".shader");
        string filePath = Path.Combine(absFolder, name);

        var stream = EditorApplication.GetEmbeddedResource("NewShader.template");
        if (stream == null)
        {
            Debug.LogError("Failed to create shader: embedded resource 'NewShader.template' is missing.");
            return null;
        }

        using (StreamReader reader = new StreamReader(stream))
        {
            File.WriteAllText(filePath, reader.ReadToEnd().Replace("{[shaderName]}", shaderName));
        }

        EditorAssetBackend.Instance?.InvalidateFolderIndex();
        return string.IsNullOrEmpty(relativeFolder) ? name : relativeFolder + "/" + name;
    }

    public static string? CreateFolder(string folderName, string relativeFolder)
    {
        string absFolder = AssetCreateMenu.GetAbsoluteFolder(relativeFolder);
        if (!Directory.Exists(absFolder)) return null;

        string name = AssetCreateMenu.FindUniqueName(absFolder, folderName, "");
        string newPath = Path.Combine(absFolder, name);
        Directory.CreateDirectory(newPath);
        MetaFile.EnsureMeta(newPath, "DefaultImporter");
        EditorAssetBackend.Instance?.InvalidateFolderIndex();
        Debug.Log($"Created folder: {name}");
        string relPath = string.IsNullOrEmpty(relativeFolder) ? name : relativeFolder + "/" + name;
        return relPath;
    }

    /// <summary>
    /// Create an asset file on disk for the given registry entry.
    /// Returns the relative path on success, null on failure.
    /// </summary>
    private static string? CreateAsset(AssetMenuEntry entry, string relativeFolder, string? filename = null)
    {
        string absFolder = AssetCreateMenu.GetAbsoluteFolder(relativeFolder);
        if (!Directory.Exists(absFolder)) return null;

        string name = AssetCreateMenu.FindUniqueName(absFolder, filename ?? $"New {entry.Name}", entry.Extension);
        string filePath = Path.Combine(absFolder, name);

        try
        {
            EngineObject instance = AssetCreateMenu.CreateTransientAsset(entry);
            try
            {
                var echo = Serializer.Serialize(typeof(object), instance);
                File.WriteAllText(filePath, echo.WriteToString());
            }
            finally
            {
                instance.Dispose();
            }

            EditorAssetBackend.Instance?.InvalidateFolderIndex();
            Debug.Log($"Created {entry.Name}: {name}");
            return string.IsNullOrEmpty(relativeFolder) ? name : relativeFolder + "/" + name;
        }
        catch (Exception ex)
        {
            Debug.LogError($"Failed to create {entry.Name}: {ex.Message}");
            return null;
        }
    }

}
