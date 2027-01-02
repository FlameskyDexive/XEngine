// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using XEngine.Runtime;
using XEngine.Runtime.Rendering;

namespace XEngine.Samples.BeaconKeep;

/// <summary>Use Renderer2D during play without modifying the project's pipeline assets.</summary>
[RequireComponent(typeof(Camera)), AddComponentMenu("Samples/Beacon Keep/Renderer 2D")]
public sealed class BeaconRenderer2D : MonoBehaviour
{
    private QualitySettings.QualityTier _tier;
    private StandardRenderPipelineAsset? _previous, _override;
    private StandardRenderData? _renderer;

    public override void OnEnable()
    {
        if (Graphics.IsHeadless || _override is not null) return;
        _tier = QualitySettings.Tier;
        _previous = QualitySettings.PipelineOverrideFor(_tier);
        _renderer = new StandardRenderData { Kind = RendererKind.Renderer2D };
        _override = new StandardRenderPipelineAsset { Renderer = _renderer, ShadowsEnabled = false };
        QualitySettings.SetPipelineOverride(_tier, _override);
    }

    public override void OnDispose()
    {
        Restore();
        base.OnDispose();
    }

    public override void OnDisable() => Restore();

    private void Restore()
    {
        if (_override is null) return;
        if (ReferenceEquals(QualitySettings.PipelineOverrideFor(_tier), _override))
            QualitySettings.SetPipelineOverride(_tier, _previous);
        _override.Dispose();
        _renderer?.Dispose();
        _override = _previous = null;
        _renderer = null;
    }
}
