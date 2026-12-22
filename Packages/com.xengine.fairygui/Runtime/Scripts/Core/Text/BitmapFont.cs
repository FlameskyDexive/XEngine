// This file is part of the FairyGUI package for the XEngine Game Engine.
// Licensed under the MIT License. See the LICENSE file in the project root for details.
// Ported from FairyGUI-unity (MIT License).

using System.Collections.Generic;

using XEngine.Runtime.Resources;

namespace FairyGUI
{
    /// <summary>
    /// Bitmap font supporting both FairyGUI package bitmap fonts and AngelCode BMFont
    /// (text and XML <c>.fnt</c>) parsed via XEngine's <see cref="BitmapFontData.Parse"/>.
    /// </summary>
    public class BitmapFont : BaseFont
    {
        public class BMGlyph
        {
            public float x;
            public float y;
            public float width;
            public float height;
            public int advance;
            public int lineHeight;
            public Vector2[] uv = new Vector2[4];
            public int channel; // 0-R, 1-G, 2-B, 3-A (when hasChannel is true)
        }

        public int size;
        public bool resizable;
        public bool hasChannel;

        protected Dictionary<int, BMGlyph> _dict;
        protected BMGlyph? _glyph;
        private float _scale;

        private static Vector3 _bottomLeft;
        private static Vector3 _topLeft;
        private static Vector3 _topRight;
        private static Vector3 _bottomRight;
        private static readonly Color32[] _vertexColors = new Color32[4];

        public BitmapFont()
        {
            canTint = true;
            hasChannel = false;
            customOutline = true;
            shader = ShaderConfig.bmFontShader;

            _dict = new Dictionary<int, BMGlyph>();
            _scale = 1f;
        }

        /// <summary>
        /// Loads glyphs from an AngelCode BMFont text or XML <c>.fnt</c> payload backed by
        /// <paramref name="atlas"/>.
        /// </summary>
        public static BitmapFont LoadFromAngelCode(string name, string fntContent, NTexture atlas, bool hasChannel = false)
        {
            BitmapFontData parsed = BitmapFontData.Parse(fntContent);
            BitmapFont font = new BitmapFont
            {
                name = string.IsNullOrEmpty(name) ? parsed.FaceName : name,
                mainTexture = atlas,
                size = Mathf.Max(1, Mathf.RoundToInt(parsed.Size)),
                resizable = true,
                hasChannel = hasChannel,
                shader = hasChannel ? ShaderConfig.bmFontShader : ShaderConfig.imageShader,
            };

            float scaleW = parsed.ScaleW > 0f ? parsed.ScaleW : (atlas != null && atlas.width > 0 ? atlas.width : 1f);
            float scaleH = parsed.ScaleH > 0f ? parsed.ScaleH : (atlas != null && atlas.height > 0 ? atlas.height : 1f);
            Rect uvRect = atlas != null ? atlas.uvRect : new Rect(0f, 0f, 1f, 1f);
            int lineH = Mathf.Max(1, Mathf.RoundToInt(parsed.LineHeight));

            foreach (KeyValuePair<int, BitmapGlyph> kv in parsed.Glyphs)
            {
                BitmapGlyph src = kv.Value;
                float u0 = uvRect.x + (src.X / scaleW) * uvRect.width;
                float u1 = uvRect.x + ((src.X + src.Width) / scaleW) * uvRect.width;
                // BMFont row 0 is top of texture, matching Texture2D.SetData V=0 at top.
                float vTop = uvRect.y + (src.Y / scaleH) * uvRect.height;
                float vBot = uvRect.y + ((src.Y + src.Height) / scaleH) * uvRect.height;

                BMGlyph g = new BMGlyph
                {
                    x = src.XOffset,
                    y = src.YOffset,
                    width = src.Width,
                    height = src.Height,
                    advance = Mathf.RoundToInt(src.XAdvance),
                    lineHeight = lineH,
                    channel = 0,
                };
                // Order matches DrawGlyph: bottomLeft, topLeft, topRight, bottomRight.
                g.uv[0] = new Vector2(u0, vBot);
                g.uv[1] = new Vector2(u0, vTop);
                g.uv[2] = new Vector2(u1, vTop);
                g.uv[3] = new Vector2(u1, vBot);

                font._dict[src.Id] = g;
            }

            return font;
        }

        public void AddChar(char ch, BMGlyph glyph)
        {
            _dict[ch] = glyph;
        }

        public override void SetFormat(TextFormat format, float fontSizeScale)
        {
            if (resizable && size > 0)
                _scale = (float)format.size / size * fontSizeScale;
            else
                _scale = fontSizeScale;

            if (canTint)
                format.FillVertexColors(_vertexColors);
        }

        public override bool GetGlyph(char ch, out float width, out float height, out float baseline)
        {
            if (ch == ' ')
            {
                width = Mathf.RoundToInt(size * _scale / 2f);
                height = Mathf.RoundToInt(size * _scale);
                baseline = height;
                _glyph = null;
                return true;
            }

            if (_dict.TryGetValue(ch, out _glyph))
            {
                width = Mathf.RoundToInt(_glyph.advance * _scale);
                height = Mathf.RoundToInt(_glyph.lineHeight * _scale);
                baseline = height;
                return true;
            }

            width = 0f;
            height = 0f;
            baseline = 0f;
            return false;
        }

        public override void DrawGlyph(VertexBuffer vb, float x, float y)
        {
            if (_glyph == null)
                return;

            _topLeft.x = x + _glyph.x * _scale;
            _topLeft.y = y + (_glyph.lineHeight - _glyph.y) * _scale;
            _bottomRight.x = x + (_glyph.x + _glyph.width) * _scale;
            _bottomRight.y = _topLeft.y - _glyph.height * _scale;

            _topRight.x = _bottomRight.x;
            _topRight.y = _topLeft.y;
            _bottomLeft.x = _topLeft.x;
            _bottomLeft.y = _bottomRight.y;

            vb.vertices.Add(_bottomLeft);
            vb.vertices.Add(_topLeft);
            vb.vertices.Add(_topRight);
            vb.vertices.Add(_bottomRight);

            vb.uvs.AddRange(_glyph.uv);

            if (hasChannel)
            {
                Vector2 channel = new Vector2(_glyph.channel, 0f);
                vb.uvs2.Add(channel);
                vb.uvs2.Add(channel);
                vb.uvs2.Add(channel);
                vb.uvs2.Add(channel);
            }

            if (canTint)
            {
                vb.colors.Add(_vertexColors[0]);
                vb.colors.Add(_vertexColors[1]);
                vb.colors.Add(_vertexColors[2]);
                vb.colors.Add(_vertexColors[3]);
            }
            else
            {
                vb.colors.Add(Color.white);
                vb.colors.Add(Color.white);
                vb.colors.Add(Color.white);
                vb.colors.Add(Color.white);
            }
        }

        public override bool HasCharacter(char ch)
        {
            return ch == ' ' || _dict.ContainsKey(ch);
        }

        public override int GetLineHeight(int fontSize)
        {
            if (_dict.Count > 0)
            {
                using Dictionary<int, BMGlyph>.Enumerator et = _dict.GetEnumerator();
                et.MoveNext();
                if (resizable && size > 0)
                    return Mathf.RoundToInt((float)et.Current.Value.lineHeight * fontSize / size);
                return et.Current.Value.lineHeight;
            }
            return 0;
        }
    }
}
