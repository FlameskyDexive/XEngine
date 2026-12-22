// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;

using XEngine.OrigamiUI;
using XEngine.Quill;
using XEngine.Runtime.Resources;
using XEngine.Vector;

using Color = System.Drawing.Color;

namespace XEngine.Editor.GUI;

/// <summary>
/// Paints a cleaned PNG icon embedded in the editor assembly. PNG candidates are
/// generated at high resolution and normalized offline, then drawn as one cached
/// textured quad. Chrome sources are caller-tinted. Types sources keep their
/// authored accent and follow the caller's alpha for disabled states.
/// </summary>
public sealed class EditorRasterIcon : IStableOrigamiIcon
{
    private const string ResourcePrefix = "XEngine.Editor.Resources.Icons.png.";
    private static readonly Dictionary<string, EditorRasterIcon?> Cache = new(StringComparer.Ordinal);

    private readonly Texture2D _texture;
    private readonly bool _monochrome;
    private readonly string _name;
    private readonly Dictionary<int, Texture2D> _variantTextures = new();

    private EditorRasterIcon(string name, Texture2D texture, bool monochrome)
    {
        _name = name;
        _texture = texture;
        _monochrome = monochrome;
    }

    public object? PaintDependency => _texture;

    public static EditorRasterIcon? TryLoad(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        if (Cache.TryGetValue(name, out var cached)) return cached;

        EditorRasterIcon? icon = null;
        try
        {
            using Stream? stream = Assembly.GetExecutingAssembly()
                .GetManifestResourceStream(ResourcePrefix + name + ".png");
            if (stream != null)
            {
                var texture = Texture2D.LoadFromStream(stream, generateMipmaps: false);
                texture.Name = "EditorIcon." + name;
                icon = new EditorRasterIcon(name, texture, name.StartsWith("Chrome.", StringComparison.Ordinal));
            }
        }
        catch
        {
            icon = null;
        }

        Cache[name] = icon;
        return icon;
    }

    public void Draw(Canvas canvas, Rect rect, Color color, float strokeWidth = 1.5f)
    {
        float width = (float)rect.Size.X;
        float height = (float)rect.Size.Y;
        if (width <= 0f || height <= 0f || !float.IsFinite(width) || !float.IsFinite(height)) return;

        Texture2D texture = SelectTexture(Math.Max(width, height));
        if (texture.IsDisposed) return;

        byte alpha = color.A;
        var tint = _monochrome
            ? Color32.FromArgb(alpha, color.R, color.G, color.B)
            : Color32.FromArgb(alpha, 255, 255, 255);
        canvas.DrawImage(texture, (float)rect.Min.X, (float)rect.Min.Y, width, height, tint);
    }

    private Texture2D SelectTexture(float logicalSize)
    {
        // The master remains the fallback for large or unusual bounds. The small
        // variants reduce resampling blur at the common editor sizes.
        int target = logicalSize <= 16f ? 16 : logicalSize <= 20f ? 20 : logicalSize <= 24f ? 24 : logicalSize <= 32f ? 32 : 0;
        if (target == 0) return _texture;
        if (_variantTextures.TryGetValue(target, out var existing)) return existing;

        try
        {
            using Stream? stream = Assembly.GetExecutingAssembly()
                .GetManifestResourceStream(ResourcePrefix + _name + "@" + target + ".png");
            if (stream == null) return _texture;
            var texture = Texture2D.LoadFromStream(stream, generateMipmaps: false);
            texture.Name = "EditorIcon." + _name + "@" + target;
            _variantTextures[target] = texture;
            return texture;
        }
        catch
        {
            return _texture;
        }
    }
}
