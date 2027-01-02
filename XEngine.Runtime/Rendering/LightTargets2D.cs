// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System.Collections.Generic;
using XEngine.Runtime.Resources;

namespace XEngine.Runtime.Rendering;

/// <summary>Per-camera light buffers. Different receiver masks can share a buffer if they
/// see exactly the same lights. A multi-bit light is added only once, never once per bit.</summary>
internal sealed class LightTargets2D(RTHandle first)
{
    private readonly List<RTHandle> _targets = [first];
    private readonly int[] _groups = new int[1 << RenderingLayerMask.Count];
    private readonly uint[] _masks = new uint[1 << RenderingLayerMask.Count];
    private readonly bool[] _directional = new bool[1 << RenderingLayerMask.Count];
    private static readonly TextureImageFormat[] s_signed = [TextureImageFormat.Short4];
    private readonly List<(RTHandle X, RTHandle Y)> _directions = [];
    internal RenderTexture X(int group) => _directions[group].X.RenderTexture!;
    internal RenderTexture Y(int group) => _directions[group].Y.RenderTexture!;
    private int _bound;
    public int Count { get; private set; }
    public uint Receivers { get; private set; }
    internal bool Directional(int index) => _directional[index];
    public uint Mask(int index) => _masks[index];
    public RenderTexture Target(int index) => _targets[index].RenderTexture!;

    internal void Group(ScriptableRenderContext ctx, int[] visible, int count)
    {
        Count = 0;
        Receivers = 0;
        System.Array.Fill(_groups, -1);
        for (int i = 0; i < ctx.Renderables.Count; i++)
        {
            if (ctx.CulledRenderableIndices[i]) continue;
            uint mask = ctx.Renderables[i].GetRenderingLayerMask() & RenderingLayerMask.Everything.Mask;
            int group = _groups[mask];
            if (group < 0)
            {
                Receivers |= mask;
                group = 0;
                while (group < Count && !Equivalent(mask, _masks[group], visible, count)) group++;
                if (group == Count)
                {
                    _directional[group] = false;
                    _masks[Count++] = mask;
                }
                _groups[mask] = group;
            }
            if (_directional[group] || count == 0) continue;
            var properties = ctx.Renderables[i] switch
            {
                SpriteBatchRenderable sprites => sprites.Properties,
                MeshRenderable mesh => mesh.Properties,
                _ => null
            };
            if (properties == null || properties.GetVector4("_SpriteMaps").X == 0) continue;
            for (int j = 0; j < count; ++j)
            {
                var light = Light2DSystem.Instance[visible[j]];
                if (light.LightType == Light2DType.Global || (mask & light.RenderingLayers.Mask) == 0) continue;
                _directional[group] = true;
                break;
            }
        }
        _bound = -1;
    }

    private static bool Equivalent(uint a, uint b, int[] visible, int count)
    {
        var lights = Light2DSystem.Instance;
        for (int i = 0; i < count; i++)
        {
            uint layers = lights[visible[i]].RenderingLayers.Mask;
            if (((a & layers) == 0) != ((b & layers) == 0)) return false;
        }
        return true;
    }

    public void Allocate(RTHandleSystem owner, TextureImageFormat[] formats)
    {
        for (int i = 0; i < Count; i++)
        {
            if (i == _targets.Count) _targets.Add(new RTHandle(RTHandleNames.Light2D));
            _targets[i].Alloc(owner.ReferenceWidth, owner.ReferenceHeight, false, _directional[i] ? s_signed : formats);
            if (!_directional[i]) continue;
            while (_directions.Count <= i)
                _directions.Add((new RTHandle("_LightDirectionX2D"), new RTHandle("_LightDirectionY2D")));
            // Preserve unclamped base energy even when the camera outputs LDR.
            _directions[i].X.Alloc(owner.ReferenceWidth, owner.ReferenceHeight, false, s_signed);
            _directions[i].Y.Alloc(owner.ReferenceWidth, owner.ReferenceHeight, false, s_signed);
            RenderStats.RecordNormalLightGroup();
        }
        for (int i = 0; i < _directions.Count; ++i)
            if (i >= Count || !_directional[i]) { _directions[i].X.Release(); _directions[i].Y.Release(); }
        for (int i = Count; i < _targets.Count; i++) _targets[i].Release();
    }

    public void Bind(CommandBuffer cmd, uint layers)
    {
        int group = _groups[layers & RenderingLayerMask.Everything.Mask];
        if (group < 0 || group == _bound) return;
        cmd.SetGlobalTexture(Renderer2D.LightTextureName, Target(group).MainTexture);
        if (_directional[group])
        {
            cmd.SetGlobalTexture("_LightDirectionX2D", X(group).MainTexture);
            cmd.SetGlobalTexture("_LightDirectionY2D", Y(group).MainTexture);
        }
        else if (_bound < 0 || _directional[_bound]) BindFlat(cmd);
        _bound = group;
    }

    internal static void BindFlat(CommandBuffer cmd)
    {
        var black = Texture2D.LoadDefault(DefaultTexture.Emission);
        cmd.SetGlobalTexture("_LightDirectionX2D", black);
        cmd.SetGlobalTexture("_LightDirectionY2D", black);
    }

    public void Release(bool dispose = false)
    {
        Count = 0;
        for (int i = 0; i < _directions.Count; ++i)
        {
            var (x, y) = _directions[i];
            if (dispose) { x.Dispose(); y.Dispose(); }
            else { x.Release(); y.Release(); }
        }
        for (int i = 1; i < _targets.Count; i++)
            if (dispose) _targets[i].Dispose(); else _targets[i].Release();
    }
}
