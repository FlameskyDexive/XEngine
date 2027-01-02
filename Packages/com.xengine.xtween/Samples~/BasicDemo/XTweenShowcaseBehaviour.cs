// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using XEngine.Runtime;
using XEngine.Runtime.Resources;
using XEngine.Vector;
using XEngine.XTween;

namespace XEngine.XTween.Samples;

/// <summary>
/// Minimal XTween acceptance demo: moves a GameObject while tinting its material color in parallel,
/// then scales it up upon arrival. Requires no UI package.
/// </summary>
public sealed class XTweenShowcaseBehaviour : MonoBehaviour
{
    public Material? TargetMaterial;
    public Float3 MoveTarget = new(0f, 3f, 0f);
    public Color TintTarget = new(1f, 0.35f, 0.2f, 1f);
    public Float3 ArrivalScale = new(1.5f, 1.5f, 1.5f);
    public float MoveDuration = 1.0f;
    public float ScaleDuration = 0.35f;

    private XSequence? _sequence;

    public override void Start()
    {
        if (GameObject is null) return;

        XSequence seq = XTween.Sequence()
            .SetLink(GameObject)
            .Append(GameObject.Transform.XMove(MoveTarget, MoveDuration).SetEase(XEase.OutCubic));

        if (TargetMaterial is not null)
            seq.Join(TargetMaterial.XColor("_Color", TintTarget, MoveDuration).SetEase(XEase.InOutSine));

        seq.Append(GameObject.Transform.XScale(ArrivalScale, ScaleDuration).SetEase(XEase.OutBack));
        seq.OnComplete(() => Debug.Log("[XTweenShowcase] Sequence completed."));

        _sequence = seq;
    }

    public override void OnDispose()
    {
        _sequence?.Kill();
        _sequence = null;
        base.OnDispose();
    }
}
