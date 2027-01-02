// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System.Collections.Generic;
using XEngine.Runtime.Resources;

namespace XEngine.Runtime.Rendering;

/// <summary>
/// Active <see cref="ShadowCaster2D"/> list. No LINQ, no per-frame alloc; the 2D shadow pass indexes this list.
/// </summary>
public sealed class ShadowCaster2DSystem
{
    public static ShadowCaster2DSystem Instance { get; } = new();

    private readonly List<ShadowCaster2D> _casters = new();

    public int Count => _casters.Count;

    public ShadowCaster2D this[int index] => _casters[index];

    public void Register(ShadowCaster2D caster)
    {
        if (caster == null || caster.IsDisposed)
            return;
        for (int i = 0; i < _casters.Count; i++)
        {
            if (_casters[i] == caster)
                return;
        }

        _casters.Add(caster);
    }

    public void Unregister(ShadowCaster2D caster)
    {
        for (int i = _casters.Count - 1; i >= 0; i--)
        {
            if (_casters[i] == caster)
            {
                _casters.RemoveAt(i);
                return;
            }
        }
    }

    private readonly List<IShadowSource2D> _sources = [];
    private readonly List<ShadowGeometry2D> _samples = [];

    public void RegisterSource(IShadowSource2D source)
    {
        if (!_sources.Contains(source)) _sources.Add(source);
    }

    public void UnregisterSource(IShadowSource2D source) => _sources.Remove(source);

    internal void Collect(List<ShadowGeometry2D> output, Scene? scene = null, bool managed = false)
    {
        bool Included(MonoBehaviour component) => !component.IsDisposed && component.EnabledInHierarchy &&
            (managed ? component.Scene?.IsManagedBySceneManager == true : scene is null || ReferenceEquals(component.Scene, scene));
        output.Clear();
        for (int i = 0; i < Count; i++)
        {
            var caster = _casters[i];
            if (!caster.CastsShadows || !Included(caster)) continue;
            var shape = caster.Geometry();
            if (shape.Count > 0) output.Add(shape);
        }
        for (int i = 0; i < _sources.Count; i++)
            if (_sources[i] is not MonoBehaviour component || Included(component)) _sources[i].CollectShadows(output);
    }

    internal bool Occludes(Vector.Float2 origin, Vector.Float2 sample, uint mask, Scene? scene)
    {
        Collect(_samples, scene, scene?.IsManagedBySceneManager == true);
        bool hit = false;
        for (int i = 0; i < _samples.Count && !hit; i++)
            hit = (_samples[i].Layers & mask) != 0 && _samples[i].Occludes(origin, sample);
        _samples.Clear();
        return hit;
    }

    public void ResetForTests()
    {
        _casters.Clear();
        _sources.Clear();
        _samples.Clear();
    }
}
