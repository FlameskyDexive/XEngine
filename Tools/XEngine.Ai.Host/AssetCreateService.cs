using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using XEngine.Ai.Protocol;
using XEngine.Data.Provenance;
using XEngine.Echo;
using ChangeProvenance = XEngine.Data.Provenance.ChangeProvenance;

namespace XEngine.Ai.Host;

/// <summary>Result of creating a new native Echo asset (.mat or .scene) offline.</summary>
public sealed record AssetCreateResult(
    string TargetAsset,
    string Guid,
    string Importer,
    bool Overwritten,
    bool DryRun,
    string ContentHash,
    string Summary);

/// <summary>
/// Offline creation of native XEngine Echo <c>.mat</c> and <c>.scene</c> assets with normal
/// <c>.meta</c> minting (preserving existing <c>.meta</c> GUID on overwrite — never altering XEngine's
/// GUID generation policy) and journaled provenance.
/// </summary>
public sealed class AssetCreateService
{
    private readonly ProjectDescriptor _project;
    private readonly ChangeJournal _journal;

    public AssetCreateService(ProjectDescriptor project, ChangeJournal journal)
    {
        _project = project;
        _journal = journal;
    }

    public async Task<AssetCreateResult> CreateMaterialAsync(
        string destinationRelative,
        string shaderSpec,
        IReadOnlyList<SceneFieldPatch>? properties,
        ChangeProvenance provenance,
        bool overwrite,
        bool dryRun,
        CancellationToken cancellationToken = default)
    {
        string normalized = NormalizeAssetPath(destinationRelative, ".mat");
        string abs = _project.ResolveAssetPath(normalized);
        bool exists = File.Exists(abs);
        if (exists && !overwrite)
            throw new InvalidOperationException($"asset_exists: '{normalized}' already exists. Pass overwrite=true to replace.");

        if (!BuiltInShaderCatalog.TryResolveShaderGuid(
                string.IsNullOrWhiteSpace(shaderSpec) ? "Default/Standard" : shaderSpec,
                _project.ProjectRoot,
                out Guid shaderGuid,
                out string shaderLabel))
        {
            throw new ArgumentException(
                $"Unknown shader '{shaderSpec}'. Pass a built-in name (e.g. Default/Standard, Default/Unlit, Default/Sprite, Default/Particle), a project .shader path, or a shader GUID.");
        }

        string guid = ResolveGuidForWrite(abs + ".meta", exists && overwrite);
        EchoObject mat = BuildEmptyMaterialEcho(Path.GetFileNameWithoutExtension(abs), shaderGuid);
        if (properties is { Count: > 0 })
        {
            foreach (SceneFieldPatch patch in properties)
                ApplyMaterialPatch(mat, patch);
        }

        string afterHash = ProvenancedDelta.ContentHash(mat);
        string summary = $"Created material '{normalized}' using {shaderLabel} (GUID {guid[..8]}...).";
        if (!dryRun)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(abs)!);
            WriteTextAtomic(abs, mat.WriteToString());
            WriteMetaAtomic(abs + ".meta", guid, "MaterialImporter", 1);
            await RecordCreateAsync(normalized, exists && overwrite ? "material_overwrite" : "material_create",
                summary, afterHash, provenance, cancellationToken);
        }

        return new AssetCreateResult(normalized, guid, "MaterialImporter", exists && overwrite, dryRun, afterHash, summary);
    }

    public async Task<AssetCreateResult> CreateSceneAsync(
        string destinationRelative,
        string template,
        ChangeProvenance provenance,
        bool overwrite,
        bool dryRun,
        CancellationToken cancellationToken = default)
    {
        string normalized = NormalizeAssetPath(destinationRelative, ".scene");
        string abs = _project.ResolveAssetPath(normalized);
        bool exists = File.Exists(abs);
        if (exists && !overwrite)
            throw new InvalidOperationException($"asset_exists: '{normalized}' already exists. Pass overwrite=true to replace.");

        string tmpl = string.IsNullOrWhiteSpace(template) ? "3d-default" : template.Trim().ToLowerInvariant();
        if (tmpl is not ("empty" or "3d-default" or "2d-default"))
            throw new ArgumentException($"Unknown scene template '{template}'. Expected empty | 3d-default | 2d-default.");

        string guid = ResolveGuidForWrite(abs + ".meta", exists && overwrite);
        EchoObject scene = BuildSceneEcho(tmpl);
        string afterHash = ProvenancedDelta.ContentHash(scene);
        string summary = $"Created scene '{normalized}' (template={tmpl}, GUID {guid[..8]}...).";

        if (!dryRun)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(abs)!);
            WriteTextAtomic(abs, scene.WriteToString());
            WriteMetaAtomic(abs + ".meta", guid, "SceneImporter", AssetWriter.InferImporterVersion("SceneImporter"));
            await RecordCreateAsync(normalized, exists && overwrite ? "scene_overwrite" : "scene_create",
                summary, afterHash, provenance, cancellationToken);
        }

        return new AssetCreateResult(normalized, guid, "SceneImporter", exists && overwrite, dryRun, afterHash, summary);
    }

    internal static EchoObject BuildEmptyMaterialEcho(string name, Guid shaderGuid)
    {
        EchoObject root = EchoObject.NewCompound();
        root["$id"] = new EchoObject(1);
        root["$type"] = new EchoObject("XEngine.Runtime.Resources.Material, XEngine.Runtime");
        root["Name"] = new EchoObject(name);

        EchoObject shaderRef = EchoObject.NewCompound();
        shaderRef["AssetID"] = new EchoObject(shaderGuid.ToString());
        root["_shader"] = shaderRef;

        EchoObject props = EchoObject.NewCompound();
        props["$id"] = new EchoObject(2);
        props["_colors"] = MakeEntriesCompound(3);
        props["_vectors2"] = MakeEntriesCompound(4);
        props["_vectors3"] = MakeEntriesCompound(5);
        props["_vectors4"] = MakeEntriesCompound(6);
        props["_floats"] = MakeEntriesCompound(7);
        props["_ints"] = MakeEntriesCompound(8);
        props["_matrices"] = MakeEntriesCompound(9);
        props["_matrixArr"] = MakeEntriesCompound(10);
        props["_textures"] = MakeEntriesCompound(11);
        root["_properties"] = props;
        return root;
    }

    internal static void ApplyMaterialPatch(EchoObject materialRoot, SceneFieldPatch patch)
    {
        string path = patch.Path.Trim().TrimStart('/');
        EchoObject props = materialRoot.Get("_properties")!;

        // Support ergonomic property paths like "_textures/_MainTex" or "_colors/_MainColor" or
        // "_floats/_AlphaCutoff" or "_ints/_Cull" or "_vectors2/_Tiling" or "_vectors4/_FaceX".
        string[] segs = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segs.Length >= 2 && segs[0] is "_textures" or "_colors" or "_floats" or "_ints" or "_vectors2" or "_vectors3" or "_vectors4")
        {
            string bucket = segs[0];
            string key = segs[1];
            EchoObject? bucketCompound = props.Get(bucket);
            if (bucketCompound is null) return;
            EchoObject entries = bucketCompound.Get("entries")!;
            EchoObject? existing = FindEntry(entries, key);
            if (existing is null)
            {
                existing = EchoObject.NewCompound();
                existing["Key"] = new EchoObject(key);
                entries.ListAdd(existing);
            }

            existing["Value"] = bucket switch
            {
                "_textures" => MakeAssetRefValue(patch.Value),
                "_colors" => ParseColorValue(patch.Value),
                "_floats" => new EchoObject(ParseFloat(patch.Value)),
                "_ints" => new EchoObject(ParseInt(patch.Value)),
                "_vectors2" => ParseVectorValue(patch.Value, 2),
                "_vectors3" => ParseVectorValue(patch.Value, 3),
                "_vectors4" => ParseVectorValue(patch.Value, 4),
                _ => new EchoObject(patch.Value),
            };
            return;
        }

        EchoFacade.SetPathValue(materialRoot, path, patch.Value);
    }

    internal static EchoObject BuildSceneEcho(string template)
    {
        int nextId = 2;
        EchoObject root = EchoObject.NewCompound();
        root["$id"] = new EchoObject(1);
        root["$type"] = new EchoObject("XEngine.Runtime.Resources.Scene, XEngine.Runtime, Version=1.0.0.0, Culture=neutral, PublicKeyToken=null");

        EchoObject ser = EchoObject.NewCompound();
        ser["$id"] = new EchoObject(nextId++);
        EchoObject array = EchoObject.NewList();
        ser["array"] = array;
        root["serializeObj"] = ser;

        if (template is "3d-default" or "2d-default")
        {
            bool is2d = template == "2d-default";
            EchoObject camGo = MakeGameObject("Main Camera", ref nextId,
                pos: is2d ? (0f, 0f, -10f) : (0f, 1f, -10f));
            EchoObject cam = ComponentRegistry.MakeMinimalNode(ComponentRegistry.ResolveTypeString("Camera")!);
            cam["FieldOfView"] = new EchoObject(60f);
            cam["NearClipPlane"] = new EchoObject(0.1f);
            cam["FarClipPlane"] = new EchoObject(1000f);
            if (is2d)
            {
                cam["Projection"] = new EchoObject(1);
                cam["OrthographicSize"] = new EchoObject(5f);
            }
            camGo.Get("Components")!.ListAdd(cam);
            camGo.Get("Components")!.ListAdd(ComponentRegistry.MakeMinimalNode(ComponentRegistry.ResolveTypeString("AudioListener")!));
            array.ListAdd(camGo);

            if (!is2d)
            {
                EchoObject lightGo = MakeGameObject("Directional Light", ref nextId,
                    pos: (0f, 3f, 0f),
                    rot: (0.40821788f, -0.23456968f, 0.10938163f, 0.8754261f));
                EchoObject light = ComponentRegistry.MakeMinimalNode(ComponentRegistry.ResolveTypeString("DirectionalLight")!);
                light["Intensity"] = new EchoObject(1f);
                lightGo.Get("Components")!.ListAdd(light);
                array.ListAdd(lightGo);
            }
            else
            {
                EchoObject esGo = MakeGameObject("EventSystem", ref nextId);
                esGo.Get("Components")!.ListAdd(ComponentRegistry.MakeMinimalNode(ComponentRegistry.ResolveTypeString("EventSystem")!));
                array.ListAdd(esGo);
            }
        }

        EchoFacade.RebuildIdentifierArrays(root);
        return root;
    }

    internal static EchoObject MakeGameObject(
        string name,
        ref int nextEchoId,
        (float X, float Y, float Z)? pos = null,
        (float X, float Y, float Z, float W)? rot = null,
        (float X, float Y, float Z)? scale = null,
        string? identifier = null)
    {
        var p = pos ?? (0f, 0f, 0f);
        var r = rot ?? (0f, 0f, 0f, 1f);
        var s = scale ?? (1f, 1f, 1f);

        EchoObject go = EchoObject.NewCompound();
        go["$id"] = new EchoObject(nextEchoId++);
        go["$type"] = new EchoObject("XEngine.Runtime.GameObject, XEngine.Runtime, Version=1.0.0.0, Culture=neutral, PublicKeyToken=null");
        go["Name"] = new EchoObject(name);
        go["AssetPath"] = new EchoObject("");
        go["Identifier"] = new EchoObject(identifier ?? Guid.NewGuid().ToString());
        go["Static"] = new EchoObject((byte)0);
        go["Enabled"] = new EchoObject((byte)1);
        go["EnabledInHierarchy"] = new EchoObject((byte)1);
        go["TagIndex"] = new EchoObject(0);
        go["LayerIndex"] = new EchoObject(0);
        go["HideFlags"] = new EchoObject(0);

        EchoObject tr = EchoObject.NewCompound();
        tr["$id"] = new EchoObject(nextEchoId++);
        tr["$type"] = new EchoObject("XEngine.Vector.Transform, XEngine.Runtime, Version=1.0.0.0, Culture=neutral, PublicKeyToken=null");
        tr["_localPosition"] = MakeFloat3(p.X, p.Y, p.Z);
        tr["_localScale"] = MakeFloat3(s.X, s.Y, s.Z);
        tr["_localRotation"] = MakeQuaternion(r.X, r.Y, r.Z, r.W);
        go["Transform"] = tr;
        go["Components"] = EchoObject.NewList();
        go["Children"] = EchoObject.NewList();
        return go;
    }

    internal static EchoObject MakeFloat3(float x, float y, float z)
    {
        EchoObject v = EchoObject.NewCompound();
        v["X"] = new EchoObject(x);
        v["Y"] = new EchoObject(y);
        v["Z"] = new EchoObject(z);
        return v;
    }

    internal static EchoObject MakeQuaternion(float x, float y, float z, float w)
    {
        EchoObject q = EchoObject.NewCompound();
        q["X"] = new EchoObject(x);
        q["Y"] = new EchoObject(y);
        q["Z"] = new EchoObject(z);
        q["W"] = new EchoObject(w);
        return q;
    }

    internal static string ResolveGuidForWrite(string metaPath, bool preserveExisting)
    {
        if (preserveExisting && File.Exists(metaPath))
        {
            try
            {
                EchoObject existing = EchoObject.ReadFromString(File.ReadAllText(metaPath));
                if (existing.TryGet("guid", out EchoObject? g) && g!.TagType == EchoType.String && !string.IsNullOrWhiteSpace(g.StringValue))
                    return g.StringValue;
            }
            catch { /* mint fresh */ }
        }
        return Guid.NewGuid().ToString("N");
    }

    internal static void WriteMetaAtomic(string metaPath, string guid, string importer, int version, EchoObject? settings = null)
    {
        EchoObject meta = EchoObject.NewCompound();
        meta["guid"] = new EchoObject(guid);
        meta["importer"] = new EchoObject(importer);
        meta["importerVersion"] = new EchoObject(version);
        if (settings is not null)
            meta["settings"] = settings;
        WriteTextAtomic(metaPath, meta.WriteToString());
    }

    internal static void WriteTextAtomic(string path, string content)
    {
        string tmp = path + ".tmp";
        File.WriteAllText(tmp, content);
        File.Move(tmp, path, overwrite: true);
    }

    private async Task RecordCreateAsync(
        string targetAsset, string operation, string summary, string afterHash,
        ChangeProvenance provenance, CancellationToken cancellationToken)
    {
        EchoObject delta = EchoObject.NewCompound();
        delta["operation"] = new EchoObject(operation);
        delta["summary"] = new EchoObject(summary);
        EchoObject enriched = ProvenancedDelta.WithProvenance(delta, provenance);
        await _journal.AppendAsync(targetAsset, enriched, provenance, "", afterHash, cancellationToken);
    }

    private static string NormalizeAssetPath(string path, string requiredExt)
    {
        string clean = path.Trim().Replace('\\', '/').TrimStart('/');
        if (!clean.EndsWith(requiredExt, StringComparison.OrdinalIgnoreCase))
            clean += requiredExt;
        return clean.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase) ? clean : "Assets/" + clean;
    }

    private static EchoObject MakeEntriesCompound(int id)
    {
        EchoObject c = EchoObject.NewCompound();
        c["$id"] = new EchoObject(id);
        c["entries"] = EchoObject.NewList();
        return c;
    }

    private static EchoObject? FindEntry(EchoObject entries, string key)
    {
        foreach (EchoObject item in entries.List)
        {
            if (item.TryGet("Key", out EchoObject? k) && k!.TagType == EchoType.String
                && string.Equals(k.StringValue, key, StringComparison.Ordinal))
                return item;
        }
        return null;
    }

    private static EchoObject MakeAssetRefValue(string guid)
    {
        EchoObject c = EchoObject.NewCompound();
        c["AssetID"] = new EchoObject(guid.Trim());
        return c;
    }

    private static EchoObject ParseColorValue(string raw)
    {
        float[] comps = ParseFloatList(raw, 4, defaultLast: 1f);
        EchoObject c = EchoObject.NewCompound();
        c["R"] = new EchoObject(comps[0]);
        c["G"] = new EchoObject(comps[1]);
        c["B"] = new EchoObject(comps[2]);
        c["A"] = new EchoObject(comps[3]);
        return c;
    }

    private static EchoObject ParseVectorValue(string raw, int dim)
    {
        float[] comps = ParseFloatList(raw, dim, defaultLast: 0f);
        EchoObject c = EchoObject.NewCompound();
        c["X"] = new EchoObject(comps[0]);
        c["Y"] = new EchoObject(comps[1]);
        if (dim >= 3) c["Z"] = new EchoObject(comps[2]);
        if (dim >= 4) c["W"] = new EchoObject(comps[3]);
        return c;
    }

    private static float[] ParseFloatList(string raw, int dim, float defaultLast)
    {
        string trimmed = raw.Trim().Trim('[', ']', '(', ')');
        string[] parts = trimmed.Split([',', ' '], StringSplitOptions.RemoveEmptyEntries);
        var result = new float[dim];
        for (int i = 0; i < dim; i++)
        {
            result[i] = i < parts.Length
                ? ParseFloat(parts[i])
                : (i == dim - 1 ? defaultLast : 0f);
        }
        return result;
    }

    private static float ParseFloat(string raw) =>
        float.TryParse(raw.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out float v) ? v : 0f;

    private static int ParseInt(string raw) =>
        int.TryParse(raw.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int v) ? v : 0;
}
