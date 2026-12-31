// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Runtime.CompilerServices;
using XEngine.Runtime.Resources;
using Kind = XEngine.Runtime.Rendering.GenericMaterialUniformPacking.GenericUniformOpKind;
using Op = XEngine.Runtime.Rendering.GenericMaterialUniformPacking.GenericUniformOp;

namespace XEngine.Runtime.Rendering;

/// <summary>
/// Translator-local template for small constant buffers with many fixed
/// fields. Only explicitly supplied scalar, vector or matrix fields from a
/// recorded snapshot can stay packed. Resolve all other values at draw time.
/// No native resources, shader or property snapshots are retained.
/// </summary>
internal sealed class MaterialUniformSnapshotCache
{
    private const int MaxDynamic = 8;
    private readonly Entry?[] _slots = new Entry?[128];

    private sealed class Entry
    {
        public long Id, Version;
        public Op[]? Plan;
        public int Size, Live;
        public Op[]? Overrides;
        public byte[]? Template;

        public void Build(Op[] plan, PropertyState state, int size)
        {
            Id = state.SnapshotId;
            Version = state.MutationVersion;
            Plan = plan;
            Size = size;
            Live = -1;
            int fixedCount = 0, cursor = 0, count = 0;
            for (int i = 0; i < plan.Length; i++)
            {
                ref readonly var op = ref plan[i];
                if (op.Kind == Kind.Skip) continue;
                // Exclude overlapping fields, arrays and texture-dependent
                // decode flags. They use the regular ordered write plan.
                int width = op.Kind switch
                {
                    Kind.Float or Kind.Int => 4,
                    Kind.Vec2 => 8,
                    Kind.Vec3 => 12,
                    Kind.Vec4 => 16,
                    Kind.Matrix44 => 64,
                    _ => 0,
                };
                if (width == 0 || op.Offset < cursor || op.Offset > size - width) return;
                cursor = op.Offset + width;
                bool supplied = op.Kind switch
                {
                    Kind.Float => state._floats.ContainsKey(op.Name),
                    Kind.Int => state._ints.ContainsKey(op.Name),
                    Kind.Vec2 => state._vectors2.ContainsKey(op.Name),
                    Kind.Vec3 => state._vectors3.ContainsKey(op.Name),
                    Kind.Vec4 => state._vectors4.ContainsKey(op.Name) || state._colors.ContainsKey(op.Name),
                    Kind.Matrix44 => state._matrices.ContainsKey(op.Name),
                    _ => false,
                };
                if (supplied) ++fixedCount;
                else
                {
                    if (count == MaxDynamic) return;
                    Overrides ??= new Op[MaxDynamic];
                    Overrides[count++] = op;
                }
            }
            if (fixedCount < 4) return;
            if (Template == null || Template.Length < size) Template = new byte[size];
            // Globals and shader defaults are resolved by the live operations
            // on every use, including this first draw.
            GenericMaterialUniformPacking.Pack(plan, state, null, Template.AsSpan(0, size));
            Live = count;
        }
    }

    public bool TryPack(Op[] plan, PropertyState? state, Shader? shader, Span<byte> target)
    {
        if (state is not { SnapshotId: > 0 } || plan.Length is < 4 or > 64 || target.Length is < 16 or > 1024)
            return false;
        int key = unchecked((int)state.SnapshotId + RuntimeHelpers.GetHashCode(plan)) & (_slots.Length - 1);
        var entry = _slots[key] ??= new();
        if (state.SnapshotId != entry.Id || state.MutationVersion != entry.Version ||
            target.Length != entry.Size || !ReferenceEquals(entry.Plan, plan))
            entry.Build(plan, state, target.Length);

        if (entry.Live < 0) return false;
        entry.Template.AsSpan(0, target.Length).CopyTo(target);
        if (entry.Live != 0)
            GenericMaterialUniformPacking.PackFields(entry.Overrides.AsSpan(0, entry.Live), state, shader, target);
        return true;
    }
}
