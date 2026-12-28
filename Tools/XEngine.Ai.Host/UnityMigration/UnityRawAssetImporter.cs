using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using XEngine.Ai.Protocol;
using XEngine.Data.Provenance;
using XEngine.Echo;
using ChangeProvenance = XEngine.Data.Provenance.ChangeProvenance;

namespace XEngine.Ai.Host.UnityMigration;

/// <summary>
/// Batch copies raw source assets (models, textures, audio, fonts, <c>.inputactions</c>, Spine,
/// raw data) from an opened Unity project into the target XEngine project while preserving XEngine's
/// standard GUID generation strategy (fresh <c>Guid.NewGuid()</c> on first import, preserving the
/// existing <c>.meta</c> GUID on overwrite). Aligns Texture/Model importer settings and persists
/// <c>.xengine/migration/unity-guid-map.json</c> and <c>unity-anim-events.json</c>.
/// </summary>
internal static class UnityRawAssetImporter
{
    private static readonly HashSet<string> TextureExts = new(StringComparer.OrdinalIgnoreCase)
        { ".png", ".jpg", ".jpeg", ".bmp", ".tga", ".psd", ".hdr", ".dds", ".exr" };
    private static readonly HashSet<string> ModelExts = new(StringComparer.OrdinalIgnoreCase)
        { ".fbx", ".glb", ".gltf", ".obj" };
    private static readonly HashSet<string> AudioExts = new(StringComparer.OrdinalIgnoreCase)
        { ".wav", ".mp3", ".ogg", ".flac" };
    private static readonly HashSet<string> FontExts = new(StringComparer.OrdinalIgnoreCase)
        { ".ttf", ".otf" };
    private static readonly HashSet<string> RawDataExts = new(StringComparer.OrdinalIgnoreCase)
        { ".inputactions", ".atlas", ".skel", ".bytes", ".txt", ".json", ".xml", ".csv" };

    // Unity YAML derived assets & code are NEVER raw-copied; they are converted natively in later stages.
    private static readonly HashSet<string> ExcludedExts = new(StringComparer.OrdinalIgnoreCase)
        { ".meta", ".mat", ".controller", ".overridecontroller", ".prefab", ".unity", ".anim", ".asset", ".shader", ".shadergraph", ".hlsl", ".cginc", ".cs", ".asmdef", ".asmref", ".playable" };

    public static async Task<UnityRawImportResult> ImportRawAsync(
        string unityProjectRoot,
        ProjectDescriptor targetProject,
        ChangeJournal journal,
        string destinationRootRel,
        string? includeGlobs,
        string? excludeGlobs,
        string? pathMapJson,
        bool overwrite,
        ChangeProvenance provenance,
        bool dryRun,
        CancellationToken cancellationToken = default)
    {
        string srcRoot = UnityMigrationLedger.RequireUnityProjectRoot(unityProjectRoot);
        string srcAssetsDir = Path.Combine(srcRoot, "Assets");
        string destRelRoot = UnityMigrationLedger.NormalizeRelPath(
            string.IsNullOrWhiteSpace(destinationRootRel) ? "Assets/Migrated" : destinationRootRel).TrimEnd('/');
        if (!destRelRoot.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(destRelRoot, "Assets", StringComparison.OrdinalIgnoreCase))
        {
            destRelRoot = "Assets/" + destRelRoot;
        }

        Dictionary<string, string>? pathMap = UnityMigrationLedger.ParsePathMapJson(pathMapJson);
        Dictionary<string, UnityGuidMapEntry> guidMap = UnityMigrationLedger.LoadGuidMap(targetProject.ProjectRoot);
        var animEvents = new Dictionary<string, Dictionary<string, UnityClipMetaEntry>>(StringComparer.OrdinalIgnoreCase);
        var legacyFbxList = new List<UnityLegacyFbxEntry>();
        var warnings = new List<string>();

        int copied = 0, skipped = 0, texturesAligned = 0, spritesSliced = 0, modelsAligned = 0, clipsWithEvents = 0;

        foreach (string srcFile in Directory.EnumerateFiles(srcAssetsDir, "*", SearchOption.AllDirectories))
        {
            cancellationToken.ThrowIfCancellationRequested();
            string ext = Path.GetExtension(srcFile).ToLowerInvariant();
            if (ExcludedExts.Contains(ext)) continue;

            string kind = ClassifyRawKind(ext);
            if (kind is null) continue;

            string srcRel = Path.GetRelativePath(srcAssetsDir, srcFile).Replace('\\', '/');
            if (!UnityMigrationLedger.MatchesFilters(srcRel, includeGlobs, excludeGlobs))
            {
                skipped++;
                continue;
            }

            string mappedRel = UnityMigrationLedger.ApplyPathMap(srcRel, pathMap);
            string destRel = destRelRoot.Equals("Assets", StringComparison.OrdinalIgnoreCase)
                ? "Assets/" + mappedRel
                : $"{destRelRoot}/{mappedRel}";
            string destAbs = targetProject.ResolveAssetPath(destRel);
            string destMetaAbs = destAbs + ".meta";

            bool destExists = File.Exists(destAbs);
            if (destExists && !overwrite)
            {
                // Still record existing target asset in the GUID map so downstream converters resolve it.
                string? existingUnityGuid = UnityMigrationLedger.ReadUnityMetaGuid(srcFile + ".meta");
                string existingEngineGuid = AssetCreateService.ResolveGuidForWrite(destMetaAbs, preserveExisting: true);
                if (existingUnityGuid is not null && File.Exists(destMetaAbs))
                {
                    guidMap[existingUnityGuid] = new UnityGuidMapEntry(
                        existingUnityGuid, srcRel, destRel, existingEngineGuid, kind, AssetWriter.InferImporter(destAbs));
                }
                skipped++;
                continue;
            }

            if (ext == ".fbx" && UnityMigrationLedger.DetectLegacyFbx(srcFile, srcRel) is { } legacy)
            {
                legacyFbxList.Add(legacy);
                warnings.Add($"Legacy FBX {legacy.DetectedVersion} ({legacy.Format}): '{srcRel}' — may fail Clay import until upgraded to FBX 7400/glTF.");
            }

            string importer = AssetWriter.InferImporter(destAbs);
            int importerVersion = AssetWriter.InferImporterVersion(importer);
            // XEngine's existing GUID generation strategy: fresh Guid.NewGuid() on new asset,
            // preserve existing .meta GUID when overwriting so references survive re-runs.
            string engineGuid = AssetCreateService.ResolveGuidForWrite(destMetaAbs, preserveExisting: destExists && overwrite);

            EchoObject? alignedSettings = null;
            string srcMeta = srcFile + ".meta";
            if (kind == "Texture")
            {
                alignedSettings = UnityMetaAligner.AlignTextureSettings(srcMeta, warnings, out int sc);
                if (alignedSettings is not null) texturesAligned++;
                spritesSliced += sc;
            }
            else if (kind == "Model")
            {
                alignedSettings = UnityMetaAligner.AlignModelSettings(srcMeta, out Dictionary<string, UnityClipMetaEntry>? clips);
                if (alignedSettings is not null) modelsAligned++;
                if (clips is { Count: > 0 })
                {
                    animEvents[destRel] = clips;
                    foreach (UnityClipMetaEntry c in clips.Values)
                        if (c.Events.Count > 0) clipsWithEvents++;
                }
            }

            if (!dryRun)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(destAbs)!);
                File.Copy(srcFile, destAbs, overwrite: true);
                AssetCreateService.WriteMetaAtomic(destMetaAbs, engineGuid, importer, importerVersion, alignedSettings);
            }

            string? unityGuid = UnityMigrationLedger.ReadUnityMetaGuid(srcMeta);
            if (unityGuid is not null)
            {
                guidMap[unityGuid] = new UnityGuidMapEntry(
                    unityGuid, srcRel, destRel, engineGuid, kind, importer);
            }

            copied++;
        }

        string guidMapPath = UnityMigrationLedger.MigrationFilePath(targetProject.ProjectRoot, UnityMigrationLedger.GuidMapFileName);
        string animEventsPath = UnityMigrationLedger.MigrationFilePath(targetProject.ProjectRoot, UnityMigrationLedger.AnimEventsFileName);

        if (!dryRun)
        {
            UnityMigrationLedger.SaveGuidMap(targetProject.ProjectRoot, guidMap);
            UnityMigrationLedger.WriteJsonAtomic(animEventsPath, animEvents);
            if (legacyFbxList.Count > 0)
            {
                UnityMigrationLedger.WriteJsonAtomic(
                    UnityMigrationLedger.MigrationFilePath(targetProject.ProjectRoot, "legacy-fbx.json"),
                    new { files = legacyFbxList });
            }

            EchoObject delta = EchoObject.NewCompound();
            delta["operation"] = new EchoObject("unity_import_raw");
            delta["summary"] = new EchoObject($"Imported {copied} raw asset(s) from '{srcRoot}' into '{destRelRoot}'.");
            await journal.AppendAsync(destRelRoot, ProvenancedDelta.WithProvenance(delta, provenance), provenance, "", "", cancellationToken);
        }

        return new UnityRawImportResult(
            srcRoot, destRelRoot, dryRun, copied, skipped,
            texturesAligned, spritesSliced, modelsAligned, clipsWithEvents,
            legacyFbxList.Count, guidMapPath, animEventsPath, warnings);
    }

    private static string? ClassifyRawKind(string ext)
    {
        if (TextureExts.Contains(ext)) return "Texture";
        if (ModelExts.Contains(ext)) return "Model";
        if (AudioExts.Contains(ext)) return "Audio";
        if (FontExts.Contains(ext)) return "Font";
        if (RawDataExts.Contains(ext)) return "RawData";
        return null;
    }
}
