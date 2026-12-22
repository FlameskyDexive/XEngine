using XEngine.Clay.Formats.Fbx;
using XEngine.Clay.Internal.Intermediate;
using XEngine.Vector;

namespace XEngine.Clay.PostProcess;

/// <summary>Explicit FBX data/root conversion, separate from the legacy engine convention.</summary>
internal static class FbxAxisConversion
{
    private static Float3 MirrorX(Float3 v) => new(-v.X, v.Y, v.Z);
    private static Quaternion MirrorX(Quaternion q) => new(q.X, -q.Y, -q.Z, q.W);

    internal static void Apply(IntermediateScene scene, FbxAxisBasis axes, bool bake)
    {
        Float4x4 h = bake ? axes.Matrix : Float4x4.CreateScale(new Float3(-1, 1, 1));
        Float4x4 inverse = Float4x4.Transpose(h); // signed orthogonal basis
        int determinant = bake ? axes.Determinant : -1;

        // Baked FBX stacks were converted before composition so Euler order,
        // pivots and curve samples all travel through the same path.
        if (!bake)
        {
            foreach (var node in scene.Nodes)
            {
                if (ReferenceEquals(node, scene.Root)) continue;
                if (ReferenceEquals(node.Parent, scene.Root)) continue; // converted by the FBX stack
                node.LocalPosition = MirrorX(node.LocalPosition);
                node.LocalRotation = MirrorX(node.LocalRotation);
            }
            foreach (var clip in scene.Animations)
                foreach (var binding in clip.Bindings)
                    ConvertUnbakedBinding(binding, scene.Root);
        }

        foreach (var mesh in scene.Meshes)
        {
            for (int i = 0; i < mesh.Positions.Count; i++) mesh.Positions[i] = Map(h, mesh.Positions[i]);
            if (mesh.Normals is { } normals)
                for (int i = 0; i < normals.Count; i++) normals[i] = Map(h, normals[i]);
            if (mesh.Tangents is { } tangents)
                for (int i = 0; i < tangents.Count; i++)
                {
                    Float4 t = tangents[i];
                    tangents[i] = new Float4(Map(h, t.XYZ), t.W * determinant);
                }
            if (determinant < 0)
                foreach (var face in mesh.Faces)
                {
                    if (face.Indices.Length == 3) (face.Indices[1], face.Indices[2]) = (face.Indices[2], face.Indices[1]);
                    else Array.Reverse(face.Indices);
                }
            foreach (var shape in mesh.BlendShapes)
                foreach (var frame in shape.Frames)
                {
                    MapArray(h, frame.DeltaPositions);
                    if (frame.DeltaNormals is { } dn) MapArray(h, dn);
                    if (frame.DeltaTangents is { } dt) MapArray(h, dt);
                }
        }
        foreach (var skin in scene.Skins)
            for (int i = 0; i < skin.InverseBindPoses.Count; i++)
                skin.InverseBindPoses[i] = h * skin.InverseBindPoses[i] * inverse;
        if (determinant < 0) SourceNormalTopology.FlipFbxPolygonWinding(scene);
    }

    private static Float3 Map(Float4x4 h, Float3 v) => (h * new Float4(v, 0)).XYZ;
    private static void MapArray(Float4x4 h, Float3[] values)
    {
        for (int i = 0; i < values.Length; i++) values[i] = Map(h, values[i]);
    }

    private static void ConvertUnbakedBinding(IntermediateAnimationBinding binding, IntermediateNode root)
    {
        bool sourceRoot = ReferenceEquals(binding.TargetNode?.Parent, root);
        if (sourceRoot) return; // sampled from the already converted FBX root stack
        int dimension = binding.Dimension;
        if (binding.Property == AnimatedProperty.Position && dimension == 3)
            for (int i = 0; i + 2 < binding.Values.Count; i += dimension)
            {
                Float3 v = new(binding.Values[i], binding.Values[i + 1], binding.Values[i + 2]);
                v = MirrorX(v);
                binding.Values[i] = v.X; binding.Values[i + 1] = v.Y; binding.Values[i + 2] = v.Z;
            }
        else if (binding.Property == AnimatedProperty.Rotation && dimension == 4)
            for (int i = 0; i + 3 < binding.Values.Count; i += dimension)
            {
                // Quaternion conversion and left multiplication are linear in all
                // four components, including cubic in/out derivatives. Do not normalize tangents.
                Quaternion q = MirrorX(new Quaternion(binding.Values[i], binding.Values[i + 1],
                    binding.Values[i + 2], binding.Values[i + 3]));
                binding.Values[i] = q.X; binding.Values[i + 1] = q.Y;
                binding.Values[i + 2] = q.Z; binding.Values[i + 3] = q.W;
            }
    }
}
