using System;
using System.Collections.Generic;
using System.IO;
using XEngine.Echo;
using XEngine.Editor.Core;
using XEngine.Editor.Projects;
using XEngine.OrigamiUI;
using XEngine.Runtime;
using XEngine.Runtime.Rendering;
using XEngine.Runtime.Resources;

namespace XEngine.Editor.Inspector;

/// <summary>A single persistent material preset operation. History owns text and GUIDs, never GPU resources.</summary>
internal sealed class MaterialPresetEdit
{
    private sealed record State(Guid Shader, string Properties, string Overrides)
    {
        internal static State FromData(EchoObject data, bool imported = false)
        {
            ValidateEncodedProperties(data["_properties"]);
            var values = Serializer.Deserialize<PropertyState>(data["_properties"])!; ValidateProperties(values);
            var overrides = data.TryGet("_overrides", out var encodedOverrides) && encodedOverrides.TagType != EchoType.Null
                ? Serializer.Deserialize<HashSet<string>>(encodedOverrides)
                : imported ? new HashSet<string>() : null;
            if (overrides == null) throw new IOException("The material overrides are malformed.");
            // Match Material.OnAfterDeserialize's legacy override migration in imported caches.
            if (imported && overrides.Count == 0)
                foreach (string name in values.EnumerateNames()) overrides.Add(name);
            var names = new List<string>(overrides); names.Sort(StringComparer.Ordinal);
            return new(Guid.Parse(data["_shader"]["AssetID"].StringValue),
                CanonicalProperties(values),
                Serializer.Serialize(typeof(List<string>), names).WriteToString());
        }

        internal static State Capture(Material material)
        {
            ValidateProperties(material._properties);
            if (material.ShaderRef.AssetID == Guid.Empty) throw new IOException("A preset requires a persistent Shader.");
            var names = new List<string>(material._overrides); names.Sort(StringComparer.Ordinal);
            return new(material.ShaderRef.AssetID,
                CanonicalProperties(Serializer.Deserialize<PropertyState>(Serializer.Serialize(typeof(PropertyState), material._properties))!),
                Serializer.Serialize(typeof(List<string>), names).WriteToString());
        }

        internal EchoObject Data()
        {
            var data = EchoObject.NewCompound();
            var shader = EchoObject.NewCompound(); shader["AssetID"] = new(Shader.ToString());
            data["_shader"] = shader;
            var context = new SerializationContext();
            data["_properties"] = Serializer.Serialize(typeof(PropertyState),
                Serializer.Deserialize<PropertyState>(EchoObject.ReadFromString(Properties)), context);
            data["_overrides"] = Serializer.Serialize(typeof(HashSet<string>),
                new HashSet<string>(Serializer.Deserialize<List<string>>(EchoObject.ReadFromString(Overrides))!), context);
            return data;
        }
    }

    private readonly WeakReference<EditorAssetBackend> _backend;
    private readonly Guid _guid;
    private readonly string _root, _path, _importer, _metaImporter;
    private readonly MaterialEditorGUI.SavedSourceReceipt _receipt;
    private readonly long _epoch;
    private byte[] _source;
    private readonly State _before, _after;

    private MaterialPresetEdit(Material material, State before, State after)
    {
        var db = EditorAssetBackend.Instance ?? throw new IOException("No material project is open.");
        _backend = new(db); _guid = material.AssetID;
        _root = Project.Current?.AssetsPath ?? throw new IOException("No material project is open.");
        var entry = db.GetEntry(_guid) ?? throw new IOException("The material is no longer indexed.");
        _path = entry.Path; _importer = entry.ImporterType;
        string absolute = db.GetEntryAbsolutePath(entry);
        _metaImporter = entry.SourceMetaImporterType ?? entry.ImporterType;
        _source = File.ReadAllBytes(absolute);
        // A new gesture must not adopt a changed file while editing an older loaded cache.
        // Check the trusted imported timestamp AND authored data from its binary cache; the
        // latter also catches semantic writes that deliberately preserve the source timestamp.
        string cache = Path.Combine(Project.Current!.CachePath, $"{_guid}.asset");
        if (entry.NeedsReimport || File.GetLastWriteTimeUtc(absolute).Ticks != entry.LastModifiedTicks
            || State.FromData(EchoObject.ReadFromString(System.Text.Encoding.UTF8.GetString(_source)), imported: true)
                != State.FromData(EchoObject.ReadFromBinary(new FileInfo(cache)), imported: true))
            throw new IOException("The material source changed since import. Reload the material.");
        MergeSource(EchoObject.ReadFromString(System.Text.Encoding.UTF8.GetString(_source)), before.Data());
        _receipt = MaterialEditorGUI.CaptureSavedSourceReceipt(db, _guid); _epoch = _receipt.Epoch;
        _before = before; _after = after;
    }

    internal static EchoObject CaptureData(Material material) => State.Capture(material).Data();

    internal static bool Change(Preset preset, Material material, bool acceptUnchanged = false)
    {
        if (material.IsDisposed || material.AssetID == Guid.Empty || Origami.IsReadOnly || Application.IsPlaying
            || preset.ResolveTargetType() != typeof(Material)) return false;
        try
        {
            var before = State.Capture(material);
            var data = EchoObject.ReadFromString(preset.Data);
            bool shaderExcluded = preset.Excluded.Contains("_shader");
            bool propertiesExcluded = preset.Excluded.Contains("_properties");
            bool overridesExcluded = preset.Excluded.Contains("_overrides");
            Guid shader = shaderExcluded ? before.Shader : Guid.Parse(data["_shader"]["AssetID"].StringValue);
            if (!shaderExcluded && (shader == Guid.Empty || AssetDatabase.Get(shader) is not Shader { IsDisposed: false }))
                return false;
            string properties = before.Properties, overrides = before.Overrides;
            if (!propertiesExcluded)
            {
                ValidateEncodedProperties(data["_properties"]);
                var values = Serializer.Deserialize<PropertyState>(data["_properties"])
                    ?? throw new IOException("The preset properties are malformed.");
                ValidateProperties(values);
                properties = CanonicalProperties(values);
            }
            if (!overridesExcluded)
            {
                var names = Serializer.Deserialize<HashSet<string>>(data["_overrides"])
                    ?? throw new IOException("The preset overrides are malformed.");
                var sorted = new List<string>(names); sorted.Sort(StringComparer.Ordinal);
                overrides = Serializer.Serialize(typeof(List<string>), sorted).WriteToString();
            }
            var after = new State(shader, properties, overrides);
            if (before == after) return acceptUnchanged;
            var edit = new MaterialPresetEdit(material, before, after);
            // Check source and state before completing an earlier continuous gesture.
            if (edit.Resolve(before, out _) == null) return false;
            Undo.CommitNumericEdits();
            if (!edit.Apply(before, after)) return false;
            Undo.RegisterAssetAction("Apply Material Preset", () => edit.Apply(after, before), () => edit.Apply(before, after));
            return true;
        }
        catch (Exception ex) { Debug.LogWarning("Material preset unchanged: " + ex.Message); return false; }
    }

    private Material? Resolve(State expected, out Guid sourceShader)
    {
        sourceShader = Guid.Empty;
        if (_receipt.Epoch != _epoch || !_backend.TryGetTarget(out var db)
            || !ReferenceEquals(db, EditorAssetBackend.Instance) || _root != Project.Current?.AssetsPath) return null;
        var entry = db.GetEntry(_guid);
        if (entry?.MainAssetType != typeof(Material) || entry.Path != _path || entry.ImporterType != _importer
            || (entry.SourceMetaImporterType ?? entry.ImporterType) != _metaImporter) return null;
        string path = Path.GetFullPath(db.GetEntryAbsolutePath(entry));
        string prefix = Path.GetFullPath(_root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (!path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) || !path.EndsWith(".mat", StringComparison.OrdinalIgnoreCase)
            || !File.Exists(path) || (File.GetAttributes(path) & FileAttributes.ReadOnly) != 0) return null;
        var meta = MetaFile.Read(path + ".meta");
        if (meta.Guid != _guid || meta.ImporterType != _metaImporter) return null;
        if (AssetDatabase.Get(_guid) is not Material { IsDisposed: false } material) return null;
        byte[] bytes = File.ReadAllBytes(path);
        if (!MaterialEditorGUI.MatchesLastSavedSource(material, bytes)
            || (!bytes.AsSpan().SequenceEqual(_source) && !_receipt.Matches(bytes)))
        { MaterialEditorGUI.CancelPendingSave(material); return null; }
        var doc = EchoObject.ReadFromString(System.Text.Encoding.UTF8.GetString(bytes));
        sourceShader = Guid.Parse(doc["_shader"]["AssetID"].StringValue);
        if (sourceShader != expected.Shader && MaterialEditorGUI.PendingShaderSource(material) != sourceShader) return null;
        _source = bytes;
        return State.Capture(material) == expected ? material : null;
    }

    private bool Apply(State expected, State replacement)
    {
        try
        {
            if (Origami.IsReadOnly || Application.IsPlaying) return false;
            var material = Resolve(expected, out Guid sourceShader); if (material == null) return false;
            // Fully deserialize and validate before changing the live material or its save state.
            var data = EchoObject.ReadFromString(replacement.Properties);
            var values = Serializer.Deserialize<PropertyState>(data)!; ValidateProperties(values);
            var names = Serializer.Deserialize<List<string>>(EchoObject.ReadFromString(replacement.Overrides))!;
            MaterialEditorGUI.MarkShaderDirty(material, sourceShader, preserveSourceFields: true, expectedSource: _source);
            // Preserve PropertyState identity; clear recorded draw handles, then restore exact typed buckets.
            material._properties.Clear(); Serializer.DeserializeInto(data, material._properties);
            material._overrides.Clear(); foreach (string name in names) material._overrides.Add(name);
            material.RestoreShaderReference(new(replacement.Shader)); // Invalidate keyword keys and state hash.
            return true;
        }
        catch (Exception ex) { Debug.LogWarning("Material preset unchanged: " + ex.Message); return false; }
    }

    private static void ValidateProperties(PropertyState state)
    {
        if (state._buffers.Count != 0 || state._bufferBindings.Count != 0)
            throw new IOException("Runtime buffers cannot be captured in a material preset.");
        ValidateTextures(state._textures); ValidateTextures(state._textures3D);
        ValidateTextures(state._textures2DArray); ValidateTextures(state._texturesCube);
    }

    private static void ValidateEncodedProperties(EchoObject data)
    {
        foreach (string name in new[] { "_buffers", "_bufferBindings" })
            if (data.TryGet(name, out var bucket) && bucket.TryGet("entries", out var entries)
                && entries.List.Count != 0) throw new IOException("Runtime buffers are not preset values.");
        RejectInline(data);
        var definitions = new HashSet<int>();
        Visit(data, node => { if (node.TryGet("$id", out var id) && !IsIdReference(node)) definitions.Add(Convert.ToInt32(id.Value)); });
        Visit(data, node =>
        {
            if (IsIdReference(node) && !definitions.Contains(Convert.ToInt32(node["$id"].Value)))
                throw new IOException("A material value references an object outside its property state.");
        });
    }

    private static void RejectInline(EchoObject data)
    {
        if (data.TagType == EchoType.Compound)
            foreach (var pair in data.Tags)
            {
                if (pair.Key == "Instance") throw new IOException("Inline runtime resources are not preset values.");
                RejectInline(pair.Value);
            }
        else if (data.TagType == EchoType.List)
            foreach (var item in data.List) RejectInline(item);
    }

    private static void ValidateTextures<T>(Dictionary<string, AssetRef<T>> values) where T : EngineObject
    {
        foreach (var value in values.Values)
            if (value.IsRuntimeResource)
                throw new IOException("Runtime textures cannot be captured in a material preset.");
    }

    private static string CanonicalProperties(PropertyState state)
    {
        state._colors = Ordered(state._colors); state._floats = Ordered(state._floats); state._ints = Ordered(state._ints);
        state._vectors2 = Ordered(state._vectors2); state._vectors3 = Ordered(state._vectors3); state._vectors4 = Ordered(state._vectors4);
        state._matrices = Ordered(state._matrices); state._matrixArr = Ordered(state._matrixArr);
        state._textures = Ordered(state._textures); state._textures3D = Ordered(state._textures3D);
        state._textures2DArray = Ordered(state._textures2DArray); state._texturesCube = Ordered(state._texturesCube);
        return Serializer.Serialize(typeof(PropertyState), state).WriteToString();
    }

    private static Dictionary<string, T> Ordered<T>(Dictionary<string, T> values)
    {
        var names = new List<string>(values.Keys); names.Sort(StringComparer.Ordinal);
        var result = new Dictionary<string, T>(names.Count);
        foreach (string name in names) result.Add(name, values[name]);
        return result;
    }

    private static readonly string[] AuthoredFields = ["_shader", "_properties", "_overrides"];

    // Patch only authored values. Keep source metadata/future fields and rebase incoming Echo
    // object IDs so their new dictionaries cannot collide with retained document objects.
    internal static EchoObject MergeSource(EchoObject source, EchoObject authored)
    {
        var removedIds = new HashSet<int>(); int maxId = 0;
        foreach (string field in AuthoredFields)
            if (source.TryGet(field, out var previous)) Visit(previous, node =>
            { if (node.TryGet("$id", out var id)) removedIds.Add(Convert.ToInt32(id.Value)); });
        Visit(source, node => { if (node.TryGet("$id", out var id)) maxId = Math.Max(maxId, Convert.ToInt32(id.Value)); });
        foreach (var pair in source.Tags)
        {
            if (Array.IndexOf(AuthoredFields, pair.Key) >= 0) continue;
            Visit(pair.Value, node =>
            {
                if (node.TryGet("$ref", out var reference) && removedIds.Contains(Convert.ToInt32(reference.Value)))
                    throw new IOException("A source extension references material values; this preset cannot replace them safely.");
                if (IsIdReference(node) && removedIds.Contains(Convert.ToInt32(node["$id"].Value)))
                    throw new IOException("A source extension references material values; this preset cannot replace them safely.");
            });
        }
        var fields = new EchoObject[AuthoredFields.Length]; var ids = new Dictionary<int, int>();
        for (int i = 0; i < fields.Length; i++)
        {
            fields[i] = authored[AuthoredFields[i]].Clone();
            Visit(fields[i], node => { if (node.TryGet("$id", out var id) && !IsIdReference(node)) ids.TryAdd(Convert.ToInt32(id.Value), ++maxId); });
        }
        for (int i = 0; i < fields.Length; i++)
        {
            Visit(fields[i], node =>
            {
                if (node.TryGet("$id", out var id))
                {
                    if (!ids.TryGetValue(Convert.ToInt32(id.Value), out int replacement))
                        throw new IOException("A preset value has an unsupported external reference.");
                    node["$id"] = new(replacement);
                }
                if (node.TryGet("$ref", out var reference))
                {
                    if (!ids.TryGetValue(Convert.ToInt32(reference.Value), out int replacement))
                        throw new IOException("A preset value has an unsupported external reference.");
                    node["$ref"] = new(replacement);
                }
            });
        }
        var result = source.Clone();
        for (int i = 0; i < fields.Length; i++) result[AuthoredFields[i]] = fields[i];
        return result;
    }

    private static bool IsIdReference(EchoObject node)
        => node.Value is Dictionary<string, EchoObject> fields && fields.ContainsKey("$id")
            && (fields.Count == 1 || (fields.Count == 2 && fields.ContainsKey("$type")));

    private static void Visit(EchoObject data, Action<EchoObject> action)
    {
        if (data.TagType == EchoType.Compound)
        {
            action(data);
            foreach (var pair in data.Tags) Visit(pair.Value, action);
        }
        else if (data.TagType == EchoType.List)
            foreach (var item in data.List) Visit(item, action);
    }
}
