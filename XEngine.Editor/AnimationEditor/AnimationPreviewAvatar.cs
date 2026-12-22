// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.IO;

using XEngine.Animation;
using XEngine.Echo;
using XEngine.Editor.GUI;
using XEngine.Editor.Theming;
using XEngine.Runtime;
using XEngine.Runtime.Resources;
using XEngine.Vector;

namespace XEngine.Editor.AnimationEditor;

/// <summary>
/// Resolves the Inspector animation-preview avatar and builds a debug-skeleton fallback
/// from clip bone paths when no Model/Prefab is available (M17b).
/// </summary>
public static class AnimationPreviewAvatar
{
    private readonly record struct AutoAvatarCacheEntry(int DbEntryCount, Guid ResolvedAvatarGuid);
    private readonly record struct PrefabSkeletonInfo(bool HasSkinnedMesh, bool HasAnyMesh, HashSet<string> Names, HashSet<string> Paths);

    private static readonly Dictionary<Guid, AutoAvatarCacheEntry> s_autoAvatarCache = new();
    private static readonly Dictionary<Guid, (long Ticks, PrefabSkeletonInfo Info)> s_prefabSkeletonCache = new();

    public static void ClearAutoAvatarCache()
    {
        s_autoAvatarCache.Clear();
        s_prefabSkeletonCache.Clear();
    }

    public static bool IsPreviewable(EngineObject? asset)
    {
        if (asset is Mesh or Material or PrefabAsset or Texture2D
            or AnimationClip or XEngine.Animation.AnimatorController
            or XEngine.Animation.BlendTree or XEngine.Animation.AvatarMask)
            return true;
        return asset != null && asset.GetType().Name == "TimelineAsset";
    }

    public static bool IsAnimationPreview(EngineObject? asset)
        => asset is AnimationClip or XEngine.Animation.AnimatorController
            or XEngine.Animation.BlendTree or XEngine.Animation.AvatarMask
            || (asset != null && asset.GetType().Name == "TimelineAsset");

    public static EngineObject? ResolveAvatar(Guid previewAssetGuid)
        => ResolveAvatar(previewAssetGuid, out _);

    public static EngineObject? ResolveAvatar(Guid previewAssetGuid, out bool isCustom)
    {
        isCustom = false;
        // A user-selected model must also override an embedded clip's source model.
        // Auto (or an unavailable custom model) falls back to that source below.
        if (Guid.TryParse(EditorSettings.Instance.LastAnimationPreviewAvatarGuid, out Guid last)
            && last != Guid.Empty)
        {
            EngineObject? loaded = AssetDatabase.Get(last);
            if (loaded is PrefabAsset)
            {
                isCustom = true;
                return loaded;
            }
        }

        var db = EditorAssetBackend.Instance;
        if (db == null || previewAssetGuid == Guid.Empty)
            return null;

        if (db.TryGetParentGuid(previewAssetGuid, out Guid parentGuid))
        {
            EngineObject? parent = AssetDatabase.Get(parentGuid);
            if (parent is PrefabAsset parentPrefab)
            {
                // Embedded clip inside a model FBX with meshes uses that source model directly.
                // Animation-only FBXs (e.g. Anbi@Idle.FBX with skeleton but no mesh) search for
                // a compatible renderable rigged model before falling back to the bare parent.
                var parentInfo = GetPrefabSkeletonInfo(parentGuid, parentPrefab, db.GetEntry(parentGuid)?.LastModifiedTicks ?? 0L);
                if (parentInfo.HasAnyMesh)
                    return parentPrefab;

                EngineObject? matchedForAnimOnlyFbx = ResolveCompatibleRenderableAvatar(db, previewAssetGuid, db.GetEntry(parentGuid)?.Path ?? "");
                if (matchedForAnimOnlyFbx is PrefabAsset)
                    return matchedForAnimOnlyFbx;

                return parentPrefab;
            }
        }

        // Standalone .anim / .controller / .blendtree registered in the AssetDatabase (INSP-19):
        // resolve a compatible rigged PrefabAsset in the same folder or project so standalone
        // clips preview on their character instead of an empty drop prompt or white fallback.
        AssetEntry? entry = db.GetEntry(previewAssetGuid);
        if (entry == null)
            return null;

        return ResolveCompatibleRenderableAvatar(db, previewAssetGuid, entry.Path);
    }

    private static EngineObject? ResolveCompatibleRenderableAvatar(EditorAssetBackend db, Guid previewAssetGuid, string sourcePath)
    {
        int dbCount = 0;
        foreach (AssetEntry _ in db.GetAllEntries()) dbCount++;

        if (s_autoAvatarCache.TryGetValue(previewAssetGuid, out AutoAvatarCacheEntry cached)
            && cached.DbEntryCount == dbCount)
        {
            if (cached.ResolvedAvatarGuid == Guid.Empty)
                return null;
            EngineObject? cachedAvatar = AssetDatabase.Get(cached.ResolvedAvatarGuid);
            if (cachedAvatar is PrefabAsset { IsDisposed: false })
                return cachedAvatar;
            s_autoAvatarCache.Remove(previewAssetGuid);
        }

        AnimationClip? clip = ExtractClipForMatching(AssetDatabase.Get(previewAssetGuid));
        if (clip == null || clip.Bones.Count == 0)
        {
            s_autoAvatarCache[previewAssetGuid] = new AutoAvatarCacheEntry(dbCount, Guid.Empty);
            return null;
        }

        var clipPaths = new HashSet<string>(StringComparer.Ordinal);
        var clipLeafNames = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < clip.Bones.Count; i++)
        {
            string bonePath = clip.Bones[i].BoneName ?? "";
            if (string.IsNullOrEmpty(bonePath)) continue;
            clipPaths.Add(bonePath);
            int slash = bonePath.LastIndexOf('/');
            string leaf = slash >= 0 ? bonePath[(slash + 1)..] : bonePath;
            if (!string.IsNullOrEmpty(leaf))
                clipLeafNames.Add(leaf);
        }

        if (clipLeafNames.Count == 0)
        {
            s_autoAvatarCache[previewAssetGuid] = new AutoAvatarCacheEntry(dbCount, Guid.Empty);
            return null;
        }

        string normalizedSource = sourcePath.Replace('\\', '/');
        string sourceDir = Path.GetDirectoryName(normalizedSource)?.Replace('\\', '/') ?? "";
        string sourcePrefix = ExtractStemPrefix(Path.GetFileNameWithoutExtension(normalizedSource));

        Guid bestGuid = Guid.Empty;
        long bestScore = 0;
        string bestPath = "";
        int minRequiredMatches = clipLeafNames.Count == 1 ? 1 : 2;

        foreach (AssetEntry candidate in db.GetAllEntries())
        {
            if (candidate.Guid == previewAssetGuid || candidate.MainAssetType != typeof(PrefabAsset))
                continue;
            if (AssetDatabase.Get(candidate.Guid) is not PrefabAsset prefab || prefab.IsDisposed || prefab.GameObjectData == null)
                continue;

            PrefabSkeletonInfo info = GetPrefabSkeletonInfo(candidate.Guid, prefab, candidate.LastModifiedTicks);
            if (!info.HasAnyMesh || info.Names.Count == 0)
                continue;

            int pathMatches = 0;
            foreach (string p in clipPaths)
            {
                if (info.Paths.Contains(p)) pathMatches++;
            }

            int nameMatches = 0;
            foreach (string leaf in clipLeafNames)
            {
                if (info.Names.Contains(leaf)) nameMatches++;
            }

            int effectiveMatches = Math.Max(pathMatches, nameMatches);
            if (effectiveMatches < minRequiredMatches)
                continue;

            float ratio = (float)effectiveMatches / clipLeafNames.Count;
            if (effectiveMatches < 3 && ratio < 0.25f)
                continue;

            string candidateNorm = candidate.Path.Replace('\\', '/');
            string candidateDir = Path.GetDirectoryName(candidateNorm)?.Replace('\\', '/') ?? "";
            string candidateStem = Path.GetFileNameWithoutExtension(candidateNorm);

            long score = (long)pathMatches * 1000L + (long)nameMatches * 250L;
            if (info.HasSkinnedMesh) score += 50_000L;
            if (string.Equals(sourceDir, candidateDir, StringComparison.OrdinalIgnoreCase)) score += 10_000L;
            if (!string.IsNullOrEmpty(sourcePrefix)
                && (candidateStem.Equals(sourcePrefix, StringComparison.OrdinalIgnoreCase)
                    || candidateStem.StartsWith(sourcePrefix, StringComparison.OrdinalIgnoreCase)))
                score += 5_000L;
            if (!candidateStem.Contains('@'))
                score += 500L;

            bool isBetter = score > bestScore
                || (score == bestScore && bestGuid != Guid.Empty
                    && (candidateStem.Length < Path.GetFileNameWithoutExtension(bestPath).Length
                        || (candidateStem.Length == Path.GetFileNameWithoutExtension(bestPath).Length
                            && string.Compare(candidateNorm, bestPath, StringComparison.OrdinalIgnoreCase) < 0)));

            if (isBetter)
            {
                bestScore = score;
                bestGuid = candidate.Guid;
                bestPath = candidateNorm;
            }
        }

        s_autoAvatarCache[previewAssetGuid] = new AutoAvatarCacheEntry(dbCount, bestGuid);
        return bestGuid != Guid.Empty ? AssetDatabase.Get(bestGuid) : null;
    }

    private static string ExtractStemPrefix(string stem)
    {
        if (string.IsNullOrEmpty(stem)) return "";
        int at = stem.IndexOf('@');
        if (at > 0) return stem[..at];
        int underscore = stem.IndexOf('_');
        if (underscore > 0) return stem[..underscore];
        return stem;
    }

    private static AnimationClip? ExtractClipForMatching(EngineObject? asset)
    {
        switch (asset)
        {
            case AnimationClip clip:
                return clip;
            case AnimatorController controller:
                for (int i = 0; i < controller.States.Count; i++)
                {
                    if (controller.States[i].Motion.Res is { } c) return c;
                    if (controller.States[i].BlendTree?.Res is { Children.Count: > 0 } bt && bt.Children[0].Clip.Res is { } bcc)
                        return bcc;
                }
                for (int l = 0; l < controller.Layers.Count; l++)
                {
                    var states = controller.Layers[l].Root?.States ?? controller.Layers[l].States;
                    for (int i = 0; i < states.Count; i++)
                    {
                        if (states[i].Motion.Res is { } c) return c;
                    }
                }
                return null;
            case BlendTree tree:
                return tree.Children.Count > 0 ? tree.Children[0].Clip.Res : null;
            default:
                return null;
        }
    }

    private static PrefabSkeletonInfo GetPrefabSkeletonInfo(Guid guid, PrefabAsset prefab, long ticks)
    {
        if (guid != Guid.Empty && s_prefabSkeletonCache.TryGetValue(guid, out var cached) && cached.Ticks == ticks)
            return cached.Info;

        bool hasSkinned = false;
        bool hasAnyMesh = false;
        var names = new HashSet<string>(StringComparer.Ordinal);
        var paths = new HashSet<string>(StringComparer.Ordinal);

        if (prefab.GameObjectData != null)
            ScanPrefabNode(prefab.GameObjectData, parentPath: "", isRoot: true, ref hasSkinned, ref hasAnyMesh, names, paths);

        var info = new PrefabSkeletonInfo(hasSkinned, hasAnyMesh, names, paths);
        if (guid != Guid.Empty)
            s_prefabSkeletonCache[guid] = (ticks, info);
        return info;
    }

    private static void ScanPrefabNode(
        EchoObject node,
        string parentPath,
        bool isRoot,
        ref bool hasSkinned,
        ref bool hasAnyMesh,
        HashSet<string> names,
        HashSet<string> paths)
    {
        EchoObject payload = node.TryGet("$value", out EchoObject? unwrapped) && unwrapped != null ? unwrapped : node;
        string name = payload.Get("Name")?.StringValue ?? "";
        string currentPath = isRoot ? "" : (string.IsNullOrEmpty(parentPath) ? name : $"{parentPath}/{name}");

        if (!string.IsNullOrEmpty(name))
            names.Add(name);
        if (!string.IsNullOrEmpty(currentPath))
            paths.Add(currentPath);

        if (payload.Get("Components") is { List: { } comps })
        {
            for (int i = 0; i < comps.Count; i++)
            {
                string? typeStr = comps[i].Get("$type")?.StringValue;
                if (string.IsNullOrEmpty(typeStr)) continue;
                if (typeStr.Contains("SkinnedMeshRenderer", StringComparison.Ordinal))
                {
                    hasSkinned = true;
                    hasAnyMesh = true;
                }
                else if (typeStr.Contains("MeshRenderer", StringComparison.Ordinal))
                {
                    hasAnyMesh = true;
                }
            }
        }

        if (payload.Get("Children") is { List: { } children })
        {
            for (int i = 0; i < children.Count; i++)
                ScanPrefabNode(children[i], currentPath, isRoot: false, ref hasSkinned, ref hasAnyMesh, names, paths);
        }
    }

    public static void UseAutomaticAvatar()
    {
        EditorSettings.Instance.LastAnimationPreviewAvatarGuid = "";
        EditorSettings.Instance.Save();
    }

    public static void RememberAvatar(EngineObject avatar)
    {
        if (avatar.AssetID == Guid.Empty) return;
        EditorSettings.Instance.LastAnimationPreviewAvatarGuid = avatar.AssetID.ToString("N");
        EditorSettings.Instance.Save();
    }

    internal static bool TryChooseAvatar(object? selected)
    {
        if (selected == null)
        {
            UseAutomaticAvatar();
            return true;
        }
        if (selected is not PrefabAsset model || model.IsDisposed || model.AssetID == Guid.Empty)
            return false;
        RememberAvatar(model);
        return true;
    }

    public static bool TryAcceptDrop(object? payload, out EngineObject? avatar)
    {
        avatar = null;
        if (payload is not AssetDragPayload drag) return false;
        EngineObject? loaded = AssetDatabase.Get(drag.AssetGuid);
        if (loaded is not PrefabAsset) return false;
        avatar = loaded;
        RememberAvatar(loaded);
        return true;
    }

    /// <summary>
    /// Builds an empty GameObject hierarchy whose child names match <paramref name="clip"/> bone
    /// paths, so <see cref="Animator"/> can write TRS. Tiny cubes mark each bone for orbit preview.
    /// </summary>
    public static GameObject BuildSkeletonSubject(AnimationClip clip)
    {
        var root = new GameObject("PreviewSkeleton");
        var nodes = new Dictionary<string, GameObject>(StringComparer.Ordinal) { [""] = root };

        var bones = clip.Bones;
        for (int i = 0; i < bones.Count; i++)
        {
            string path = bones[i].BoneName ?? "";
            if (string.IsNullOrEmpty(path)) continue;
            EnsureBonePath(nodes, path);
        }

        return root;
    }

    private static GameObject EnsureBonePath(Dictionary<string, GameObject> nodes, string path)
    {
        if (nodes.TryGetValue(path, out GameObject? existing))
            return existing;

        int slash = path.LastIndexOf('/');
        string parentPath = slash < 0 ? "" : path[..slash];
        string name = slash < 0 ? path : path[(slash + 1)..];
        GameObject parent = EnsureBonePath(nodes, parentPath);

        var go = new GameObject(name);
        go.SetParent(parent);
        AttachBoneMarker(go);
        nodes[path] = go;
        return go;
    }

    private static Mesh? s_boneMesh;
    private static Material? s_boneMat;

    private static void AttachBoneMarker(GameObject go)
    {
        try
        {
            s_boneMesh ??= Mesh.CreateCube(new Float3(0.04f, 0.04f, 0.04f));
            s_boneMat ??= new Material(Shader.LoadDefault(DefaultShader.Unlit));
            var mr = go.AddComponent<MeshRenderer>();
            mr.Mesh = s_boneMesh;
            mr.Material = s_boneMat;
        }
        catch
        {
            // Headless tests have no GPU shader compiler; hierarchy still animates via Transforms.
        }
    }
}
