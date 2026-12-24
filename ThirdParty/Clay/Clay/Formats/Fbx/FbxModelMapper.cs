// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using XEngine.Clay.Importer;
using XEngine.Clay.Internal.Intermediate;
using XEngine.Clay.PostProcess;
using XEngine.Vector;

namespace XEngine.Clay.Formats.Fbx;

/// <summary>
/// Builds the <see cref="IntermediateNode"/> hierarchy from FBX <c>Model</c> objects, including
/// the full FBX transform pipeline (translation + rotation pivots, offsets, pre-/post-rotation,
/// rotation order, geometric transform).
/// </summary>
/// <remarks>
/// FBX's "Transform" on a Model is the product of nine 4x4 matrices applied in this order:
/// <code>
///   World = Parent * T * Roff * Rp * Rpre * R * Rpost^-1 * Rp^-1 * Soff * Sp * S * Sp^-1
/// </code>
/// We collapse that into a single local TRS by composing the whole chain and decomposing the
/// resulting matrix. Geometric translation/rotation/scale (a per-node "object-space" offset that
/// FBX applies between the node transform and the geometry, NOT inherited by children) is baked
/// directly into the geometry vertices because our node has a single TRS, not a separate slot
/// for it.
/// </remarks>
internal static class FbxModelMapper
{
    /// <summary>
    /// Immutable FBX local-transform stack for one Model. Animation curves author only the
    /// middle Lcl T/R/S values; pivots, offsets and pre/post rotations must be composed around
    /// every animated sample exactly as they are for the static node pose.
    /// </summary>
    internal readonly struct LocalTransformStack
    {
        internal readonly Float3 DefaultTranslation;
        internal readonly Float3 DefaultRotationDegrees;
        internal readonly Float3 DefaultScale;

        private readonly Float3 _rotationOffset;
        private readonly Float3 _rotationPivot;
        private readonly Float3 _scalingOffset;
        private readonly Float3 _scalingPivot;
        private readonly Quaternion _preRotation;
        private readonly Quaternion _postRotation;
        private readonly int _rotationOrder;
        private readonly FbxAxisBasis? _axes;
        private readonly FbxAxisBasis? _unbakedRootAxes;
        private readonly bool _nativePolicy, _skinned, _nativeRotationActive;
        private readonly Float3 _sourcePivot;
        private readonly Quaternion _sourcePre, _sourcePost;

        // With no pivots or offsets, local rotation and scale never move the local origin.
        internal bool HasUnpivotedOrigin => _rotationOffset == Float3.Zero &&
            _rotationPivot == Float3.Zero && _scalingOffset == Float3.Zero &&
            _scalingPivot == Float3.Zero;

        internal LocalTransformStack(
            Float3 defaultTranslation,
            Float3 defaultRotationDegrees,
            Float3 defaultScale,
            Float3 rotationOffset,
            Float3 rotationPivot,
            Float3 scalingOffset,
            Float3 scalingPivot,
            Quaternion preRotation,
            Quaternion postRotation,
            int rotationOrder,
            FbxAxisBasis? axes = null, FbxAxisBasis? unbakedRootAxes = null,
            bool nativePolicy = false, bool skinned = false, Float3 sourcePivot = default,
            Quaternion sourcePre = default, Quaternion sourcePost = default, bool nativeRotationActive = false)
        {
            DefaultTranslation = defaultTranslation;
            DefaultRotationDegrees = defaultRotationDegrees;
            DefaultScale = defaultScale;
            _rotationOffset = rotationOffset;
            _rotationPivot = rotationPivot;
            _scalingOffset = scalingOffset;
            _scalingPivot = scalingPivot;
            _preRotation = preRotation;
            _postRotation = postRotation;
            _rotationOrder = rotationOrder;
            _axes = axes;
            _unbakedRootAxes = unbakedRootAxes;
            _nativePolicy = nativePolicy; _skinned = skinned; _sourcePivot = sourcePivot;
            _sourcePre = sourcePre; _sourcePost = sourcePost; _nativeRotationActive = nativeRotationActive;
        }

        internal LocalTransformStack WithUnbakedRoot(FbxAxisBasis axes) => new(
            DefaultTranslation, DefaultRotationDegrees, DefaultScale, _rotationOffset,
            _rotationPivot, _scalingOffset, _scalingPivot, _preRotation, _postRotation,
            _rotationOrder, _axes, axes, _nativePolicy, _skinned, _sourcePivot, _sourcePre, _sourcePost, _nativeRotationActive);

        /// <summary>
        /// Composes one absolute FBX local-transform sample. XEngine matrices use column vectors,
        /// so the right-most operation is applied first and the FBX stack is written in the same
        /// parent-from-child order as the specification.
        /// </summary>
        internal Float4x4 ComposeMatrix(
            Float3 translation,
            Float3 rotationDegrees,
            Float3 scale, bool animationSample = false)
        {
            Quaternion sourceRotation = EulerToQuat(rotationDegrees, _rotationOrder);
            Quaternion effectiveRotation = _nativeRotationActive
                ? _sourcePre * sourceRotation * Quaternion.Conjugate(_sourcePost) : sourceRotation;
            Quaternion localRotation = effectiveRotation;
            Quaternion pivotRotation = effectiveRotation;
            Float3 staticEuler = _nativePolicy ? FbxNativeTransform.EulerDegrees(effectiveRotation, _rotationOrder) : rotationDegrees;
            Float3 pivotOffset = Float3.Zero;
            if (_nativePolicy && _sourcePivot != Float3.Zero)
            {
                Quaternion k = pivotRotation * Quaternion.Conjugate(_sourcePre * sourceRotation * _sourcePost);
                Quaternion f = k * k * pivotRotation;
                pivotOffset = _sourcePivot - Rotate(f, _sourcePivot);
                if (_axes is { } pivotAxes) pivotOffset = pivotAxes.Position(pivotOffset);
            }
            if (_axes is { } axes)
            {
                translation = axes.Position(translation);
                rotationDegrees = axes.Euler(rotationDegrees);
                staticEuler = axes.Euler(staticEuler);
                scale = axes.Scale(scale);
                // Unity preserves the source rotation order for animation curves,
                // while static defaults compose mapped Euler components in XYZ.
                Float3 imaginary = axes.Euler(new Float3(localRotation.X, localRotation.Y, localRotation.Z));
                localRotation = new Quaternion(imaginary.X, imaginary.Y, imaginary.Z, localRotation.W);
            }
            Float4x4 matrix = Float4x4.Identity;
            matrix *= Float4x4.CreateTranslation(translation);
            matrix *= Float4x4.CreateTranslation(_rotationOffset);
            matrix *= Float4x4.CreateTranslation(_nativePolicy ? pivotOffset : _rotationPivot);
            if (_nativePolicy)
            {
                Quaternion rotation = animationSample ? localRotation
                    : _unbakedRootAxes.HasValue ? effectiveRotation : EulerToQuat(staticEuler, 0);
                matrix *= Float4x4.CreateFromQuaternion(rotation);
            }
            else
            {
                matrix *= Float4x4.CreateFromQuaternion(_preRotation);
                matrix *= Float4x4.CreateFromQuaternion(EulerToQuat(rotationDegrees, _rotationOrder));
                matrix *= Float4x4.CreateFromQuaternion(Quaternion.Conjugate(_postRotation));
            }
            if (!_nativePolicy) matrix *= Float4x4.CreateTranslation(-_rotationPivot);
            matrix *= Float4x4.CreateTranslation(_scalingOffset);
            matrix *= Float4x4.CreateTranslation(_scalingPivot);
            matrix *= Float4x4.CreateScale(scale);
            matrix *= Float4x4.CreateTranslation(-_scalingPivot);
            if (_unbakedRootAxes is { } rootAxes)
            {
                // Translation before the rotation pivot uses the declared root
                // axes. Terms after that boundary follow the root correction.
                // Converting the final translation as one vector loses pivots.
                Float3 prefix = translation + _rotationOffset + _rotationPivot;
                Float4x4 mirror = Float4x4.CreateScale(new Float3(-1, 1, 1));
                Float4x4 correction = Float4x4.CreateFromQuaternion(rootAxes.RootRotation);
                Float3 position = rootAxes.RootPosition(prefix)
                    + (correction * mirror * new Float4(matrix.c3.XYZ - prefix, 0)).XYZ;
                matrix = correction * mirror * matrix * mirror;
                matrix.c3 = new Float4(position, 1);
                if (!animationSample && _rotationOrder != 0)
                {
                    // SDK decomposes the compensated root in its authored order;
                    // Unity reconstructs its static default with fixed XYZ.
                    FbxNativeTransform.Decompose(matrix, out _, out Quaternion q, out Float3 s);
                    matrix = Float4x4.CreateTRS(position, FbxNativeTransform.RecomposeXYZ(q, _rotationOrder), s);
                }
            }
            if (_nativePolicy && _skinned && _sourcePivot != Float3.Zero)
            {
                Float3 rotatedPivot = Rotate(pivotRotation, _sourcePivot);
                Float3 adjustment;
                if (_unbakedRootAxes is { } skinAxes)
                {
                    Float3 mirrored = new(-rotatedPivot.X, rotatedPivot.Y, rotatedPivot.Z);
                    Float3 mirroredPivot = new(-_sourcePivot.X, _sourcePivot.Y, _sourcePivot.Z);
                    adjustment = Rotate(skinAxes.RootRotation, mirrored) - mirroredPivot;
                }
                else
                {
                    adjustment = rotatedPivot - _sourcePivot;
                    if (_axes is { } skinBakeAxes) adjustment = skinBakeAxes.Position(adjustment);
                }
                matrix.c3 += new Float4(adjustment, 0);
            }
            return matrix;
        }

        private static Float3 Rotate(Quaternion q, Float3 v)
            => (Float4x4.CreateFromQuaternion(q) * new Float4(v, 0)).XYZ;

        internal void Decompose(
            Float3 translation,
            Float3 rotationDegrees,
            Float3 scale,
            out Float3 localPosition,
            out Quaternion localRotation,
            out Float3 localScale, bool animationSample = false)
        {
            Float4x4 matrix = ComposeMatrix(translation, rotationDegrees, scale, animationSample);
            if (_nativePolicy) FbxNativeTransform.Decompose(matrix, out localPosition, out localRotation, out localScale);
            else SceneBakerHelpers.DecomposeMatrix(matrix, out localPosition, out localRotation, out localScale);
        }
    }

    internal readonly struct GeometricTransformEntry
    {
        public required FbxMeshMapper.GeometryMapping Range { get; init; }
        public required Float3 Translation { get; init; }
        public required Float3 RotationDegrees { get; init; }
        public required Float3 Scale { get; init; }
    }

    public sealed class ModelMapping
    {
        public required IntermediateNode Root { get; init; }
        public required Dictionary<long, IntermediateNode> NodesByFbxId { get; init; }
        /// <summary>
        /// Complete per-node FBX transform stacks. Animation mapping uses these to evaluate
        /// animated Lcl T/R/S in the same decomposed local space as the static reference pose.
        /// </summary>
        public required Dictionary<long, LocalTransformStack> TransformStacks { get; init; }
        internal Dictionary<long, GeometricTransformEntry>? PendingGeometricTransforms { get; init; }
    }

    public static ModelMapping Map(
        FbxDocument doc,
        FbxMeshMapper.MeshMapping meshMapping,
        FbxMaterialMapper.MaterialMapping materialMapping,
        IntermediateScene scene,
        ImportContext ctx)
    {
        // 1. Build a flat list of every Model object (excluding RootNode itself which is the
        // virtual scene root referenced by id 0).
        var nodesByFbxId = new Dictionary<long, IntermediateNode>();
        var transformStacks = new Dictionary<long, LocalTransformStack>();
        var modelObjects = new List<FbxObject>();
        foreach (var obj in doc.Objects.Values)
        {
            if (obj.ObjectType != "Model") continue;
            modelObjects.Add(obj);
            var n = new IntermediateNode
            {
                Name = string.IsNullOrEmpty(obj.Name) ? $"Model_{obj.Id}" : obj.Name,
            };
            LocalTransformStack transformStack = CaptureTransformStack(obj.Properties,
                ctx.Settings.BakeAxisConversion == true ? scene.FbxAxes : null,
                scene.FbxAxes.HasValue, HasSkin(doc, obj.Id));
            transformStack.Decompose(
                transformStack.DefaultTranslation,
                transformStack.DefaultRotationDegrees,
                transformStack.DefaultScale,
                out Float3 localPosition,
                out Quaternion localRotation,
                out Float3 localScale);
            n.LocalPosition = localPosition;
            n.LocalRotation = localRotation;
            n.LocalScale = localScale;
            nodesByFbxId[obj.Id] = n;
            transformStacks[obj.Id] = transformStack;
        }

        // 2. Parent each node via OO connections (Model -> Model destination).
        foreach (var src in modelObjects)
        {
            if (!doc.ConnectionsBySource.TryGetValue(src.Id, out var conns)) continue;
            foreach (var c in conns)
            {
                if (c.Type != "OO") continue;
                if (!doc.Objects.TryGetValue(c.Destination, out var dst)) continue;
                if (dst.ObjectType != "Model") continue;
                var childNode = nodesByFbxId[src.Id];
                var parentNode = nodesByFbxId[dst.Id];
                if (ReferenceEquals(childNode, parentNode)) continue;
                // A Model with OO connections to two Models would otherwise land in both children
                // lists while its single Parent pointer names one of them, so the depth-first walk
                // reaches it twice. The first connection wins.
                if (childNode.Parent is not null)
                {
                    ctx.Log.Warning($"Model '{childNode.Name}' is connected to more than one parent; keeping the first.", "FbxModelMapper");
                    continue;
                }

                childNode.Parent = parentNode;
                parentNode.Children.Add(childNode);
            }
        }

        // 3. Wire mesh + skin references onto each Model node.
        Dictionary<long, GeometricTransformEntry>? pendingGeometricTransforms = null;
        foreach (var modelObj in modelObjects)
        {
            var node = nodesByFbxId[modelObj.Id];
            AttachMeshes(modelObj, node, doc, meshMapping, materialMapping, scene, ctx, ref pendingGeometricTransforms);
        }

        // 4. Build the scene root: a synthetic root with the orphans (models that had no parent)
        // as its children. FBX's RootNode id 0 isn't typically materialized as an object.
        var root = new IntermediateNode { Name = "<RootNode>" };
        foreach (var source in modelObjects)
        {
            var node = nodesByFbxId[source.Id];
            if (node.Parent is null)
            {
                if (ctx.Settings.BakeAxisConversion == false && scene.FbxAxes is { } axes)
                {
                    LocalTransformStack stack = transformStacks[source.Id].WithUnbakedRoot(axes);
                    transformStacks[source.Id] = stack;
                    stack.Decompose(stack.DefaultTranslation, stack.DefaultRotationDegrees, stack.DefaultScale,
                        out Float3 position, out Quaternion rotation, out Float3 scale);
                    node.LocalPosition = position; node.LocalRotation = rotation; node.LocalScale = scale;
                }
                node.Parent = root;
                root.Children.Add(node);
            }
        }

        NodeGraph.ValidateNoCycles(nodesByFbxId.Values);

        scene.Nodes.Clear();
        NodeGraph.Flatten(root, scene.Nodes);

        return new ModelMapping
        {
            Root = root,
            NodesByFbxId = nodesByFbxId,
            TransformStacks = transformStacks,
            PendingGeometricTransforms = pendingGeometricTransforms,
        };
    }

    private static void AttachMeshes(
        FbxObject modelObj, IntermediateNode node, FbxDocument doc,
        FbxMeshMapper.MeshMapping meshMapping,
        FbxMaterialMapper.MaterialMapping materialMapping,
        IntermediateScene scene, ImportContext ctx,
        ref Dictionary<long, GeometricTransformEntry>? pendingGeometricTransforms)
    {
        // Materials are connected directly from Material -> Model (OO). Collect them in order.
        var materialSlot = new List<int>();
        if (doc.ConnectionsByDestination.TryGetValue(modelObj.Id, out var conns))
        {
            foreach (var c in conns)
            {
                if (c.Type != "OO") continue;
                if (!doc.Objects.TryGetValue(c.Source, out var srcObj)) continue;
                if (srcObj.ObjectType != "Material") continue;
                materialSlot.Add(materialMapping.MaterialIndex.GetValueOrDefault(srcObj.Id, -1));
            }
        }

        // Find every Geometry attached to this Model. For each, look up the IntermediateMeshes
        // we already produced (one per material slot).
        bool firstMeshOnNode = true;
        if (doc.ConnectionsByDestination.TryGetValue(modelObj.Id, out var conns2))
        {
            foreach (var c in conns2)
            {
                if (c.Type != "OO") continue;
                if (!doc.Objects.TryGetValue(c.Source, out var srcObj)) continue;
                if (srcObj.ObjectType != "Geometry" || srcObj.Subtype != "Mesh") continue;
                if (!meshMapping.GeometryToMeshes.TryGetValue(srcObj.Id, out var range)) continue;
                if (range.MeshCount == 0) continue;

                // Record geometric transform for this geometry (baked once after blend shapes are mapped
                // so positions, normals, tangents, winding, and morph deltas stay in the same space).
                RecordGeometricTransformIfNeeded(modelObj, srcObj.Id, range, ref pendingGeometricTransforms);

                // Resolve per-mesh material from the per-slot table.
                for (int i = 0; i < range.MeshCount; i++)
                {
                    int meshIdx = range.FirstMeshIndex + i;
                    int slot = meshMapping.MaterialSlotPerMesh[meshIdx];
                    scene.Meshes[meshIdx].MaterialIndex = slot < materialSlot.Count ? materialSlot[slot] : -1;
                }

                if (firstMeshOnNode)
                {
                    node.MeshIndex = range.FirstMeshIndex;
                    firstMeshOnNode = false;
                    for (int i = 1; i < range.MeshCount; i++)
                    {
                        var sub = new IntermediateNode
                        {
                            Name = $"{node.Name}_slot{i}",
                            Parent = node,
                            MeshIndex = range.FirstMeshIndex + i,
                        };
                        node.Children.Add(sub);
                    }
                }
                else
                {
                    for (int i = 0; i < range.MeshCount; i++)
                    {
                        var sub = new IntermediateNode
                        {
                            Name = $"{node.Name}_geom{srcObj.Id}_slot{i}",
                            Parent = node,
                            MeshIndex = range.FirstMeshIndex + i,
                        };
                        node.Children.Add(sub);
                    }
                }
            }
        }
        _ = ctx;
    }

    private static bool HasSkin(FbxDocument doc, long modelId)
    {
        if (!doc.ConnectionsByDestination.TryGetValue(modelId, out var inputs)) return false;
        foreach (var input in inputs)
        {
            if (input.Type != "OO" || !doc.Objects.TryGetValue(input.Source, out var geometry)
                || geometry.ObjectType != "Geometry" || geometry.Subtype != "Mesh") continue;
            if (!doc.ConnectionsByDestination.TryGetValue(geometry.Id, out var deformers)) continue;
            foreach (var link in deformers)
                if (link.Type == "OO" && doc.Objects.TryGetValue(link.Source, out var deformer)
                    && deformer.ObjectType == "Deformer" && deformer.Subtype == "Skin") return true;
        }
        return false;
    }

    internal static LocalTransformStack CaptureTransformStack(FbxPropertyTable p, FbxAxisBasis? axes = null,
        bool nativeRotationPolicy = false, bool skinned = false)
    {
        ReadVec3(p, "Lcl Translation", out var lclT, Float3.Zero);
        ReadVec3(p, "Lcl Rotation", out var lclR, Float3.Zero);
        ReadVec3(p, "Lcl Scaling", out var lclS, Float3.One);

        ReadVec3(p, "RotationOffset", out var rotOff, Float3.Zero);
        ReadVec3(p, "RotationPivot", out var rotPiv, Float3.Zero);
        ReadVec3(p, "ScalingOffset", out var scaleOff, Float3.Zero);
        ReadVec3(p, "ScalingPivot", out var scalePiv, Float3.Zero);
        ReadVec3(p, "PreRotation", out var preRot, Float3.Zero);
        ReadVec3(p, "PostRotation", out var postRot, Float3.Zero);

        Float3 sourcePivot = rotPiv;
        Quaternion sourcePre = EulerToQuat(preRot, 0), sourcePost = EulerToQuat(postRot, 0);
        if (axes is { } basis)
        {
            rotOff = basis.Position(rotOff); rotPiv = basis.Position(rotPiv);
            scaleOff = basis.Position(scaleOff); scalePiv = basis.Position(scalePiv);
            preRot = basis.Euler(preRot); postRot = basis.Euler(postRot);
        }

        int rotOrder = p.GetIntOr("RotationOrder", 0); // 0 = XYZ Euler (default)
        if (nativeRotationPolicy && (uint)rotOrder > 5) rotOrder = 0; // Match existing unsupported-order fallback.
        if (nativeRotationPolicy && p.GetIntOr("RotationActive", 0) == 0)
        {
            rotOrder = 0;
            preRot = Float3.Zero;
            postRot = Float3.Zero;
        }
        Quaternion Rpre = EulerToQuat(preRot, 0);    // pre/post are always XYZ regardless of RotationOrder
        Quaternion Rpost = EulerToQuat(postRot, 0);

        return new LocalTransformStack(
            lclT,
            lclR,
            lclS,
            rotOff,
            rotPiv,
            scaleOff,
            scalePiv,
            Rpre,
            Rpost,
            rotOrder, axes, nativePolicy: nativeRotationPolicy, skinned: skinned,
            sourcePivot: sourcePivot, sourcePre: sourcePre, sourcePost: sourcePost,
            nativeRotationActive: nativeRotationPolicy && p.GetIntOr("RotationActive", 0) != 0);
    }

    /// <summary>
    /// Captures a model's geometric transform (which doesn't inherit to children) for baking into
    /// the attached geometry once all per-geometry streams (including blend shapes) have been mapped.
    /// First-wins per geometry ID so shared geometries are never double-baked.
    /// </summary>
    private static void RecordGeometricTransformIfNeeded(
        FbxObject modelObj, long geometryId, FbxMeshMapper.GeometryMapping range,
        ref Dictionary<long, GeometricTransformEntry>? pending)
    {
        var p = modelObj.Properties;
        bool hasT = p.TryGetVec3("GeometricTranslation", out var gtX, out var gtY, out var gtZ);
        bool hasR = p.TryGetVec3("GeometricRotation", out var grX, out var grY, out var grZ);
        bool hasS = p.TryGetVec3("GeometricScaling", out var gsX, out var gsY, out var gsZ);
        if (!hasT && !hasR && !hasS) return;

        Float3 gt = new((float)gtX, (float)gtY, (float)gtZ);
        Float3 gr = new((float)grX, (float)grY, (float)grZ);
        Float3 gs = hasS ? new Float3((float)gsX, (float)gsY, (float)gsZ) : Float3.One;
        if (gt == Float3.Zero && gr == Float3.Zero && gs == Float3.One) return;

        pending ??= new Dictionary<long, GeometricTransformEntry>();
        pending.TryAdd(geometryId, new GeometricTransformEntry
        {
            Range = range,
            Translation = gt,
            RotationDegrees = gr,
            Scale = gs,
        });
    }

    /// <summary>
    /// Bakes recorded per-geometry FBX geometric transforms into vertex positions, normals
    /// (via inverse-transpose), tangents (flipping handedness on negative determinant),
    /// face winding + source normal topology (on negative determinant), and blend-shape deltas.
    /// </summary>
    internal static void BakeGeometricTransforms(ModelMapping modelMapping, IntermediateScene scene)
    {
        var pending = modelMapping.PendingGeometricTransforms;
        if (pending is null || pending.Count == 0) return;

        HashSet<SourceNormalTopology>? flippedTopologies = null;
        foreach (var entry in pending.Values)
        {
            Float3 gt = entry.Translation;
            Float3 gr = entry.RotationDegrees;
            Float3 gs = entry.Scale;

            Quaternion geomRot = EulerToQuat(gr, 0);
            Float4x4 geomMatrix = Float4x4.CreateTRS(gt, geomRot, gs);
            Float4x4 rotMatrix = Float4x4.CreateFromQuaternion(geomRot);
            Float4x4 linearMatrix = rotMatrix * Float4x4.CreateScale(gs);

            // Inverse-transpose of (R * S) is R * S^-1; orthogonal R is its own inverse-transpose.
            Float3 invScale = new(
                MathF.Abs(gs.X) > 1e-8f ? 1f / gs.X : 0f,
                MathF.Abs(gs.Y) > 1e-8f ? 1f / gs.Y : 0f,
                MathF.Abs(gs.Z) > 1e-8f ? 1f / gs.Z : 0f);
            Float4x4 normalMatrix = rotMatrix * Float4x4.CreateScale(invScale);
            bool flipHandedness = gs.X * gs.Y * gs.Z < 0f;

            var range = entry.Range;
            for (int m = range.FirstMeshIndex; m < range.FirstMeshIndex + range.MeshCount; m++)
            {
                var mesh = scene.Meshes[m];

                // Transform blend-shape deltas before mutating base normals/tangents so normal
                // deltas can be re-derived cleanly under arbitrary rotation + non-uniform scale.
                foreach (var shape in mesh.BlendShapes)
                {
                    foreach (var frame in shape.Frames)
                    {
                        var dp = frame.DeltaPositions;
                        for (int i = 0; i < dp.Length; i++)
                            dp[i] = TransformDirection(linearMatrix, dp[i]);

                        if (frame.DeltaNormals is { } dn)
                        {
                            var baseNormals = mesh.Normals;
                            for (int i = 0; i < dn.Length; i++)
                            {
                                Float3 delta = dn[i];
                                if (Float3.LengthSquared(delta) <= 1e-12f) continue;
                                if (baseNormals is not null && i < baseNormals.Count && Float3.LengthSquared(baseNormals[i]) > 1e-12f)
                                {
                                    Float3 n0 = TransformUnitVector(normalMatrix, rotMatrix, baseNormals[i]);
                                    Float3 n1 = TransformUnitVector(normalMatrix, rotMatrix, baseNormals[i] + delta);
                                    dn[i] = n1 - n0;
                                }
                                else
                                {
                                    Float3 signedDelta = new(
                                        gs.X < 0f ? -delta.X : delta.X,
                                        gs.Y < 0f ? -delta.Y : delta.Y,
                                        gs.Z < 0f ? -delta.Z : delta.Z);
                                    dn[i] = TransformDirection(rotMatrix, signedDelta);
                                }
                            }
                        }

                        if (frame.DeltaTangents is { } dt)
                        {
                            var baseTangents = mesh.Tangents;
                            for (int i = 0; i < dt.Length; i++)
                            {
                                Float3 delta = dt[i];
                                if (Float3.LengthSquared(delta) <= 1e-12f) continue;
                                if (baseTangents is not null && i < baseTangents.Count && Float3.LengthSquared(baseTangents[i].XYZ) > 1e-12f)
                                {
                                    Float3 t0 = TransformUnitVector(linearMatrix, rotMatrix, baseTangents[i].XYZ);
                                    Float3 t1 = TransformUnitVector(linearMatrix, rotMatrix, baseTangents[i].XYZ + delta);
                                    dt[i] = t1 - t0;
                                }
                                else
                                {
                                    Float3 signedDelta = new(
                                        gs.X < 0f ? -delta.X : delta.X,
                                        gs.Y < 0f ? -delta.Y : delta.Y,
                                        gs.Z < 0f ? -delta.Z : delta.Z);
                                    dt[i] = TransformDirection(rotMatrix, signedDelta);
                                }
                            }
                        }
                    }
                }

                for (int i = 0; i < mesh.Positions.Count; i++)
                {
                    var v = mesh.Positions[i];
                    var v4 = geomMatrix * new Float4(v.X, v.Y, v.Z, 1f);
                    mesh.Positions[i] = new Float3(v4.X, v4.Y, v4.Z);
                }

                if (mesh.Normals is { } normals)
                {
                    for (int i = 0; i < normals.Count; i++)
                        normals[i] = TransformUnitVector(normalMatrix, rotMatrix, normals[i]);
                }

                if (mesh.Tangents is { } tangents)
                {
                    for (int i = 0; i < tangents.Count; i++)
                    {
                        Float4 t = tangents[i];
                        Float3 tt = TransformUnitVector(linearMatrix, rotMatrix, t.XYZ);
                        tangents[i] = new Float4(tt, flipHandedness ? -t.W : t.W);
                    }
                }

                if (flipHandedness)
                {
                    for (int fi = 0; fi < mesh.Faces.Count; fi++)
                    {
                        var face = mesh.Faces[fi];
                        if (face.Indices.Length == 3)
                            (face.Indices[1], face.Indices[2]) = (face.Indices[2], face.Indices[1]);
                        else if (face.Indices.Length > 3)
                            Array.Reverse(face.Indices);
                    }

                    if (mesh.NormalTopology is { FbxPolygons: not null } topology)
                    {
                        flippedTopologies ??= new HashSet<SourceNormalTopology>();
                        if (flippedTopologies.Add(topology))
                            topology.FlipFbxPolygonWinding();
                    }
                }
            }
        }
    }

    private static Float3 TransformDirection(Float4x4 m, Float3 v)
        => (m * new Float4(v.X, v.Y, v.Z, 0f)).XYZ;

    private static Float3 TransformUnitVector(Float4x4 primary, Float4x4 fallbackRotation, Float3 v)
    {
        if (Float3.LengthSquared(v) <= 1e-12f) return v;
        Float3 tv = TransformDirection(primary, v);
        float lenSq = Float3.LengthSquared(tv);
        if (lenSq > 1e-12f) return tv / MathF.Sqrt(lenSq);
        tv = TransformDirection(fallbackRotation, v);
        lenSq = Float3.LengthSquared(tv);
        return lenSq > 1e-12f ? tv / MathF.Sqrt(lenSq) : v;
    }

    private static void ReadVec3(FbxPropertyTable p, string name, out Float3 dst, Float3 fallback)
    {
        if (p.TryGetVec3(name, out double x, out double y, out double z))
            dst = new Float3((float)x, (float)y, (float)z);
        else
            dst = fallback;
    }

    private static Quaternion EulerToQuat(Float3 eulerDegrees, int rotationOrder)
    {
        float rx = eulerDegrees.X * MathF.PI / 180f;
        float ry = eulerDegrees.Y * MathF.PI / 180f;
        float rz = eulerDegrees.Z * MathF.PI / 180f;
        Quaternion qx = Quaternion.AxisAngle(new Float3(1f, 0f, 0f), rx);
        Quaternion qy = Quaternion.AxisAngle(new Float3(0f, 1f, 0f), ry);
        Quaternion qz = Quaternion.AxisAngle(new Float3(0f, 0f, 1f), rz);

        // FBX rotation orders: 0=XYZ, 1=XZY, 2=YZX, 3=YXZ, 4=ZXY, 5=ZYX, 6=SphericXYZ (rare, skip).
        return rotationOrder switch
        {
            0 => qz * qy * qx, // R = Rz * Ry * Rx (Euler XYZ extrinsic)
            1 => qy * qz * qx,
            2 => qx * qz * qy,
            3 => qz * qx * qy,
            4 => qy * qx * qz,
            5 => qx * qy * qz,
            _ => qz * qy * qx,
        };
    }
}
