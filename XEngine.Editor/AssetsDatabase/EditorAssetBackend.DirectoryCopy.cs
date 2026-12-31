using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using XEngine.Animation;
using XEngine.Clay.Formats.Fbx;
using XEngine.Clay.Formats.Gltf;
using XEngine.Echo;
using XEngine.Editor.Importers;
using XEngine.Editor.Projects;
using XEngine.Runtime;
using XEngine.Runtime.Resources;

namespace XEngine.Editor;

internal sealed record AssetDirectoryCopyResult(bool SourceTreePublished, string? Path, Guid Guid,
    IReadOnlyList<string> Imported, IReadOnlyList<string> SourceOnly, IReadOnlyList<string> Failed, string? Error);

public partial class EditorAssetBackend
{
    private sealed record CopyFamily(AssetEntry Entry, Type? ExpectedType, HashSet<Guid> References, CopyModelPngPlan? Png = null);
    private Dictionary<Guid, CopyFamily>? _copyFamilies;
    private readonly HashSet<Guid> _copyImporting = new();
    private string? _copyImportError;
    private CopyEchoBatch? _activeCopyEchoes;
    private sealed class CopyEchoBatch
    {
        internal sealed record Receipt(AssetCopyTreeSnapshot.Stamp Stamp, Guid Owner, string EntryPath, string StagePath);
        internal readonly Dictionary<string, Receipt> Files = new(StringComparer.OrdinalIgnoreCase);
        internal bool Active = true;
        internal long Expires;
    }
    private readonly List<CopyEchoBatch> _copyEchoBatches = new();

    internal AssetDirectoryCopyResult DuplicateAssetDirectory(string sourceRelativePath)
    {
        bool published = false;
        string? destination = null;
        Guid rootGuid = Guid.Empty;
        var imported = new List<string>(); var sourceOnly = new List<string>(); var failed = new List<string>();
        CopyEchoBatch? echoes = null;
        bool ownsBatch = false;
        try
        {
            RequireDirectoryCopyContext();
            var snapshot = AssetCopyTreeSnapshot.Capture(_project.AssetsPath, sourceRelativePath, _guidToEntry.Values);
            var sources = new List<AssetEntry>(); var newIds = new List<Guid>(); var occupied = new HashSet<Guid>(_guidToEntry.Keys);
            occupied.UnionWith(_subAssetIndex.Keys);
            foreach (var entry in _guidToEntry.Values) foreach (var child in entry.SubAssets) occupied.Add(child.Guid);
            foreach (var member in snapshot.Members)
            {
                if (member.Entry.NeedsReimport) throw new IOException("Reimport the original before copying: " + member.Entry.Path);
                if (!member.Entry.IsFolder)
                {
                    var meta = MetaFile.ReadDocument(EchoTextFormat.Read(member.Companion, true));
                    if (member.Entry.LastModifiedTicks != member.Source!.Value.Ticks
                        || ComputeMetaFingerprint(meta) != member.Entry.MetaFingerprint)
                        throw new IOException("The original import is stale; reimport it before copying: " + member.Entry.Path);
                    for (int i = 0; i < member.Entry.SubAssets.Length; i++)
                        if (!_subAssetIndex.TryGetValue(member.Entry.SubAssets[i].Guid, out var route)
                            || route.parentGuid != member.Entry.Guid || route.index != i)
                            throw new IOException("The original subasset routes are incomplete; reimport before copying.");
                }
                sources.Add(member.Entry); newIds.Add(Guid.NewGuid());
            }
            var identities = AssetCopyIdentityMap.Create(sources, newIds, occupied);
            string sourceAbsolute = AssetCopyTreeSnapshot.Resolve(_project.AssetsPath, sourceRelativePath);
            string parent = Path.GetDirectoryName(sourceAbsolute)!;
            string name = Utils.UniqueNames.MakeUnique(Path.GetFileName(sourceAbsolute), candidate =>
            {
                string path = Path.Combine(parent, candidate);
                return File.Exists(path) || Directory.Exists(path) || File.Exists(path + ".meta") || Directory.Exists(path + ".meta")
                    || _pathToGuid.ContainsKey(ToRelativePath(path));
            }, stripExistingSuffix: false);
            destination = ToRelativePath(Path.Combine(parent, name));
            rootGuid = identities.MapMain(snapshot.Members[0].Entry.Guid);
            var families = new Dictionary<Guid, CopyFamily>();
            foreach (var member in snapshot.Members)
            {
                var entry = AssetCopyTreeSnapshot.CloneEntry(member.Entry);
                entry.Guid = identities.MapMain(entry.Guid);
                entry.Path = destination + entry.Path[sourceRelativePath.Length..];
                entry.LastModifiedTicks = 0; entry.NeedsReimport = !entry.IsFolder;
                entry.Dependencies = RemapCopyReferences(entry.Dependencies, identities);
                foreach (var child in entry.SubAssets)
                {
                    child.Guid = identities.Mappings[child.Guid];
                    child.Dependencies = RemapCopyReferences(child.Dependencies, identities);
                }
                var references = new HashSet<Guid>(entry.Dependencies);
                foreach (var child in entry.SubAssets) references.UnionWith(child.Dependencies);
                families.Add(entry.Guid, new CopyFamily(entry, null, references));
                if (member.Entry.Path == sourceRelativePath) rootGuid = entry.Guid;
            }
            using var stage = snapshot.Prepare(_project.TempPath, identities,
                (member, path) =>
                {
                    var family = families[identities.MapMain(member.Entry.Guid)];
                    var rewriter = new AssetCopyEchoRewriter(identities);
                    byte[]? bytes = PlanCopySource(member.Entry, path, family.Entry.Path, sourceRelativePath, destination,
                        identities, rewriter, out Type expectedType, out CopyModelPngPlan? png);
                    family.References.UnionWith(rewriter.References);
                    families[family.Entry.Guid] = family with { ExpectedType = expectedType, Png = png };
                    return bytes;
                }, member =>
                {
                    var family = families[identities.MapMain(member.Entry.Guid)];
                    var rewriter = new AssetCopyEchoRewriter(identities);
                    bool model = !member.Entry.IsFolder && EditorRegistries.CreateImporterByName(member.Entry.ImporterType)?.GetType() == typeof(EditorModelImporter);
                    var document = rewriter.RewriteCompanion(member.Companion, member.Entry.Guid, member.Entry.ImporterType, model);
                    family.References.UnionWith(rewriter.References);
                    var meta = MetaFile.ReadDocument(document);
                    family.Entry.MetaFingerprint = ComputeMetaFingerprint(meta);
                    family.Entry.Labels = meta.Labels;
                    return document.WriteToString();
                });
            var order = OrderCopyFamilies(families);
            echoes = PrepareCopyEchoes(snapshot, stage, families, identities);
            stage.Publish(destination, _guidToEntry.Values, () =>
            {
                RequireDirectoryCopyContext();
                foreach (var family in families.Values)
                {
                    RequireCopyPngInputsUnchanged(family.Png);
                    if (_pathToGuid.ContainsKey(family.Entry.Path) || _guidToEntry.ContainsKey(family.Entry.Guid)
                        || _subAssetIndex.ContainsKey(family.Entry.Guid)) throw new IOException("A target path or identity became occupied.");
                    foreach (var child in family.Entry.SubAssets)
                        if (_guidToEntry.ContainsKey(child.Guid) || _subAssetIndex.ContainsKey(child.Guid))
                            throw new IOException("A target subasset identity became occupied.");
                }
            });
            published = true;
            // No importer, callbacks or yielding between publication and complete registration.
            foreach (var family in families.Values)
            {
                var entry = family.Entry;
                if (!_guidToEntry.TryAdd(entry.Guid, entry)) throw new IOException("Could not register a copied main identity.");
                _pathToGuid.Add(entry.Path, entry.Guid);
                _dependencies.SetDependencies(entry.Guid, entry.Dependencies);
            }
            foreach (var family in families.Values)
                for (int i = 0; i < family.Entry.SubAssets.Length; i++)
                {
                    var child = family.Entry.SubAssets[i];
                    if (!_subAssetIndex.TryAdd(child.Guid, (family.Entry.Guid, i))) throw new IOException("Could not register a copied child identity.");
                    _dependencies.SetDependencies(child.Guid, child.Dependencies);
                }
            MarkFolderIndexDirty(); LabelIndexVersion++;
            _copyEchoBatches.Add(echoes);
            _copyFamilies = families;
            _activeCopyEchoes = echoes;
            ownsBatch = true;
            SaveCopyMetadata();
            var failedIds = new HashSet<Guid>();
            var owners = CopyOwners(families);
            foreach (var family in order)
            {
                if (family.Entry.IsFolder) { sourceOnly.Add(family.Entry.Path); continue; }
                bool blocked = false;
                foreach (Guid reference in family.References)
                    if (owners.TryGetValue(reference, out Guid owner) && failedIds.Contains(owner)) { blocked = true; break; }
                if (blocked)
                {
                    failedIds.Add(family.Entry.Guid); failed.Add(family.Entry.Path + ": a copied dependency failed to import.");
                    continue;
                }
                bool success = RunImport(family.Entry, out string? error, out bool onlySource);
                if (success) imported.Add(family.Entry.Path);
                else if (onlySource) sourceOnly.Add(family.Entry.Path);
                else { failedIds.Add(family.Entry.Guid); failed.Add(family.Entry.Path + ": " + (error ?? "Import failed.")); }
            }
            foreach (var family in order)
            {
                if (family.Entry.IsFolder) continue;
                bool invalid = !CopyOutputUnchanged(family.Entry) || !CopyPngInputsUnchanged(family.Png);
                foreach (Guid reference in family.References)
                    if (owners.TryGetValue(reference, out Guid owner) && owner != family.Entry.Guid && failedIds.Contains(owner)) invalid = true;
                if (!invalid) continue;
                family.Entry.NeedsReimport = true; family.Entry.LastModifiedTicks = 0;
                imported.Remove(family.Entry.Path); sourceOnly.Remove(family.Entry.Path);
                if (failedIds.Add(family.Entry.Guid)) failed.Add(family.Entry.Path + ": the copied source or dependency changed during the batch.");
            }
            SaveCopyMetadata();
            if (IsResourcesPath(destination)) RefreshResourcesMap();
            else foreach (var family in families.Values)
                if (IsResourcesPath(family.Entry.Path)) { RefreshResourcesMap(); break; }
            if (imported.Count > 0)
            {
                OnAssetsImported?.Invoke(imported.ToArray());
                var batch = new AssetChangeBatch();
                batch.AddImportedRange(imported);
                batch.FlushToPostprocessors();
            }
            return new(true, destination, rootGuid, imported, sourceOnly, failed, failed.Count == 0 ? null : string.Join("\n", failed));
        }
        catch (Exception ex)
        {
            if (published)
                try { SaveCopyMetadata(); } catch (Exception saveError) { failed.Add("Index save: " + saveError.Message); }
            return new(published, published ? destination : null, published ? rootGuid : Guid.Empty,
                imported, sourceOnly, failed, ex.Message);
        }
        finally
        {
            if (ownsBatch) { _copyFamilies = null; _activeCopyEchoes = null; _copyImporting.Clear(); _copyImportError = null; }
            if (echoes != null) { echoes.Active = false; echoes.Expires = DateTime.UtcNow.Ticks + InternalWriteRecordLifetimeTicks; }
        }
    }

    private void SaveCopyMetadata()
    {
        if (!MetadataCache.TrySave(_project.MetadataDbPath, _guidToEntry.Values, out string? error))
            throw new IOException("Could not persist the copied asset index: " + error);
    }

    private void RequireDirectoryCopyContext()
    {
        if (!ReferenceEquals(Instance, this) || !ReferenceEquals(Project.Current, _project)) throw new IOException("The project changed; reselect the directory.");
        if (Environment.CurrentManagedThreadId != _mainThreadId) throw new IOException("Duplicate directories on the editor thread.");
        if (Application.IsPlaying) throw new IOException("Exit Play mode before duplicating a directory.");
        if (HasPendingBackgroundImports || _pendingFileEvents != null || _copyFamilies != null)
            throw new IOException("Wait for asset work to finish before duplicating a directory.");
    }

    private static void ValidateCopyPng(ReadOnlyMemory<byte> bytes)
    {
        try
        {
            // Use the importer's CPU decoder without creating a GPU texture or changing
            // any resident asset. Signature-only and unused corrupt images must refuse.
            using var image = new ImageMagick.MagickImage(bytes.Span);
            using var pixels = image.GetPixels();
            byte[] data = pixels.ToByteArray(ImageMagick.PixelMapping.RGBA)!;
            if (image.Width == 0 || image.Height == 0 || data.Length != checked((int)image.Width * (int)image.Height * 4))
                throw new InvalidDataException("Invalid embedded PNG dimensions or pixels.");
        }
        catch (Exception error)
        { throw new InvalidDataException("Embedded PNG could not be decoded before directory copy.", error); }
    }

    private byte[]? PlanCopySource(AssetEntry source, string absolute, string destinationPath,
        string sourceRoot, string destinationRoot, AssetCopyIdentityMap identities,
        AssetCopyEchoRewriter rewriter, out Type expectedType, out CopyModelPngPlan? png)
    {
        png = null;
        var importer = EditorRegistries.GetImporterForFile(absolute);
        if (importer == null || importer.GetType().Name != source.ImporterType)
            throw new InvalidDataException("The registered source importer changed. Refresh the original first: " + source.Path);
        expectedType = source.MainAssetType ?? throw new InvalidDataException("Unknown original runtime type: " + source.Path);
        if (importer.GetType() == typeof(EditorModelImporter))
        {
            string extension = Path.GetExtension(absolute);
            byte[] sourceBytes = File.ReadAllBytes(absolute);
            if (extension.Equals(".fbx", StringComparison.OrdinalIgnoreCase))
                FbxCopyInspection.RequireSelfContainedAscii(sourceBytes);
            else if (extension.Equals(".gltf", StringComparison.OrdinalIgnoreCase) || extension.Equals(".glb", StringComparison.OrdinalIgnoreCase))
            {
                png = PlanCopyModelPng(source, absolute, destinationPath, sourceRoot, destinationRoot, identities, rewriter,
                    sourceBytes, extension.Equals(".glb", StringComparison.OrdinalIgnoreCase));
            }
            else throw new InvalidDataException("This model format requires a path-reference adapter before directory copy.");
            string siblings = Path.Combine(Path.GetDirectoryName(absolute)!, "Texture", "Materials");
            if (Directory.Exists(siblings))
            {
                string[] materials = Directory.GetFiles(siblings, "*.mat");
                if (materials.Length > 1) throw new InvalidDataException("Multiple implicit sibling materials require deterministic selection before copying.");
                foreach (string material in materials)
                {
                    var entry = GetEntry(ToRelativePath(material));
                    if (entry == null) throw new InvalidDataException("An implicit sibling material is not indexed.");
                    rewriter.AddReference(entry.Guid);
                }
            }
            return null;
        }
        if (importer.GetType() == typeof(TextureImporter) && Path.GetExtension(absolute).Equals(".png", StringComparison.OrdinalIgnoreCase))
        {
            using var input = File.OpenRead(absolute);
            Span<byte> signature = stackalloc byte[8];
            if (input.Read(signature) != 8 || !signature.SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }))
                throw new InvalidDataException("Invalid PNG source signature.");
            return null;
        }
        string text = File.ReadAllText(absolute, new UTF8Encoding(false, true));
        var document = EchoTextFormat.Read(text, requireEndOfInput: true);
        if (document.TagType != EchoType.Compound || !document.TryGet("$type", out var typeTag) || typeTag.TagType != EchoType.String)
            throw new InvalidDataException("No supported native source envelope: " + source.Path);
        Type? root = TypeNameRegistry.ResolveFullTypeName(typeTag.StringValue);
        bool prefab = root == typeof(GameObject) && (importer.GetType() == typeof(PrefabImporter) || importer.GetType().FullName == "XEngine.UnityImporter.Editor.UnityPrefabImporter");
        bool materialRoot = root == typeof(Material) && (importer.GetType() == typeof(MaterialImporter) || importer.GetType().FullName == "XEngine.UnityImporter.Editor.UnityMatImporter");
        bool scene = root == typeof(Scene) && importer.GetType() == typeof(SceneImporter);
        bool asset = importer is ScriptableObjectImporter && (root == typeof(AnimationClip) || root == typeof(AnimatorController)
            || root == typeof(AnimatorOverrideController) || root == typeof(BlendTree) || root == typeof(AvatarMask));
        if (!prefab && !materialRoot && !scene && !asset) throw new InvalidDataException("No copy adapter for this importer/source schema: " + source.Path);
        expectedType = prefab ? typeof(PrefabAsset) : root!;
        return Encoding.UTF8.GetBytes(rewriter.RewriteNativeDocument(text, root!).WriteToString());
    }

    private static Guid[] RemapCopyReferences(Guid[] references, AssetCopyIdentityMap identities)
    {
        var result = new Guid[references.Length];
        for (int i = 0; i < references.Length; i++) result[i] = identities.TryMap(references[i], out Guid mapped) ? mapped : references[i];
        return result;
    }

    private static Dictionary<Guid, Guid> CopyOwners(Dictionary<Guid, CopyFamily> families)
    {
        var owners = new Dictionary<Guid, Guid>();
        foreach (var family in families.Values)
        { owners.Add(family.Entry.Guid, family.Entry.Guid); foreach (var child in family.Entry.SubAssets) owners.Add(child.Guid, family.Entry.Guid); }
        return owners;
    }

    private static List<CopyFamily> OrderCopyFamilies(Dictionary<Guid, CopyFamily> families)
    {
        var owners = CopyOwners(families);
        var states = new Dictionary<Guid, int>(); var order = new List<CopyFamily>();
        foreach (Guid id in families.Keys) Visit(id);
        return order;
        void Visit(Guid id)
        {
            if (states.TryGetValue(id, out int state))
            { if (state == 1) throw new InvalidDataException("Internal cyclic asset dependencies require a cycle-aware copy adapter."); return; }
            states.Add(id, 1);
            foreach (Guid reference in families[id].References)
                if (owners.TryGetValue(reference, out Guid owner) && owner != id) Visit(owner);
            states[id] = 2; order.Add(families[id]);
        }
    }

    private CopyEchoBatch PrepareCopyEchoes(AssetCopyTreeSnapshot snapshot, AssetCopyTreeSnapshot.Stage stage,
        Dictionary<Guid, CopyFamily> families, AssetCopyIdentityMap identities)
    {
        var batch = new CopyEchoBatch();
        foreach (var member in snapshot.Members)
        {
            var entry = families[identities.MapMain(member.Entry.Guid)].Entry;
            string oldPath = stage.PathFor(member), newPath = ResolveAssetAbsolutePath(entry.Path);
            if (!entry.IsFolder) Add(oldPath, newPath, entry);
            Add(oldPath + ".meta", newPath + ".meta", entry);
        }
        return batch;
        void Add(string stagePath, string destinationPath, AssetEntry entry) => batch.Files.Add(destinationPath,
            new CopyEchoBatch.Receipt(AssetCopyTreeSnapshot.Fingerprint(stagePath), entry.Guid, entry.Path, stagePath));
    }

    private bool TrySuppressCopyEcho(FileEvent evt)
    {
        if (evt.Type is not (FileEventType.Created or FileEventType.Modified or FileEventType.Renamed)) return false;
        foreach (var batch in _copyEchoBatches)
        {
            if (!batch.Files.TryGetValue(evt.Path, out var receipt)) continue;
            bool match = _pathToGuid.TryGetValue(receipt.EntryPath, out Guid owner) && owner == receipt.Owner
                && (evt.Type != FileEventType.Renamed || string.Equals(evt.OldPath, receipt.StagePath, StringComparison.OrdinalIgnoreCase));
            try { match &= AssetCopyTreeSnapshot.Fingerprint(evt.Path) == receipt.Stamp; }
            catch { match = false; }
            if (match) return true;
            batch.Files.Remove(evt.Path);
        }
        return false;
    }

    private void ValidateCopyImport(ImportCoreResult result, CopyFamily family)
    {
        if (result.SourceOnly)
        {
            result.SourceOnly = false;
            result.Error = "The copied runtime asset unexpectedly produced no main object.";
        }
        if (!result.Success || result.Error != null) return;
        string? error = null;
        if (_copyImportError != null) error = _copyImportError;
        else if (!CopyOutputUnchanged(family.Entry)) error = "A copied source or companion changed during import; retry after the external edit settles.";
        else if (result.MainAsset == null || result.MainAsset.AssetID != family.Entry.Guid
            || result.MainAssetType != family.ExpectedType) error = "The copied main identity/type differs from its planned family.";
        else
        {
            var expected = new Dictionary<string, SubAssetEntry>(StringComparer.Ordinal);
            foreach (var child in family.Entry.SubAssets) expected.Add(child.StableSourceId, child);
            if ((result.SubAssetEntries?.Count ?? 0) != expected.Count) error = "The copied subasset membership differs from its planned family.";
            else if (result.SubAssetEntries != null)
                foreach (var child in result.SubAssetEntries)
                    if (!expected.Remove(child.StableSourceId, out var original) || child.Guid != original.Guid || child.TypeName != original.TypeName)
                    { error = "The copied subasset identity/type differs from its planned family."; break; }
        }
        if (error != null) { result.Success = false; result.SourceOnly = false; result.Error = error; }
        else if (family.Png != null)
        {
            // Preserve the normal rejected-result cleanup path; never throw past ApplyImportResult.
            try { ValidateCopyPngBindings(result, family.Png); }
            catch (Exception ex) { result.Success = false; result.SourceOnly = false; result.Error = ex.Message; }
        }
    }

    private bool CopyOutputUnchanged(AssetEntry entry)
    {
        if (_activeCopyEchoes == null) return false;
        string path = GetEntryAbsolutePath(entry);
        try
        {
            return _activeCopyEchoes.Files.TryGetValue(path, out var source) && AssetCopyTreeSnapshot.Fingerprint(path) == source.Stamp
                && _activeCopyEchoes.Files.TryGetValue(path + ".meta", out var meta) && AssetCopyTreeSnapshot.Fingerprint(path + ".meta") == meta.Stamp;
        }
        catch { return false; }
    }
}
