using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using XEngine.Ai.Protocol;
using XEngine.Data.Provenance;
using XEngine.Echo;
using XEngine.UnityImporter.Editor;
using ChangeProvenance = XEngine.Data.Provenance.ChangeProvenance;

namespace XEngine.Ai.Host.UnityMigration;

/// <summary>
/// Converts standalone Unity YAML <c>.anim</c> files (ClassID 74) into native XEngine Echo
/// <c>.anim</c> assets: TRS bone curves (position, quaternion rotation, Euler→quaternion rotation,
/// scale), blend-shape weight tracks, generic float property curves, 2D sprite frame tracks, and
/// animation events. Preserves XEngine's standard GUID strategy and updates
/// <c>.xengine/migration/unity-guid-map.json</c>.
/// </summary>
internal static class UnityAnimClipConverter
{
    private const string ClipType =
        "XEngine.Runtime.AnimationClip, XEngine.Runtime, Version=1.0.0.0, Culture=neutral, PublicKeyToken=null";
    private const string CurveType =
        "XEngine.Runtime.AnimationCurve, XEngine.Runtime, Version=1.0.0.0, Culture=neutral, PublicKeyToken=null";

    private sealed class BoneAccumulator
    {
        public string BoneName { get; }
        public List<KeySample>? PosX, PosY, PosZ;
        public List<KeySample>? RotX, RotY, RotZ, RotW;
        public List<KeySample>? ScaleX, ScaleY, ScaleZ;
        public BoneAccumulator(string name) => BoneName = name;
    }

    private readonly record struct KeySample(float Time, float Value, float InSlope, float OutSlope);

    public static async Task<UnityClipConvertResult> ConvertAsync(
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
        string destRelRoot = NormalizeDestRoot(destinationRootRel);

        Dictionary<string, string>? pathMap = UnityMigrationLedger.ParsePathMapJson(pathMapJson);
        Dictionary<string, UnityGuidMapEntry> guidMap = UnityMigrationLedger.LoadGuidMap(targetProject.ProjectRoot);
        var warnings = new List<string>();

        int converted = 0, skipped = 0, totalBoneCurves = 0, totalFloatCurves = 0, totalEvents = 0;

        foreach (string srcFile in Directory.EnumerateFiles(srcAssetsDir, "*.anim", SearchOption.AllDirectories))
        {
            cancellationToken.ThrowIfCancellationRequested();
            string srcRel = Path.GetRelativePath(srcAssetsDir, srcFile).Replace('\\', '/');
            if (!UnityMigrationLedger.MatchesFilters(srcRel, includeGlobs, excludeGlobs))
            {
                skipped++;
                continue;
            }

            if (!UnityAssetSniffer.IsUnityYaml(srcFile))
            {
                warnings.Add($"Skipping non-YAML animation clip '{srcRel}'.");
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
                string? existingUGuid = UnityMigrationLedger.ReadUnityMetaGuid(srcFile + ".meta");
                if (existingUGuid is not null && File.Exists(destMetaAbs))
                {
                    string existingEGuid = AssetCreateService.ResolveGuidForWrite(destMetaAbs, preserveExisting: true);
                    guidMap[existingUGuid] = new UnityGuidMapEntry(
                        existingUGuid, srcRel, destRel, existingEGuid, "AnimationClip", "ScriptableObjectImporter");
                }
                skipped++;
                continue;
            }

            List<UnityYamlDocument> docs;
            try
            {
                docs = UnityYaml.ParseFile(srcFile);
            }
            catch (Exception ex)
            {
                warnings.Add($"Failed to parse Unity clip '{srcRel}': {ex.Message}");
                skipped++;
                continue;
            }

            UnityYamlDocument? clipDoc = docs.FirstOrDefault(d => d.ClassId == 74);
            if (clipDoc is null)
            {
                warnings.Add($"No AnimationClip (ClassID 74) document in '{srcRel}'.");
                skipped++;
                continue;
            }

            EchoObject clipEcho = ConvertClipDocument(
                clipDoc.Root, Path.GetFileNameWithoutExtension(srcFile), guidMap,
                out int boneCount, out int floatCount, out int evCount);

            totalBoneCurves += boneCount;
            totalFloatCurves += floatCount;
            totalEvents += evCount;

            string engineGuid = AssetCreateService.ResolveGuidForWrite(destMetaAbs, preserveExisting: destExists && overwrite);
            if (!dryRun)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(destAbs)!);
                AssetCreateService.WriteTextAtomic(destAbs, clipEcho.WriteToString());
                AssetCreateService.WriteMetaAtomic(destMetaAbs, engineGuid, "ScriptableObjectImporter", 1);
            }

            string? unityGuid = UnityMigrationLedger.ReadUnityMetaGuid(srcFile + ".meta");
            if (unityGuid is not null)
            {
                guidMap[unityGuid] = new UnityGuidMapEntry(
                    unityGuid, srcRel, destRel, engineGuid, "AnimationClip", "ScriptableObjectImporter");
            }

            converted++;
        }

        if (!dryRun)
        {
            UnityMigrationLedger.SaveGuidMap(targetProject.ProjectRoot, guidMap);
            EchoObject delta = EchoObject.NewCompound();
            delta["operation"] = new EchoObject("unity_convert_clips");
            delta["summary"] = new EchoObject($"Converted {converted} Unity .anim clip(s) into '{destRelRoot}' ({totalBoneCurves} bone tracks, {totalFloatCurves} float curves, {totalEvents} events).");
            await journal.AppendAsync(destRelRoot, ProvenancedDelta.WithProvenance(delta, provenance), provenance, "", "", cancellationToken);
        }

        return new UnityClipConvertResult(
            srcRoot, destRelRoot, dryRun, converted, skipped,
            totalBoneCurves, totalFloatCurves, totalEvents, warnings);
    }

    internal static EchoObject ConvertClipDocument(
        UnityYamlNode root,
        string fallbackName,
        IReadOnlyDictionary<string, UnityGuidMapEntry> guidMap,
        out int boneTrackCount,
        out int floatCurveCount,
        out int eventCount)
    {
        string name = root.ScalarOf("m_Name") is { Length: > 0 } n ? n : fallbackName;
        float sampleRate = ParseFloat(root.ScalarOf("m_SampleRate"), 60f);
        if (sampleRate <= 0f) sampleRate = 60f;

        UnityYamlNode? settings = root["m_AnimationClipSettings"];
        float stopTime = ParseFloat(settings?.ScalarOf("m_StopTime"), 0f);
        bool loopTime = ParseBool(settings?.ScalarOf("m_LoopTime"), ParseInt(root.ScalarOf("m_WrapMode"), 0) == 2);
        bool loopPose = ParseBool(settings?.ScalarOf("m_LoopBlend"), false);
        float cycleOffset = ParseFloat(settings?.ScalarOf("m_CycleOffset"), 0f);

        var bones = new Dictionary<string, BoneAccumulator>(StringComparer.Ordinal);
        BoneAccumulator GetBone(string path)
        {
            if (!bones.TryGetValue(path, out BoneAccumulator? b))
            {
                b = new BoneAccumulator(path);
                bones[path] = b;
            }
            return b;
        }

        float maxKeyTime = 0f;
        void TrackTime(float t) { if (t > maxKeyTime) maxKeyTime = t; }

        // 1. Position curves.
        foreach (UnityYamlNode entry in Enumerate(root["m_PositionCurves"]))
        {
            string path = entry.ScalarOf("path") ?? "";
            List<UnityYamlNode>? keys = entry["curve"]?["m_Curve"]?.List;
            if (keys is not { Count: > 0 }) continue;
            BoneAccumulator bone = GetBone(path);
            bone.PosX = new List<KeySample>(keys.Count);
            bone.PosY = new List<KeySample>(keys.Count);
            bone.PosZ = new List<KeySample>(keys.Count);
            foreach (UnityYamlNode k in keys)
            {
                float t = ParseFloat(k.ScalarOf("time"), 0f);
                TrackTime(t);
                UnityYamlNode? v = k["value"];
                UnityYamlNode? iS = k["inSlope"];
                UnityYamlNode? oS = k["outSlope"];
                bone.PosX.Add(new KeySample(t, ParseFloat(v?.ScalarOf("x"), 0f), ParseFloat(iS?.ScalarOf("x"), 0f), ParseFloat(oS?.ScalarOf("x"), 0f)));
                bone.PosY.Add(new KeySample(t, ParseFloat(v?.ScalarOf("y"), 0f), ParseFloat(iS?.ScalarOf("y"), 0f), ParseFloat(oS?.ScalarOf("y"), 0f)));
                bone.PosZ.Add(new KeySample(t, ParseFloat(v?.ScalarOf("z"), 0f), ParseFloat(iS?.ScalarOf("z"), 0f), ParseFloat(oS?.ScalarOf("z"), 0f)));
            }
        }

        // 2. Quaternion rotation curves.
        foreach (UnityYamlNode entry in Enumerate(root["m_RotationCurves"]))
        {
            string path = entry.ScalarOf("path") ?? "";
            List<UnityYamlNode>? keys = entry["curve"]?["m_Curve"]?.List;
            if (keys is not { Count: > 0 }) continue;
            BoneAccumulator bone = GetBone(path);
            bone.RotX = new List<KeySample>(keys.Count);
            bone.RotY = new List<KeySample>(keys.Count);
            bone.RotZ = new List<KeySample>(keys.Count);
            bone.RotW = new List<KeySample>(keys.Count);
            foreach (UnityYamlNode k in keys)
            {
                float t = ParseFloat(k.ScalarOf("time"), 0f);
                TrackTime(t);
                UnityYamlNode? v = k["value"];
                UnityYamlNode? iS = k["inSlope"];
                UnityYamlNode? oS = k["outSlope"];
                bone.RotX.Add(new KeySample(t, ParseFloat(v?.ScalarOf("x"), 0f), ParseFloat(iS?.ScalarOf("x"), 0f), ParseFloat(oS?.ScalarOf("x"), 0f)));
                bone.RotY.Add(new KeySample(t, ParseFloat(v?.ScalarOf("y"), 0f), ParseFloat(iS?.ScalarOf("y"), 0f), ParseFloat(oS?.ScalarOf("y"), 0f)));
                bone.RotZ.Add(new KeySample(t, ParseFloat(v?.ScalarOf("z"), 0f), ParseFloat(iS?.ScalarOf("z"), 0f), ParseFloat(oS?.ScalarOf("z"), 0f)));
                bone.RotW.Add(new KeySample(t, ParseFloat(v?.ScalarOf("w"), 1f), ParseFloat(iS?.ScalarOf("w"), 0f), ParseFloat(oS?.ScalarOf("w"), 0f)));
            }
        }

        // 3. Euler rotation curves (only when no quaternion rotation curve exists for the bone).
        foreach (UnityYamlNode entry in Enumerate(root["m_EulerCurves"]))
        {
            string path = entry.ScalarOf("path") ?? "";
            List<UnityYamlNode>? keys = entry["curve"]?["m_Curve"]?.List;
            if (keys is not { Count: > 0 }) continue;
            BoneAccumulator bone = GetBone(path);
            if (bone.RotX is not null) continue;

            bone.RotX = new List<KeySample>(keys.Count);
            bone.RotY = new List<KeySample>(keys.Count);
            bone.RotZ = new List<KeySample>(keys.Count);
            bone.RotW = new List<KeySample>(keys.Count);

            Quaternion prev = Quaternion.Identity;
            bool hasPrev = false;
            foreach (UnityYamlNode k in keys)
            {
                float t = ParseFloat(k.ScalarOf("time"), 0f);
                TrackTime(t);
                UnityYamlNode? v = k["value"];
                float ex = ParseFloat(v?.ScalarOf("x"), 0f);
                float ey = ParseFloat(v?.ScalarOf("y"), 0f);
                float ez = ParseFloat(v?.ScalarOf("z"), 0f);
                Quaternion q = UnityEulerToQuaternion(ex, ey, ez);
                if (hasPrev && Quaternion.Dot(prev, q) < 0f)
                    q = new Quaternion(-q.X, -q.Y, -q.Z, -q.W);
                prev = q;
                hasPrev = true;
                bone.RotX.Add(new KeySample(t, q.X, 0f, 0f));
                bone.RotY.Add(new KeySample(t, q.Y, 0f, 0f));
                bone.RotZ.Add(new KeySample(t, q.Z, 0f, 0f));
                bone.RotW.Add(new KeySample(t, q.W, 0f, 0f));
            }
        }

        // 4. Scale curves.
        foreach (UnityYamlNode entry in Enumerate(root["m_ScaleCurves"]))
        {
            string path = entry.ScalarOf("path") ?? "";
            List<UnityYamlNode>? keys = entry["curve"]?["m_Curve"]?.List;
            if (keys is not { Count: > 0 }) continue;
            BoneAccumulator bone = GetBone(path);
            bone.ScaleX = new List<KeySample>(keys.Count);
            bone.ScaleY = new List<KeySample>(keys.Count);
            bone.ScaleZ = new List<KeySample>(keys.Count);
            foreach (UnityYamlNode k in keys)
            {
                float t = ParseFloat(k.ScalarOf("time"), 0f);
                TrackTime(t);
                UnityYamlNode? v = k["value"];
                UnityYamlNode? iS = k["inSlope"];
                UnityYamlNode? oS = k["outSlope"];
                bone.ScaleX.Add(new KeySample(t, ParseFloat(v?.ScalarOf("x"), 1f), ParseFloat(iS?.ScalarOf("x"), 0f), ParseFloat(oS?.ScalarOf("x"), 0f)));
                bone.ScaleY.Add(new KeySample(t, ParseFloat(v?.ScalarOf("y"), 1f), ParseFloat(iS?.ScalarOf("y"), 0f), ParseFloat(oS?.ScalarOf("y"), 0f)));
                bone.ScaleZ.Add(new KeySample(t, ParseFloat(v?.ScalarOf("z"), 1f), ParseFloat(iS?.ScalarOf("z"), 0f), ParseFloat(oS?.ScalarOf("z"), 0f)));
            }
        }

        // 5. Float curves -> BlendShapes & GenericCurves.
        var blendShapeNodes = EchoObject.NewList();
        var genericCurveNodes = EchoObject.NewList();
        int floatCurves = 0;

        foreach (UnityYamlNode entry in Enumerate(root["m_FloatCurves"]))
        {
            string path = entry.ScalarOf("path") ?? "";
            string attr = entry.ScalarOf("attribute") ?? "";
            int classId = ParseInt(entry.ScalarOf("classID"), 0);
            List<UnityYamlNode>? keys = entry["curve"]?["m_Curve"]?.List;
            if (keys is not { Count: > 0 } || string.IsNullOrEmpty(attr)) continue;

            var samples = new List<KeySample>(keys.Count);
            foreach (UnityYamlNode k in keys)
            {
                float t = ParseFloat(k.ScalarOf("time"), 0f);
                TrackTime(t);
                samples.Add(new KeySample(
                    t,
                    ParseFloat(k.ScalarOf("value"), 0f),
                    ParseFloat(k.ScalarOf("inSlope"), 0f),
                    ParseFloat(k.ScalarOf("outSlope"), 0f)));
            }

            if (attr.StartsWith("blendShape.", StringComparison.Ordinal))
            {
                var bs = EchoObject.NewCompound();
                bs["Path"] = new EchoObject(path);
                bs["ShapeName"] = new EchoObject(attr["blendShape.".Length..]);
                bs["Weight"] = BuildCurveEcho(samples);
                blendShapeNodes.ListAdd(bs);
            }
            else
            {
                var gc = EchoObject.NewCompound();
                gc["Path"] = new EchoObject(path);
                gc["TypeName"] = new EchoObject(MapFloatCurveClassId(classId));
                gc["Property"] = new EchoObject(MapFloatCurveProperty(classId, attr));
                gc["Curve"] = BuildCurveEcho(samples);
                genericCurveNodes.ListAdd(gc);
            }
            floatCurves++;
        }

        // 6. PPtr sprite frame tracks.
        var spriteTrackNodes = EchoObject.NewList();
        foreach (UnityYamlNode entry in Enumerate(root["m_PPtrCurves"]))
        {
            string attr = entry.ScalarOf("attribute") ?? "";
            if (!attr.Contains("Sprite", StringComparison.OrdinalIgnoreCase)) continue;
            string path = entry.ScalarOf("path") ?? "";
            int classId = ParseInt(entry.ScalarOf("classID"), 212);
            List<UnityYamlNode>? keys = entry["curve"]?.List;
            if (keys is not { Count: > 0 }) continue;

            var track = EchoObject.NewCompound();
            track["Path"] = new EchoObject(path);
            track["TypeName"] = new EchoObject(classId == 212 ? "SpriteRenderer" : "Image");
            track["Property"] = new EchoObject("m_Sprite");
            var keyList = EchoObject.NewList();
            foreach (UnityYamlNode k in keys)
            {
                float t = ParseFloat(k.ScalarOf("time"), 0f);
                TrackTime(t);
                string? uGuid = k["value"]?.ScalarOf("guid")?.ToLowerInvariant();
                string spriteGuid = uGuid is not null && guidMap.TryGetValue(uGuid, out UnityGuidMapEntry? mapped)
                    ? mapped.XEngineGuid
                    : Guid.Empty.ToString();
                var kn = EchoObject.NewCompound();
                kn["Time"] = new EchoObject(t);
                var sRef = EchoObject.NewCompound();
                sRef["AssetID"] = new EchoObject(spriteGuid);
                kn["Sprite"] = sRef;
                keyList.ListAdd(kn);
            }
            track["Keys"] = keyList;
            spriteTrackNodes.ListAdd(track);
        }

        // 7. Animation events.
        var eventNodes = EchoObject.NewList();
        foreach (UnityYamlNode ev in Enumerate(root["m_Events"]))
        {
            string fn = ev.ScalarOf("functionName") ?? "";
            if (string.IsNullOrWhiteSpace(fn)) continue;
            float t = ParseFloat(ev.ScalarOf("time"), 0f);
            TrackTime(t);
            var en = EchoObject.NewCompound();
            en["Time"] = new EchoObject(t);
            en["FunctionName"] = new EchoObject(fn);
            en["FloatParam"] = new EchoObject(ParseFloat(ev.ScalarOf("floatParameter"), 0f));
            en["IntParam"] = new EchoObject(ParseInt(ev.ScalarOf("intParameter"), 0));
            en["StringParam"] = new EchoObject(ev.ScalarOf("data") ?? "");
            string? objGuid = ev["objectReferenceParameter"]?.ScalarOf("guid")?.ToLowerInvariant();
            if (objGuid is not null && guidMap.TryGetValue(objGuid, out UnityGuidMapEntry? mapped))
                en["ObjectParam"] = new EchoObject(mapped.XEngineGuid);
            eventNodes.ListAdd(en);
        }

        float duration = stopTime > 0f ? stopTime : maxKeyTime;
        var clip = EchoObject.NewCompound();
        clip["$type"] = new EchoObject(ClipType);
        clip["Name"] = new EchoObject(name);
        clip["Duration"] = new EchoObject(duration);
        clip["TicksPerSecond"] = new EchoObject(sampleRate);
        clip["FrameRate"] = new EchoObject(sampleRate);
        clip["DurationInTicks"] = new EchoObject(duration * sampleRate);
        clip["Wrap"] = new EchoObject(loopTime ? 1 : 0);
        clip["LoopTime"] = new EchoObject(loopTime);
        if (loopPose) clip["LoopPose"] = new EchoObject(true);
        if (cycleOffset != 0f) clip["CycleOffset"] = new EchoObject(cycleOffset);

        var boneList = EchoObject.NewList();
        foreach (BoneAccumulator b in bones.Values)
        {
            var bn = EchoObject.NewCompound();
            bn["BoneName"] = new EchoObject(b.BoneName);
            if (b.PosX is not null) bn["PosX"] = BuildCurveEcho(b.PosX);
            if (b.PosY is not null) bn["PosY"] = BuildCurveEcho(b.PosY);
            if (b.PosZ is not null) bn["PosZ"] = BuildCurveEcho(b.PosZ);
            if (b.RotX is not null) bn["RotX"] = BuildCurveEcho(b.RotX);
            if (b.RotY is not null) bn["RotY"] = BuildCurveEcho(b.RotY);
            if (b.RotZ is not null) bn["RotZ"] = BuildCurveEcho(b.RotZ);
            if (b.RotW is not null) bn["RotW"] = BuildCurveEcho(b.RotW);
            if (b.ScaleX is not null) bn["ScaleX"] = BuildCurveEcho(b.ScaleX);
            if (b.ScaleY is not null) bn["ScaleY"] = BuildCurveEcho(b.ScaleY);
            if (b.ScaleZ is not null) bn["ScaleZ"] = BuildCurveEcho(b.ScaleZ);
            boneList.ListAdd(bn);
        }
        clip["Bones"] = boneList;
        clip["BlendShapes"] = blendShapeNodes;
        if (genericCurveNodes.List.Count > 0) clip["GenericCurves"] = genericCurveNodes;
        if (spriteTrackNodes.List.Count > 0) clip["SpriteTracks"] = spriteTrackNodes;
        if (eventNodes.List.Count > 0) clip["Events"] = eventNodes;

        boneTrackCount = bones.Count;
        floatCurveCount = floatCurves;
        eventCount = eventNodes.List.Count;
        return clip;
    }

    private static EchoObject BuildCurveEcho(List<KeySample> samples)
    {
        var curve = EchoObject.NewCompound();
        curve["$type"] = new EchoObject(CurveType);
        curve["PreLoop"] = new EchoObject(0);
        curve["PostLoop"] = new EchoObject(0);
        var keys = EchoObject.NewList();
        foreach (KeySample s in samples)
        {
            var k = EchoObject.NewCompound();
            k["Position"] = new EchoObject(s.Time);
            k["Value"] = new EchoObject(s.Value);
            k["TangentIn"] = new EchoObject(s.InSlope);
            k["TangentOut"] = new EchoObject(s.OutSlope);
            k["Continuity"] = new EchoObject(0);
            keys.ListAdd(k);
        }
        curve["Keys"] = keys;
        return curve;
    }

    /// <summary>Converts Unity intrinsic ZXY Euler angles (degrees) into a unit quaternion.</summary>
    private static Quaternion UnityEulerToQuaternion(float degX, float degY, float degZ)
    {
        const float deg2Rad = MathF.PI / 180f;
        float rx = degX * deg2Rad * 0.5f;
        float ry = degY * deg2Rad * 0.5f;
        float rz = degZ * deg2Rad * 0.5f;

        Quaternion qx = new(MathF.Sin(rx), 0f, 0f, MathF.Cos(rx));
        Quaternion qy = new(0f, MathF.Sin(ry), 0f, MathF.Cos(ry));
        Quaternion qz = new(0f, 0f, MathF.Sin(rz), MathF.Cos(rz));
        // Unity applies Z then X then Y: q = qY * qX * qZ
        return Quaternion.Normalize(qy * qx * qz);
    }

    private static string MapFloatCurveClassId(int classId) => classId switch
    {
        1 => "XEngine.Runtime.GameObject",
        4 => "XEngine.Vector.Transform",
        20 => "XEngine.Runtime.Camera",
        23 => "XEngine.Runtime.MeshRenderer",
        108 => "XEngine.Runtime.DirectionalLight",
        137 => "XEngine.Runtime.SkinnedMeshRenderer",
        212 => "XEngine.Runtime.SpriteRenderer",
        224 => "XEngine.Runtime.UI.RectTransform",
        _ => $"UnityClass_{classId}",
    };

    private static string MapFloatCurveProperty(int classId, string attr) => attr switch
    {
        "m_IsActive" => "Enabled",
        "m_Intensity" => "Intensity",
        "field of view" => "FieldOfView",
        _ => attr,
    };

    private static IEnumerable<UnityYamlNode> Enumerate(UnityYamlNode? node) =>
        node?.List ?? (IEnumerable<UnityYamlNode>)Array.Empty<UnityYamlNode>();

    private static float ParseFloat(string? s, float def) =>
        float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out float v) ? v : def;

    private static int ParseInt(string? s, int def) =>
        int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out int v) ? v : def;

    private static bool ParseBool(string? s, bool def)
    {
        if (string.IsNullOrWhiteSpace(s)) return def;
        if (s == "1" || s.Equals("true", StringComparison.OrdinalIgnoreCase)) return true;
        if (s == "0" || s.Equals("false", StringComparison.OrdinalIgnoreCase)) return false;
        return def;
    }

    private static string NormalizeDestRoot(string dest)
    {
        string d = UnityMigrationLedger.NormalizeRelPath(string.IsNullOrWhiteSpace(dest) ? "Assets/Migrated" : dest).TrimEnd('/');
        if (!d.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase) && !d.Equals("Assets", StringComparison.OrdinalIgnoreCase))
            d = "Assets/" + d;
        return d;
    }
}
