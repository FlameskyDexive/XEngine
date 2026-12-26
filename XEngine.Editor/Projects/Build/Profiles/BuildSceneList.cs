// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;

using XEngine.Editor.Projects.Settings;

namespace XEngine.Editor.Build.Profiles;

/// <summary>Scene edits belong to the profile being displayed, or to the project when none is selected.</summary>
internal readonly struct BuildSceneList(BuildSettings settings, BuildProfileHandle? owner)
{
    internal List<SceneBuildEntry> Entries => owner?.Profile.ResolveScenes(settings) ?? settings.Scenes;
    private List<SceneBuildEntry> Editable => owner?.Profile.EditScenes(settings) ?? settings.Scenes;

    internal static bool IsScene(AssetEntry? entry) =>
        entry != null && entry.Guid != Guid.Empty && !entry.IsFolder &&
        entry.Path.EndsWith(".scene", StringComparison.OrdinalIgnoreCase);

    internal static int CountEnabled(IReadOnlyList<SceneBuildEntry> scenes)
    {
        int count = 0;
        for (int i = 0; i < scenes.Count; i++)
            if (scenes[i].Enabled && scenes[i].SceneGuid != Guid.Empty) count++;
        return count;
    }

    internal bool TryAdd(AssetEntry entry)
    {
        if (!IsScene(entry) || Entries.Exists(scene => scene.SceneGuid == entry.Guid)) return false;
        Editable.Add(new SceneBuildEntry { Path = entry.Path, SceneGuid = entry.Guid });
        return true;
    }

    internal void SetEnabled(int index, bool enabled) => Editable[index].Enabled = enabled;

    internal void RemoveAt(int index) => Editable.RemoveAt(index);

    internal void Move(int from, int to)
    {
        if (from == to || from < 0 || from >= Entries.Count || to < 0 || to >= Entries.Count) return;
        var scenes = Editable;
        var scene = scenes[from];
        scenes.RemoveAt(from);
        scenes.Insert(to, scene);
    }

    // Save once per drop, including multi-selection and reordering. The next draw obtains
    // a fresh handle because saving a profile reimports its asset.
    internal void Save()
    {
        if (owner is { } handle) BuildProfileRegistry.Save(handle);
        else EditorRegistries.SaveSettings();
    }
}
