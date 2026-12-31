using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.Serialization;
using XEngine.Echo;
using XEngine.Runtime;
using XEngine.Animation;
using XEngine.Runtime.Resources;
using XEngine.Editor.Importers;

namespace XEngine.Editor;

/// <summary>Pure transforms for explicitly selected native Echo schemas. This is not source
/// format discovery: callers must independently validate the importer and source format.
/// No deserialization, live asset resolution, or original-document mutation occurs here.</summary>
internal sealed class AssetCopyEchoRewriter(AssetCopyIdentityMap identities)
{
    // Serialized references, including editor-only references. Object identity headers do not
    // contribute edges. The copy scheduler may conservatively order this superset of import edges.
    internal HashSet<Guid> References { get; } = new();
    internal void AddReference(Guid source)
    {
        if (source != Guid.Empty) References.Add(identities.TryMap(source, out Guid mapped) ? mapped : source);
    }
    internal EchoObject RewriteNativeDocument(string text, Type rootType,
        IReadOnlyDictionary<string, Type>? overrideValueTypes = null)
    {
        if (!IsNativeRootType(rootType))
            throw new InvalidDataException("No copy reference adapter for this native document type.");
        var root = EchoTextFormat.Read(text, requireEndOfInput: true);
        if (rootType == typeof(GameObject) && IsVariantDocument(root))
        {
            RewriteVariantDocument(root, overrideValueTypes);
            return root;
        }
        if (!HasType(root, rootType) || IsReferenceStub(root))
            throw new InvalidDataException("The native document root type does not match the selected adapter.");
        Visit(root, rootType, overrideValueTypes);
        return root;
    }

    private static bool IsVariantDocument(EchoObject root)
        => root.TagType == EchoType.Compound
           && root.TryGet(PrefabVariantData.FormatKey, out var fmt)
           && fmt.TagType == EchoType.String
           && string.Equals(fmt.StringValue, PrefabVariantData.VariantFormatValue, StringComparison.Ordinal);

    private void RewriteVariantDocument(EchoObject root, IReadOnlyDictionary<string, Type>? overrideValueTypes)
    {
        if (root.TryGet("BasePrefabAssetId", out var baseId))
            RewriteGuid(baseId);
        if (root.TryGet("AddedGameObjects", out var addedGos) && addedGos.TagType == EchoType.List)
        {
            foreach (var item in addedGos.List)
            {
                if (item.TagType == EchoType.Compound && item.TryGet("GameObjectData", out var goData))
                    Visit(goData, typeof(GameObject), overrideValueTypes);
            }
        }
        if (root.TryGet("AddedComponents", out var addedComps) && addedComps.TagType == EchoType.List)
        {
            foreach (var item in addedComps.List)
            {
                if (item.TagType == EchoType.Compound && item.TryGet("ComponentData", out var compData))
                    Visit(compData, typeof(MonoBehaviour), overrideValueTypes);
            }
        }
        if (root.TryGet("PropertyOverrides", out var propOverrides))
            Visit(propOverrides, typeof(List<PropertyOverride>), overrideValueTypes);
    }

    internal EchoObject RewriteCompanion(string text, Guid sourceMain, string expectedImporter, bool modelSettings)
    {
        var root = EchoTextFormat.Read(text, requireEndOfInput: true);
        if (root.TagType != EchoType.Compound || !root.TryGet("guid", out var guid)
            || guid.TagType != EchoType.String || !Guid.TryParse(guid.StringValue, out var parsed)
            || parsed != sourceMain || !root.TryGet("importer", out var importer)
            || importer.TagType != EchoType.String || importer.StringValue != expectedImporter)
            throw new InvalidDataException("The source companion identity or importer changed.");
        guid.StringValue = identities.MapMain(sourceMain).ToString();
        if (root.TryGet("labels", out var labels))
        {
            if (labels.TagType != EchoType.List) throw new InvalidDataException("Invalid labels.");
            foreach (var label in labels.List)
                if (label.TagType != EchoType.String) throw new InvalidDataException("Invalid label.");
        }
        if (root.TryGet("settings", out var settings))
        {
            if (settings.TagType != EchoType.Compound) throw new InvalidDataException("Invalid import settings.");
            if (modelSettings)
            {
                if (settings.TryGet("avatarSourceGuid", out var avatar)) RewriteGuid(avatar);
                RewriteRemaps(settings, "materialRemaps", rewriteKeys: true);
                RewriteRemaps(settings, "extractRemap", rewriteKeys: false);
            }
            if (expectedImporter == nameof(TextureImporter) && settings.TryGet("sprite", out var sprite))
                Visit(sprite, typeof(SpriteImportSettings), null);
        }
        return root;
    }

    private void RewriteRemaps(EchoObject settings, string name, bool rewriteKeys)
    {
        if (!settings.TryGet(name, out var remaps)) return;
        if (remaps.TagType != EchoType.Compound) throw new InvalidDataException($"Invalid {name}.");
        var keys = new List<(string Old, string New)>();
        var resultingKeys = new HashSet<string>(StringComparer.Ordinal);
        var guidKeys = new HashSet<Guid>();
        var outputGuids = new HashSet<Guid>();
        foreach (var pair in remaps.Tags)
        {
            string key = pair.Key;
            if (rewriteKeys)
            {
                if (!Guid.TryParse(key, out Guid source) || source == Guid.Empty || !guidKeys.Add(source))
                    throw new InvalidDataException($"Invalid or duplicate {name} identity.");
                if (identities.TryMap(source, out Guid target)) key = target.ToString();
                if (!outputGuids.Add(Guid.Parse(key))) throw new InvalidDataException($"Colliding {name} identity.");
            }
            if (!resultingKeys.Add(key)) throw new InvalidDataException($"Colliding {name} key.");
            RewriteGuid(pair.Value);
            if (key != pair.Key) keys.Add((pair.Key, key));
        }
        foreach (var key in keys) remaps.Rename(key.Old, key.New);
    }

    // The declared field type, not a coincidental tag name, establishes reference semantics.
    // Reflection inspects metadata only. It never constructs objects or runs callbacks.
    private void Visit(EchoObject node, Type declaredType, IReadOnlyDictionary<string, Type>? overrideValueTypes)
    {
        if (node.TagType == EchoType.Null) return;
        declaredType = Nullable.GetUnderlyingType(declaredType) ?? declaredType;
        if (declaredType == typeof(StateMachineBehaviourSlot) && IsLegacyBehaviourString(node))
            return;
        if (declaredType.IsPrimitive || declaredType.IsEnum || declaredType == typeof(string)
            || declaredType == typeof(Guid) || declaredType == typeof(decimal) || declaredType == typeof(byte[])) return;
        Type type = declaredType;
        if (node.TagType == EchoType.Compound && node.TryGet("$type", out var typeTag))
        {
            if (typeTag.TagType != EchoType.String) throw new InvalidDataException("Invalid type envelope.");
            type = TypeNameRegistry.ResolveFullTypeName(typeTag.StringValue)
                ?? throw new InvalidDataException("Unknown serialized type.");
            if (!declaredType.IsAssignableFrom(type)) throw new InvalidDataException("Mismatched serialized type.");
            if (node.TryGet("$value", out var body)) node = body;
        }
        if (IsReferenceStub(node)) return;
        if (type.IsAbstract || type.IsInterface || type == typeof(object))
            throw new InvalidDataException("A concrete serialized type is required for this field.");
        if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(AssetRef<>))
        {
            RequireCompound(node);
            if (!node.TryGet("AssetID", out var id)) throw new InvalidDataException("Missing AssetRef identity.");
            Guid reference = RewriteGuid(id);
            if (reference == Guid.Empty && node.TryGet("Instance", out var instance))
                Visit(instance, type.GetGenericArguments()[0], overrideValueTypes);
            return;
        }
        if (type.IsArray)
        {
            if (node.TagType == EchoType.Compound)
            {
                if (node.TryGet("array", out var array)) node = array;
                else if (node.TryGet("elements", out var elements)) node = elements;
                else throw new InvalidDataException("Missing array body.");
            }
            VisitList(node, type.GetElementType()!, overrideValueTypes);
            return;
        }
        if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(Dictionary<,>))
        {
            RequireCompound(node);
            Type[] args = type.GetGenericArguments();
            if (node.TryGet("entries", out var entries) && entries.TagType == EchoType.List)
            {
                foreach (var entry in entries.List)
                {
                    RequireCompound(entry);
                    if (!entry.TryGet("key", out var key) || !entry.TryGet("value", out var value))
                        throw new InvalidDataException("Invalid dictionary entry.");
                    Visit(key, args[0], overrideValueTypes);
                    Visit(value, args[1], overrideValueTypes);
                }
            }
            else if (args[0] == typeof(string))
            {
                foreach (var pair in node.Tags)
                    if (pair.Key is not ("$id" or "$type")) Visit(pair.Value, args[1], overrideValueTypes);
            }
            else throw new InvalidDataException("Unsupported legacy dictionary schema.");
            return;
        }
        if (type.IsGenericType && (type.GetGenericTypeDefinition() == typeof(List<>)
            || type.GetGenericTypeDefinition() == typeof(HashSet<>)))
        {
            if (node.TagType == EchoType.Compound && node.TryGet("$values", out var values)) node = values;
            VisitList(node, type.GetGenericArguments()[0], overrideValueTypes);
            return;
        }
        if (type == typeof(StateMachineBehaviourSlot))
        {
            VisitBehaviourSlot(node, overrideValueTypes);
            return;
        }
        if (type == typeof(StateMachineBehaviourAssetDependency))
        {
            RequireCompound(node);
            if (!node.TryGet("AssetId", out var assetId))
                throw new InvalidDataException("Missing state behaviour asset dependency identity.");
            RewriteGuid(assetId);
            Require(node, "Role", EchoType.String);
            return;
        }
        RequireCompound(node);
        if (typeof(EngineObject).IsAssignableFrom(type) && !IsNativeRootType(type)
            && type != typeof(MeshRenderer) && type != typeof(SkinnedMeshRenderer) && type != typeof(Animator))
            throw new InvalidDataException($"No copy adapter for embedded object type: {type.FullName}.");
        if (type == typeof(GameObject))
        {
            Require(node, "Name", EchoType.String);
            Require(node, "Identifier", EchoType.String);
            if (!Guid.TryParse(node["Identifier"].StringValue, out _)) throw new InvalidDataException("Invalid GameObject identity.");
            Require(node, "Transform", EchoType.Compound);
            Require(node, "Components", EchoType.List);
            Require(node, "Children", EchoType.List);
            if (node.TryGet("AssetID", out var ownIdentity)) RewriteGuid(ownIdentity, reference: false);
            RewriteOptional(node, "PrefabAssetId");
            if (node.TryGet("IconAssetGuid", out var icon)
                && (icon.TagType != EchoType.String || icon.StringValue != "")) RewriteGuid(icon);
            Visit(node["Transform"], typeof(XEngine.Vector.Transform), overrideValueTypes);
            VisitList(node["Components"], typeof(MonoBehaviour), overrideValueTypes);
            VisitList(node["Children"], typeof(GameObject), overrideValueTypes);
            if (node.TryGet("PrefabOverrides", out var overrides))
                Visit(overrides, typeof(List<PropertyOverride>), overrideValueTypes);
            return;
        }
        if (type == typeof(AnimationClip))
        {
            Require(node, "Name", EchoType.String);
            Require(node, "Bones", EchoType.List);
            Require(node, "BlendShapes", EchoType.List);
            foreach (string scalar in new[] { "Duration", "TicksPerSecond", "DurationInTicks", "Wrap" })
                if (!node.TryGet(scalar, out var number) || number.TagType is not
                    (EchoType.Int or EchoType.Long or EchoType.Float or EchoType.Double))
                    throw new InvalidDataException($"Invalid clip {scalar}.");
            if (node.TryGet("Events", out var events))
            {
                if (events.TagType != EchoType.List) throw new InvalidDataException("Invalid animation events.");
                foreach (var item in events.List)
                {
                    RequireCompound(item);
                    RewriteOptional(item, "ObjectParam");
                }
            }
            return; // The manual clip schema's other fields contain curves, paths and scalar data.
        }
        if (type == typeof(PropertyOverride))
        {
            Require(node, "Path", EchoType.String);
            if (!node.TryGet("Value", out var value)) throw new InvalidDataException("Missing override value.");
            // Value is pre-serialized AST, so its field type must come from the target schema.
            // Without that context even a scalar GUID can be either an asset or a local identifier.
            if (overrideValueTypes == null || !overrideValueTypes.TryGetValue(node["Path"].StringValue, out var valueType))
                throw new InvalidDataException("Copying prefab overrides requires the resolved target field schema.");
            Visit(value, valueType, overrideValueTypes);
            return;
        }
        if (type == typeof(AnimationCurve)) return; // This manual scalar-curve format contains no asset references.
        if (type.Assembly != typeof(EngineObject).Assembly && type.Assembly != typeof(XEngine.Vector.Float3).Assembly
            && type != typeof(SpriteImportSettings) && type != typeof(SpriteSliceData)
            && !typeof(StateMachineBehaviour).IsAssignableFrom(type))
            throw new InvalidDataException($"Unsupported copy schema: {type.FullName}.");
        if (typeof(XEngine.Echo.ISerializable).IsAssignableFrom(type) && !type.IsDefined(typeof(GenerateSerializerAttribute), false))
            throw new InvalidDataException($"No copy adapter for custom serialization: {type.FullName}.");
        if (type == typeof(Scene)) Require(node, "serializeObj", EchoType.Compound);
        if (type == typeof(Material))
        {
            Require(node, "_shader", EchoType.Compound);
            Require(node, "_properties", EchoType.Compound);
        }
        if (type == typeof(AnimatorController) || type == typeof(AnimatorOverrideController))
        {
            Require(node, "DefaultStateName", EchoType.String);
            foreach (string collection in new[] { "Parameters", "States", "Transitions", "AnyStateTransitions", "Layers" })
                if (!node.TryGet(collection, out _)) throw new InvalidDataException($"Missing controller {collection}.");
        }
        foreach (var field in Fields(type))
        {
            EchoObject? fieldValue = null;
            if (!TryField(node, field.Name, out fieldValue))
                foreach (var alias in field.Field.GetCustomAttributes<FormerlySerializedAsAttribute>())
                    if (TryField(node, alias.oldName, out fieldValue)) break;
            if (fieldValue == null) continue;
            if (field.Field.DeclaringType == typeof(EngineObject) && field.Field.Name == nameof(EngineObject.AssetID))
                RewriteGuid(fieldValue, reference: false);
            else Visit(fieldValue, field.Field.FieldType, overrideValueTypes);
        }
    }

    private void VisitBehaviourSlot(EchoObject node, IReadOnlyDictionary<string, Type>? overrideValueTypes)
    {
        RequireCompound(node);
        Require(node, "Id", EchoType.String);
        Require(node, "TypeName", EchoType.String);
        string typeName = node["TypeName"].StringValue;

        if (node.TryGet("Fields", out var fields) && fields.TagType != EchoType.Null)
        {
            Type? behaviourType = RuntimeUtils.FindType(typeName);
            if (behaviourType == null || behaviourType.IsAbstract
                || !typeof(StateMachineBehaviour).IsAssignableFrom(behaviourType))
                throw new InvalidDataException("Cannot safely copy fields for an unresolved state behaviour type.");
            Visit(fields, behaviourType, overrideValueTypes);
        }

        if (node.TryGet("Dependencies", out var dependencies) && dependencies.TagType != EchoType.Null)
            Visit(dependencies, typeof(List<StateMachineBehaviourAssetDependency>), overrideValueTypes);
    }

    private static bool IsLegacyBehaviourString(EchoObject node)
    {
        if (node.TagType == EchoType.String) return true;
        return node.TagType == EchoType.Compound
            && node.TryGet("$t", out var tagType) && tagType.TagType == EchoType.String
            && TypeNameRegistry.ResolveCompactTypeName(tagType.StringValue) == typeof(string)
            && node.TryGet("$v", out var value) && value.TagType == EchoType.String;
    }

    private void VisitList(EchoObject list, Type elementType, IReadOnlyDictionary<string, Type>? overrideValueTypes)
    {
        if (list.TagType != EchoType.List) throw new InvalidDataException("Invalid collection body.");
        foreach (var item in list.List) Visit(item, elementType, overrideValueTypes);
    }

    private static IEnumerable<(string Name, FieldInfo Field)> Fields(Type type)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        for (Type? current = type; current != null && current != typeof(object); current = current.BaseType)
            foreach (var field in current.GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly))
                if ((field.IsPublic || field.IsDefined(typeof(SerializeFieldAttribute)) || field.IsDefined(typeof(DataMemberAttribute)))
                    && !field.IsDefined(typeof(SerializeIgnoreAttribute)) && !field.IsDefined(typeof(NonSerializedAttribute)))
                    yield return (names.Add(field.Name) ? field.Name : $"{field.Name}@{field.DeclaringType!.FullName}", field);
    }

    private static bool TryField(EchoObject node, string name, out EchoObject? value)
    {
        if (node.TryGet(name, out value)) return true;
        foreach (var pair in node.Tags)
            if (string.Equals(pair.Key, name, StringComparison.OrdinalIgnoreCase))
            { value = pair.Value; return true; }
        value = null;
        return false;
    }

    private static bool IsReferenceStub(EchoObject node)
    {
        if (node.TagType != EchoType.Compound || !node.TryGet("$id", out var id) || id.TagType != EchoType.Int) return false;
        foreach (string key in node.Tags.Keys) if (key is not ("$id" or "$type")) return false;
        return true;
    }

    private static void RequireCompound(EchoObject node)
    {
        if (node.TagType != EchoType.Compound) throw new InvalidDataException("Expected an object body.");
    }

    private static void Require(EchoObject node, string name, EchoType type)
    {
        if (!node.TryGet(name, out var value) || value.TagType != type)
            throw new InvalidDataException($"Invalid or missing {name}.");
    }

    private void RewriteOptional(EchoObject node, string name)
    {
        if (node.TryGet(name, out var value)) RewriteGuid(value);
    }

    private static bool HasType(EchoObject node, Type type)
    {
        if (node.TagType != EchoType.Compound || !node.TryGet("$type", out var tag) || tag.TagType != EchoType.String)
            return false;
        return TypeNameRegistry.ResolveFullTypeName(tag.StringValue) == type;
    }

    private static bool IsNativeRootType(Type type) => type == typeof(GameObject) || type == typeof(Scene)
        || type == typeof(Material) || type == typeof(AnimationClip) || type == typeof(AnimatorController)
        || type == typeof(AnimatorOverrideController) || type == typeof(BlendTree) || type == typeof(AvatarMask);

    private Guid RewriteGuid(EchoObject tag, bool reference = true)
    {
        if (tag.TagType == EchoType.Compound && tag.Tags.Count == 2 && tag.TryGet("$t", out var type)
            && type.TagType == EchoType.String && type.StringValue == "g"
            && tag.TryGet("$v", out var value)) tag = value;
        if (tag.TagType != EchoType.String || !Guid.TryParse(tag.StringValue, out Guid source))
            throw new InvalidDataException("Malformed asset reference.");
        if (source != Guid.Empty && identities.TryMap(source, out Guid target))
        {
            tag.StringValue = target.ToString(tag.StringValue.Length == 32 ? "N" : "D");
            source = target;
        }
        if (reference && source != Guid.Empty) References.Add(source);
        return source;
    }
}
