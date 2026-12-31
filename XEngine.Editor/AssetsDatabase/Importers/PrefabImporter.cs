using System;
using System.Collections.Generic;
using System.IO;

using XEngine.Echo;
using XEngine.Editor.Prefabs;
using XEngine.Runtime;
using XEngine.Runtime.Resources;

namespace XEngine.Editor.Importers;

/// <summary>
/// Imports .prefab files — both regular serialized GameObject hierarchies and sparse Prefab Variants
/// (<c>"$prefabFormat": "variant"</c>). For variants, the base prefab chain (including Model Prefabs
/// and nested variant chains) is resolved and baked into <see cref="PrefabAsset.GameObjectData"/> at
/// import time so runtime instantiation carries zero variant-resolution overhead.
/// </summary>
[ImporterFor(".prefab")]
public class PrefabImporter : AssetImporter
{
    // 2: record the media files of inline VideoClips as dependencies.
    // 3: support sparse Prefab Variants ("$prefabFormat": "variant") baked against their base chain.
    public override int Version => 3;

    public override bool Import(ImportContext ctx)
    {
        try
        {
            string text = File.ReadAllText(ctx.AbsolutePath);
            var goEcho = EchoObject.ReadFromString(text);

            var dependencies = new HashSet<Guid>();
            ImportHelper.CollectAssetDependencies(goEcho, dependencies);

            if (PrefabVariantCodec.IsVariantEcho(goEcho))
                return ImportVariant(ctx, goEcho, dependencies);

            var prefab = new PrefabAsset();
            prefab.GameObjectData = goEcho;

            ctx.SetMainAsset(prefab);
            foreach (var dep in dependencies)
                ctx.AddDependency(dep);
        }
        catch (Exception ex)
        {
            Debug.LogError($"Failed to import prefab: {ctx.AbsolutePath}\n{ex.Message}");
            return false;
        }
        return true;
    }

    private static bool ImportVariant(ImportContext ctx, EchoObject variantEcho, HashSet<Guid> rawDependencies)
    {
        PrefabVariantData variantData = PrefabVariantCodec.ReadVariantData(variantEcho);
        if (variantData.BasePrefabAssetId == Guid.Empty)
            return ctx.Fail($"Prefab variant '{ctx.AbsolutePath}' is missing a valid BasePrefabAssetId.");

        var visited = new HashSet<Guid>();
        if (ctx.AssetGuid != Guid.Empty)
            visited.Add(ctx.AssetGuid);

        ctx.AddDependency(variantData.BasePrefabAssetId, "PrefabVariantBase");
        foreach (Guid dep in rawDependencies)
            ctx.AddDependency(dep);

        if (!PrefabVariantCodec.ResolvePrefabTree(
                variantData.BasePrefabAssetId,
                visited,
                (depGuid, role) => ctx.AddDependency(depGuid, role),
                out GameObject? resolvedTree,
                out string? resolveError)
            || resolvedTree == null)
        {
            return ctx.Fail(resolveError ?? $"Failed to resolve base prefab {variantData.BasePrefabAssetId} for variant '{ctx.AbsolutePath}'.");
        }

        try
        {
            PrefabVariantCodec.ApplyVariantDataToTree(resolvedTree, variantData);

            var serCtx = ImportHelper.CreateTrackingContext();
            EchoObject? bakedEcho = Serializer.Serialize(typeof(object), resolvedTree, serCtx);
            if (bakedEcho == null)
                return ctx.Fail($"Failed to serialize baked prefab variant '{ctx.AbsolutePath}'.");

            foreach (var dep in serCtx.Dependencies)
                ctx.AddDependency(dep.Guid, dep.Role);

            var bakedDeps = new HashSet<Guid>();
            ImportHelper.CollectAssetDependencies(bakedEcho, bakedDeps);
            foreach (Guid dep in bakedDeps)
                ctx.AddDependency(dep);

            var prefab = new PrefabAsset
            {
                InstanceType = PrefabInstanceType.Variant,
                BasePrefabAssetId = variantData.BasePrefabAssetId,
                VariantDataEcho = variantEcho.WriteToString(),
                VariantData = variantData,
                GameObjectData = bakedEcho,
            };
            ctx.SetMainAsset(prefab);
            return true;
        }
        finally
        {
            resolvedTree.Dispose();
        }
    }
}
