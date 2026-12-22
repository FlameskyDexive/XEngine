// This file is part of the FairyGUI package for the XEngine Game Engine.
// Licensed under the MIT License. See the LICENSE file in the project root for details.
// Ported from FairyGUI-unity (MIT License).

namespace FairyGUI
{
    /// <summary>
    /// Base class for all FairyGUI font implementations (dynamic Scribe fonts and bitmap fonts).
    /// </summary>
    public class BaseFont
    {
        public string name = string.Empty;
        public NTexture? mainTexture;
        public bool canTint;
        public bool customBold;
        public bool customBoldAndItalic;
        public bool customOutline;
        public string shader = ShaderConfig.textShader;
        public bool keepCrisp;
        public int version;

        protected internal static bool textRebuildFlag;

        protected const float SupScale = 0.58f;
        protected const float SupOffset = 0.33f;

        public virtual void SetFormat(TextFormat format, float fontSizeScale)
        {
        }

        public virtual void PrepareCharacters(string text, TextFormat format, float fontSizeScale)
        {
        }

        public virtual void Prepare(TextFormat format)
        {
        }

        public virtual bool BuildGraphics(NGraphics graphics)
        {
            return false;
        }

        public virtual void StartDraw(NGraphics graphics)
        {
        }

        public virtual bool GetGlyph(char ch, out float width, out float height, out float baseline)
        {
            width = 0f;
            height = 0f;
            baseline = 0f;
            return false;
        }

        public virtual void DrawGlyph(VertexBuffer vb, float x, float y)
        {
        }

        public virtual void DrawLine(VertexBuffer vb, float x, float y, float width, int fontSize, int type)
        {
        }

        public virtual bool HasCharacter(char ch)
        {
            return false;
        }

        public virtual int GetLineHeight(int size)
        {
            return 0;
        }

        public virtual void Dispose()
        {
        }
    }
}
