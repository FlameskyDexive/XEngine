using System.Buffers.Binary;
using System.Text.Json;
using XEngine.Clay.Internal.IO;

namespace XEngine.Clay.Formats.Gltf;

/// <summary>Conservative copy admission for glTF 2.0 with inline buffers, without images or
/// extensions. This checks the source container and file-read boundary, not the full glTF schema.
/// It does not resolve files, convert models, or create runtime resources.</summary>
public static class GltfCopyInspection
{
    public sealed record PngTexture(string Name, string? RelativeUri);
    public sealed record PngBinding(string MaterialName, string? TextureName);
    public sealed record PngLayout(IReadOnlyList<string> EmbeddedNames, IReadOnlyList<string> ExternalImages,
        IReadOnlyList<PngTexture> Textures, IReadOnlyList<PngBinding> Bindings);

    public static void RequireSelfContained(byte[] bytes, bool binary)
        => Inspect(bytes, binary, null);

    /// <summary>Admits uniquely named embedded PNG textures used by base-color/UV0 bindings.
    /// The caller supplies the CPU image decoder and must verify that every returned
    /// stable id exists as an imported texture. All images, including unused ones, are decoded.</summary>
    public static IReadOnlyList<string> RequireSelfContainedPngTextures(byte[] bytes, bool binary,
        Action<ReadOnlyMemory<byte>> validatePng)
    {
        ArgumentNullException.ThrowIfNull(validatePng);
        return Inspect(bytes, binary, validatePng).EmbeddedNames;
    }

    /// <summary>Inspect inline geometry plus embedded or ordinary relative PNG images. The caller
    /// resolves each external image, validates its ownership and supplies the exact bytes to decode.</summary>
    public static PngLayout InspectPngCopy(byte[] bytes, bool binary, Action<ReadOnlyMemory<byte>> validatePng,
        Func<string, ReadOnlyMemory<byte>> readRelativePng)
    {
        ArgumentNullException.ThrowIfNull(validatePng);
        ArgumentNullException.ThrowIfNull(readRelativePng);
        return Inspect(bytes, binary, validatePng, readRelativePng);
    }

    private static PngLayout Inspect(byte[] bytes, bool binary, Action<ReadOnlyMemory<byte>>? validatePng,
        Func<string, ReadOnlyMemory<byte>>? readRelativePng = null)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        bool embeddedPng = validatePng != null;
        ReadOnlyMemory<byte> json = bytes;
        ReadOnlyMemory<byte>? bin = null;
        if (binary) ReadContainer(bytes, out json, out bin);
        try
        {
            using var document = JsonDocument.Parse(json);
            JsonElement root = document.RootElement;
            Require(root.ValueKind == JsonValueKind.Object, "Expected a glTF JSON object.");
            InspectObjectTree(root, embeddedPng);
            Require(root.TryGetProperty("asset", out var asset) && asset.ValueKind == JsonValueKind.Object
                && asset.TryGetProperty("version", out var version) && version.ValueKind == JsonValueKind.String
                && version.GetString() == "2.0", "Directory copy requires explicit glTF asset.version 2.0.");
            if (asset.TryGetProperty("minVersion", out var minimum))
                Require(minimum.ValueKind == JsonValueKind.String && minimum.GetString() == "2.0", "Unsupported glTF minimum version.");
            if (!embeddedPng) { EmptyArray(root, "images"); EmptyArray(root, "textures"); }
            EmptyArray(root, "extensionsUsed"); EmptyArray(root, "extensionsRequired");
            var lengths = new List<int>();
            var payloads = new List<ReadOnlyMemory<byte>>();
            bool usedBin = false;
            if (root.TryGetProperty("buffers", out var buffers))
            {
                Require(buffers.ValueKind == JsonValueKind.Array, "Invalid glTF buffers array.");
                foreach (JsonElement buffer in buffers.EnumerateArray())
                {
                    Require(buffer.ValueKind == JsonValueKind.Object, "Invalid glTF buffer.");
                    int length = Integer(buffer, "byteLength", 1);
                    int index = lengths.Count; lengths.Add(length);
                    if (!buffer.TryGetProperty("uri", out var uri))
                    {
                        Require(binary && index == 0 && bin.HasValue, "A URI-less buffer requires GLB buffer 0 and a BIN chunk.");
                        var payload = bin!.Value.Span;
                        Require(payload.Length >= length && payload.Length - length <= 3, "GLB BIN length does not match buffer 0.");
                        for (int i = length; i < payload.Length; i++) Require(payload[i] == 0, "Invalid GLB BIN padding.");
                        usedBin = true;
                        payloads.Add(bin.Value[..length]);
                    }
                    else
                    {
                        Require(uri.ValueKind == JsonValueKind.String, "Invalid glTF buffer URI.");
                        string value = uri.GetString()!;
                        const string octets = "data:application/octet-stream;base64,";
                        const string gltf = "data:application/gltf-buffer;base64,";
                        int prefix = value.StartsWith(octets, StringComparison.OrdinalIgnoreCase) ? octets.Length
                            : value.StartsWith(gltf, StringComparison.OrdinalIgnoreCase) ? gltf.Length : 0;
                        Require(prefix != 0, "External or unadapted glTF buffer URI requires a path adapter.");
                        byte[] decoded = Convert.FromBase64String(value[prefix..]);
                        Require(decoded.Length == length && Convert.ToBase64String(decoded) == value[prefix..],
                            "Invalid glTF inline buffer length or noncanonical base64.");
                        payloads.Add(decoded);
                    }
                }
            }
            Require(!bin.HasValue || usedBin, "An unreferenced GLB BIN chunk is not admitted for copy.");
            var imageViews = new List<ReadOnlyMemory<byte>>();
            if (root.TryGetProperty("bufferViews", out var views))
            {
                Require(views.ValueKind == JsonValueKind.Array, "Invalid glTF bufferViews array.");
                foreach (var view in views.EnumerateArray())
                {
                    Require(view.ValueKind == JsonValueKind.Object, "Invalid glTF bufferView.");
                    int buffer = Integer(view, "buffer", 0), length = Integer(view, "byteLength", 1);
                    int offset = view.TryGetProperty("byteOffset", out _) ? Integer(view, "byteOffset", 0) : 0;
                    Require(buffer < lengths.Count && length <= lengths[buffer] && offset <= lengths[buffer] - length,
                        "glTF bufferView is outside its inline buffer.");
                    imageViews.Add(payloads[buffer].Slice(offset, length));
                }
            }
            return embeddedPng ? InspectPngTextures(root, imageViews, validatePng!, readRelativePng)
                : new PngLayout(Array.Empty<string>(), Array.Empty<string>(), Array.Empty<PngTexture>(), Array.Empty<PngBinding>());
        }
        catch (JsonException error) { throw new InvalidDataException("Malformed glTF copy source.", error); }
        catch (FormatException error) { throw new InvalidDataException("Malformed glTF inline buffer.", error); }
    }

    private static void ReadContainer(byte[] bytes, out ReadOnlyMemory<byte> json, out ReadOnlyMemory<byte>? bin)
    {
        Require(bytes.Length >= 20 && bytes.Length % 4 == 0, "Invalid GLB container length.");
        var source = bytes.AsSpan();
        Require(BinaryPrimitives.ReadUInt32LittleEndian(source) == Glb.Magic
            && BinaryPrimitives.ReadUInt32LittleEndian(source[4..]) == 2
            && BinaryPrimitives.ReadUInt32LittleEndian(source[8..]) == bytes.Length, "Invalid GLB header or total length.");
        int cursor = 12; json = default; bin = null;
        while (cursor < bytes.Length)
        {
            Require(bytes.Length - cursor >= 8, "Incomplete GLB chunk header.");
            uint size = BinaryPrimitives.ReadUInt32LittleEndian(source[cursor..]);
            uint type = BinaryPrimitives.ReadUInt32LittleEndian(source[(cursor + 4)..]);
            cursor += 8;
            Require(size % 4 == 0 && size <= bytes.Length - cursor, "Unaligned or out-of-range GLB chunk.");
            var payload = bytes.AsMemory(cursor, (int)size);
            if (json.IsEmpty)
            {
                Require(type == Glb.JsonChunkType && size > 0, "The first GLB chunk must contain JSON.");
                json = payload;
            }
            else
            {
                Require(type == Glb.BinChunkType && !bin.HasValue, "Duplicate or unadapted GLB chunk.");
                bin = payload;
            }
            cursor += (int)size;
        }
        Require(!json.IsEmpty, "Missing GLB JSON chunk.");
    }

    private static void InspectObjectTree(JsonElement node, bool embeddedPng, bool schema = true)
    {
        if (node.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in node.EnumerateArray()) InspectObjectTree(item, embeddedPng, schema);
        }
        else if (node.ValueKind == JsonValueKind.Object)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in node.EnumerateObject())
            {
                Require(names.Add(property.Name), "Duplicate glTF JSON property: " + property.Name);
                if (schema && property.Name == "extensions")
                    Require(property.Value.ValueKind == JsonValueKind.Object && !property.Value.EnumerateObject().MoveNext(),
                        "glTF extensions require a dedicated copy adapter.");
                if (schema && (property.Name is ("normalTexture" or "occlusionTexture" or "emissiveTexture" or "metallicRoughnessTexture")
                    || (!embeddedPng && property.Name == "baseColorTexture")))
                    throw new InvalidDataException("glTF texture bindings require an image copy adapter.");
                // extras is exporter metadata, never a file-read schema. Still reject duplicate
                // properties there, but do not interpret its arbitrary names as glTF fields.
                InspectObjectTree(property.Value, embeddedPng, schema && property.Name != "extras");
            }
        }
    }

    private static PngLayout InspectPngTextures(JsonElement root, List<ReadOnlyMemory<byte>> views,
        Action<ReadOnlyMemory<byte>> validatePng, Func<string, ReadOnlyMemory<byte>>? readRelativePng)
    {
        // Sampler/alternate UV/channel semantics are not forwarded by the current runtime
        // texture resolver. Do not advertise fidelity for those routes through directory copy.
        EmptyArray(root, "samplers");
        int imageCount = 0;
        var imageUris = new List<string?>();
        var externalImages = new List<string>();
        if (root.TryGetProperty("images", out var images))
        {
            Require(images.ValueKind == JsonValueKind.Array, "Invalid glTF images array.");
            foreach (var image in images.EnumerateArray())
            {
                Require(image.ValueKind == JsonValueKind.Object, "Invalid glTF image.");
                bool uri = image.TryGetProperty("uri", out var value), view = image.TryGetProperty("bufferView", out _);
                Require(uri != view, "A copied glTF image requires exactly one source.");
                bool mime = image.TryGetProperty("mimeType", out var mimeType);
                Require(!mime || (mimeType.ValueKind == JsonValueKind.String && mimeType.GetString() == "image/png"), "Only embedded PNG images are adapted.");
                ReadOnlyMemory<byte> pixels;
                string? relativeUri = null;
                if (uri)
                {
                    Require(value.ValueKind == JsonValueKind.String, "Invalid glTF image URI.");
                    string text = value.GetString()!;
                    const string prefix = "data:image/png;base64,";
                    if (text.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    {
                        byte[] decoded = Convert.FromBase64String(text[prefix.Length..]);
                        Require(Convert.ToBase64String(decoded) == text[prefix.Length..], "Noncanonical glTF image base64.");
                        pixels = decoded;
                    }
                    else
                    {
                        Require(readRelativePng != null, "External or unadapted glTF image URI requires a path adapter.");
                        RequireRelativePngUri(text);
                        relativeUri = text; externalImages.Add(text);
                        pixels = readRelativePng!(text);
                    }
                }
                else
                {
                    Require(mime, "A bufferView PNG image requires an explicit MIME type.");
                    int index = Integer(image, "bufferView", 0);
                    Require(index < views.Count, "Invalid glTF image bufferView.");
                    pixels = views[index];
                }
                Require(pixels.Length >= 8 && pixels.Span[..8].SequenceEqual(new byte[] {137,80,78,71,13,10,26,10}), "Embedded image is not a PNG source.");
                // Validate every image, even unused ones. A matching imported-texture set
                // cannot detect an invalid image which the model importer never resolves.
                validatePng(pixels);
                imageUris.Add(relativeUri);
                imageCount++;
            }
        }
        var names = new HashSet<string>(StringComparer.Ordinal);
        var result = new List<string>();
        var texturePlans = new List<PngTexture>();
        var bindingPlans = new List<PngBinding>();
        if (root.TryGetProperty("textures", out var textures))
        {
            Require(textures.ValueKind == JsonValueKind.Array, "Invalid glTF textures array.");
            foreach (var texture in textures.EnumerateArray())
            {
                Require(texture.ValueKind == JsonValueKind.Object, "Invalid glTF texture.");
                int source = Integer(texture, "source", 0);
                Require(source < imageCount && !texture.TryGetProperty("sampler", out _), "Texture source or sampler requires an adapter.");
                Require(texture.TryGetProperty("name", out var name) && name.ValueKind == JsonValueKind.String
                    && !string.IsNullOrWhiteSpace(name.GetString()), "Copied PNG textures require explicit nonempty names.");
                string stableId = name.GetString()!;
                Require(names.Add(stableId), "Duplicate embedded texture names require an identity adapter.");
                texturePlans.Add(new PngTexture(stableId, imageUris[source]));
                if (imageUris[source] == null) result.Add(stableId);
            }
        }
        if (root.TryGetProperty("materials", out var materials))
        {
            Require(materials.ValueKind == JsonValueKind.Array, "Invalid glTF materials array.");
            var materialNames = new HashSet<string>(StringComparer.Ordinal);
            foreach (var material in materials.EnumerateArray())
            {
                Require(material.ValueKind == JsonValueKind.Object, "Invalid glTF material.");
                string? materialName = null;
                if (externalImages.Count != 0)
                {
                    Require(material.TryGetProperty("name", out var name) && name.ValueKind == JsonValueKind.String
                        && !string.IsNullOrWhiteSpace(name.GetString()) && materialNames.Add(name.GetString()!),
                        "Relative PNG materials require explicit unique names.");
                    materialName = name.GetString()!;
                }
                if (!material.TryGetProperty("pbrMetallicRoughness", out var pbr))
                {
                    if (materialName != null) bindingPlans.Add(new PngBinding(materialName, null));
                    continue;
                }
                Require(pbr.ValueKind == JsonValueKind.Object, "Invalid glTF PBR material.");
                if (!pbr.TryGetProperty("baseColorTexture", out var binding))
                {
                    if (materialName != null) bindingPlans.Add(new PngBinding(materialName, null));
                    continue;
                }
                Require(binding.ValueKind == JsonValueKind.Object, "Invalid glTF base color binding.");
                int textureIndex = Integer(binding, "index", 0);
                Require(textureIndex < texturePlans.Count, "Invalid glTF base color texture index.");
                if (binding.TryGetProperty("texCoord", out _)) Require(Integer(binding, "texCoord", 0) == 0, "Only base color UV0 bindings are adapted.");
                if (materialName != null) bindingPlans.Add(new PngBinding(materialName, texturePlans[textureIndex].Name));
            }
        }
        return new PngLayout(result, externalImages, texturePlans, bindingPlans);
    }

    private static void RequireRelativePngUri(string uri)
    {
        Require(uri.Length > 0 && !uri.StartsWith('/') && uri.EndsWith(".png", StringComparison.OrdinalIgnoreCase),
            "Only ordinary relative PNG image URIs are adapted.");
        foreach (char c in uri)
            Require(!char.IsControl(c) && c is not ('%' or '\\' or ':' or '?' or '#' or '<' or '>' or '"' or '|' or '*'),
                "Encoded, rooted or aliased PNG image URIs require a path adapter.");
        foreach (string segment in uri.Split('/'))
        {
            Require(segment.Length != 0 && segment != "." && (segment == ".." || (!segment.EndsWith('.') && !segment.EndsWith(' '))),
                "Aliased PNG path segment.");
            string stem = segment.Split('.')[0].ToUpperInvariant();
            Require(stem is not ("CON" or "PRN" or "AUX" or "NUL")
                && !(stem.Length == 4 && (stem.StartsWith("COM", StringComparison.Ordinal) || stem.StartsWith("LPT", StringComparison.Ordinal))
                    && stem[3] is >= '1' and <= '9'), "Reserved PNG path segment.");
        }
    }

    private static int Integer(JsonElement owner, string name, int minimum)
    {
        Require(owner.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number
            && value.TryGetInt32(out int integer) && integer >= minimum, "Invalid glTF integer: " + name);
        return value.GetInt32();
    }

    private static void EmptyArray(JsonElement root, string name)
    {
        if (root.TryGetProperty(name, out var value))
            Require(value.ValueKind == JsonValueKind.Array && value.GetArrayLength() == 0, "Unadapted glTF copy field: " + name);
    }

    private static void Require(bool value, string message)
    {
        if (!value) throw new InvalidDataException(message);
    }
}
