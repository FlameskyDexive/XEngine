// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using XEngine.Runtime.Rendering;
using XEngine.Runtime.Resources;
using XEngine.Vector;

namespace XEngine.Runtime;

public partial class SpriteRenderer
{
    [NonSerialized] internal SpriteSkin? Skin;
    [NonSerialized] private SpriteSkin? _bakedSkin;
    [NonSerialized] private uint _skinRevision, _poseVersion, _texWidth, _texHeight;
    [NonSerialized] private SpriteRect _skinRect;

    internal SpriteSkin? PreparedSkin => DrawMode == SpriteDrawMode.Simple && Skin is { IsDisposed: false } skin &&
        skin.Prepare(FlipX, FlipY) ? skin : null;

    private void EnsureSkinnedMesh(SpriteSkin skin, Sprite sprite, Texture2D texture)
    {
        var rect = sprite.Rect;
        bool rebuild = !ReferenceEquals(_bakedSkin, skin) || _skinRevision != skin.Revision ||
            !ReferenceEquals(_bakedSprite, sprite) || !_bakedColor.Equals(Color) ||
            _texWidth != texture.Width || _texHeight != texture.Height || _skinRect.X != rect.X ||
            _skinRect.Y != rect.Y || _skinRect.Width != rect.Width || _skinRect.Height != rect.Height;
        if (!rebuild && _poseVersion == skin.PoseVersion) return;
        _mesh ??= new Mesh();
        if (rebuild)
        {
            int n = skin.Positions.Length;
            var uv = new Float2[n];
            var colors = new Color32[n];
            var normals = new Float3[n];
            var tangents = new Float4[n];
            var tint = (Color32)Color;
            for (int i = 0; i < n; i++)
            {
                uv[i] = new((rect.X + skin.UV[i].X * rect.Width) / texture.Width,
                            (rect.Y + skin.UV[i].Y * rect.Height) / texture.Height);
                colors[i] = tint;
                normals[i] = new(0, 0, -1);
                tangents[i] = new(1, 0, 0, 1);
            }
            _mesh.AssignStreams(skin.Positions, uv, null, null, normals, colors, skin.Triangles);
            _mesh.Tangents = tangents;
            _skinRect = rect;
            _texWidth = texture.Width;
            _texHeight = texture.Height;
            _bakedSkin = skin;
            _skinRevision = skin.Revision;
            Snapshot(sprite);
        }
        _mesh.MarkSpritePose(skin.LocalBounds);
        _poseVersion = skin.PoseVersion;
    }
}
