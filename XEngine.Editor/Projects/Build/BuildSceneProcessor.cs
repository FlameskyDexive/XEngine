// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using XEngine.Echo;
using XEngine.Editor.AssetsDatabase;
using XEngine.Editor.Projects;
using XEngine.Runtime;
using XEngine.Runtime.Resources;

namespace XEngine.Editor.Build;

/// <summary>
/// Marks a component type as editor-only so <see cref="BuildSceneProcessor"/> strips it from
/// player scene payloads during builds without touching the source scene on disk.
/// </summary>
[AttributeUsage(AttributeTargets.Class, Inherited = true)]
public sealed class EditorOnlyComponentAttribute : Attribute { }

/// <summary>
/// Build-time scene processing pass: loads each scene in the build closure into a detached
/// build-only <see cref="Scene"/> instance, strips all <see cref="GameObject"/>s tagged
/// <c>"EditorOnly"</c> (plus their subtrees) and any <see cref="EditorOnlyComponentAttribute"/>
/// components, invokes every <see cref="IProcessSceneWithReport"/> and
/// <see cref="PostProcessSceneAttribute"/> hook, and writes the modified binary Echo payload into
/// <c>payloadOverrides</c> so the user's authored scene asset on disk is never modified.
/// </summary>
public static class BuildSceneProcessor
{
    public const string EditorOnlyTag = "Editor Only";
    public const string CompactEditorOnlyTag = "EditorOnly";

    public static bool IsEditorOnlyTag(string? tag) =>
        string.Equals(tag, EditorOnlyTag, StringComparison.OrdinalIgnoreCase) ||
        string.Equals(tag, CompactEditorOnlyTag, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Strips <c>EditorOnly</c> objects/components from a live or build-only <see cref="Scene"/>
    /// in place and returns the number of stripped GameObjects and components.
    /// </summary>
    public static (int StrippedGameObjects, int StrippedComponents) StripEditorOnlyInPlace(Scene scene)
    {
        ArgumentNullException.ThrowIfNull(scene);

        var allObjects = new List<GameObject>(scene.AllObjects);
        var toRemove = new List<GameObject>();
        int strippedComponents = 0;

        for (int i = 0; i < allObjects.Count; i++)
        {
            if (!allObjects[i].Parent.IsValid())
                CollectStrippingTargets(allObjects[i], toRemove, ref strippedComponents);
        }

        for (int i = 0; i < toRemove.Count; i++)
        {
            GameObject go = toRemove[i];
            if (!go.IsDisposed)
            {
                scene.Remove(go);
                go.Dispose();
            }
        }
        scene.Flush();

        return (toRemove.Count, strippedComponents);
    }

    private static void CollectStrippingTargets(
        GameObject go,
        List<GameObject> toRemove,
        ref int strippedComponents)
    {
        if (go.IsDisposed) return;

        if (IsEditorOnlyTag(go.Tag))
        {
            toRemove.Add(go);
            return; // Destroying the parent strips the entire subtree
        }

        // Strip components marked [EditorOnlyComponent]
        var comps = new List<MonoBehaviour>(go.GetComponents<MonoBehaviour>());
        for (int c = 0; c < comps.Count; c++)
        {
            MonoBehaviour comp = comps[c];
            if (comp != null && comp.GetType().IsDefined(typeof(EditorOnlyComponentAttribute), inherit: true))
            {
                go.RemoveComponent(comp);
                strippedComponents++;
            }
        }

        int childCount = go.Children.Count;
        for (int i = 0; i < childCount; i++)
            CollectStrippingTargets(go.Children[i], toRemove, ref strippedComponents);
    }

    /// <summary>
    /// Processes every scene GUID in <paramref name="collectedAssets"/>, populating
    /// <paramref name="payloadOverrides"/> with stripped &amp; hook-processed binary Echo scene payloads.
    /// </summary>
    public static void ProcessScenesForBuild(
        IEnumerable<Guid> collectedAssets,
        BuildReport report,
        IDictionary<Guid, byte[]> payloadOverrides,
        CancellationToken cancellation = default)
    {
        Project? project = Project.Current;
        EditorAssetBackend? db = EditorAssetBackend.Instance;
        if (project == null || db == null) return;

        using var step = report.BeginStep("Process Build Scenes & Strip EditorOnly", depth: 1);

        foreach (Guid guid in collectedAssets)
        {
            cancellation.ThrowIfCancellationRequested();
            string? relPath = db.GuidToPath(guid);
            if (string.IsNullOrEmpty(relPath) || !relPath.EndsWith(".scene", StringComparison.OrdinalIgnoreCase))
                continue;

            string cachePath = Path.Combine(project.CachePath, $"{guid}.asset");
            if (!File.Exists(cachePath))
                continue;

            byte[] originalBytes = payloadOverrides.TryGetValue(guid, out byte[]? existing)
                ? existing
                : File.ReadAllBytes(cachePath);

            Scene? tempScene = null;
            try
            {
                using var readStream = new MemoryStream(originalBytes, writable: false);
                using var reader = new BinaryReader(readStream, Encoding.UTF8, leaveOpen: true);
                EchoObject rootEcho = EchoObject.ReadFromBinary(reader);
                tempScene = Serializer.Deserialize<Scene>(rootEcho);
                if (tempScene == null) continue;

                report.Stripping.ProcessedSceneCount++;
                var (strippedGos, strippedComps) = StripEditorOnlyInPlace(tempScene);
                report.Stripping.StrippedEditorOnlyGameObjects += strippedGos;
                report.Stripping.StrippedEditorOnlyComponents += strippedComps;

                BuildCallbackDispatcher.RunProcessScene(tempScene, report, cancellation);

                EchoObject processedEcho = Serializer.Serialize(tempScene);
                using var writeStream = new MemoryStream(originalBytes.Length);
                using (var writer = new BinaryWriter(writeStream, Encoding.UTF8, leaveOpen: true))
                    processedEcho.WriteToBinary(writer);
                payloadOverrides[guid] = writeStream.ToArray();
            }
            catch (BuildFailedException)
            {
                throw;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                report.AddMessage(BuildMessageSeverity.Warning,
                    $"Scene build processing skipped for '{relPath}': {ex.Message}");
            }
            finally
            {
                tempScene?.Dispose();
            }
        }
    }
}
