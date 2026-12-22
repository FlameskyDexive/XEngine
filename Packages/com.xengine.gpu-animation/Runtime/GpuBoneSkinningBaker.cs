using System;
using System.Collections.Generic;

using XEngine.Animation;
using XEngine.Animation.Humanoid;
using XEngine.Playables;
using XEngine.Runtime;
using XEngine.Runtime.Resources;
using XEngine.Vector;

namespace XEngine.GpuAnimation;

public sealed class GpuBoneSkinningBakeRequest
{
    public GameObject? Target;
    public List<AnimationClip> Clips = new();
    public Avatar? Avatar;
    public float Fps = 30f;
    public int? FrameCountOverride;
    public bool HalfPrecision;
    public bool PinRootToReferencePose = true;
    public Action<float>? Progress;
}

public sealed class GpuBoneSkinningBakeResult
{
    public BakedGpuBoneSkinning Asset = null!;
    public Mesh SkinnedMesh = null!;
}

/// <summary>
/// Headless bone-matrix texture baker for <see cref="GpuBoneSkinningCrowd"/>.
/// Samples skeleton animation clips once offline and packs 3 rows per bone per frame into a compact
/// RGBA texture, enabling GPU-instanced 4-bone skinning for hundreds of crowd enemies with per-instance
/// crossfades and exact CPU weapon socket evaluation.
/// </summary>
public static class GpuBoneSkinningBaker
{
    public static GpuBoneSkinningBakeResult Bake(GpuBoneSkinningBakeRequest request)
    {
        if (request.Target == null) throw new InvalidOperationException("Bake request has no target GameObject.");
        if (request.Clips.Count == 0) throw new InvalidOperationException("Bake request has no clips.");

        var smr = request.Target.GetComponentInChildren<SkinnedMeshRenderer>()
            ?? throw new InvalidOperationException($"No SkinnedMeshRenderer under '{request.Target.Name}'.");
        Mesh mesh = smr.SharedMesh.Res
            ?? throw new InvalidOperationException($"SkinnedMeshRenderer '{request.Target.Name}' has no mesh.");
        Float3[]? vertices = mesh.Vertices;
        if (vertices == null || vertices.Length == 0)
            throw new InvalidOperationException($"Mesh '{mesh.Name}' has no CPU-readable vertices.");

        var binding = SkeletonBinding.Build(request.Target.Transform);
        var indexByTransform = new Dictionary<Transform, int>(binding.BoneCount);
        for (int i = 0; i < binding.BoneCount; i++)
            if (binding.Bones[i] != null && !indexByTransform.ContainsKey(binding.Bones[i]!))
                indexByTransform[binding.Bones[i]!] = i;

        Transform?[] smrBones = smr.Bones ?? Array.Empty<Transform?>();
        Float4x4[] bindPoses = mesh.BindPoses ?? Array.Empty<Float4x4>();
        int boneCount = Math.Max(1, Math.Max(bindPoses.Length, smrBones.Length));
        int width = GpuAnimMath.NextPowerOfTwo(boneCount * 3);

        var boneNames = new string[boneCount];
        for (int i = 0; i < boneCount; i++)
            boneNames[i] = (i < smrBones.Length && smrBones[i] != null) ? smrBones[i]!.GameObject.Name : $"Bone_{i}";

        var layout = new (AnimationClip Clip, int Frames, int Start)[request.Clips.Count];
        int totalFrames = 0;
        for (int c = 0; c < request.Clips.Count; c++)
        {
            int frames = request.FrameCountOverride ?? GpuAnimationBaker.DefaultFrameCount(request.Clips[c], request.Fps);
            layout[c] = (request.Clips[c], frames, totalFrames);
            totalFrames += frames;
        }

        var asset = new BakedGpuBoneSkinning(request.Target.Name + ".gpubone")
        {
            TextureWidth = width,
            TextureHeight = totalFrames,
            BoneCount = boneCount,
            BoneNames = boneNames,
            Precision = request.HalfPrecision ? GpuAnimationPrecision.Half16 : GpuAnimationPrecision.Float32,
            BoneMatrices = new float[width * totalFrames * 4],
            SocketMatrices = new float[boneCount * totalFrames * 12],
            FrameBoundsMin = new float[totalFrames * 3],
            FrameBoundsMax = new float[totalFrames * 3],
        };

        var boneWorld = new Float4x4[binding.BoneCount];
        var boneWorldComputed = new bool[binding.BoneCount];
        var skin = new Float4x4[boneCount];
        bool hasWeights = mesh.BoneIndices != null && mesh.BoneWeights != null;
        int totalSamples = Math.Max(1, totalFrames);

        for (int c = 0; c < layout.Length; c++)
        {
            var (clip, frames, start) = layout[c];

            AnimationClipPlayable playable = clip.IsHumanoid && request.Avatar != null
                ? new HumanoidClipPlayable(clip, request.Avatar)
                : new AnimationClipPlayable(clip);
            playable.Bind(binding);
            playable.Play();
            playable.Weight = 1f;

            float dt = clip.Duration > 0f ? clip.Duration / frames : 0f;

            for (int f = 0; f < frames; f++)
            {
                float t = f * dt;
                playable.SetTime(t);
                playable.ProcessFrame(new PlayableContext(0f, t, isScrubbing: true));
                Pose? pose = playable.Output;
                if (pose == null) throw new InvalidOperationException($"Clip '{clip.Name}' produced no pose at t={t}.");

                if (request.PinRootToReferencePose && !string.IsNullOrEmpty(clip.RootBonePath))
                {
                    int rootIdx = binding.IndexOfBonePath(clip.RootBonePath);
                    if (rootIdx >= 0)
                        pose.Bones[rootIdx].LocalPosition = binding.ReferencePose[rootIdx].LocalPosition;
                }

                Array.Clear(boneWorldComputed, 0, boneWorldComputed.Length);
                ComputeBoneWorld(binding, indexByTransform, pose, boneWorld, boneWorldComputed);

                int row = start + f;
                for (int b = 0; b < boneCount; b++)
                {
                    Transform? bone = b < smrBones.Length ? smrBones[b] : null;
                    Float4x4 worldOfBone = bone != null
                        ? WorldOfBone(binding, indexByTransform, pose, boneWorld, boneWorldComputed, bone)
                        : Float4x4.Identity;
                    Float4x4 bind = b < bindPoses.Length ? bindPoses[b] : Float4x4.Identity;
                    Float4x4 m = worldOfBone * bind;
                    skin[b] = m;

                    WriteAffineRows(asset.BoneMatrices, asset.BoneTexelFloatOffset(row, b, 0), m);
                    WriteAffineRows(asset.SocketMatrices, (row * boneCount + b) * 12, worldOfBone);
                }

                float minX = float.MaxValue, minY = float.MaxValue, minZ = float.MaxValue;
                float maxX = float.MinValue, maxY = float.MinValue, maxZ = float.MinValue;
                for (int v = 0; v < vertices.Length; v++)
                {
                    Float3 pos = SkinPosition(mesh, vertices, hasWeights, v, skin);
                    if (pos.X < minX) minX = pos.X;
                    if (pos.Y < minY) minY = pos.Y;
                    if (pos.Z < minZ) minZ = pos.Z;
                    if (pos.X > maxX) maxX = pos.X;
                    if (pos.Y > maxY) maxY = pos.Y;
                    if (pos.Z > maxZ) maxZ = pos.Z;
                }
                asset.FrameBoundsMin[row * 3] = minX;
                asset.FrameBoundsMin[row * 3 + 1] = minY;
                asset.FrameBoundsMin[row * 3 + 2] = minZ;
                asset.FrameBoundsMax[row * 3] = maxX;
                asset.FrameBoundsMax[row * 3 + 1] = maxY;
                asset.FrameBoundsMax[row * 3 + 2] = maxZ;

                request.Progress?.Invoke((row + 1) / (float)totalSamples);
            }

            asset.Clips.Add(new GpuAnimationClipInfo
            {
                Name = clip.Name,
                FrameStart = start,
                FrameCount = frames,
                AnimLength = clip.Duration,
                Fps = request.Fps,
            });
        }

        return new GpuBoneSkinningBakeResult { Asset = asset, SkinnedMesh = CloneMeshForGpuBoneSkinning(mesh, asset) };
    }

    private static void WriteAffineRows(float[] dst, int offset, Float4x4 m)
    {
        dst[offset + 0] = m.c0.X; dst[offset + 1] = m.c1.X; dst[offset + 2] = m.c2.X; dst[offset + 3] = m.c3.X;
        dst[offset + 4] = m.c0.Y; dst[offset + 5] = m.c1.Y; dst[offset + 6] = m.c2.Y; dst[offset + 7] = m.c3.Y;
        dst[offset + 8] = m.c0.Z; dst[offset + 9] = m.c1.Z; dst[offset + 10] = m.c2.Z; dst[offset + 11] = m.c3.Z;
    }

    private static Mesh CloneMeshForGpuBoneSkinning(Mesh source, BakedGpuBoneSkinning asset)
    {
        var cloned = new Mesh { Name = source.Name + "_GpuBoneSkinned" };
        cloned.Vertices = (Float3[])source.Vertices!.Clone();
        if (source.Normals != null && source.Normals.Length == source.Vertices.Length) cloned.Normals = (Float3[])source.Normals.Clone();
        if (source.Tangents != null && source.Tangents.Length == source.Vertices.Length) cloned.Tangents = (Float4[])source.Tangents.Clone();
        if (source.UV != null && source.UV.Length == source.Vertices.Length) cloned.UV = (Float2[])source.UV.Clone();
        if (source.UV2 != null && source.UV2.Length == source.Vertices.Length) cloned.UV2 = (Float2[])source.UV2.Clone();
        if (source.Colors != null && source.Colors.Length == source.Vertices.Length) cloned.Colors = (Color[])source.Colors.Clone();
        if (source.BoneIndices != null && source.BoneIndices.Length == source.Vertices.Length) cloned.BoneIndices = (Float4[])source.BoneIndices.Clone();
        if (source.BoneWeights != null && source.BoneWeights.Length == source.Vertices.Length) cloned.BoneWeights = (Float4[])source.BoneWeights.Clone();
        if (source.Indices != null) cloned.Indices = (uint[])source.Indices.Clone();
        if (source.SubMeshCount > 1)
        {
            cloned.SetSubMeshCount(source.SubMeshCount);
            for (int s = 0; s < source.SubMeshCount; s++)
                cloned.SetSubMesh(s, source.GetSubMesh(s));
        }
        cloned.RecalculateBounds();
        return cloned;
    }

    private static void ComputeBoneWorld(SkeletonBinding binding, Dictionary<Transform, int> indexByTransform, Pose pose, Float4x4[] world, bool[] computed)
    {
        for (int i = 0; i < binding.BoneCount; i++)
            WorldOfIndex(binding, indexByTransform, pose, world, computed, i);
    }

    private static Float4x4 WorldOfIndex(SkeletonBinding binding, Dictionary<Transform, int> indexByTransform, Pose pose, Float4x4[] world, bool[] computed, int index)
    {
        if (computed[index]) return world[index];
        computed[index] = true;
        Transform? t = binding.Bones[index];
        if (t == null) { world[index] = Float4x4.Identity; return Float4x4.Identity; }

        Float4x4 local = Float4x4.CreateTRS(
            (pose.Bones[index].Channels & PoseChannel.Position) != 0 ? pose.Bones[index].LocalPosition : binding.ReferencePose[index].LocalPosition,
            (pose.Bones[index].Channels & PoseChannel.Rotation) != 0 ? pose.Bones[index].LocalRotation : binding.ReferencePose[index].LocalRotation,
            (pose.Bones[index].Channels & PoseChannel.Scale) != 0 ? pose.Bones[index].LocalScale : binding.ReferencePose[index].LocalScale);
        Transform? parent = t.Parent;
        Float4x4 parentWorld;
        if (parent != null && indexByTransform.TryGetValue(parent, out int parentIndex))
            parentWorld = WorldOfIndex(binding, indexByTransform, pose, world, computed, parentIndex);
        else if (parent != null)
            parentWorld = LiveWorld(parent);
        else
            parentWorld = Float4x4.Identity;

        world[index] = parentWorld * local;
        return world[index];
    }

    private static Float4x4 WorldOfBone(SkeletonBinding binding, Dictionary<Transform, int> indexByTransform, Pose pose, Float4x4[] world, bool[] computed, Transform bone)
        => indexByTransform.TryGetValue(bone, out int index)
            ? WorldOfIndex(binding, indexByTransform, pose, world, computed, index)
            : LiveWorld(bone);

    private static Float4x4 LiveWorld(Transform t)
    {
        Float4x4 local = Float4x4.CreateTRS(t.LocalPosition, t.LocalRotation, t.LocalScale);
        return t.Parent != null ? LiveWorld(t.Parent) * local : local;
    }

    private static Float3 SkinPosition(Mesh mesh, Float3[] vertices, bool hasWeights, int v, Float4x4[] skin)
    {
        if (!hasWeights) return vertices[v];
        Float4 idx = mesh.BoneIndices![v];
        Float4 wgt = mesh.BoneWeights![v];
        if (wgt.X + wgt.Y + wgt.Z + wgt.W < 0.01f) return vertices[v];

        Float3 p = vertices[v];
        Float3 acc = Float3.Zero;
        AccumulatePosition(ref acc, skin, (int)MathF.Round(idx.X), wgt.X, p);
        AccumulatePosition(ref acc, skin, (int)MathF.Round(idx.Y), wgt.Y, p);
        AccumulatePosition(ref acc, skin, (int)MathF.Round(idx.Z), wgt.Z, p);
        AccumulatePosition(ref acc, skin, (int)MathF.Round(idx.W), wgt.W, p);
        return acc;
    }

    private static void AccumulatePosition(ref Float3 acc, Float4x4[] skin, int oneBased, float w, Float3 p)
    {
        if (oneBased <= 0 || w <= 0f || oneBased > skin.Length) return;
        Float4x4 m = skin[oneBased - 1];
        acc.X += (m.c0.X * p.X + m.c1.X * p.Y + m.c2.X * p.Z + m.c3.X) * w;
        acc.Y += (m.c0.Y * p.X + m.c1.Y * p.Y + m.c2.Y * p.Z + m.c3.Y) * w;
        acc.Z += (m.c0.Z * p.X + m.c1.Z * p.Y + m.c2.Z * p.Z + m.c3.Z) * w;
    }
}
