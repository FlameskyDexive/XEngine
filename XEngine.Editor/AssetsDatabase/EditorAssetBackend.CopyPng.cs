using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using XEngine.Clay.Formats.Gltf;
using XEngine.Echo;
using XEngine.Editor.Importers;
using XEngine.Runtime;
using XEngine.Runtime.Resources;

namespace XEngine.Editor;

public partial class EditorAssetBackend
{
    private sealed record CopyPngInput(AssetEntry Entry, string Source,
        AssetCopyTreeSnapshot.Stamp SourceStamp, AssetCopyTreeSnapshot.Stamp MetaStamp,
        AssetCopyTreeSnapshot.Stamp CacheStamp);
    private sealed record CopyPngBinding(Guid Material, Guid Texture);
    private sealed class CopyModelPngPlan
    {
        internal readonly Dictionary<string, CopyPngInput> Inputs = new(StringComparer.OrdinalIgnoreCase);
        internal readonly Dictionary<string, AssetCopyTreeSnapshot.Stamp> MaterialCaches = new(StringComparer.OrdinalIgnoreCase);
        internal readonly List<CopyPngBinding> Bindings = new();
    }

    private CopyModelPngPlan? PlanCopyModelPng(AssetEntry source, string absolute, string destinationPath,
        string sourceRoot, string destinationRoot, AssetCopyIdentityMap identities, AssetCopyEchoRewriter rewriter,
        byte[] bytes, bool binary)
    {
        var plan = new CopyModelPngPlan();
        var byUri = new Dictionary<string, CopyPngInput>(StringComparer.Ordinal);
        var layout = GltfCopyInspection.InspectPngCopy(bytes, binary, ValidateCopyPng, uri =>
        {
            string target = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(absolute)!, uri.Replace('/', Path.DirectorySeparatorChar)));
            AssetCopyTreeSnapshot.RequireOrdinaryPath(_project.AssetsPath, target);
            if (!plan.Inputs.TryGetValue(target, out var input))
            {
                input = CaptureCopyPngInput(target);
                plan.Inputs.Add(target, input);
            }
            string expected = input.Entry.Path;
            if (identities.TryMap(input.Entry.Guid, out _))
                expected = destinationRoot + expected[sourceRoot.Length..];
            string resolvedCopy = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(ResolveAssetAbsolutePath(destinationPath))!, uri.Replace('/', Path.DirectorySeparatorChar)));
            AssetCopyTreeSnapshot.RequireOrdinaryPath(_project.AssetsPath, resolvedCopy);
            if (!string.Equals(resolvedCopy, Path.GetFullPath(ResolveAssetAbsolutePath(expected)), StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("The relative PNG URI would bind the wrong image after copying; a URI rewrite adapter is required.");
            byUri[uri] = input;
            rewriter.AddReference(input.Entry.Guid);
            return File.ReadAllBytes(target);
        });
        var importedTextures = new HashSet<string>(StringComparer.Ordinal);
        foreach (var child in source.SubAssets) if (child.Type == typeof(Texture2D)) importedTextures.Add(child.StableSourceId);
        if (!importedTextures.SetEquals(layout.EmbeddedNames))
            throw new InvalidDataException("Embedded PNG texture outputs are incomplete; reimport/repair the original before copying.");
        if (layout.ExternalImages.Count == 0) return null;

        var textures = new Dictionary<string, Guid>(StringComparer.Ordinal);
        foreach (var texture in layout.Textures)
        {
            Guid id = texture.RelativeUri != null ? byUri[texture.RelativeUri].Entry.Guid
                : FindCopyPngChild(source, texture.Name, typeof(Texture2D)).Guid;
            textures.Add(texture.Name, id);
        }
        foreach (var binding in layout.Bindings)
        {
            var material = FindCopyPngChild(source, binding.MaterialName, typeof(Material));
            Guid texture = binding.TextureName == null ? BuiltInAssets.GuidFor(DefaultTexture.Grid) : textures[binding.TextureName];
            string cache = GetCachePath(material.Guid);
            AssetCopyTreeSnapshot.RequireOrdinaryPath(_project.CachePath, cache);
            var stamp = AssetCopyTreeSnapshot.Fingerprint(cache);
            var echo = EchoObject.ReadFromBinary(new FileInfo(cache));
            if (ReadCopyBaseColorGuid(echo) != texture || !Array.Exists(material.Dependencies, id => id == texture))
                throw new InvalidDataException("The original model material does not bind its declared PNG image; reimport/repair before copying.");
            plan.MaterialCaches[cache] = stamp;
            plan.Bindings.Add(new CopyPngBinding(identities.Mappings[material.Guid],
                identities.TryMap(texture, out Guid mapped) ? mapped : texture));
            rewriter.AddReference(texture);
        }
        RequireCopyPngInputsUnchanged(plan);
        return plan;
    }

    private static SubAssetEntry FindCopyPngChild(AssetEntry source, string stableId, Type type)
    {
        SubAssetEntry? result = null;
        foreach (var child in source.SubAssets)
            if (child.StableSourceId == stableId && child.Type == type)
            {
                if (result != null) throw new InvalidDataException("Ambiguous model PNG child identity.");
                result = child;
            }
        return result ?? throw new InvalidDataException("The model PNG binding has no matching imported child.");
    }

    private CopyPngInput CaptureCopyPngInput(string absolute)
    {
        AssetCopyTreeSnapshot.RequireOrdinaryPath(_project.AssetsPath, absolute + ".meta");
        var entry = GetEntry(ToRelativePath(absolute));
        if (entry == null || entry.IsFolder || entry.NeedsReimport || entry.MainAssetType != typeof(Texture2D)
            || EditorRegistries.GetImporterForFile(absolute)?.GetType() != typeof(TextureImporter)
            || entry.ImporterType != nameof(TextureImporter) || entry.ImporterVersion != new TextureImporter().Version)
            throw new InvalidDataException("A relative PNG must be an indexed, current Texture2D main asset.");
        var sourceStamp = AssetCopyTreeSnapshot.Fingerprint(absolute);
        var metaStamp = AssetCopyTreeSnapshot.Fingerprint(absolute + ".meta");
        var meta = MetaFile.ReadDocument(EchoTextFormat.Read(File.ReadAllText(absolute + ".meta", new UTF8Encoding(false, true)), true));
        if (meta.Guid != entry.Guid || meta.ImporterType != entry.ImporterType || entry.LastModifiedTicks != sourceStamp.Ticks
            || ComputeMetaFingerprint(meta) != entry.MetaFingerprint)
            throw new InvalidDataException("The relative PNG import is stale or has a different identity.");
        string cache = GetCachePath(entry.Guid);
        AssetCopyTreeSnapshot.RequireOrdinaryPath(_project.CachePath, cache);
        var cacheStamp = AssetCopyTreeSnapshot.Fingerprint(cache);
        var echo = EchoObject.ReadFromBinary(new FileInfo(cache));
        if (!echo.TryGet("$type", out var type) || type.TagType != EchoType.String
            || TypeNameRegistry.ResolveFullTypeName(type.StringValue) != typeof(Texture2D))
            throw new InvalidDataException("A relative PNG requires a valid Texture2D cache.");

        // Detect source edits with restored timestamps as well as damaged/stale cache pixels.
        // Match the desktop importer's CPU conversion, without allocating a GPU resource.
        var settings = new TextureImporter().DefaultSettings()!;
        if (meta.Settings != null) foreach (var pair in meta.Settings.Tags) settings[pair.Key] = pair.Value.Clone();
        bool normalMap = TextureImporter.ResolveImportType(settings) == TextureImportType.NormalMap;
        // A normal map is linear without alpha, whatever the sRGB and alpha settings say.
        bool mipmaps = settings["generateMipmaps"].BoolValue, srgb = !normalMap && settings["sRGB"].BoolValue;
        using var image = new ImageMagick.MagickImage(File.ReadAllBytes(absolute));
        TextureImporter.ApplyPixelSettings(image, settings,
            normalMap ? TextureAlphaSource.None : TextureImporter.ResolveAlphaSource(settings));
        image.Flip();
        using var pixels = image.GetPixels();
        byte[] rgba = pixels.ToByteArray(ImageMagick.PixelMapping.RGBA)!;
        bool sampling = srgb && settings["sRGBSampling"].BoolValue;
        var min = (TextureMin)settings["minFilter"].IntValue;
        if (!mipmaps) min = min switch
        {
            TextureMin.NearestMipmapNearest or TextureMin.NearestMipmapLinear => TextureMin.Nearest,
            TextureMin.LinearMipmapNearest or TextureMin.LinearMipmapLinear => TextureMin.Linear,
            _ => min
        };
        if (image.Width == 0 || image.Height == 0 || echo["Width"].UIntValue != image.Width || echo["Height"].UIntValue != image.Height
            || echo["ImageFormat"].IntValue != (int)(sampling ? TextureImageFormat.Color4bSrgb : TextureImageFormat.Color4b)
            || echo["Srgb"].BoolValue != srgb || echo["IsMipMapped"].BoolValue != mipmaps
            || echo["MinFilter"].IntValue != (int)min || echo["MagFilter"].IntValue != settings["magFilter"].IntValue
            || echo["Wrap"].IntValue != settings["wrapMode"].IntValue
            || !echo["Data"].ByteArrayValue.AsSpan().SequenceEqual(rgba))
            throw new InvalidDataException("The relative PNG pixels disagree with the imported cache; reimport before copying.");
        return new CopyPngInput(AssetCopyTreeSnapshot.CloneEntry(entry), absolute, sourceStamp, metaStamp, cacheStamp);
    }

    private static Guid ReadCopyBaseColorGuid(EchoObject material)
    {
        if (material.TryGet("$assetId", out _) || material.TryGet("$ref", out _)
            || !material.TryGet("$type", out var type) || type.TagType != EchoType.String
            || TypeNameRegistry.ResolveFullTypeName(type.StringValue) != typeof(Material))
            throw new InvalidDataException("Invalid cached model material type.");
        var textures = material["_properties"]["_textures"];
        EchoObject? reference = null;
        if (textures.TryGet("entries", out var entries))
        {
            if (entries.TagType != EchoType.List) throw new InvalidDataException("Invalid material texture dictionary.");
            var keys = new HashSet<string>(StringComparer.Ordinal);
            foreach (var item in entries.List)
            {
                var key = item["key"];
                if (key.TagType != EchoType.String || !keys.Add(key.StringValue)) throw new InvalidDataException("Invalid or duplicate material texture slot.");
                if (key.StringValue == "_MainTex") reference = item["value"];
            }
        }
        else textures.TryGet("_MainTex", out reference);
        if (reference == null || reference.TagType != EchoType.Compound || !reference.TryGet("AssetID", out var id)
            || id.TagType != EchoType.String || !Guid.TryParse(id.StringValue, out Guid guid) || guid == Guid.Empty)
            throw new InvalidDataException("The cached material needs an explicit PNG reference.");
        return guid;
    }

    private void RequireCopyPngInputsUnchanged(CopyModelPngPlan? plan)
    {
        if (plan == null) return;
        foreach (var input in plan.Inputs.Values)
        {
            AssetCopyTreeSnapshot.RequireOrdinaryPath(_project.AssetsPath, input.Source);
            AssetCopyTreeSnapshot.RequireOrdinaryPath(_project.AssetsPath, input.Source + ".meta");
            string cache = GetCachePath(input.Entry.Guid);
            AssetCopyTreeSnapshot.RequireOrdinaryPath(_project.CachePath, cache);
            var current = GetEntry(input.Entry.Path);
            if (current == null || !AssetCopyTreeSnapshot.SameEntry(input.Entry, current)
                || AssetCopyTreeSnapshot.Fingerprint(input.Source) != input.SourceStamp
                || AssetCopyTreeSnapshot.Fingerprint(input.Source + ".meta") != input.MetaStamp
                || AssetCopyTreeSnapshot.Fingerprint(cache) != input.CacheStamp)
                throw new IOException("A relative PNG source, companion, cache or identity changed during directory copy.");
        }
        foreach (var pair in plan.MaterialCaches)
        {
            AssetCopyTreeSnapshot.RequireOrdinaryPath(_project.CachePath, pair.Key);
            if (AssetCopyTreeSnapshot.Fingerprint(pair.Key) != pair.Value)
                throw new IOException("The original PNG material cache changed during directory copy.");
        }
    }

    private bool CopyPngInputsUnchanged(CopyModelPngPlan? plan)
    {
        try { RequireCopyPngInputsUnchanged(plan); return true; }
        catch { return false; }
    }

    private void ValidateCopyPngBindings(ImportCoreResult result, CopyModelPngPlan plan)
    {
        RequireCopyPngInputsUnchanged(plan);
        foreach (var binding in plan.Bindings)
        {
            Material? material = null; SubAssetEntry? metadata = null;
            if (result.SubAssets != null) foreach (var asset in result.SubAssets)
                if (asset.AssetID == binding.Material) material = asset as Material;
            if (result.SubAssetEntries != null) foreach (var entry in result.SubAssetEntries)
                if (entry.Guid == binding.Material) metadata = entry;
            if (material == null || metadata == null || material._properties.GetTextureRef("_MainTex").AssetID != binding.Texture
                || !Array.Exists(metadata.Dependencies, id => id == binding.Texture))
                throw new InvalidDataException("The copied model material PNG binding differs from its planned image identity.");
        }
    }
}
