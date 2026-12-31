using System;
using System.Collections.Generic;
using System.Globalization;

using XEngine.Echo;

namespace XEngine.Ai.Host;

/// <summary>
/// Addresses the properties in a material's <c>_properties</c>. Every bucket (<c>_floats</c>,
/// <c>_colors</c>, <c>_textures</c>, …) is an Echo dictionary, which Echo writes as
/// <c>{"$id":n,"entries":[{"key":k,"value":v}]}</c> (ThirdParty/Echo DictionaryFormat) and still
/// reads in the older plain form <c>{k: v}</c> (the engine's own Assets/Defaults/*.mat use it).
/// Readers here accept both; writers keep the form the bucket already has, and new buckets are
/// created in the engine-written <c>entries</c> form.
/// </summary>
internal static class MaterialEchoBuckets
{
    /// <summary>The buckets of the engine's PropertyState, in the order its .mat files list them.</summary>
    internal static readonly string[] All =
    [
        "_colors", "_vectors2", "_vectors3", "_vectors4", "_floats", "_ints", "_matrices", "_matrixArr",
        "_floatArr", "_vector4Arr", "_textures", "_textures3D", "_textures2DArray", "_texturesCube",
        "_buffers", "_bufferBindings",
    ];

    private static readonly string[] AssetRefBuckets = ["_textures", "_textures3D", "_textures2DArray", "_texturesCube"];

    /// <summary>A new bucket in the engine-written form. <paramref name="id"/> is 0 for a bucket added
    /// into an existing file, where a made-up id could shadow a real reference.</summary>
    internal static EchoObject NewBucket(int id)
    {
        EchoObject c = EchoObject.NewCompound();
        if (id > 0) c["$id"] = new EchoObject(id);
        c["entries"] = EchoObject.NewList();
        return c;
    }

    /// <summary>Lists the (name, value) of every property in a bucket, in either form.</summary>
    internal static IEnumerable<(string Name, EchoObject? Value)> Enumerate(EchoObject bucket)
    {
        if (bucket.TagType != EchoType.Compound) yield break;
        if (bucket.TryGet("entries", out EchoObject? entries) && entries!.TagType == EchoType.List)
        {
            foreach (EchoObject entry in entries.List)
            {
                if (entry.TagType != EchoType.Compound) continue;
                if (!TryGetEither(entry, "key", "Key", out EchoObject? key) || key!.TagType != EchoType.String) continue;
                entry.TryGet("value", out EchoObject? value);
                yield return (key.StringValue, value);
            }
            yield break;
        }

        foreach (string name in bucket.GetNames())
        {
            if (name.StartsWith('$')) continue;
            yield return (name, bucket.Get(name));
        }
    }

    /// <summary>
    /// Applies one patch to a material. "<c>_properties/_floats/_X</c>" (the "<c>_properties/</c>"
    /// segment is optional) sets the whole property from the value text of its bucket: "r,g,b,a" for a
    /// color, "x,y[,z[,w]]" for a vector, a number, or a texture GUID. "<c>_properties/_colors/_MainColor/R</c>"
    /// sets one field of a compound value. Any other path is a plain Echo pointer (<c>_shader/AssetID</c>).
    /// A material written by the earlier host, whose entries Echo cannot read, is repaired on the way.
    /// </summary>
    internal static void Apply(EchoObject materialRoot, string path, string value)
    {
        if (!TryParsePropertyPath(path, out string bucketName, out string key, out string? field))
        {
            EchoFacade.SetPathValue(materialRoot, path, value);
            return;
        }

        EchoObject properties;
        if (materialRoot.TryGet("_properties", out EchoObject? found) && found!.TagType == EchoType.Compound)
            properties = found;
        else
            materialRoot["_properties"] = properties = EchoObject.NewCompound();

        // The earlier host wrote "Key"/"Value" entries, which Echo's reader rejects: a material with any
        // property failed to load. Rename them all, so the patched material loads again.
        foreach (string name in properties.GetNames())
        {
            if (properties.TryGet(name, out EchoObject? bucket) && bucket!.TagType == EchoType.Compound)
                RepairEntries(bucket);
        }

        if (properties.TryGet(bucketName, out EchoObject? existing) && existing!.TagType == EchoType.Compound)
        {
            Apply(existing, bucketName, key, field, value);
            return;
        }

        EchoObject created = NewBucket(0);
        properties[bucketName] = created;
        Apply(created, bucketName, key, field, value);
    }

    private static void Apply(EchoObject bucket, string bucketName, string key, string? field, string value)
    {
        if (field is null)
        {
            SetValue(bucket, key, ParseValue(bucketName, value));
            return;
        }

        // One field of a compound value: find or create the value, then set the leaf.
        EchoObject current = GetOrCreateValue(bucket, key, () => DefaultValue(bucketName));
        string[] fields = field.Split('/');
        for (int i = 0; i < fields.Length - 1; i++)
        {
            if (current.TryGet(fields[i], out EchoObject? next) && next!.TagType == EchoType.Compound)
            {
                current = next;
                continue;
            }
            EchoObject made = EchoObject.NewCompound();
            current[fields[i]] = made;
            current = made;
        }

        string leaf = fields[^1];
        // Asset IDs are GUID text, never numbers: an all-digit GUID would otherwise land as a float.
        current[leaf] = leaf == "AssetID"
            ? new EchoObject(value.Trim())
            : EchoFacade.ParseLiteral(value, current.TryGet(leaf, out EchoObject? existing) ? existing : null);
    }

    private static void RepairEntries(EchoObject bucket)
    {
        foreach (EchoObject entry in EntriesOf(bucket))
        {
            if (entry.TagType != EchoType.Compound) continue;
            Rename(entry, "Key", "key");
            Rename(entry, "Value", "value");
        }
    }

    private static void Rename(EchoObject compound, string from, string to)
    {
        if (!compound.Contains(from)) return;
        if (compound.Contains(to)) compound.Remove(from);
        else compound.Rename(from, to);
    }

    /// <summary>Parses "_properties/_colors/_MainColor/R" into bucket, property and the optional
    /// field path inside the property's value (null for the whole value).</summary>
    private static bool TryParsePropertyPath(string path, out string bucket, out string key, out string? field)
    {
        bucket = key = "";
        field = null;
        string[] segs = path.Trim().TrimStart('/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        int i = segs.Length > 0 && segs[0] == "_properties" ? 1 : 0;
        if (segs.Length < i + 2 || Array.IndexOf(All, segs[i]) < 0) return false;
        bucket = segs[i];
        key = segs[i + 1];
        if (segs.Length > i + 2) field = string.Join('/', segs[(i + 2)..]);
        return true;
    }

    private static EchoObject ParseValue(string bucketName, string raw)
    {
        if (Array.IndexOf(AssetRefBuckets, bucketName) >= 0)
        {
            EchoObject assetRef = EchoObject.NewCompound();
            assetRef["AssetID"] = new EchoObject(raw.Trim());
            return assetRef;
        }
        if (bucketName == "_colors") return ParseComponents(raw, "R", "G", "B", "A", lastDefault: 1f);
        if (bucketName == "_vectors2") return ParseComponents(raw, "X", "Y", null, null, lastDefault: 0f);
        if (bucketName == "_vectors3") return ParseComponents(raw, "X", "Y", "Z", null, lastDefault: 0f);
        if (bucketName == "_vectors4") return ParseComponents(raw, "X", "Y", "Z", "W", lastDefault: 0f);
        if (bucketName == "_floats") return new EchoObject(ParseFloat(raw));
        if (bucketName == "_ints") return new EchoObject(ParseInt(raw));
        throw new InvalidOperationException(
            $"Cannot set a whole '{bucketName}' value from '{raw}': set its fields individually " +
            "(e.g. _properties/_matrices/_X/M11).");
    }

    /// <summary>The value a missing compound starts from when only one of its fields is patched.</summary>
    private static EchoObject DefaultValue(string bucketName) => bucketName switch
    {
        // White, like the engine's own fallback for an unset color.
        "_colors" => ParseComponents("1,1,1,1", "R", "G", "B", "A", lastDefault: 1f),
        "_vectors2" => ParseComponents("", "X", "Y", null, null, lastDefault: 0f),
        "_vectors3" => ParseComponents("", "X", "Y", "Z", null, lastDefault: 0f),
        "_vectors4" => ParseComponents("", "X", "Y", "Z", "W", lastDefault: 0f),
        _ => EchoObject.NewCompound(),
    };

    /// <summary>"r,g,b,a" (or any separator) into {R,G,B,A}; a missing component is 0, except the
    /// last one, which is <paramref name="lastDefault"/>.</summary>
    private static EchoObject ParseComponents(string raw, string n0, string n1, string? n2, string? n3, float lastDefault)
    {
        string[] names = n2 is null ? [n0, n1] : n3 is null ? [n0, n1, n2] : [n0, n1, n2, n3];
        string[] parts = raw.Trim().Trim('[', ']', '(', ')').Split([',', ' '], StringSplitOptions.RemoveEmptyEntries);

        EchoObject c = EchoObject.NewCompound();
        for (int i = 0; i < names.Length; i++)
        {
            c[names[i]] = new EchoObject(i < parts.Length
                ? ParseFloat(parts[i])
                : (i == names.Length - 1 ? lastDefault : 0f));
        }
        return c;
    }

    private static float ParseFloat(string raw) =>
        float.TryParse(raw.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out float v) ? v : 0f;

    private static int ParseInt(string raw) =>
        int.TryParse(raw.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int v) ? v : 0;

    private static bool TryGetEither(EchoObject c, string a, string b, out EchoObject? value) =>
        c.TryGet(a, out value) || c.TryGet(b, out value);

    private static List<EchoObject> EntriesOf(EchoObject bucket) =>
        bucket.TryGet("entries", out EchoObject? entries) && entries!.TagType == EchoType.List
            ? entries.List
            : [];

    /// <summary>Replaces or adds a property value, keeping the bucket's form.</summary>
    private static void SetValue(EchoObject bucket, string key, EchoObject value)
    {
        if (bucket.TryGet("entries", out EchoObject? entries) && entries!.TagType == EchoType.List)
        {
            EchoObject? entry = FindEntry(entries.List, key);
            if (entry is null)
            {
                entry = EchoObject.NewCompound();
                entry["key"] = new EchoObject(key);
                entry["value"] = value;
                entries.ListAdd(entry);
                return;
            }
            entry["value"] = value;
            return;
        }

        bucket[key] = value;
    }

    /// <summary>The property's compound value, created with <paramref name="create"/> when missing
    /// (or when it is a scalar that has no fields), keeping the bucket's form.</summary>
    private static EchoObject GetOrCreateValue(EchoObject bucket, string key, Func<EchoObject> create)
    {
        if (bucket.TryGet("entries", out EchoObject? entries) && entries!.TagType == EchoType.List)
        {
            EchoObject? entry = FindEntry(entries.List, key);
            if (entry is not null && entry.TryGet("value", out EchoObject? value) && value!.TagType == EchoType.Compound)
                return value;
            EchoObject made = create();
            if (entry is null)
            {
                entry = EchoObject.NewCompound();
                entry["key"] = new EchoObject(key);
                entry["value"] = made;
                entries.ListAdd(entry);
            }
            else
            {
                entry["value"] = made;
            }
            return made;
        }

        if (bucket.TryGet(key, out EchoObject? legacy) && legacy!.TagType == EchoType.Compound) return legacy;
        EchoObject created = create();
        bucket[key] = created;
        return created;
    }

    private static EchoObject? FindEntry(List<EchoObject> entries, string key)
    {
        foreach (EchoObject entry in entries)
        {
            if (entry.TagType != EchoType.Compound) continue;
            if (TryGetEither(entry, "key", "Key", out EchoObject? k) && k!.TagType == EchoType.String
                && string.Equals(k.StringValue, key, StringComparison.Ordinal))
                return entry;
        }
        return null;
    }
}
