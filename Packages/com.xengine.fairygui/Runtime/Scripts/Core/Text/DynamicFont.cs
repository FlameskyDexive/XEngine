// This file is part of the FairyGUI package for the XEngine Game Engine.
// Licensed under the MIT License. See the LICENSE file in the project root for details.
// Ported from FairyGUI-unity (MIT License).

using System;

using XEngine.Runtime.Resources;
using XEngine.Scribe;

namespace FairyGUI
{
    /// <summary>
    /// Dynamic TrueType/OpenType font backed by FairyGUI's own Scribe <see cref="FairyScribeAtlas"/>.
    /// Supports crisp pixel-grid coverage rasterization, automatic CJK fallback, synthetic italic shear,
    /// and FairyGUI's <c>BOLD_OFFSET</c> vertex emboldening.
    /// </summary>
    public class DynamicFont : BaseFont
    {
        private const float ItalicShearFactor = 0.22f;

        private readonly FairyScribeAtlas _atlas;
        private FontFile _font;
        private int _atlasVersion;

        private float _logicalSize = 12f;
        private float _rasterSize = 12f;
        private float _scaleFactor = 1f;
        private float _contextScale;
        private float _worldOriginX;
        private float _worldOriginY;
        private bool _forceSdf;
        private float _ascent;
        private float _lineHeight;
        private TextFormat _format = new();
        private bool _boldVertice;
        private bool _italicShear;

        private AtlasGlyph? _currentGlyph;
        private float _currentAdvance;

        private static Vector3 _bottomLeft;
        private static Vector3 _topLeft;
        private static Vector3 _topRight;
        private static Vector3 _bottomRight;

        private static readonly Color32[] _vertexColors = new Color32[4];

        private static readonly Vector3[] BOLD_OFFSET =
        {
            new Vector3(-0.5f, 0f, 0f),
            new Vector3(0.5f, 0f, 0f),
            new Vector3(0f, -0.5f, 0f),
            new Vector3(0f, 0.5f, 0f)
        };

        public DynamicFont() : this(string.Empty, (FontFile?)null, FairyScribeAtlas.Shared)
        {
        }

        public DynamicFont(string name, FontAsset fontAsset)
            : this(name, fontAsset?.FontFile, FairyScribeAtlas.Shared)
        {
        }

        public DynamicFont(string name, FontFile? fontFile)
            : this(name, fontFile, FairyScribeAtlas.Shared)
        {
        }

        internal DynamicFont(string name, FontFile? fontFile, FairyScribeAtlas atlas)
        {
            _atlas = atlas ?? FairyScribeAtlas.Shared;
            this.name = name ?? string.Empty;
            this.canTint = true;
            this.keepCrisp = true;
            this.customBold = true;
            this.customOutline = true;
            this.shader = ShaderConfig.textShader;

            _font = fontFile ?? _atlas.ResolveFontFile(this.name);
            _atlasVersion = _atlas.AtlasVersion;
            mainTexture = _atlas.GetAtlasTexture();
        }

        public FontFile nativeFontFile
        {
            get => _font;
            set
            {
                _font = value ?? _atlas.GetDefaultFontFile();
                version++;
            }
        }

        internal FairyScribeAtlas Atlas => _atlas;

        /// <summary>
        /// Supplies the active <see cref="TextField"/>'s effective screen scale, world-space
        /// pixel origin (for exact physical-pixel snapping), and whether SDF rendering must be
        /// forced (e.g. rotated, non-uniformly scaled, or WorldSpace panels).
        /// </summary>
        internal void SetRenderContext(float effectiveScale, float worldOriginX, float worldOriginY, bool forceSdf)
        {
            _contextScale = effectiveScale > 0f ? effectiveScale : 0f;
            _worldOriginX = worldOriginX;
            _worldOriginY = worldOriginY;
            _forceSdf = forceSdf;
        }

        public override void Dispose()
        {
            // Shared atlas lifetime is managed by FairyScribeAtlas / FontManager.Clear.
        }

        public override void SetFormat(TextFormat format, float fontSizeScale)
        {
            _format = format;
            float activeScale = _contextScale > 0f ? _contextScale : FairyRuntimeSettings.contentScaleFactor;
            _scaleFactor = keepCrisp ? MathF.Max(0.01f, activeScale) : 1f;

            float logical = MathF.Max(1f, format.size * fontSizeScale);
            if (_format.specialStyle == TextFormat.SpecialStyle.Subscript ||
                _format.specialStyle == TextFormat.SpecialStyle.Superscript)
            {
                logical *= SupScale;
            }

            _logicalSize = logical;
            _rasterSize = MathF.Max(1f, logical * _scaleFactor);

            // Compute layout vertical metrics at logical size so line height and wrapping stay
            // scale-invariant when a parent component or UIContentScaler scales the UI.
            _atlas.System.GetScaledVMetrics(_font, _logicalSize, out float asc, out float desc, out float gap);
            _ascent = asc > 0f ? asc : _logicalSize * 0.85f;
            float fullHeight = asc - desc + gap;
            _lineHeight = fullHeight > 0f ? fullHeight : _logicalSize * 1.25f;

            bool faceIsBold = _font.Style == FontStyle.Bold || _font.Style == FontStyle.BoldItalic;
            bool faceIsItalic = _font.Style == FontStyle.Italic || _font.Style == FontStyle.BoldItalic;

            _boldVertice = format.bold && !faceIsBold && (customBold || (format.italic && customBoldAndItalic));
            _italicShear = format.italic && !faceIsItalic;

            format.FillVertexColors(_vertexColors);
        }

        public override void PrepareCharacters(string text, TextFormat format, float fontSizeScale)
        {
            if (string.IsNullOrEmpty(text))
                return;

            SetFormat(format, fontSizeScale);

            int len = text.Length;
            for (int i = 0; i < len; i++)
            {
                char ch = text[i];
                if (ch == '\n' || ch == '\r' || ch == '\0')
                    continue;
                _atlas.GetOrCreateGlyph(ch == '\t' ? ' ' : ch, _font, _rasterSize, _forceSdf);
            }

            CheckAtlasVersion();
        }

        public override void StartDraw(NGraphics graphics)
        {
            _atlas.SyncGpuTexture();
            CheckAtlasVersion();
            if (graphics.texture != mainTexture && mainTexture != null)
                graphics.SetShaderAndTexture(shader, mainTexture);
        }

        public override bool GetGlyph(char ch, out float width, out float height, out float baseline)
        {
            AtlasGlyph? ag = _atlas.GetOrCreateGlyph(ch, _font, _rasterSize, _forceSdf);
            CheckAtlasVersion();

            if (ag == null)
            {
                if (ch == ' ')
                {
                    _currentGlyph = null;
                    _currentAdvance = _logicalSize * 0.5f;
                }
                else
                {
                    width = height = baseline = 0f;
                    _currentGlyph = null;
                    return false;
                }
            }
            else
            {
                _currentGlyph = ag;
                GlyphMetrics? metrics = _atlas.System.GetGlyphMetricsByIndex(ag.Font, ag.GlyphIndex, _logicalSize);
                _currentAdvance = metrics?.AdvanceWidth ?? (_logicalSize * 0.5f);
            }

            width = _currentAdvance;
            height = _lineHeight;
            baseline = _ascent;

            if (_boldVertice)
                width += 1f;

            if (_format.specialStyle == TextFormat.SpecialStyle.Subscript)
            {
                height /= SupScale;
                baseline /= SupScale;
            }
            else if (_format.specialStyle == TextFormat.SpecialStyle.Superscript)
            {
                height = height / SupScale + baseline * SupOffset;
                baseline *= (SupOffset + 1f / SupScale);
            }

            height = Mathf.RoundToInt(height);
            baseline = Mathf.RoundToInt(baseline);

            return true;
        }

        public override void DrawGlyph(VertexBuffer vb, float x, float y)
        {
            if (_currentGlyph == null || !_currentGlyph.IsInAtlas ||
                _currentGlyph.AtlasWidth <= 0 || _currentGlyph.AtlasHeight <= 0)
            {
                return;
            }

            if (_format.specialStyle == TextFormat.SpecialStyle.Subscript)
                y -= Mathf.RoundToInt(_ascent * SupOffset);
            else if (_format.specialStyle == TextFormat.SpecialStyle.Superscript)
                y += Mathf.RoundToInt(_ascent * (1f / SupScale - 1f + SupOffset));

            if (_currentGlyph.IsPixelCoverage)
            {
                float invScale = 1f / _scaleFactor;
                // Scribe's pixel-grid rasterizer clamps at a 5.0px floor (RasterHalfPixels >= 10).
                // Keep exact 1:1 texel sizing at >= 4.75px for crisp rendering; scale down only
                // when the requested physical size is below the 5px floor.
                float bakedPx = _currentGlyph.RasterHalfPixels * 0.5f;
                float tinyRatio = (_rasterSize < 4.75f && bakedPx > 0f) ? (_rasterSize / bakedPx) : 1f;

                float physPenX = MathF.Round(_worldOriginX + x * _scaleFactor);
                float physBaseY = MathF.Round(_worldOriginY + y * _scaleFactor);

                float physLeft = physPenX + _currentGlyph.BitmapOffsetX * tinyRatio;
                float physRight = physLeft + _currentGlyph.AtlasWidth * tinyRatio;
                // BitmapOffsetY is Y-down from baseline; FairyGUI vertex Y is Y-up.
                float physTop = physBaseY - _currentGlyph.BitmapOffsetY * tinyRatio;
                float physBot = physTop - _currentGlyph.AtlasHeight * tinyRatio;

                float leftX = (physLeft - _worldOriginX) * invScale;
                float rightX = (physRight - _worldOriginX) * invScale;
                float topY = (physTop - _worldOriginY) * invScale;
                float botY = (physBot - _worldOriginY) * invScale;

                float italicShift = _italicShear ? MathF.Max(0f, topY - botY) * ItalicShearFactor : 0f;

                _topLeft.x = leftX + italicShift;
                _topLeft.y = topY;
                _topLeft.z = 0f;

                _topRight.x = rightX + italicShift;
                _topRight.y = topY;
                _topRight.z = 0f;

                _bottomLeft.x = leftX;
                _bottomLeft.y = botY;
                _bottomLeft.z = 0f;

                _bottomRight.x = rightX;
                _bottomRight.y = botY;
                _bottomRight.z = 0f;

                // Encode UV + 2.0f to select FairyGUI/Text.shader's direct 1:1 coverage branch.
                Vector2 uvBottomLeft = new Vector2(_currentGlyph.U0 + 2f, _currentGlyph.V1 + 2f);
                Vector2 uvTopLeft = new Vector2(_currentGlyph.U0 + 2f, _currentGlyph.V0 + 2f);
                Vector2 uvTopRight = new Vector2(_currentGlyph.U1 + 2f, _currentGlyph.V0 + 2f);
                Vector2 uvBottomRight = new Vector2(_currentGlyph.U1 + 2f, _currentGlyph.V1 + 2f);

                EmitQuad(vb, _bottomLeft, _topLeft, _topRight, _bottomRight,
                    uvBottomLeft, uvTopLeft, uvTopRight, uvBottomRight);

                if (_boldVertice)
                {
                    // Crisp 1-physical-pixel horizontal emboldening avoids ±0.5px bilinear blur.
                    Vector3 boldShift = new Vector3(invScale, 0f, 0f);
                    EmitQuad(vb,
                        _bottomLeft + boldShift,
                        _topLeft + boldShift,
                        _topRight + boldShift,
                        _bottomRight + boldShift,
                        uvBottomLeft, uvTopLeft, uvTopRight, uvBottomRight);
                }
            }
            else
            {
                float sc = _currentGlyph.Font.ScaleForSize(_logicalSize);
                float leftX = (float)(_currentGlyph.RegionX0 * sc);
                float rightX = (float)(_currentGlyph.RegionX1 * sc);
                float topY = (float)(_currentGlyph.RegionY1 * sc);
                float botY = (float)(_currentGlyph.RegionY0 * sc);

                float italicShift = _italicShear ? MathF.Max(0f, topY - botY) * ItalicShearFactor : 0f;

                _topLeft.x = x + leftX + italicShift;
                _topLeft.y = y + topY;
                _topLeft.z = 0f;

                _topRight.x = x + rightX + italicShift;
                _topRight.y = y + topY;
                _topRight.z = 0f;

                _bottomLeft.x = x + leftX;
                _bottomLeft.y = y + botY;
                _bottomLeft.z = 0f;

                _bottomRight.x = x + rightX;
                _bottomRight.y = y + botY;
                _bottomRight.z = 0f;

                // Keep UVs in [0, 1] so FairyGUI/Text.shader runs SDF edge reconstruction.
                Vector2 uvBottomLeft = new Vector2(_currentGlyph.U0, _currentGlyph.V1);
                Vector2 uvTopLeft = new Vector2(_currentGlyph.U0, _currentGlyph.V0);
                Vector2 uvTopRight = new Vector2(_currentGlyph.U1, _currentGlyph.V0);
                Vector2 uvBottomRight = new Vector2(_currentGlyph.U1, _currentGlyph.V1);

                EmitQuad(vb, _bottomLeft, _topLeft, _topRight, _bottomRight,
                    uvBottomLeft, uvTopLeft, uvTopRight, uvBottomRight);

                if (_boldVertice)
                {
                    for (int b = 0; b < 4; b++)
                    {
                        Vector3 offset = BOLD_OFFSET[b];
                        EmitQuad(vb,
                            _bottomLeft + offset,
                            _topLeft + offset,
                            _topRight + offset,
                            _bottomRight + offset,
                            uvBottomLeft, uvTopLeft, uvTopRight, uvBottomRight);
                    }
                }
            }
        }

        public override void DrawLine(VertexBuffer vb, float x, float y, float width, int fontSize, int type)
        {
            float thickness = Mathf.Max(1f, fontSize / 16f);
            float offset;
            if (type == 0)
                offset = -Mathf.Max(1f, Mathf.RoundToInt(fontSize * 0.12f));
            else
                offset = Mathf.RoundToInt(fontSize * 0.35f);

            _topLeft.x = x;
            _topLeft.y = y + offset;
            _topLeft.z = 0f;

            _bottomRight.x = x + width;
            _bottomRight.y = _topLeft.y - thickness;
            _bottomRight.z = 0f;

            _topRight.x = _bottomRight.x;
            _topRight.y = _topLeft.y;
            _topRight.z = 0f;

            _bottomLeft.x = _topLeft.x;
            _bottomLeft.y = _bottomRight.y;
            _bottomLeft.z = 0f;

            // Sample Scribe's white texel via the direct coverage branch (+2.0) to avoid SDF derivatives.
            Vector2 u0 = new Vector2(_atlas.WhiteRectCenterUv.x + 2f, _atlas.WhiteRectCenterUv.y + 2f);
            EmitQuad(vb, _bottomLeft, _topLeft, _topRight, _bottomRight, u0, u0, u0, u0);

            if (_boldVertice)
            {
                Vector3 boldOffset = new Vector3(0f, -1f / _scaleFactor, 0f);
                EmitQuad(vb,
                    _bottomLeft + boldOffset,
                    _topLeft + boldOffset,
                    _topRight + boldOffset,
                    _bottomRight + boldOffset,
                    u0, u0, u0, u0);
            }
        }

        public override bool HasCharacter(char ch)
        {
            return _atlas.HasCharacter(_font, ch);
        }

        public override int GetLineHeight(int size)
        {
            if (size <= 0)
                return 0;

            _atlas.System.GetScaledVMetrics(_font, size, out float asc, out float desc, out float gap);
            float fullHeight = asc - desc + gap;
            return Mathf.RoundToInt(fullHeight > 0f ? fullHeight : size * 1.25f);
        }

        private void CheckAtlasVersion()
        {
            if (_atlasVersion == _atlas.AtlasVersion)
                return;

            _atlasVersion = _atlas.AtlasVersion;
            mainTexture = _atlas.GetAtlasTexture();
            textRebuildFlag = true;
            version++;
        }

        private static void EmitQuad(
            VertexBuffer vb,
            Vector3 bl, Vector3 tl, Vector3 tr, Vector3 br,
            Vector2 uvBl, Vector2 uvTl, Vector2 uvTr, Vector2 uvBr)
        {
            vb.vertices.Add(bl);
            vb.vertices.Add(tl);
            vb.vertices.Add(tr);
            vb.vertices.Add(br);

            vb.uvs.Add(uvBl);
            vb.uvs.Add(uvTl);
            vb.uvs.Add(uvTr);
            vb.uvs.Add(uvBr);

            vb.colors.Add(_vertexColors[0]);
            vb.colors.Add(_vertexColors[1]);
            vb.colors.Add(_vertexColors[2]);
            vb.colors.Add(_vertexColors[3]);
        }
    }
}
