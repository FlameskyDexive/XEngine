// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using XEngine.Ai.Protocol;
using XEngine.Echo;
using XEngine.Editor.Projects;
using XEngine.Runtime.Resources;

namespace XEngine.Editor.AssetsDatabase;

/// <summary>Result of materializing one or more FBX/glTF-backed <see cref="ModelPrefabRecipe"/> entries.</summary>
public sealed record ModelPrefabMaterializeItem(
    string OutputPrefabRelPath,
    string PrefabGuid,
    bool Succeeded,
    int MaterialOverridesApplied,
    bool AnimatorAttached,
    string? Error);

public sealed record ModelPrefabMaterializeResult(
    bool Succeeded,
    int MaterializedCount,
    int FailedCount,
    IReadOnlyList<ModelPrefabMaterializeItem> Items,
    string? Error);

/// <summary>
/// Materializes authoritative native <c>.prefab</c> files from imported model assets
/// (<see cref="PrefabAsset"/> produced by <c>EditorModelImporter</c>) using
/// <see cref="ModelPrefabRecipe"/> specifications emitted by <c>unity-convert-prefabs</c>.
/// Operates directly on the cloned Echo <see cref="PrefabAsset.GameObjectData"/> tree so Clay's
/// bone hierarchy, <c>SkinnedMeshRenderer</c> bind poses, and internal <c>$ref</c> identities stay
/// 100% intact headlessly or inside a live editor.
/// </summary>
public static class ModelPrefabMaterializer
{
    private const string RuntimeAssembly = "XEngine.Runtime, Version=1.0.0.0, Culture=neutral, PublicKeyToken=null";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
    };

    private sealed class RecipesEnvelope
    {
        public List<ModelPrefabRecipe>? Recipes { get; set; }
    }

    public static ModelPrefabMaterializeResult MaterializeFromFile(
        EditorAssetBackend db,
        string projectRoot,
        string recipesJsonPath,
        bool refreshDatabase = true)
    {
        if (db is null)
            return new ModelPrefabMaterializeResult(false, 0, 0, Array.Empty<ModelPrefabMaterializeItem>(), "EditorAssetBackend is not available.");

        string absRecipes = Path.IsPathRooted(recipesJsonPath)
            ? recipesJsonPath
            : Path.Combine(projectRoot, recipesJsonPath);
        if (!File.Exists(absRecipes))
            return new ModelPrefabMaterializeResult(false, 0, 0, Array.Empty<ModelPrefabMaterializeItem>(), $"Recipes file not found: '{absRecipes}'.");

        List<ModelPrefabRecipe> recipes;
        try
        {
            string raw = File.ReadAllText(absRecipes);
            if (raw.TrimStart().StartsWith('['))
                recipes = JsonSerializer.Deserialize<List<ModelPrefabRecipe>>(raw, JsonOptions) ?? new();
            else
                recipes = JsonSerializer.Deserialize<RecipesEnvelope>(raw, JsonOptions)?.Recipes ?? new();
        }
        catch (Exception ex)
        {
            return new ModelPrefabMaterializeResult(false, 0, 0, Array.Empty<ModelPrefabMaterializeItem>(), $"Failed to parse recipes JSON: {ex.Message}");
        }

        return MaterializeBatch(db, projectRoot, recipes, refreshDatabase);
    }

    public static ModelPrefabMaterializeResult MaterializeBatch(
        EditorAssetBackend db,
        string projectRoot,
        IReadOnlyList<ModelPrefabRecipe> recipes,
        bool refreshDatabase = true)
    {
        if (db is null)
            return new ModelPrefabMaterializeResult(false, 0, 0, Array.Empty<ModelPrefabMaterializeItem>(), "EditorAssetBackend is not available.");

        var items = new List<ModelPrefabMaterializeItem>(recipes.Count);
        int ok = 0, fail = 0;

        Dictionary<string, UnityGuidMapEntry>? guidMap = TryLoadGuidMap(projectRoot);
        bool guidMapDirty = false;

        foreach (ModelPrefabRecipe recipe in recipes)
        {
            ModelPrefabMaterializeItem item = MaterializeOne(db, projectRoot, recipe);
            items.Add(item);
            if (item.Succeeded)
            {
                ok++;
                if (guidMap is not null && !string.IsNullOrWhiteSpace(recipe.SourceUnityGuid))
                {
                    guidMap[recipe.SourceUnityGuid.ToLowerInvariant()] = new UnityGuidMapEntry(
                        recipe.SourceUnityGuid.ToLowerInvariant(),
                        recipe.SourcePrefabRelPath,
                        recipe.OutputPrefabRelPath,
                        item.PrefabGuid,
                        "Prefab",
                        "PrefabImporter");
                    guidMapDirty = true;
                }
            }
            else
            {
                fail++;
            }
        }

        if (guidMapDirty && guidMap is not null)
            TrySaveGuidMap(projectRoot, guidMap);

        if (refreshDatabase && ok > 0)
            db.RefreshAll();

        return new ModelPrefabMaterializeResult(fail == 0, ok, fail, items, fail == 0 ? null : $"{fail} recipe(s) failed.");
    }

    public static ModelPrefabMaterializeItem MaterializeOne(
        EditorAssetBackend db,
        string projectRoot,
        ModelPrefabRecipe recipe)
    {
        try
        {
            if (!Guid.TryParse(recipe.ModelXEngineGuid, out Guid modelGuid) || modelGuid == Guid.Empty)
                return new ModelPrefabMaterializeItem(recipe.OutputPrefabRelPath, "", false, 0, false, $"Invalid ModelXEngineGuid '{recipe.ModelXEngineGuid}'.");

            if (db.Get(modelGuid) is not PrefabAsset modelPrefab || modelPrefab.GameObjectData is null)
                return new ModelPrefabMaterializeItem(recipe.OutputPrefabRelPath, "", false, 0, false, $"Model '{recipe.ModelRelPath}' ({modelGuid:N}) did not resolve to an imported PrefabAsset.");

            EchoObject rootGo = modelPrefab.GameObjectData.Clone();

            int overridesApplied = ApplyMaterialOverrides(rootGo, recipe.MaterialOverrides);
            bool animatorAttached = ApplyAnimator(rootGo, recipe.AnimatorControllerGuid, recipe.ApplyRootMotion);
            ApplyExtraComponents(rootGo, recipe.ExtraComponents);
            ApplyChildAnchors(rootGo, recipe.ChildAnchors);

            string rel = recipe.OutputPrefabRelPath.Replace('\\', '/').TrimStart('/');
            if (!rel.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase))
                rel = "Assets/" + rel;
            string destAbs = Path.Combine(projectRoot, rel.Replace('/', Path.DirectorySeparatorChar));
            string destMetaAbs = destAbs + ".meta";

            // Follow XEngine's standard GUID strategy: preserve existing .meta GUID on overwrite, mint new GUID otherwise.
            string prefabGuid = ResolveOrMintGuid(destMetaAbs);

            Directory.CreateDirectory(Path.GetDirectoryName(destAbs)!);
            WriteAtomic(destAbs, rootGo.WriteToString());
            WriteMetaAtomic(destMetaAbs, prefabGuid);

            return new ModelPrefabMaterializeItem(rel, prefabGuid, true, overridesApplied, animatorAttached, null);
        }
        catch (Exception ex)
        {
            return new ModelPrefabMaterializeItem(recipe.OutputPrefabRelPath, "", false, 0, false, ex.Message);
        }
    }

    private static int ApplyMaterialOverrides(EchoObject rootGo, IReadOnlyList<ModelPrefabMaterialOverride>? overrides)
    {
        if (overrides is not { Count: > 0 }) return 0;
        var byName = new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (ModelPrefabMaterialOverride ov in overrides)
        {
            if (!string.IsNullOrWhiteSpace(ov.NodeName) && ov.MaterialGuids is { Count: > 0 })
                byName[ov.NodeName] = ov.MaterialGuids;
        }
        if (byName.Count == 0) return 0;

        int applied = 0;
        WalkGameObjects(rootGo, go =>
        {
            string name = go.TryGet("Name", out EchoObject? n) && n!.TagType == EchoType.String ? n.StringValue : "";
            if (!byName.TryGetValue(name, out IReadOnlyList<string>? matGuids)) return;
            if (!go.TryGet("Components", out EchoObject? comps) || comps!.TagType != EchoType.List) return;

            foreach (EchoObject comp in comps.List)
            {
                string t = comp.TryGet("$type", out EchoObject? ts) && ts!.TagType == EchoType.String ? ts.StringValue : "";
                if (!t.Contains("SkinnedMeshRenderer", StringComparison.Ordinal)
                    && !t.Contains("MeshRenderer", StringComparison.Ordinal))
                    continue;

                EchoObject matList = EchoObject.NewList();
                foreach (string mg in matGuids)
                {
                    EchoObject r = EchoObject.NewCompound();
                    r["AssetID"] = new EchoObject(mg);
                    matList.ListAdd(r);
                }
                comp["Materials"] = matList;
                applied++;
            }
        });
        return applied;
    }

    private static bool ApplyAnimator(EchoObject rootGo, string? controllerGuid, bool applyRootMotion)
    {
        if (string.IsNullOrWhiteSpace(controllerGuid) && !applyRootMotion) return false;
        if (!rootGo.TryGet("Components", out EchoObject? comps) || comps!.TagType != EchoType.List)
        {
            comps = EchoObject.NewList();
            rootGo["Components"] = comps;
        }

        EchoObject? animator = comps.List.FirstOrDefault(c =>
            c.TryGet("$type", out EchoObject? t) && t!.TagType == EchoType.String
            && t.StringValue.Contains("XEngine.Runtime.Animator", StringComparison.Ordinal));

        if (animator is null)
        {
            animator = MakeComponentNode($"XEngine.Runtime.Animator, {RuntimeAssembly}");
            comps.ListAdd(animator);
        }

        if (!string.IsNullOrWhiteSpace(controllerGuid))
        {
            EchoObject ctrlRef = EchoObject.NewCompound();
            ctrlRef["AssetID"] = new EchoObject(controllerGuid);
            animator["Controller"] = ctrlRef;
        }
        animator["ApplyRootMotion"] = new EchoObject(applyRootMotion);
        return true;
    }

    private static void ApplyExtraComponents(EchoObject rootGo, IReadOnlyList<ModelPrefabExtraComponent>? extras)
    {
        if (extras is not { Count: > 0 }) return;
        if (!rootGo.TryGet("Components", out EchoObject? comps) || comps!.TagType != EchoType.List)
        {
            comps = EchoObject.NewList();
            rootGo["Components"] = comps;
        }

        foreach (ModelPrefabExtraComponent extra in extras)
        {
            string fullType = extra.TypeName.Contains(',', StringComparison.Ordinal)
                ? extra.TypeName
                : $"XEngine.Runtime.{extra.TypeName}, {RuntimeAssembly}";
            EchoObject node = MakeComponentNode(fullType);
            if (extra.Fields is not null)
            {
                foreach (KeyValuePair<string, string> kv in extra.Fields)
                {
                    if (float.TryParse(kv.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out float fv))
                        node[kv.Key] = new EchoObject(fv);
                    else if (bool.TryParse(kv.Value, out bool bv))
                        node[kv.Key] = new EchoObject(bv);
                    else
                        node[kv.Key] = new EchoObject(kv.Value);
                }
            }
            comps.ListAdd(node);
        }
    }

    private static void ApplyChildAnchors(EchoObject rootGo, IReadOnlyList<ModelPrefabChildAnchor>? anchors)
    {
        if (anchors is not { Count: > 0 }) return;
        foreach (ModelPrefabChildAnchor anchor in anchors)
        {
            EchoObject parent = rootGo;
            if (!string.IsNullOrWhiteSpace(anchor.ParentNodeName))
            {
                EchoObject? found = null;
                WalkGameObjects(rootGo, g =>
                {
                    if (found is null && g.TryGet("Name", out EchoObject? n) && n!.TagType == EchoType.String
                        && string.Equals(n.StringValue, anchor.ParentNodeName, StringComparison.OrdinalIgnoreCase))
                        found = g;
                });
                if (found is not null) parent = found;
            }

            if (!parent.TryGet("Children", out EchoObject? ch) || ch!.TagType != EchoType.List)
            {
                ch = EchoObject.NewList();
                parent["Children"] = ch;
            }

            EchoObject go = EchoObject.NewCompound();
            go["$type"] = new EchoObject($"XEngine.Runtime.GameObject, {RuntimeAssembly}");
            go["Name"] = new EchoObject(anchor.Name);
            go["AssetPath"] = new EchoObject("");
            go["Identifier"] = new EchoObject(Guid.NewGuid().ToString());
            go["Static"] = new EchoObject((byte)0);
            go["Enabled"] = new EchoObject((byte)1);
            go["EnabledInHierarchy"] = new EchoObject((byte)1);
            go["TagIndex"] = new EchoObject(0);
            go["LayerIndex"] = new EchoObject(0);
            go["HideFlags"] = new EchoObject(0);

            EchoObject tr = EchoObject.NewCompound();
            tr["$type"] = new EchoObject($"XEngine.Vector.Transform, {RuntimeAssembly}");
            tr["_localPosition"] = MakeVec3(anchor.LocalPosition, 0f);
            tr["_localRotation"] = MakeQuat(anchor.LocalRotation);
            tr["_localScale"] = MakeVec3(anchor.LocalScale, 1f);
            go["Transform"] = tr;
            go["Components"] = EchoObject.NewList();
            go["Children"] = EchoObject.NewList();
            ch.ListAdd(go);
        }
    }

    private static EchoObject MakeComponentNode(string fullType)
    {
        EchoObject c = EchoObject.NewCompound();
        c["$type"] = new EchoObject(fullType);
        c["_identifier"] = MakeGuidTag(Guid.NewGuid().ToString());
        c["_enabled"] = new EchoObject(true);
        c["_enabledInHierarchy"] = new EchoObject(true);
        c["HideFlags"] = new EchoObject(0L);
        c["AssetPath"] = new EchoObject("");
        c["AssetID"] = MakeGuidTag(Guid.Empty.ToString());
        c["Name"] = new EchoObject("");
        return c;
    }

    private static EchoObject MakeGuidTag(string guid)
    {
        EchoObject g = EchoObject.NewCompound();
        g["$t"] = new EchoObject("g");
        g["$v"] = new EchoObject(guid);
        return g;
    }

    private static EchoObject MakeVec3(float[]? vals, float def)
    {
        EchoObject v = EchoObject.NewCompound();
        v["X"] = new EchoObject(vals is { Length: >= 1 } ? vals[0] : def);
        v["Y"] = new EchoObject(vals is { Length: >= 2 } ? vals[1] : def);
        v["Z"] = new EchoObject(vals is { Length: >= 3 } ? vals[2] : def);
        return v;
    }

    private static EchoObject MakeQuat(float[]? vals)
    {
        EchoObject q = EchoObject.NewCompound();
        q["X"] = new EchoObject(vals is { Length: >= 1 } ? vals[0] : 0f);
        q["Y"] = new EchoObject(vals is { Length: >= 2 } ? vals[1] : 0f);
        q["Z"] = new EchoObject(vals is { Length: >= 3 } ? vals[2] : 0f);
        q["W"] = new EchoObject(vals is { Length: >= 4 } ? vals[3] : 1f);
        return q;
    }

    private static void WalkGameObjects(EchoObject go, Action<EchoObject> visitor)
    {
        visitor(go);
        if (go.TryGet("Children", out EchoObject? ch) && ch!.TagType == EchoType.List)
        {
            foreach (EchoObject child in ch.List)
                WalkGameObjects(child, visitor);
        }
    }

    private static string ResolveOrMintGuid(string metaPath)
    {
        if (File.Exists(metaPath))
        {
            try
            {
                EchoObject meta = EchoObject.ReadFromString(File.ReadAllText(metaPath));
                if (meta.TryGet("guid", out EchoObject? g) && g!.TagType == EchoType.String && !string.IsNullOrWhiteSpace(g.StringValue))
                    return g.StringValue;
            }
            catch { /* mint new */ }
        }
        return Guid.NewGuid().ToString("N");
    }

    private static void WriteMetaAtomic(string metaPath, string guid)
    {
        EchoObject meta = EchoObject.NewCompound();
        meta["guid"] = new EchoObject(guid);
        meta["importer"] = new EchoObject("PrefabImporter");
        meta["importerVersion"] = new EchoObject(1);
        WriteAtomic(metaPath, meta.WriteToString());
    }

    private static void WriteAtomic(string path, string content)
    {
        string tmp = path + ".tmp";
        File.WriteAllText(tmp, content);
        File.Move(tmp, path, overwrite: true);
    }

    private static Dictionary<string, UnityGuidMapEntry>? TryLoadGuidMap(string projectRoot)
    {
        string path = Path.Combine(projectRoot, ".xengine", "migration", "unity-guid-map.json");
        if (!File.Exists(path)) return null;
        try
        {
            var dict = JsonSerializer.Deserialize<Dictionary<string, UnityGuidMapEntry>>(File.ReadAllText(path), JsonOptions);
            return dict is not null
                ? new Dictionary<string, UnityGuidMapEntry>(dict, StringComparer.OrdinalIgnoreCase)
                : null;
        }
        catch { return null; }
    }

    private static void TrySaveGuidMap(string projectRoot, Dictionary<string, UnityGuidMapEntry> map)
    {
        string path = Path.Combine(projectRoot, ".xengine", "migration", "unity-guid-map.json");
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            WriteAtomic(path, JsonSerializer.Serialize(map, JsonOptions));
        }
        catch { /* best effort */ }
    }
}
