using System;
using System.Collections.Generic;

using XEngine.Echo;
using XEngine.Runtime;
using XEngine.Runtime.MeshFeatures;
using XEngine.Runtime.Resources;
using XEngine.Runtime.VirtualGeometry;

namespace XEngine.Editor.Importers;

/// <summary>
/// Bridge between the runtime <see cref="MeshFeatureRegistry"/> and the editor
/// <see cref="ImportContext"/>. Walks every registered feature spec, asks it to
/// generate a feature for the mesh, and registers the result as a read-only sub-asset.
/// </summary>
public static class MeshFeatureImporter
{
    /// <summary>
    /// Generate every enabled feature for the mesh and attach them as sub-assets.
    /// Sub-asset names are <c>{meshName}_{featureKey}</c> for deterministic GUIDs
    /// across reimports.
    /// </summary>
    public static void GenerateAll(Mesh mesh, EchoObject? settings, ImportContext ctx)
        => Generate(mesh, settings, ctx, null, allowVirtualGeometry: true);

    internal static VirtualGeometryData? Generate(Mesh mesh, EchoObject? settings, ImportContext ctx,
        HashSet<string>? modelIds, bool allowVirtualGeometry)
    {
        VirtualGeometryData? geometry = null;
        foreach (var spec in MeshFeatureRegistry.Specs)
        {
            if (spec.FeatureType == typeof(VirtualGeometryData) && !allowVirtualGeometry) continue;
            EngineObject? feature;
            try
            {
                feature = spec.TryGenerate(mesh, settings);
            }
            catch (Exception ex)
            {
                Debug.LogError($"Mesh feature '{spec.Key}' generation failed for {mesh.Name}: {ex.Message}");
                continue;
            }

            if (feature == null) continue;

            string meshName = string.IsNullOrEmpty(mesh.Name) ? "Mesh" : mesh.Name;
            string displayName = $"{meshName}_{spec.Key}";
            string id = displayName;
            if (modelIds != null)
            {
                // A mesh is a sibling of its features in an imported model. Authored mesh
                // names can repeat or even match the name of another mesh's feature.
                string preferred = $"{ctx.GetStableSourceId(mesh)}_{spec.Key}";
                id = preferred;
                int suffix = 1;
                while (!modelIds.Add(id)) id = $"{preferred}_{suffix++}";
            }
            ctx.AddSubAsset(id, displayName, feature);
            if (feature is VirtualGeometryData baked) geometry = baked;
        }
        return geometry;
    }
}
