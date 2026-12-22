// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.
using System;
using System.IO;
using System.Text.Json;

namespace XEngine.Editor.GUI;

/// <summary>
/// The shape Unity's material preview is switched to, remembered in EditorPrefs
/// ("DefaultMaterialPreviewMesh") across materials and editor restarts. The order is Unity's
/// s_Meshes cycle.
/// </summary>
internal static class MaterialPreviewPreferences
{
    private sealed record Document(int Version, int Shape);

    private const int ShapeCount = (int)MaterialPreviewShape.Quad + 1;
    private static bool s_loaded;
    private static int s_shape;
    private static string? s_testFilePath;
    private static bool s_canWrite = true;

    internal static int Shape
    {
        get { EnsureLoaded(); return s_shape; }
        set
        {
            EnsureLoaded();
            if (value == s_shape) return;
            s_shape = value;
            Save();
        }
    }

    // Tests use a private temp path so they cannot read or modify a user's editor preferences.
    internal static void SetFilePathForTests(string path)
    {
        s_testFilePath = path;
        s_loaded = false;
        s_canWrite = true;
    }

    internal static void ResetForTests()
    {
        s_testFilePath = null;
        s_loaded = false;
        s_canWrite = true;
    }

    private static string? FilePath
    {
        get
        {
            if (!string.IsNullOrWhiteSpace(s_testFilePath)) return s_testFilePath;
            string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            if (string.IsNullOrWhiteSpace(appData))
                appData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            return string.IsNullOrWhiteSpace(appData)
                ? null
                : Path.Combine(appData, "XEngine", "MaterialPreview.json");
        }
    }

    private static void EnsureLoaded()
    {
        if (s_loaded) return;
        s_loaded = true;
        string? path = FilePath;
        if (path == null || !File.Exists(path)) return;

        try
        {
            if (new FileInfo(path).Length > 1024)
                throw new InvalidDataException("Material preview preferences exceed 1 KiB.");

            Document? document = JsonSerializer.Deserialize<Document>(File.ReadAllText(path));
            // A newer or damaged file stays on disk untouched; this session opens on the sphere.
            s_shape = document is { Version: 1 } && IsShape(document.Shape) ? document.Shape : 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
        {
            // Keep a corrupt/newer file intact. The editor uses the default shape for this session.
            s_shape = 0;
            s_canWrite = false;
            XEngine.Runtime.Debug.LogWarning($"Cannot load material preview preferences: {ex.Message}");
        }
    }

    private static void Save()
    {
        string? path = FilePath;
        if (!s_canWrite || path == null) return;

        string temp = path + ".tmp";
        try
        {
            string? directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
            File.WriteAllText(temp, JsonSerializer.Serialize(new Document(1, s_shape)));
            File.Move(temp, path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            s_canWrite = false;
            XEngine.Runtime.Debug.LogWarning($"Cannot save material preview preferences: {ex.Message}");
        }
        finally
        {
            try { if (File.Exists(temp)) File.Delete(temp); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    internal static bool IsShape(int value) => (uint)value < ShapeCount;
}
