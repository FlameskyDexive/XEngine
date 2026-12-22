// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;

using XEngine.Echo;
using XEngine.Runtime;
using XEngine.Runtime.ParticleSystem;
using XEngine.Runtime.Rendering;
using XEngine.Runtime.Resources;

namespace XEngine.Editor.Build;

internal static partial class VulkanShaderVariantCollector
{
    // Prefabs in the build closure can be instantiated without ever appearing in a build scene.
    // Inspect their inactive hierarchy too, since an object may be enabled at runtime.
    private static void CollectPrefabMeshUsages(
        Dictionary<Guid, RootBuilder> shaderRoots, PrefabAsset prefab, string prefabPath, OpaqueMeshFallbackBudget budget,
        ShaderVariantStripper stripper)
    {
        if (prefab.GameObjectData == null) return;
        using var reader = new PrefabVariantReader(prefab.GameObjectData, prefabPath);
        foreach (EchoObject component in reader.Components())
        {
            if (IsPrefabParticleType(component["$type"].StringValue))
            {
                if (!component.TryGet("RenderMesh", out EchoObject? particleMeshTag) ||
                    !component.TryGet("Material", out EchoObject? particleMaterialTag)) continue;
                bool particleMeshKnown = reader.TryReadMesh(particleMeshTag!, out AssetRef<Mesh> particleMeshRef);
                AssetRef<Material> particleMaterialRef = reader.Read<AssetRef<Material>>(particleMaterialTag!);
                particleMaterialRef.EnsureLoaded();
                if (!particleMeshKnown)
                {
                    AddOpaqueMeshFallback(shaderRoots, [particleMaterialRef], prefabPath, GetPrefabComponentId(component),
                        useSkinning: false, useBlendShapes: false, particle: true, budget: budget, stripper: stripper,
                        issue: reader.LastOpaqueMeshIssue!);
                    continue;
                }
                particleMeshRef.EnsureLoaded();
                if (particleMeshRef.Res is Mesh particleMesh && particleMaterialRef.Res is Material particleMaterial)
                    AddParticleMeshUsage(shaderRoots, particleMaterial, particleMesh, prefabPath,
                        GetPrefabComponentId(component), "prefab-particle-mesh");
                continue;
            }
            IsPrefabRendererType(component["$type"].StringValue, out bool skinned);
            string meshField = skinned ? "SharedMesh" : "Mesh";
            if (!component.TryGet(meshField, out EchoObject? meshTag) ||
                !component.TryGet("Materials", out EchoObject? materialsTag))
                continue;
            bool meshKnown = reader.TryReadMesh(meshTag!, out AssetRef<Mesh> meshRef);
            List<AssetRef<Material>>? materials = reader.Read<List<AssetRef<Material>>>(materialsTag!);
            if (materials == null) continue;
            if (!meshKnown)
            {
                AddOpaqueMeshFallback(shaderRoots, materials, prefabPath, GetPrefabComponentId(component),
                    useSkinning: skinned, useBlendShapes: true, particle: false, budget: budget, stripper: stripper,
                    issue: reader.LastOpaqueMeshIssue!);
                continue;
            }
            meshRef.EnsureLoaded();
            Mesh? mesh = meshRef.Res;
            if (mesh == null) continue;
            AddRendererMaterialUsages(shaderRoots, materials, mesh, prefabPath, GetPrefabComponentId(component),
                supportsBlendShapes: true, useMeshSkinning: skinned, sourceKind: "prefab-mesh");
        }
    }

    // An opaque user serializer can create arbitrary Mesh data during Deserialize. Candidate
    // bytes alone cannot prove which layout will be used, so conservatively cover every runtime
    // mesh-layout axis while requiring a known material and shader.
    private static void AddOpaqueMeshFallback(Dictionary<Guid, RootBuilder> shaderRoots,
        IReadOnlyList<AssetRef<Material>> materials, string path, Guid id, bool useSkinning,
        bool useBlendShapes, bool particle, OpaqueMeshFallbackBudget budget, ShaderVariantStripper stripper, string issue)
    {
        string source = (particle ? "prefab-particle-mesh-wildcard:" : "prefab-mesh-wildcard:") + path + ":" + id.ToString("N");
        if (materials.Count > 1024)
            throw new InvalidDataException($"Opaque Mesh fallback material slot work budget exceeded in prefab '{path}' " +
                $"({materials.Count}/1024 slots for renderer {id:N}).");
        int combinations = useBlendShapes ? 256 : 128;
        int emitted = 0;
        bool sourceRegistered = false;
        var emittedKeys = new HashSet<(Guid Shader, string Keywords)>();
        var scannedMaterialStates = new HashSet<(Guid Shader, string Keywords)>();
        for (int materialIndex = 0; materialIndex < materials.Count; materialIndex++)
        {
            AssetRef<Material> materialRef = materials[materialIndex];
            if (materialRef.IsExplicitNull) continue; // Runtime skips null material slots.
            materialRef.EnsureLoaded();
            Material? material = materialRef.Res;
            if (material == null)
                throw new InvalidDataException($"Opaque Mesh fallback cannot resolve material slot {materialIndex} in prefab '{path}'.");
            AssetRef<Shader> shaderRef = material.ShaderRef;
            if (shaderRef.IsExplicitNull) continue; // Runtime skips a null shader.
            shaderRef.EnsureLoaded();
            Shader? shader = shaderRef.Res;
            Guid shaderGuid = shaderRef.AssetID;
            if (shaderGuid == Guid.Empty && shader != null) shaderGuid = shader.AssetID;
            if (shader == null || shaderGuid == Guid.Empty)
                throw new InvalidDataException($"Opaque Mesh fallback cannot resolve shader for material slot {materialIndex} in prefab '{path}'.");

            if (!stripper.KeepShaderAsset(shaderGuid) || !stripper.KeepShader(shader)) continue;
            // Uniforms are irrelevant to variant selection. Do not re-enumerate 256 layouts
            // for identical shader/keyword states in repeated material slots.
            if (!scannedMaterialStates.Add((shaderGuid, shader.BuildKeywordKey(material._localKeywords)))) continue;
            budget.BeginScan(path);

            var keywords = new Dictionary<string, bool>(material._localKeywords, StringComparer.Ordinal);
            bool canInstanceSkin = !particle && useSkinning &&
                ReferenceEquals(shader, Shader.LoadDefault(DefaultShader.Standard));
            for (int mask = 0; mask < combinations; mask++)
            {
                keywords["HAS_NORMALS"] = (mask & 1) != 0;
                keywords["HAS_TANGENTS"] = (mask & 2) != 0;
                keywords["HAS_UV"] = (mask & 4) != 0;
                keywords["HAS_UV2"] = (mask & 8) != 0;
                keywords["HAS_COLORS"] = (mask & 16) != 0;
                bool indices = (mask & 32) != 0, weights = (mask & 64) != 0;
                keywords["HAS_BONEINDICES"] = indices;
                keywords["HAS_BONEWEIGHTS"] = weights;
                keywords["SKINNED"] = useSkinning && indices && weights;
                keywords["BLENDSHAPES"] = useBlendShapes && (mask & 128) != 0;
                if (particle)
                {
                    keywords["GPU_INSTANCING"] = true;
                    keywords["PARTICLE_MESH"] = true;
                }
                AddVariant(source);
                // RenderPipeline's automatic skinned batching is only available to Standard
                // and only when both bone channels exist; it can be selected at runtime even
                // when this prefab contains a single renderer (more may be instantiated).
                if (canInstanceSkin && indices && weights)
                {
                    bool hadInstancing = keywords.TryGetValue("GPU_INSTANCING", out bool previousInstancing);
                    keywords["GPU_INSTANCING"] = true;
                    AddVariant(source + ":skinned-instanced");
                    if (hadInstancing) keywords["GPU_INSTANCING"] = previousInstancing;
                    else keywords.Remove("GPU_INSTANCING");
                }

                void AddVariant(string reason)
                {
                    string canonical = shader.BuildKeywordKey(keywords);
                    // Collect gates every expansion on the base canonical key; applying exactly
                    // the same gate here cannot remove a later lighting/particle expansion.
                    if (!stripper.KeepCanonicalKeywordSet(canonical) || !emittedKeys.Add((shaderGuid, canonical))) return;
                    if (!sourceRegistered)
                    {
                        budget.BeginSource(path);
                        sourceRegistered = true;
                    }
                    budget.Add(path, shaderGuid, canonical, shader.PassArray.Length);
                    AddShaderUsage(shaderRoots, shaderGuid, shader, reason, new Dictionary<string, bool>(keywords, StringComparer.Ordinal));
                    emitted++;
                }
            }
        }
        Debug.LogWarning($"[VulkanShaderVariantCollector] {issue} in '{path}' ({id:N}); " +
            $"conservative mesh-layout fallback emitted {emitted} shader/keyword roots. " +
            "User-defined runtime material or keyword changes are not inferred.");
    }

    private sealed class OpaqueMeshFallbackBudget
    {
        private const int MaxPerPrefab = 512;
        private const int MaxPerBuild = 4096;
        // Conservatively account for per-pass descriptor expansion (base, lighting pair,
        // particle pair) instead of treating one shader/key root as one compiled artifact.
        private const long MaxEstimatedPerPrefab = 8192;
        private const long MaxEstimatedPerBuild = 65536;
        private const int MaxSourcesPerPrefab = 64;
        private const int MaxSourcesPerBuild = 1024;
        private const int MaxScansPerPrefab = 1024;
        private const int MaxScansPerBuild = 8192;
        private const int MaxUsagesPerPrefab = 32768;
        private const int MaxUsagesPerBuild = 65536;
        private readonly Dictionary<string, HashSet<(Guid Shader, string Keywords)>> _perPrefab = new(StringComparer.Ordinal);
        private readonly HashSet<(Guid Shader, string Keywords)> _all = [];
        private readonly Dictionary<string, long> _estimatedPerPrefab = new(StringComparer.Ordinal);
        private long _estimatedAll;
        private readonly Dictionary<string, int> _sourcesPerPrefab = new(StringComparer.Ordinal);
        private readonly Dictionary<string, int> _scansPerPrefab = new(StringComparer.Ordinal);
        private readonly Dictionary<string, int> _usagesPerPrefab = new(StringComparer.Ordinal);
        private int _sourceCount;
        private int _scanCount;
        private int _usageCount;

        internal void BeginScan(string path)
        {
            int scans = _scansPerPrefab.GetValueOrDefault(path) + 1;
            _scansPerPrefab[path] = scans;
            if (scans > MaxScansPerPrefab || ++_scanCount > MaxScansPerBuild)
                throw new InvalidDataException($"Opaque Mesh fallback scan work budget exceeded in prefab '{path}' " +
                    $"(prefab {scans}/{MaxScansPerPrefab}, build {_scanCount}/{MaxScansPerBuild}).");
        }

        internal void BeginSource(string path)
        {
            int sources = _sourcesPerPrefab.GetValueOrDefault(path) + 1;
            _sourcesPerPrefab[path] = sources;
            if (sources > MaxSourcesPerPrefab || ++_sourceCount > MaxSourcesPerBuild)
                throw new InvalidDataException($"Opaque Mesh fallback source budget exceeded in prefab '{path}' " +
                    $"(prefab {sources}/{MaxSourcesPerPrefab}, build {_sourceCount}/{MaxSourcesPerBuild}).");
        }

        internal void Add(string path, Guid shader, string keywords, int passCount)
        {
            if (!_perPrefab.TryGetValue(path, out var current))
                _perPrefab.Add(path, current = []);
            var key = (shader, keywords);
            long cost = Math.Max(1, (long)passCount) * 5;
            int usages = _usagesPerPrefab.GetValueOrDefault(path) + 1;
            _usagesPerPrefab[path] = usages;
            if (usages > MaxUsagesPerPrefab || ++_usageCount > MaxUsagesPerBuild)
                throw new InvalidDataException($"Opaque Mesh fallback usage budget exceeded in prefab '{path}' " +
                    $"(prefab {usages}/{MaxUsagesPerPrefab}, build {_usageCount}/{MaxUsagesPerBuild}).");
            if (current.Add(key))
                _estimatedPerPrefab[path] = _estimatedPerPrefab.GetValueOrDefault(path) + cost;
            if (_all.Add(key)) _estimatedAll += cost;
            long estimated = _estimatedPerPrefab.GetValueOrDefault(path);
            if (current.Count > MaxPerPrefab || _all.Count > MaxPerBuild ||
                estimated > MaxEstimatedPerPrefab || _estimatedAll > MaxEstimatedPerBuild)
                throw new InvalidDataException($"Opaque Mesh fallback budget exceeded in prefab '{path}' " +
                    $"(prefab {current.Count}/{MaxPerPrefab}, build {_all.Count}/{MaxPerBuild} unique shader/keyword roots; " +
                    $"estimated expanded descriptors {estimated}/{MaxEstimatedPerPrefab} prefab, {_estimatedAll}/{MaxEstimatedPerBuild} build).");
        }
    }

    private static Guid GetPrefabComponentId(EchoObject component) =>
        component.TryGet("_identifier", out EchoObject? idTag) && Guid.TryParse(idTag!.StringValue, out Guid id)
            ? id : Guid.Empty;

    private static void AddParticleMeshUsage(Dictionary<Guid, RootBuilder> shaderRoots, Material material,
        Mesh mesh, string path, Guid particleId, string sourceKind)
    {
        var keywords = new Dictionary<string, bool>(CreateMeshVariantKeywords(material._localKeywords, mesh,
            supportsBlendShapes: false, isInstanced: true, useMeshSkinning: false), StringComparer.Ordinal);
        keywords["PARTICLE_MESH"] = true;
        AddMaterialUsage(shaderRoots, material, sourceKind + ":" + path + ":" + particleId.ToString("N"), keywords);
    }

    private static bool IsPrefabRendererType(string? name, out bool skinned)
    {
        skinned = false;
        if (string.IsNullOrEmpty(name)) return false;
        // Resolving the Type does not instantiate the component; derived renderers inherit
        // the same serialized fields and can appear in authored prefabs too.
        Type? type = TypeNameRegistry.ResolveFullTypeName(name);
        if (type == null) return false;
        skinned = typeof(SkinnedMeshRenderer).IsAssignableFrom(type);
        return skinned || typeof(MeshRenderer).IsAssignableFrom(type);
    }

    private static bool IsPrefabParticleType(string? name) => !string.IsNullOrEmpty(name) &&
        TypeNameRegistry.ResolveFullTypeName(name) is Type type && typeof(ParticleSystemComponent).IsAssignableFrom(type);

    // Read only the built-in renderer fields from raw Echo. Deserializing a GameObject would
    // execute constructors and callbacks for every user component in the prefab at build time.
    private sealed class PrefabVariantReader : IDisposable
    {
        private readonly Dictionary<int, EchoObject> _definitions = new();
        private readonly Dictionary<Type, Dictionary<string, Type>> _fieldTypes = new();
        private readonly HashSet<EchoObject> _opaqueNodes = new(ReferenceEqualityComparer.Instance);
        private readonly SerializationContext _context = new();
        private readonly EchoObject _root;
        private readonly string _path;
        private string? _readError;
        private bool _opaqueMeshUnresolved;
        internal string? LastOpaqueMeshIssue { get; private set; }

        internal PrefabVariantReader(EchoObject root, string path)
        {
            _root = root;
            _path = path;
            var pending = new Stack<(EchoObject Node, Type? DeclaredType)>();
            pending.Push((root, typeof(GameObject)));
            while (pending.Count != 0)
            {
                (EchoObject node, Type? declaredType) = pending.Pop();
                // EchoObject fields embed an already-serialized, independent tree verbatim.
                // Its reference ids belong to that tree, not to the enclosing prefab graph.
                if (declaredType == typeof(EchoObject)) continue;
                if (node.TagType == EchoType.List)
                {
                    Type? elementType = GetCollectionElementType(declaredType) ?? declaredType;
                    foreach (EchoObject item in node.List) pending.Push((item, elementType));
                }
                else if (node.TagType == EchoType.Compound)
                {
                    Type? actualType = declaredType;
                    bool unresolvedComponent = false;
                    if (node.TryGet("$type", out EchoObject? typeTag))
                    {
                        Type? resolvedType = TypeNameRegistry.ResolveFullTypeName(typeTag!.StringValue);
                        unresolvedComponent = resolvedType == null && declaredType == typeof(MonoBehaviour);
                        actualType = resolvedType ?? declaredType;
                    }
                    // Inline shaders are rejected by ResolveReference. Their private graph may
                    // use independent ids, so do not index it before producing that diagnostic.
                    if (actualType != null && typeof(Shader).IsAssignableFrom(actualType)) continue;
                    if (node.TryGet("$id", out EchoObject? id) && HasBody(node))
                    {
                        if (!_definitions.TryAdd(id!.IntValue, node))
                            throw new InvalidDataException($"Duplicate Echo reference in prefab '{path}'.");
                    }
                    // Material properties contain texture payloads, which are irrelevant to
                    // shader identity/keywords and can allocate GPU resources on deserialize.
                    // Index the PropertyState itself for shared references, not its contents.
                    if (actualType == typeof(PropertyState)) continue;
                    // A hand-written ISerializable implementation can emit an independent Echo
                    // tree under any key, so no reflection-based field map can identify its ids.
                    // Do not inspect its body. A renderer reference into that body fails explicitly
                    // as unresolved instead of guessing which id namespace owns it.
                    if (unresolvedComponent || IsOpaqueCustomSerialization(actualType))
                    {
                        _opaqueNodes.Add(node);
                        continue;
                    }
                    foreach (KeyValuePair<string, EchoObject> entry in node.Tags)
                    {
                        Type? childType = GetSerializedFieldType(actualType, entry.Key);
                        pending.Push((entry.Value, childType));
                    }
                }
            }
            _context.OnDeserialize = ResolveReference;
        }

        private static bool IsOpaqueCustomSerialization(Type? type)
        {
            if (type == null || !typeof(ISerializable).IsAssignableFrom(type) ||
                type.Assembly == typeof(Mesh).Assembly || type.Assembly == typeof(XEngine.Vector.Float3).Assembly ||
                type.Assembly == typeof(object).Assembly) return false;
            try
            {
                InterfaceMapping mapping = type.GetInterfaceMap(typeof(ISerializable));
                for (int i = 0; i < mapping.InterfaceMethods.Length; i++)
                {
                    if (mapping.InterfaceMethods[i].Name == nameof(ISerializable.Serialize))
                    {
                        Type? declaringType = mapping.TargetMethods[i].DeclaringType;
                        return declaringType == null || !declaringType.IsDefined(typeof(GenerateSerializerAttribute), false);
                    }
                }
            }
            catch (ArgumentException) { }
            return true;
        }

        private static Type? GetCollectionElementType(Type? type)
        {
            if (type == null) return null;
            if (type.IsArray) return type.GetElementType();
            if (type.IsGenericType && (type.GetGenericTypeDefinition() == typeof(List<>) ||
                type.GetGenericTypeDefinition() == typeof(HashSet<>))) return type.GetGenericArguments()[0];
            return null;
        }

        private Type? GetSerializedFieldType(Type? type, string name)
        {
            if (type == null) return null;
            if (name == "$values") return GetCollectionElementType(type);
            if (typeof(GameObject).IsAssignableFrom(type) && name == "Components") return typeof(MonoBehaviour);
            if (typeof(GameObject).IsAssignableFrom(type) && name == "Children") return typeof(GameObject);
            if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(Dictionary<,>) && !name.StartsWith('$'))
                return type.GetGenericArguments()[1];
            if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(AssetRef<>) && name == "Instance")
                return type.GetGenericArguments()[0];
            if (!_fieldTypes.TryGetValue(type, out Dictionary<string, Type>? fields))
            {
                fields = new Dictionary<string, Type>(StringComparer.Ordinal);
                for (Type? current = type; current != null && current != typeof(object); current = current.BaseType)
                {
                    foreach (FieldInfo field in current.GetFields(BindingFlags.Public | BindingFlags.NonPublic |
                        BindingFlags.Instance | BindingFlags.DeclaredOnly))
                    {
                        if (!field.IsPublic && !field.IsDefined(typeof(SerializeFieldAttribute), false) &&
                            !field.IsDefined(typeof(System.Runtime.Serialization.DataMemberAttribute), false)) continue;
                        if (field.IsDefined(typeof(SerializeIgnoreAttribute), false) ||
                            field.IsDefined(typeof(NonSerializedAttribute), false)) continue;
                        fields.TryAdd(field.Name, field.FieldType);
                        fields.TryAdd(field.Name + "@" + current.FullName, field.FieldType);
                        foreach (FormerlySerializedAsAttribute former in field.GetCustomAttributes<FormerlySerializedAsAttribute>())
                            fields.TryAdd(former.oldName, field.FieldType);
                    }
                }
                _fieldTypes.Add(type, fields);
            }
            return fields.TryGetValue(name, out Type? result) ? result : null;
        }

        private static bool HasBody(EchoObject node)
        {
            foreach (string key in node.Tags.Keys)
                if (key != "$id" && key != "$type") return true;
            return false;
        }

        private (bool handled, object? result) ResolveReference(EchoObject node, Type type, SerializationContext context)
        {
            // The serializer may otherwise instantiate an arbitrary type hidden in an inline
            // resource. Only framework and engine-owned data types are safe to inspect here.
            // An inline shader has no build-closure identity and cannot be retained by a root
            // after this reader disposes its temporary objects, so reject it explicitly.
            if (typeof(MonoBehaviour).IsAssignableFrom(type) || typeof(GameObject).IsAssignableFrom(type) ||
                typeof(Shader).IsAssignableFrom(type) ||
                (typeof(Mesh).IsAssignableFrom(type) && type != typeof(Mesh)) || !IsTrustedType(type))
            {
                _readError = $"Unsupported inline type '{type.FullName ?? type.Name}'";
                return (true, null);
            }
            if (node.TagType == EchoType.Compound && node.TryGet("$id", out EchoObject? id))
            {
                int referenceId = id!.IntValue;
                if (context.idToObject.TryGetValue(referenceId, out object? existing))
                {
                    if (!type.IsInstanceOfType(existing))
                    {
                        _readError = $"Echo reference {referenceId} has incompatible type";
                        return (true, null);
                    }
                    // A forward reference can have caused the definition to be read already;
                    // reaching its body later must reuse it, not populate/dispose a second copy.
                    if (!HasBody(node) || context.fullyDefinedIds.Contains(referenceId))
                        return (true, existing);
                }
                else if (!HasBody(node))
                {
                    if (!_definitions.TryGetValue(referenceId, out EchoObject? definition))
                    {
                        _readError = $"Unresolved Echo reference {referenceId}" +
                            (_opaqueNodes.Count == 0 ? "" : " (its definition may be inside opaque custom serialization)");
                        _opaqueMeshUnresolved = type == typeof(Mesh) && _opaqueNodes.Count != 0;
                        return (true, null);
                    }
                    return (true, Serializer.Deserialize(definition, type, context));
                }
            }
            if (type == typeof(PropertyState))
            {
                var empty = new PropertyState();
                if (node.TagType == EchoType.Compound && node.TryGet("$id", out EchoObject? propertyId))
                {
                    context.idToObject[propertyId!.IntValue] = empty;
                    context.fullyDefinedIds.Add(propertyId.IntValue);
                }
                return (true, empty);
            }
            if (type == typeof(Material) && node.TagType == EchoType.Compound &&
                node.TryGet("_shader", out EchoObject? shaderTag) &&
                (shaderTag!.TagType != EchoType.Compound ||
                 (shaderTag.TryGet("AssetID", out EchoObject? shaderId) &&
                  (shaderId!.TagType != EchoType.String || !Guid.TryParse(shaderId.StringValue, out _)))))
            {
                // Echo normally swallows individual field errors; accepting this would keep
                // the Material constructor's default shader and collect the wrong variant.
                _readError = "Invalid inline material shader reference";
                return (true, null);
            }
            return (false, null);
        }

        private static bool IsTrustedType(Type type)
        {
            if (type.HasElementType) return IsTrustedType(type.GetElementType()!);
            if (type.IsGenericType)
                foreach (Type argument in type.GetGenericArguments())
                    if (!IsTrustedType(argument)) return false;
            // Compare assembly identity, not simple names: a user assembly loaded into another
            // context can otherwise impersonate an engine/framework assembly by name.
            return type.Assembly == typeof(Mesh).Assembly ||
                type.Assembly == typeof(XEngine.Vector.Float3).Assembly ||
                type.Assembly == typeof(object).Assembly;
        }

        internal T? Read<T>(EchoObject value)
        {
            T? result = Serializer.Deserialize<T>(value, _context);
            if (_readError != null)
                throw new InvalidDataException($"{_readError} in prefab '{_path}'.");
            return result;
        }

        internal bool TryReadMesh(EchoObject value, out AssetRef<Mesh> mesh)
        {
            _readError = null;
            _opaqueMeshUnresolved = false;
            LastOpaqueMeshIssue = null;
            mesh = Serializer.Deserialize<AssetRef<Mesh>>(value, _context);
            if (_readError == null) return true;
            if (_opaqueMeshUnresolved)
            {
                LastOpaqueMeshIssue = _readError;
                _readError = null;
                _opaqueMeshUnresolved = false;
                return false;
            }
            throw new InvalidDataException($"{_readError} in prefab '{_path}'.");
        }

        internal IEnumerable<EchoObject> Components()
        {
            var pending = new Stack<EchoObject>();
            var visited = new HashSet<EchoObject>(ReferenceEqualityComparer.Instance);
            pending.Push(_root);
            while (pending.Count != 0)
            {
                EchoObject node = ResolveNode(pending.Pop());
                if (!visited.Add(node) || node.TagType != EchoType.Compound) continue;
                if (node.TryGet("Components", out EchoObject? components) && components!.TagType == EchoType.List)
                    foreach (EchoObject entry in components.List)
                    {
                        EchoObject component = ResolveNode(entry);
                        if (component.TagType != EchoType.Compound || !component.TryGet("$type", out EchoObject? type)) continue;
                        if (IsPrefabRendererType(type!.StringValue, out _) || IsPrefabParticleType(type.StringValue))
                        {
                            if (_opaqueNodes.Contains(component))
                                throw new InvalidDataException($"Cannot inspect opaque renderer '{type.StringValue}' in prefab '{_path}'.");
                            yield return component;
                        }
                    }
                if (node.TryGet("Children", out EchoObject? children) && children!.TagType == EchoType.List)
                    for (int i = children.List.Count - 1; i >= 0; i--) pending.Push(children.List[i]);
            }
        }

        private EchoObject ResolveNode(EchoObject node)
        {
            if (node.TagType == EchoType.Compound && node.TryGet("$id", out EchoObject? id) && !HasBody(node))
                return _definitions.TryGetValue(id!.IntValue, out EchoObject? definition) ? definition :
                    throw new InvalidDataException($"Unresolved Echo reference {id.IntValue} in prefab '{_path}'" +
                        (_opaqueNodes.Count == 0 ? "." : "; its definition may be inside opaque custom serialization."));
            return node;
        }

        public void Dispose()
        {
            // These objects were constructed from inline prefab data, not loaded from AssetDatabase.
            foreach (object value in _context.idToObject.Values)
                if (value is EngineObject owned) owned.Dispose();
        }
    }

}
