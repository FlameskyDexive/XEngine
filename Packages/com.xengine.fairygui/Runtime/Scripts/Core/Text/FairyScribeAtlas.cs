// This file is part of the FairyGUI package for the XEngine Game Engine.
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.IO;

using XEngine.Runtime;
using XEngine.Runtime.Resources;
using XEngine.Scribe;
using XEngine.Vector;

namespace FairyGUI
{
    /// <summary>
    /// Package-owned Scribe <see cref="FontSystem"/> + <see cref="IFontRenderer"/> glyph atlas,
    /// completely independent of XGUI's <c>UIFontSystem</c>.
    /// Keeps a CPU RGBA mirror so headless tests work without a GPU device and lazily syncs to
    /// an XEngine <see cref="Texture2D"/> whenever <see cref="Graphics.Device"/> is active.
    /// </summary>
    internal sealed class FairyScribeAtlas : IFontRenderer, IDisposable
    {
        private static FairyScribeAtlas? s_shared;

        private sealed class AtlasBacking
        {
            public readonly int Width;
            public readonly int Height;
            public readonly byte[] CpuRgba;
            public Texture2D? GpuTexture;
            public XEngine.Runtime.RHI.IGraphicsDevice? GpuDevice;
            public bool GpuDirty;

            public AtlasBacking(int width, int height)
            {
                Width = width;
                Height = height;
                CpuRgba = new byte[width * height * 4];
                GpuDirty = true;
            }

            public void DisposeGpu()
            {
                if (GpuTexture != null && !GpuTexture.IsDisposed)
                    GpuTexture.Dispose();
                GpuTexture = null;
                GpuDevice = null;
            }
        }

        private readonly List<AtlasBacking> _ownedBackings = new();
        private readonly Dictionary<string, FontFile> _resolvedFonts = new(StringComparer.OrdinalIgnoreCase);
        private List<FontFile>? _systemFontsCache;
        private FontFile? _defaultFontFile;
        private FontFile? _cjkFallbackFile;
        private byte[] _uploadScratch = Array.Empty<byte>();
        private AtlasBacking? _currentBacking;
        private NTexture? _atlasNTexture;
        private Vector2 _whiteRectCenterUv = new(0.002f, 0.002f);

        public FontSystem System { get; }
        public int AtlasVersion => System.AtlasVersion;
        public int Width => System.Width;
        public int Height => System.Height;
        public Vector2 WhiteRectCenterUv => _whiteRectCenterUv;

        public static FairyScribeAtlas Shared
        {
            get
            {
                if (s_shared == null)
                    s_shared = new FairyScribeAtlas();
                return s_shared;
            }
        }

        public FairyScribeAtlas(int initialWidth = 1024, int initialHeight = 1024)
        {
            System = new FontSystem(this, initialWidth, initialHeight, includeWhiteRect: true)
            {
                EnablePixelGridRasterization = true,
                MaxPixelGridFontSize = 32f,
                AllowExpansion = true,
                MaxAtlasSize = 4096,
                DistanceRange = 4f,
                Padding = 1,
            };

            FontAsset? cjk = FontAsset.TryLoadSystemCjkFallback();
            if (cjk?.FontFile != null)
            {
                _cjkFallbackFile = cjk.FontFile;
                System.AddFallbackFont(_cjkFallbackFile);
            }

            EnsureAtlasNTexture();
        }

        public NTexture GetAtlasTexture()
        {
            EnsureAtlasNTexture();
            SyncGpuTexture();
            return _atlasNTexture!;
        }

        /// <summary>Returns the CPU RGBA buffer of the active atlas (for headless inspection/tests).</summary>
        internal ReadOnlySpan<byte> GetCpuAtlasBytes(out int width, out int height)
        {
            AtlasBacking backing = (AtlasBacking)System.Texture;
            width = backing.Width;
            height = backing.Height;
            return backing.CpuRgba;
        }

        public FontFile GetDefaultFontFile()
        {
            if (_defaultFontFile != null)
                return _defaultFontFile;

            FontAsset defaultAsset = FontAsset.LoadDefault();
            _defaultFontFile = defaultAsset.FontFile;
            return _defaultFontFile;
        }

        public FontFile ResolveFontFile(string? fontName)
        {
            if (string.IsNullOrWhiteSpace(fontName))
                return GetDefaultFontFile();

            if (_resolvedFonts.TryGetValue(fontName, out FontFile? cached))
                return cached;

            // Support comma-separated fallback lists like "Microsoft YaHei, Arial"
            string[] candidates = fontName.IndexOf(',') >= 0
                ? fontName.Split(',')
                : [fontName];

            for (int i = 0; i < candidates.Length; i++)
            {
                string candidate = candidates[i].Trim();
                if (string.IsNullOrEmpty(candidate))
                    continue;

                // Direct file path
                if (File.Exists(candidate))
                {
                    try
                    {
                        FontFile ff = new FontFile(candidate);
                        _resolvedFonts[fontName] = ff;
                        return ff;
                    }
                    catch
                    {
                        // Ignore invalid font file and keep searching
                    }
                }

                // Match against CJK fallback family name first (fast path, avoids scanning OS fonts)
                if (_cjkFallbackFile != null && MatchesFamily(_cjkFallbackFile.FamilyName, candidate))
                {
                    _resolvedFonts[fontName] = _cjkFallbackFile;
                    return _cjkFallbackFile;
                }

                // Match against default font family name
                FontFile def = GetDefaultFontFile();
                if (MatchesFamily(def.FamilyName, candidate))
                {
                    _resolvedFonts[fontName] = def;
                    return def;
                }

                // Lazy system font enumeration
                FontFile? sysFont = FindSystemFont(candidate);
                if (sysFont != null)
                {
                    _resolvedFonts[fontName] = sysFont;
                    return sysFont;
                }
            }

            FontFile fallback = GetDefaultFontFile();
            _resolvedFonts[fontName] = fallback;
            return fallback;
        }

        public void RegisterFontFile(string name, FontFile fontFile)
        {
            if (!string.IsNullOrEmpty(name) && fontFile != null)
                _resolvedFonts[name] = fontFile;
        }

        public void AddFallbackFont(FontFile fontFile)
        {
            if (fontFile != null)
                System.AddFallbackFont(fontFile);
        }

        public AtlasGlyph? GetOrCreateGlyph(int codepoint, FontFile font, float pixelSize, bool forceSdf = false)
        {
            FontQuality quality = pixelSize <= 32f
                ? FontQuality.Normal
                : pixelSize <= 64f
                    ? FontQuality.High
                    : FontQuality.Ultra;

            AtlasGlyph? glyph = forceSdf
                ? System.GetOrCreateGlyphOrNotdef(codepoint, font, quality)
                : System.GetOrCreateGlyphOrNotdefForSize(codepoint, font, quality, pixelSize);
            SyncGpuTexture();
            return glyph;
        }

        public bool HasCharacter(FontFile font, char ch)
        {
            if (font.FindGlyphIndex(ch) > 0)
                return true;

            foreach (FontFile fallback in System.FallbackFonts)
            {
                if (fallback.FindGlyphIndex(ch) > 0)
                    return true;
            }

            return false;
        }

        private FontFile? FindSystemFont(string familyName)
        {
            if (_systemFontsCache == null)
            {
                _systemFontsCache = new List<FontFile>();
                try
                {
                    foreach (FontFile ff in System.EnumerateSystemFonts())
                        _systemFontsCache.Add(ff);
                }
                catch
                {
                    // Headless / sandboxed environments may disallow enumerating system fonts.
                }
            }

            for (int i = 0; i < _systemFontsCache.Count; i++)
            {
                FontFile ff = _systemFontsCache[i];
                if (MatchesFamily(ff.FamilyName, familyName))
                    return ff;
            }

            return null;
        }

        private static bool MatchesFamily(string? actual, string requested)
        {
            if (string.IsNullOrEmpty(actual))
                return false;
            return actual.Equals(requested, StringComparison.OrdinalIgnoreCase)
                || actual.Contains(requested, StringComparison.OrdinalIgnoreCase);
        }

        private void EnsureAtlasNTexture()
        {
            AtlasBacking backing = (AtlasBacking)System.Texture;
            if (_atlasNTexture == null)
            {
                SyncBackingGpu(backing);
                _atlasNTexture = backing.GpuTexture != null
                    ? new NTexture(backing.GpuTexture)
                    : new NTexture((Texture2D?)null, new Rect(0, 0, backing.Width, backing.Height));
                _atlasNTexture.destroyMethod = DestroyMethod.None;
                _currentBacking = backing;
            }
            else if (!ReferenceEquals(_currentBacking, backing))
            {
                SyncBackingGpu(backing);
                if (backing.GpuTexture != null)
                    _atlasNTexture.Reload(backing.GpuTexture, null);
                _currentBacking = backing;
            }
        }

        public void SyncGpuTexture()
        {
            AtlasBacking backing = (AtlasBacking)System.Texture;
            bool backingChanged = !ReferenceEquals(_currentBacking, backing);
            bool recreated = SyncBackingGpu(backing);
            if (_atlasNTexture == null)
            {
                EnsureAtlasNTexture();
            }
            else if ((backingChanged || recreated) && backing.GpuTexture != null)
            {
                _atlasNTexture.Reload(backing.GpuTexture, null);
                _currentBacking = backing;
            }
        }

        private static bool SyncBackingGpu(AtlasBacking backing)
        {
            XEngine.Runtime.RHI.IGraphicsDevice? device = Graphics.Device;
            if (device == null)
                return false;

            bool created = false;
            if (backing.GpuTexture == null || backing.GpuTexture.IsDisposed || !ReferenceEquals(backing.GpuDevice, device))
            {
                backing.DisposeGpu();
                Texture2D tex = new Texture2D((uint)backing.Width, (uint)backing.Height, false, TextureImageFormat.Color4b)
                {
                    Name = "FairyGUI_ScribeAtlas",
                    Srgb = false,
                };
                Graphics.SetTextureFilters(tex.Handle, TextureMin.Linear, TextureMag.Linear);
                Graphics.SetWrapS(tex.Handle, TextureWrap.ClampToEdge);
                Graphics.SetWrapT(tex.Handle, TextureWrap.ClampToEdge);

                backing.GpuTexture = tex;
                backing.GpuDevice = device;
                backing.GpuDirty = true;
                created = true;
            }

            if (backing.GpuDirty && backing.GpuTexture != null)
            {
                backing.GpuTexture.SetData<byte>(backing.CpuRgba, 0, 0, (uint)backing.Width, (uint)backing.Height);
                backing.GpuDirty = false;
            }

            return created;
        }

        #region IFontRenderer

        public object CreateTexture(int width, int height)
        {
            AtlasBacking backing = new AtlasBacking(width, height);
            _ownedBackings.Add(backing);
            // Release older GPU textures once replaced by a larger atlas.
            for (int i = 0; i < _ownedBackings.Count - 1; i++)
                _ownedBackings[i].DisposeGpu();
            return backing;
        }

        public void UpdateTextureRegion(object texture, AtlasRect bounds, byte[] data)
        {
            if (texture is not AtlasBacking backing || bounds.Width <= 0 || bounds.Height <= 0)
                return;

            int pixelCount = bounds.Width * bounds.Height;
            int byteCount = pixelCount * 4;
            if (data.Length < byteCount)
                return;

            // Detect Scribe's 4x4 white rect write (all 255s) so DrawLine can sample its center UV.
            bool isWhiteRect = bounds.Width == 4 && bounds.Height == 4
                && data[0] == 255 && data[1] == 255 && data[2] == 255 && data[3] == 255;
            if (isWhiteRect)
            {
                _whiteRectCenterUv = new Vector2(
                    (bounds.X + 2f) / backing.Width,
                    (bounds.Y + 2f) / backing.Height);
            }

            // Pack Scribe's single-channel output (analytical coverage for pixel-grid glyphs,
            // or raw signed distance field for SDF glyphs) into FairyGUI/Text's alpha channel:
            // (255, 255, 255, raw). FairyGUI/Text.shader reconstructs SDF edges in the fragment
            // shader when UV < 2.0 and samples coverage directly when UV >= 2.0.
            if (_uploadScratch.Length < byteCount)
                _uploadScratch = new byte[Math.Max(byteCount, 4096)];

            for (int p = 0; p < pixelCount; p++)
            {
                int idx = p * 4;
                byte raw = data[idx];

                _uploadScratch[idx] = 255;
                _uploadScratch[idx + 1] = 255;
                _uploadScratch[idx + 2] = 255;
                _uploadScratch[idx + 3] = raw;
            }

            // Copy into CPU mirror row-by-row.
            int dstStride = backing.Width * 4;
            int srcStride = bounds.Width * 4;
            for (int row = 0; row < bounds.Height; row++)
            {
                int dstOffset = (bounds.Y + row) * dstStride + bounds.X * 4;
                int srcOffset = row * srcStride;
                Buffer.BlockCopy(_uploadScratch, srcOffset, backing.CpuRgba, dstOffset, srcStride);
            }

            // Upload incrementally if the GPU texture already exists on the active device.
            XEngine.Runtime.RHI.IGraphicsDevice? device = Graphics.Device;
            if (device != null && backing.GpuTexture != null && !backing.GpuTexture.IsDisposed
                && ReferenceEquals(backing.GpuDevice, device) && !backing.GpuDirty)
            {
                backing.GpuTexture.SetData(
                    new Memory<byte>(_uploadScratch, 0, byteCount),
                    bounds.X,
                    bounds.Y,
                    (uint)bounds.Width,
                    (uint)bounds.Height);
            }
            else
            {
                backing.GpuDirty = true;
            }
        }

        public void DrawQuads(object texture, ReadOnlySpan<IFontRenderer.Vertex> vertices, ReadOnlySpan<int> indices)
        {
            // FairyGUI's DynamicFont emits vertices directly into FairyGUI.VertexBuffer.
        }

        #endregion

        public void Dispose()
        {
            for (int i = 0; i < _ownedBackings.Count; i++)
                _ownedBackings[i].DisposeGpu();
            _ownedBackings.Clear();
            _atlasNTexture = null;
            _currentBacking = null;
        }

        [OnAssemblyUnload]
        internal static void ResetShared()
        {
            if (s_shared != null)
            {
                s_shared.Dispose();
                s_shared = null;
            }
        }
    }
}
