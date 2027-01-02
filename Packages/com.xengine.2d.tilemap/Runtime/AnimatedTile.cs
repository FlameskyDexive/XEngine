// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;

using XEngine.Echo;
using XEngine.Runtime.Resources;

namespace XEngine.Runtime;

/// <summary>An ordered sprite sequence sampled by the Tilemap clock.</summary>
[CreateAssetMenu("2D/Animated Tile", Extension = ".animatedtile", Order = 63)]
public sealed class AnimatedTile : TileBase
{
    /// <summary>Sprites in playback order. An empty entry holds a blank frame.</summary>
    public List<AssetRef<Sprite>> AnimatedSprites = [];
    /// <summary>Alternate sequence of atlas tiles for existing assets and scripts.</summary>
    public TileBase?[] Frames = [];
    /// <summary>Base frames per second before layer and cell speed multipliers.</summary>
    public float FramesPerSecond = 1f;
    /// <summary>Lower bound of the stable per-cell speed multiplier.</summary>
    public float MinimumSpeed = 1f;
    /// <summary>Upper bound of the stable per-cell speed multiplier.</summary>
    public float MaximumSpeed = 1f;
    /// <summary>Time offset in seconds.</summary>
    public float StartTime;
    /// <summary>Zero-based starting frame, added to the time offset.</summary>
    public int StartFrame;
    /// <summary>Stop at the last frame instead of wrapping.</summary>
    public bool LoopOnce;
    /// <summary>Hold the configured starting pose.</summary>
    public bool PauseAnimation;

    /// <summary>Number of frames. The sprite list takes precedence over Frames.</summary>
    public int FrameCount => AnimatedSprites.Count != 0 ? AnimatedSprites.Count : Frames.Length;

    /// <summary>Return the tile at an elapsed time for the tile-based sequence.</summary>
    public TileBase? GetFrame(float timeSeconds) =>
        Frames.Length == 0 ? null : Frames[Sample(timeSeconds, 0, 0, Frames.Length)];

    /// <summary>Sample a cell deterministically at the given layer time.</summary>
    public int GetFrameIndex(double seconds, int x = 0, int y = 0) => Sample(seconds, x, y, FrameCount);

    private int Sample(double seconds, int x, int y, int count)
    {
        if (count <= 1) return 0;
        double speed = Math.Max(0, MinimumSpeed);
        if (MaximumSpeed > speed)
        {
            // A stable phase across saves, camera passes and chunk rebuilds.
            uint hash = unchecked((uint)(x * 73856093 ^ y * 19349663));
            hash = unchecked((hash ^ (hash >> 13)) * 1274126177u);
            speed += (MaximumSpeed - speed) * (hash / (double)uint.MaxValue);
        }
        double elapsed = (PauseAnimation ? 0 : Math.Max(0, seconds)) + Math.Max(0, StartTime);
        double frame = Math.Floor(elapsed * (FramesPerSecond > 0 ? FramesPerSecond : 1f) * speed) + Math.Max(0, StartFrame);
        if (!double.IsFinite(frame)) return 0;
        return LoopOnce ? (int)Math.Min(count - 1, frame) : (int)(frame % count);
    }
}
