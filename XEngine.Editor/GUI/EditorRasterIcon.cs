// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.IO;

using StbImageSharp;

using XEngine.OrigamiUI;
using XEngine.Quill;
using XEngine.Runtime.Resources;
using XEngine.Vector;

using Color = System.Drawing.Color;

namespace XEngine.Editor.GUI;

/// <summary>
/// Draws one cached textured quad from the original editor artwork. The registry
/// can be initialized before a graphics device exists. Only the first draw of a
/// given size uploads it. Chrome sources are caller-tinted. Types sources keep their
/// authored accent and follow the caller's alpha for disabled states.
/// </summary>
public sealed class EditorRasterIcon : IStableOrigamiIcon
{
    private const string ResourcePrefix = "XEngine.Editor.Resources.Icons.png.";
    private static readonly Dictionary<string, EditorRasterIcon?> Cache = new(StringComparer.Ordinal);

    private readonly bool _monochrome;
    private readonly string _name;
    private readonly EditorRasterIcon? _light;
    private Texture2D? _small, _medium, _large, _extraLarge, _master;

    private EditorRasterIcon(string name)
    {
        _name = name;
        _monochrome = name.StartsWith("Chrome.", StringComparison.Ordinal);
        // Alternate artwork has its own lazy DPI slots. Most icons share a single image set.
        if (name.StartsWith("Types.", StringComparison.Ordinal))
        {
            string alternate = "Light." + name;
            if (typeof(EditorRasterIcon).Assembly.GetManifestResourceInfo(ResourcePrefix + alternate + ".png") != null)
                _light = new EditorRasterIcon(alternate);
        }
    }

    public object? PaintDependency => _light == null ? null : ForTheme(Theming.EditorTheme.IsLight);
    internal EditorRasterIcon ForTheme(bool light) => light && _light != null ? _light : this;
    internal string ResourceName => _name;

    public static EditorRasterIcon? TryLoad(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        if (Cache.TryGetValue(name, out var cached)) return cached;

        using Stream? stream = typeof(EditorRasterIcon).Assembly.GetManifestResourceStream(ResourcePrefix + name + ".png");
        var icon = stream == null ? null : new EditorRasterIcon(name);
        Cache[name] = icon;
        return icon;
    }

    public void Draw(Canvas canvas, Rect rect, Color color, float strokeWidth = 1.5f)
    {
        float width = (float)rect.Size.X;
        float height = (float)rect.Size.Y;
        if (width <= 0f || height <= 0f || !float.IsFinite(width) || !float.IsFinite(height)) return;

        if (color.A == 0) return;
        float size = Math.Min(width, height);
        int target = SelectSize(size * canvas.FramebufferScale);
        Texture2D? texture = ForTheme(Theming.EditorTheme.IsLight).SelectTexture(target);
        if (texture == null) return;

        byte alpha = color.A;
        var tint = _monochrome
            ? Color32.FromArgb(alpha, color.R, color.G, color.B)
            : Color32.FromArgb(alpha, 255, 255, 255);
        canvas.DrawImage(texture, (float)rect.Min.X + (width - size) * .5f,
            (float)rect.Min.Y + (height - size) * .5f, size, size, tint);
    }

    internal static int SelectSize(float pixels)
        => pixels <= 16 ? 16 : pixels <= 20 ? 20 : pixels <= 24 ? 24 : pixels <= 32 ? 32 : 256;

    private ref Texture2D? Slot(int size)
    {
        if (size == 16) return ref _small;
        if (size == 20) return ref _medium;
        if (size == 24) return ref _large;
        if (size == 32) return ref _extraLarge;
        return ref _master;
    }

    private Texture2D? SelectTexture(int target)
    {
        ref var slot = ref Slot(target);
        if (slot != null && !slot.IsDisposed) return slot;

        string key = target == 256 ? _name : _name + "@" + target;
        using Stream? stream = typeof(EditorRasterIcon).Assembly.GetManifestResourceStream(ResourcePrefix + key + ".png");
        if (stream == null) return target == 256 ? null : SelectTexture(256);
        // Quill uses top-left image coordinates. The general-purpose texture
        // importer reverses rows for mesh UVs, which inverts UI glyphs.
        var image = ImageResult.FromStream(stream, ColorComponents.RedGreenBlueAlpha);
        slot = Texture2D.FromRgbaPixels(image.Data, (uint)image.Width, (uint)image.Height, flipY: false);
        slot.Name = "EditorIcon." + key;
        return slot;
    }
}
