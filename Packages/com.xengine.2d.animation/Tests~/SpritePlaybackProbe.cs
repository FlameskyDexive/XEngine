// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using XEngine.Runtime;

/// <summary>Record the real renderer output after reopening the authored scene in Play mode.</summary>
public sealed class SpritePlaybackProbe : MonoBehaviour
{
    public bool SawIdle;
    public bool SawEmpty;
    public bool SawChange;
    private Guid _transparent, _last;
    private Animator2D _animator = null!;
    private SpriteRenderer _renderer = null!;

    public override void Start()
    {
        _renderer = GetComponent<SpriteRenderer>()!;
        _animator = GetComponent<Animator2D>()!;
        var frames = _animator.Clips[0].Res!.SpriteTracks[0].Keys;
        _transparent = frames[1].Sprite.AssetID;
        _last = frames[2].Sprite.AssetID;
    }

    public override void LateUpdate()
    {
        var sprite = _renderer.Sprite;
        SawIdle |= _animator.Animation == "Idle";
        // An empty cel in a partially populated Aseprite sheet has its own transparent sprite.
        SawEmpty |= _transparent != Guid.Empty && sprite.AssetID == _transparent;
        SawChange |= _last != Guid.Empty && sprite.AssetID == _last;
    }
}
