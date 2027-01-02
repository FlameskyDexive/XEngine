// This file is part of the XEngine Game Engine (com.xengine.savesystem package)
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using XEngine.Echo;
using XEngine.Runtime;
using XEngine.Runtime.Resources;

namespace XEngine.SaveSystem;

/// <summary>Implemented by gameplay components whose state participates in scene save/restore.</summary>
public interface ISaveable
{
    string SaveKey { get; }
    void CaptureState(SaveDocument state);
    void RestoreState(SaveDocument state);
}

/// <summary>
/// Assigns a stable identifier to a <see cref="GameObject"/> so sibling <see cref="ISaveable"/>
/// components (for example, an opened chest or unlocked door) restore after restart and scene reload.
/// </summary>
[AddComponentMenu("Save System/Saveable Entity")]
public sealed class SaveableEntity : MonoBehaviour
{
    [SerializeField] public string EntityId = string.Empty;

    public string EnsureEntityId()
    {
        if (string.IsNullOrWhiteSpace(EntityId))
            EntityId = Guid.NewGuid().ToString("N");
        return EntityId;
    }

    public int Capture(SavePayload payload)
    {
        ArgumentNullException.ThrowIfNull(payload);
        if (IsDisposed || GameObject == null) return 0;
        string id = EnsureEntityId();
        int count = 0;
        foreach (MonoBehaviour comp in GameObject.GetComponents<MonoBehaviour>())
        {
            if (comp is ISaveable saveable && !comp.IsDisposed)
            {
                var doc = new SaveDocument();
                saveable.CaptureState(doc);
                payload.SetEntityComponent(id, saveable.SaveKey, doc);
                count++;
            }
        }
        return count;
    }

    public int Restore(SavePayload payload)
    {
        ArgumentNullException.ThrowIfNull(payload);
        if (IsDisposed || GameObject == null || string.IsNullOrWhiteSpace(EntityId)) return 0;
        int count = 0;
        foreach (MonoBehaviour comp in GameObject.GetComponents<MonoBehaviour>())
        {
            if (comp is ISaveable saveable && !comp.IsDisposed
                && payload.TryGetEntityComponent(EntityId, saveable.SaveKey, out SaveDocument doc))
            {
                saveable.RestoreState(doc);
                count++;
            }
        }
        return count;
    }
}

/// <summary>Traverses a <see cref="Scene"/> hierarchy to capture or restore all <see cref="SaveableEntity"/> nodes.</summary>
public static class SaveSceneCoordinator
{
    public static int CaptureScene(Scene scene, SavePayload payload)
    {
        ArgumentNullException.ThrowIfNull(scene);
        ArgumentNullException.ThrowIfNull(payload);

        int captured = 0;
        foreach (GameObject go in scene.AllObjects)
        {
            SaveableEntity? entity = go.GetComponent<SaveableEntity>();
            if (entity != null)
                captured += entity.Capture(payload);
        }
        return captured;
    }

    public static int RestoreScene(Scene scene, SavePayload payload)
    {
        ArgumentNullException.ThrowIfNull(scene);
        ArgumentNullException.ThrowIfNull(payload);

        int restored = 0;
        foreach (GameObject go in scene.AllObjects)
        {
            SaveableEntity? entity = go.GetComponent<SaveableEntity>();
            if (entity != null)
                restored += entity.Restore(payload);
        }
        return restored;
    }
}
