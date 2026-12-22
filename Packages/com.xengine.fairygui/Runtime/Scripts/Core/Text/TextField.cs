// This file is part of the FairyGUI package for the XEngine Game Engine.
// Licensed under the MIT License. See the LICENSE file in the project root for details.
// Ported from FairyGUI-unity (MIT License).

using System;
using System.Collections.Generic;
using System.Text;

using FairyGUI.Utils;

namespace FairyGUI
{
    /// <summary>
    /// Core text layout and mesh-generating display object supporting word-wrap, alignment,
    /// auto-sizing (Both/Height/Shrink/Ellipsis), HTML rich text, RTL, outline/shadow, and typing effect.
    /// </summary>
    public class TextField : DisplayObject, IMeshFactory
    {
        private VertAlignType _verticalAlign;
        private TextFormat _textFormat;
        private bool _input;
        private string _text;
        private AutoSizeType _autoSize;
        private bool _wordWrap;
        private bool _singleLine;
        private bool _html;
        private RTLSupport.DirectionType _textDirection;
        private int _maxWidth;

        private readonly List<HtmlElement> _elements;
        private readonly List<LineInfo> _lines;
        private List<CharPosition>? _charPositions;

        private BaseFont? _font;
        private float _textWidth;
        private float _textHeight;
        private bool _textChanged;
        private float _yOffset;
        private float _fontSizeScale;
        private float _renderScale;
        private float _renderWorldOriginX;
        private float _renderWorldOriginY;
        private bool _renderForceSdf;
        private int _fontVersion;
        private string _parsedText;
        private int _ellipsisCharIndex;
        private int _typingEffectPos;

        private RichTextField? _richTextField;

        private const int GUTTER_X = 2;
        private const int GUTTER_Y = 2;
        private const float IMAGE_BASELINE = 0.8f;
        private const int ELLIPSIS_LENGTH = 2;
        private static readonly List<LineCharInfo> sLineChars = new();

        public TextField()
        {
            _flags |= Flags.TouchDisabled;

            _textFormat = new TextFormat();
            _fontSizeScale = 1f;
            _renderScale = FairyRuntimeSettings.contentScaleFactor;

            _wordWrap = false;
            _text = string.Empty;
            _parsedText = string.Empty;
            _typingEffectPos = -1;

            _elements = new List<HtmlElement>(0);
            _lines = new List<LineInfo>(1);

            CreateGameObject("TextField");
            graphics = new NGraphics(gameObject);
            graphics.meshFactory = this;
        }

        internal void EnableRichSupport(RichTextField richTextField)
        {
            _richTextField = richTextField;
            if (richTextField is InputTextField)
            {
                _input = true;
                EnableCharPositionSupport();
            }
        }

        public void EnableCharPositionSupport()
        {
            if (_charPositions == null)
            {
                _charPositions = new List<CharPosition>();
                _textChanged = true;
            }
        }

        public TextFormat textFormat
        {
            get => _textFormat;
            set
            {
                _textFormat = value;
                ApplyFormat();
            }
        }

        public void ApplyFormat()
        {
            string fontName = _textFormat.font;
            if (string.IsNullOrEmpty(fontName))
                fontName = FairyRuntimeSettings.defaultFont;
            BaseFont newFont = FontManager.GetFont(fontName);
            if (_font != newFont)
            {
                _font = newFont;
                _fontVersion = _font.version;
                graphics!.SetShaderAndTexture(_font.shader, _font.mainTexture);
            }

            if (!string.IsNullOrEmpty(_text))
                _textChanged = true;
        }

        public AlignType align
        {
            get => _textFormat.align;
            set
            {
                if (_textFormat.align != value)
                {
                    _textFormat.align = value;
                    if (!string.IsNullOrEmpty(_text))
                        _textChanged = true;
                }
            }
        }

        public VertAlignType verticalAlign
        {
            get => _verticalAlign;
            set
            {
                if (_verticalAlign != value)
                {
                    _verticalAlign = value;
                    if (!_textChanged)
                        ApplyVertAlign();
                }
            }
        }

        public string text
        {
            get => _text;
            set
            {
                value ??= string.Empty;
                if (_text == value && !_html)
                    return;

                _text = value;
                _textChanged = true;
                _html = false;
            }
        }

        public string htmlText
        {
            get => _text;
            set
            {
                value ??= string.Empty;
                if (_text == value && _html)
                    return;

                _text = value;
                _textChanged = true;
                _html = true;
            }
        }

        public string parsedText => _parsedText;

        public AutoSizeType autoSize
        {
            get => _autoSize;
            set
            {
                if (_autoSize != value)
                {
                    _autoSize = value;
                    _textChanged = true;
                }
            }
        }

        public bool wordWrap
        {
            get => _wordWrap;
            set
            {
                if (_wordWrap != value)
                {
                    _wordWrap = value;
                    _textChanged = true;
                }
            }
        }

        public bool singleLine
        {
            get => _singleLine;
            set
            {
                if (_singleLine != value)
                {
                    _singleLine = value;
                    _textChanged = true;
                }
            }
        }

        public float stroke
        {
            get => _textFormat.outline;
            set
            {
                if (_textFormat.outline != value)
                {
                    _textFormat.outline = value;
                    _textChanged = true;
                }
            }
        }

        public Color strokeColor
        {
            get => _textFormat.outlineColor;
            set
            {
                if (_textFormat.outlineColor != value)
                {
                    _textFormat.outlineColor = value;
                    _textChanged = true;
                }
            }
        }

        public Vector2 shadowOffset
        {
            get => _textFormat.shadowOffset;
            set
            {
                _textFormat.shadowOffset = value;
                _textChanged = true;
            }
        }

        public float textWidth
        {
            get
            {
                if (_textChanged)
                    BuildLines();
                return _textWidth;
            }
        }

        public float textHeight
        {
            get
            {
                if (_textChanged)
                    BuildLines();
                return _textHeight;
            }
        }

        public int maxWidth
        {
            get => _maxWidth;
            set
            {
                if (_maxWidth != value)
                {
                    _maxWidth = value;
                    _textChanged = true;
                }
            }
        }

        public List<HtmlElement> htmlElements
        {
            get
            {
                if (_textChanged)
                    BuildLines();
                return _elements;
            }
        }

        public List<LineInfo> lines
        {
            get
            {
                if (_textChanged)
                    BuildLines();
                return _lines;
            }
        }

        public List<CharPosition> charPositions
        {
            get
            {
                if (_charPositions == null)
                    EnableCharPositionSupport();

                if (_textChanged)
                    BuildLines();

                graphics!.UpdateMesh();
                return _charPositions!;
            }
        }

        public RichTextField? richTextField => _richTextField;

        public bool Redraw()
        {
            if (_font == null)
            {
                string fontName = string.IsNullOrEmpty(_textFormat.font)
                    ? FairyRuntimeSettings.defaultFont
                    : _textFormat.font;
                _font = FontManager.GetFont(fontName);
                graphics!.SetShaderAndTexture(_font.shader, _font.mainTexture);
                _fontVersion = _font.version;
                _textChanged = true;
            }

            ComputeEffectiveRenderContext(out float effScale, out float originX, out float originY, out bool forceSdf);
            if (_font is DynamicFont df)
                df.SetRenderContext(effScale, originX, originY, forceSdf);

            bool scaleChanged = _font.keepCrisp && MathF.Abs(_renderScale - effScale) > 0.005f;
            bool modeChanged = _renderForceSdf != forceSdf;
            float dx = originX - _renderWorldOriginX;
            float dy = originY - _renderWorldOriginY;
            bool originPhaseChanged = !forceSdf && (
                MathF.Abs(dx - MathF.Round(dx)) > 0.02f ||
                MathF.Abs(dy - MathF.Round(dy)) > 0.02f);

            if (scaleChanged || modeChanged)
            {
                _renderScale = effScale;
                _renderForceSdf = forceSdf;
                _renderWorldOriginX = originX;
                _renderWorldOriginY = originY;
                if (!_textChanged)
                {
                    RequestText();
                    graphics!.SetMeshDirty();
                }
            }
            else if (originPhaseChanged)
            {
                _renderWorldOriginX = originX;
                _renderWorldOriginY = originY;
                graphics!.SetMeshDirty();
            }

            if (_font.version != _fontVersion)
            {
                _fontVersion = _font.version;
                if (_font.mainTexture != graphics!.texture)
                {
                    graphics.SetShaderAndTexture(_font.shader, _font.mainTexture);
                    InvalidateBatchingState();
                }

                _textChanged = true;
            }

            if (_textChanged)
                BuildLines();

            return graphics!.UpdateMesh();
        }

        private void ComputeEffectiveRenderContext(out float effectiveScale, out float worldOriginX, out float worldOriginY, out bool forceSdf)
        {
            float ox = 0f;
            float oy = 0f;
            float sx = 1f;
            float sy = 1f;
            bool axisAligned = true;
            bool worldSpace = false;
            bool reachedStage = false;
            bool hitPaintingRoot = false;

            for (DisplayObject? cur = this; cur != null; cur = cur.parent)
            {
                if (cur is Stage)
                {
                    reachedStage = true;
                    break;
                }

                if (cur is Container c && c.renderMode == RenderMode.WorldSpace)
                    worldSpace = true;

                var tr = cur.cachedTransform;
                var rot = tr.LocalRotation;
                if (MathF.Abs(rot.X) > 1e-4f || MathF.Abs(rot.Y) > 1e-4f || MathF.Abs(rot.Z) > 1e-4f)
                    axisAligned = false;

                var sc = tr.LocalScale;
                var pos = tr.LocalPosition;
                ox = ox * sc.X + pos.X;
                oy = oy * sc.Y + pos.Y;
                sx *= sc.X;
                sy *= sc.Y;

                // Offscreen paintingMode captures the subtree into its own local RenderTexture;
                // outer ancestor scales occur after capture and must not affect capture rasterization.
                if (!ReferenceEquals(cur, this) && cur.paintingMode)
                {
                    hitPaintingRoot = true;
                    break;
                }
            }

            // When attached to Stage with no offscreen painting root, read the exact GPU LocalToWorldMatrix
            // so physical-pixel snapping matches the vertex shader transform bit-for-bit.
            if (reachedStage && !hitPaintingRoot && !worldSpace)
            {
                XEngine.Vector.Float4x4 m = cachedTransform.LocalToWorldMatrix;
                XEngine.Vector.Float3 p0 = XEngine.Vector.Float4x4.TransformPoint(XEngine.Vector.Float3.Zero, m);
                XEngine.Vector.Float3 px = XEngine.Vector.Float4x4.TransformPoint(XEngine.Vector.Float3.UnitX, m) - p0;
                XEngine.Vector.Float3 py = XEngine.Vector.Float4x4.TransformPoint(XEngine.Vector.Float3.UnitY, m) - p0;
                ox = p0.X;
                oy = p0.Y;
                sx = px.X;
                sy = py.Y;
                if (MathF.Abs(px.Y) > 1e-3f || MathF.Abs(py.X) > 1e-3f)
                    axisAligned = false;
            }

            float absSx = MathF.Abs(sx);
            float absSy = MathF.Abs(sy);
            bool nonUniform = MathF.Abs(absSx - absSy) > 0.01f * MathF.Max(1f, MathF.Max(absSx, absSy));
            bool flipped = sx < 0f || sy < 0f;

            if (!reachedStage && !hitPaintingRoot && !worldSpace)
            {
                float csf = MathF.Max(0.01f, FairyRuntimeSettings.contentScaleFactor);
                absSx *= csf;
                absSy *= csf;
            }

            effectiveScale = MathF.Max(0.01f, MathF.Max(absSx, absSy));
            worldOriginX = ox;
            worldOriginY = oy;
            forceSdf = worldSpace || !axisAligned || nonUniform || flipped;
        }

        public int SetTypingEffectPos(int pos)
        {
            _typingEffectPos = pos;
            graphics!.SetMeshDirty();
            Redraw();
            pos = _typingEffectPos;
            _typingEffectPos = -1;
            return pos;
        }

        public bool HasCharacter(char ch)
        {
            if (_font == null)
                ApplyFormat();
            return _font != null && _font.HasCharacter(ch);
        }

        public void GetLinesShape(int startLine, float startCharX, int endLine, float endCharX,
            bool clipped, List<Rect> resultRects)
        {
            if (_lines.Count == 0)
                return;

            startLine = Mathf.Clamp(startLine, 0, _lines.Count - 1);
            endLine = Mathf.Clamp(endLine, 0, _lines.Count - 1);

            LineInfo line1 = _lines[startLine];
            LineInfo line2 = _lines[endLine];
            bool leftAlign = _textFormat.align == AlignType.Left;
            if (startLine == endLine)
            {
                Rect r = Rect.MinMaxRect(startCharX, line1.y, endCharX, line1.y + line1.height);
                resultRects.Add(clipped ? ToolSet.Intersection(ref r, ref _contentRect) : r);
            }
            else if (startLine == endLine - 1)
            {
                Rect r = Rect.MinMaxRect(startCharX, line1.y, leftAlign ? (GUTTER_X + line1.width) : _contentRect.xMax, line1.y + line1.height);
                resultRects.Add(clipped ? ToolSet.Intersection(ref r, ref _contentRect) : r);
                r = Rect.MinMaxRect(GUTTER_X, line1.y + line1.height, endCharX, line2.y + line2.height);
                resultRects.Add(clipped ? ToolSet.Intersection(ref r, ref _contentRect) : r);
            }
            else
            {
                Rect r = Rect.MinMaxRect(startCharX, line1.y, leftAlign ? (GUTTER_X + line1.width) : _contentRect.xMax, line1.y + line1.height);
                resultRects.Add(clipped ? ToolSet.Intersection(ref r, ref _contentRect) : r);
                for (int i = startLine + 1; i < endLine; i++)
                {
                    LineInfo line = _lines[i];
                    r = Rect.MinMaxRect(GUTTER_X, r.yMax, leftAlign ? (GUTTER_X + line.width) : _contentRect.xMax, line.y + line.height);
                    resultRects.Add(clipped ? ToolSet.Intersection(ref r, ref _contentRect) : r);
                }
                r = Rect.MinMaxRect(GUTTER_X, r.yMax, endCharX, line2.y + line2.height);
                resultRects.Add(clipped ? ToolSet.Intersection(ref r, ref _contentRect) : r);
            }
        }

        protected override void OnSizeChanged()
        {
            if ((_flags & Flags.UpdatingSize) == 0)
            {
                if (_autoSize == AutoSizeType.Shrink || _autoSize == AutoSizeType.Ellipsis || (_wordWrap && (_flags & Flags.WidthChanged) != 0))
                    _textChanged = true;
                else if (_autoSize != AutoSizeType.None)
                    graphics!.SetMeshDirty();

                if (_verticalAlign != VertAlignType.Top)
                    ApplyVertAlign();
            }

            base.OnSizeChanged();
        }

        public override void EnsureSizeCorrect()
        {
            if (_textChanged && _autoSize != AutoSizeType.None)
                BuildLines();
        }

        public override void Update(UpdateContext context)
        {
            if (_richTextField == null)
                Redraw();

            base.Update(context);
        }

        private void RequestText()
        {
            if (!_html)
            {
                _font!.PrepareCharacters(_parsedText, _textFormat, _fontSizeScale);
                if (_autoSize == AutoSizeType.Ellipsis)
                    _font.PrepareCharacters("…", _textFormat, _fontSizeScale);
            }
            else
            {
                int count = _elements.Count;
                for (int i = 0; i < count; i++)
                {
                    HtmlElement element = _elements[i];
                    if (element.type == HtmlElementType.Text)
                    {
                        _font!.SetFormat(element.format, _fontSizeScale);
                        _font.PrepareCharacters(element.text, element.format, _fontSizeScale);
                        if (_autoSize == AutoSizeType.Ellipsis)
                            _font.PrepareCharacters("…", element.format, _fontSizeScale);
                    }
                }
            }
        }

        private void BuildLines()
        {
            if (_font == null)
            {
                string fontName = string.IsNullOrEmpty(_textFormat.font)
                    ? FairyRuntimeSettings.defaultFont
                    : _textFormat.font;
                _font = FontManager.GetFont(fontName);
                _fontVersion = _font.version;
                graphics!.SetShaderAndTexture(_font.shader, _font.mainTexture);
            }

            _textChanged = false;
            graphics!.SetMeshDirty();
            ComputeEffectiveRenderContext(out float effScale, out float originX, out float originY, out bool forceSdf);
            _renderScale = effScale;
            _renderWorldOriginX = originX;
            _renderWorldOriginY = originY;
            _renderForceSdf = forceSdf;
            if (_font is DynamicFont df)
                df.SetRenderContext(effScale, originX, originY, forceSdf);
            _fontSizeScale = 1f;
            _ellipsisCharIndex = -1;

            Cleanup();

            if (_text.Length == 0)
            {
                LineInfo emptyLine = LineInfo.Borrow();
                emptyLine.width = 0f;
                emptyLine.height = _font.GetLineHeight(_textFormat.size);
                emptyLine.charIndex = emptyLine.charCount = 0;
                emptyLine.y = emptyLine.y2 = GUTTER_Y;
                _lines.Add(emptyLine);

                _textWidth = _textHeight = 0f;
            }
            else
            {
                ParseText();

                _font.Prepare(_textFormat);

                BuildLines2();

                if (_font.BuildGraphics(graphics))
                    InvalidateBatchingState();

                if (_autoSize == AutoSizeType.Shrink)
                    DoShrink();
            }

            if (_autoSize == AutoSizeType.Both)
            {
                _flags |= Flags.UpdatingSize;
                if (_richTextField != null)
                {
                    if (_input)
                    {
                        float w = Mathf.Max(_textFormat.size, _textWidth);
                        float h = Mathf.Max(_font.GetLineHeight(_textFormat.size) + GUTTER_Y * 2, _textHeight);
                        _richTextField.SetSize(w, h);
                    }
                    else
                    {
                        _richTextField.SetSize(_textWidth, _textHeight);
                    }
                }
                else
                {
                    SetSize(_textWidth, _textHeight);
                }
                InvalidateBatchingState();
                _flags &= ~Flags.UpdatingSize;
            }
            else if (_autoSize == AutoSizeType.Height)
            {
                _flags |= Flags.UpdatingSize;
                if (_richTextField != null)
                {
                    if (_input)
                        _richTextField.height = Mathf.Max(_font.GetLineHeight(_textFormat.size) + GUTTER_Y * 2, _textHeight);
                    else
                        _richTextField.height = _textHeight;
                }
                else
                {
                    height = _textHeight;
                }
                InvalidateBatchingState();
                _flags &= ~Flags.UpdatingSize;
            }

            _yOffset = 0f;
            ApplyVertAlign();
        }

        private void ParseText()
        {
            _textDirection = RTLSupport.DetectTextDirection(_text);

            if (_html)
            {
                HtmlParser.inst.Parse(_text, _textFormat, _elements,
                    _richTextField != null ? _richTextField.htmlParseOptions : null);
                _parsedText = string.Empty;
            }
            else
            {
                _parsedText = _text;
            }

            int elementCount = _elements.Count;
            if (elementCount == 0)
            {
                if (_textDirection != RTLSupport.DirectionType.UNKNOW)
                    _parsedText = RTLSupport.DoMapping(_parsedText);

                bool flag = _input || (_richTextField != null && _richTextField.emojies != null);
                if (!flag)
                {
                    int cnt = _parsedText.Length;
                    for (int i = 0; i < cnt; i++)
                    {
                        char ch = _parsedText[i];
                        if (ch == '\r' || char.IsHighSurrogate(ch))
                        {
                            flag = true;
                            break;
                        }
                    }
                }

                if (flag)
                {
                    StringBuilder buffer = new StringBuilder();
                    ParseText(buffer, _parsedText, -1);
                    _parsedText = buffer.ToString();
                }
            }
            else
            {
                StringBuilder buffer = new StringBuilder();
                int i = 0;
                while (i < elementCount)
                {
                    HtmlElement element = _elements[i];
                    element.charIndex = buffer.Length;
                    if (element.type == HtmlElementType.Text)
                    {
                        if (_textDirection != RTLSupport.DirectionType.UNKNOW)
                            element.text = RTLSupport.DoMapping(element.text);

                        i = ParseText(buffer, element.text, i);
                        elementCount = _elements.Count;
                    }
                    else if (element.isEntity)
                    {
                        buffer.Append(' ');
                    }
                    i++;
                }
                _parsedText = buffer.ToString();
                _textDirection = RTLSupport.DetectTextDirection(_parsedText);
            }
        }

        private void BuildLines2()
        {
            float letterSpacing = _textFormat.letterSpacing * _fontSizeScale;
            float lineSpacing = (_textFormat.lineSpacing - 1) * _fontSizeScale;
            float rectWidth = _contentRect.width - GUTTER_X * 2;
            float rectHeight = _contentRect.height > 0 ? Mathf.Max(_contentRect.height, _font!.GetLineHeight(_textFormat.size)) : 0f;
            float glyphWidth = 0f, glyphHeight = 0f, baseline = 0f;
            short wordLen = 0;
            bool wordPossible = false;
            float posx = 0f;
            bool checkEdge = _autoSize == AutoSizeType.Ellipsis;
            bool hasLine = _textFormat.underline || _textFormat.strikethrough;

            TextFormat format = _textFormat;
            _font!.SetFormat(format, _fontSizeScale);
            bool wrap = _wordWrap && !_singleLine;
            if (_maxWidth > 0)
            {
                wrap = true;
                rectWidth = _maxWidth - GUTTER_X * 2;
            }
            _textWidth = _textHeight = 0f;

            RequestText();

            int elementCount = _elements.Count;
            int elementIndex = 0;
            HtmlElement? element = elementCount > 0 ? _elements[0] : null;
            int textLength = _parsedText.Length;

            LineInfo line = LineInfo.Borrow();
            _lines.Add(line);
            line.y = line.y2 = GUTTER_Y;
            sLineChars.Clear();

            for (int charIndex = 0; charIndex < textLength; charIndex++)
            {
                char ch = _parsedText[charIndex];
                glyphWidth = glyphHeight = baseline = 0f;

                while (element != null && element.charIndex == charIndex)
                {
                    if (element.type == HtmlElementType.Text)
                    {
                        format = element.format;
                        _font.SetFormat(format, _fontSizeScale);
                        if (format.underline || format.strikethrough)
                            hasLine = true;
                    }
                    else
                    {
                        if (element.type == HtmlElementType.Link)
                            hasLine = true;

                        IHtmlObject? htmlObject = element.htmlObject;
                        if (_richTextField != null && htmlObject == null)
                        {
                            element.space = (int)(rectWidth - line.width - 4);
                            htmlObject = _richTextField.htmlPageContext.CreateObject(_richTextField, element);
                            element.htmlObject = htmlObject;
                        }
                        if (htmlObject != null)
                        {
                            glyphWidth = htmlObject.width + 2f;
                            glyphHeight = htmlObject.height;
                            baseline = glyphHeight * IMAGE_BASELINE;
                        }

                        if (element.isEntity)
                            ch = '\0';
                    }

                    elementIndex++;
                    element = elementIndex < elementCount ? _elements[elementIndex] : null;
                }

                if (ch == '\0' || ch == '\n')
                {
                    wordPossible = false;
                }
                else if (_font.GetGlyph(ch == '\t' ? ' ' : ch, out glyphWidth, out glyphHeight, out baseline))
                {
                    if (ch == '\t')
                        glyphWidth *= 4f;

                    if (wordPossible)
                    {
                        if (char.IsWhiteSpace(ch))
                        {
                            wordLen = 0;
                        }
                        else if ((ch >= 'a' && ch <= 'z') || (ch >= 'A' && ch <= 'Z')
                            || (ch >= '0' && ch <= '9')
                            || ch == '.' || ch == '"' || ch == '\''
                            || format.specialStyle == TextFormat.SpecialStyle.Subscript
                            || format.specialStyle == TextFormat.SpecialStyle.Superscript
                            || (_textDirection != RTLSupport.DirectionType.UNKNOW && RTLSupport.IsArabicLetter(ch)))
                        {
                            wordLen++;
                        }
                        else
                        {
                            wordPossible = false;
                        }
                    }
                    else if (char.IsWhiteSpace(ch))
                    {
                        wordLen = 0;
                        wordPossible = true;
                    }
                    else if (format.specialStyle == TextFormat.SpecialStyle.Subscript
                        || format.specialStyle == TextFormat.SpecialStyle.Superscript)
                    {
                        if (sLineChars.Count > 0)
                        {
                            wordLen = 2;
                            wordPossible = true;
                        }
                    }
                    else
                    {
                        wordPossible = false;
                    }
                }
                else
                {
                    wordPossible = false;
                }

                sLineChars.Add(new LineCharInfo { width = glyphWidth, height = glyphHeight, baseline = baseline });
                if (glyphWidth != 0f)
                {
                    if (posx != 0f)
                        posx += letterSpacing;
                    posx += glyphWidth;
                }

                if (ch == '\n' && !_singleLine)
                {
                    UpdateLineInfo(line, letterSpacing, sLineChars.Count);

                    LineInfo newLine = LineInfo.Borrow();
                    _lines.Add(newLine);
                    newLine.y = line.y + (line.height + lineSpacing);
                    if (newLine.y < GUTTER_Y)
                        newLine.y = GUTTER_Y;
                    newLine.y2 = newLine.y;
                    newLine.charIndex = line.charIndex + line.charCount;

                    if (checkEdge && line.y + line.height < rectHeight)
                        _ellipsisCharIndex = line.charIndex + Math.Max(0, line.charCount - ELLIPSIS_LENGTH);

                    sLineChars.Clear();
                    wordPossible = false;
                    posx = 0f;
                    line = newLine;
                }
                else if (posx > rectWidth)
                {
                    if (wrap)
                    {
                        int lineCharCount = sLineChars.Count;
                        int toMoveChars;

                        if (wordPossible && wordLen < 20 && lineCharCount > 2)
                        {
                            toMoveChars = wordLen;
                            UpdateLineInfo(line, letterSpacing, lineCharCount - (toMoveChars + 1));
                            line.charCount++;
                        }
                        else
                        {
                            toMoveChars = lineCharCount > 1 ? 1 : 0;
                            UpdateLineInfo(line, letterSpacing, lineCharCount - toMoveChars);
                        }

                        LineInfo newLine = LineInfo.Borrow();
                        _lines.Add(newLine);
                        newLine.y = line.y + (line.height + lineSpacing);
                        if (newLine.y < GUTTER_Y)
                            newLine.y = GUTTER_Y;
                        newLine.y2 = newLine.y;
                        newLine.charIndex = line.charIndex + line.charCount;

                        posx = 0f;
                        if (toMoveChars != 0)
                        {
                            for (int i = line.charCount; i < lineCharCount; i++)
                            {
                                LineCharInfo ci = sLineChars[i];
                                if (posx != 0f)
                                    posx += letterSpacing;
                                posx += ci.width;
                            }

                            sLineChars.RemoveRange(0, line.charCount);
                        }
                        else
                        {
                            sLineChars.Clear();
                        }

                        if (checkEdge && line.y + line.height < rectHeight)
                            _ellipsisCharIndex = line.charIndex + Math.Max(0, line.charCount - ELLIPSIS_LENGTH);

                        wordPossible = false;
                        line = newLine;
                    }
                    else if (checkEdge && _ellipsisCharIndex == -1)
                    {
                        _ellipsisCharIndex = line.charIndex + Math.Max(0, sLineChars.Count - ELLIPSIS_LENGTH - 1);
                    }
                }
            }

            UpdateLineInfo(line, letterSpacing, sLineChars.Count);

            if (_textWidth > 0f)
                _textWidth += GUTTER_X * 2;
            _textHeight = line.y + line.height + GUTTER_Y;

            if (checkEdge && _textWidth <= _contentRect.width && _textHeight <= _contentRect.height + GUTTER_Y)
                _ellipsisCharIndex = -1;

            if (checkEdge)
                _font.GetGlyph('…', out glyphWidth, out glyphHeight, out baseline);
            if (hasLine)
                _font.GetGlyph('_', out glyphWidth, out glyphHeight, out baseline);

            _textWidth = Mathf.RoundToInt(_textWidth);
            _textHeight = Mathf.RoundToInt(_textHeight);
        }

        private void UpdateLineInfo(LineInfo line, float letterSpacing, int cnt)
        {
            for (int i = 0; i < cnt; i++)
            {
                LineCharInfo ci = sLineChars[i];
                if (ci.baseline > line.baseline)
                {
                    line.height += (ci.baseline - line.baseline);
                    line.baseline = ci.baseline;
                }

                if (ci.height - ci.baseline > line.height - line.baseline)
                    line.height += (ci.height - ci.baseline - (line.height - line.baseline));

                if (ci.width > 0f)
                {
                    if (line.width != 0f)
                        line.width += letterSpacing;
                    line.width += ci.width;
                }
            }

            if (line.height == 0f)
            {
                if (_lines.Count == 1)
                    line.height = _textFormat.size;
                else
                    line.height = _lines[_lines.Count - 2].height;
            }

            if (line.width > _textWidth)
                _textWidth = line.width;

            line.charCount = (short)cnt;
        }

        private void DoShrink()
        {
            if (_contentRect.width <= 0f || _textFormat.size <= 0)
                return;

            if (_lines.Count > 1 && _contentRect.height > 0f && _textHeight > _contentRect.height)
            {
                int low = 0;
                int high = _textFormat.size;

                _fontSizeScale = Mathf.Sqrt(_contentRect.height / _textHeight);
                int cur = Mathf.FloorToInt(_fontSizeScale * _textFormat.size);

                while (true)
                {
                    LineInfo.Return(_lines);
                    BuildLines2();

                    if (_textWidth > _contentRect.width || _textHeight > _contentRect.height)
                        high = cur;
                    else
                        low = cur;

                    if (high - low > 1 || (high != low && cur == high))
                    {
                        cur = low + (high - low) / 2;
                        _fontSizeScale = (float)cur / _textFormat.size;
                    }
                    else
                    {
                        break;
                    }
                }
            }
            else if (_textWidth > _contentRect.width)
            {
                _fontSizeScale = _contentRect.width / _textWidth;

                LineInfo.Return(_lines);
                BuildLines2();

                if (_textWidth > _contentRect.width)
                {
                    int size = Mathf.FloorToInt(_textFormat.size * _fontSizeScale) - 1;
                    if (size < 1)
                        size = 1;
                    _fontSizeScale = (float)size / _textFormat.size;

                    LineInfo.Return(_lines);
                    BuildLines2();
                }
            }
        }

        private int ParseText(StringBuilder buffer, string source, int elementIndex)
        {
            int textLength = source.Length;
            int j = 0;
            int appendPos = 0;
            bool hasEmojies = _richTextField != null && _richTextField.emojies != null;
            while (j < textLength)
            {
                char ch = source[j];
                if (ch == '\r')
                {
                    buffer.Append(source, appendPos, j - appendPos);
                    if (j != textLength - 1 && source[j + 1] == '\n')
                        j++;
                    appendPos = j + 1;
                    buffer.Append('\n');
                }
                else
                {
                    bool highSurrogate = char.IsHighSurrogate(ch) && j + 1 < textLength;
                    if (hasEmojies)
                    {
                        uint emojiKey = highSurrogate
                            ? ((uint)source[j + 1] & 0x03FF) + ((((uint)ch & 0x03FF) + 0x40) << 10)
                            : ch;

                        if (_richTextField!.emojies!.TryGetValue(emojiKey, out Emoji? emoji))
                        {
                            HtmlElement imageElement = HtmlElement.GetElement(HtmlElementType.Image);
                            imageElement.Set("src", emoji.url);
                            if (emoji.width != 0)
                                imageElement.Set("width", emoji.width);
                            if (emoji.height != 0)
                                imageElement.Set("height", emoji.height);
                            imageElement.text = highSurrogate ? source.Substring(j, 2) : source.Substring(j, 1);
                            imageElement.format.align = _textFormat.align;
                            _elements.Insert(++elementIndex, imageElement);

                            buffer.Append(source, appendPos, j - appendPos);
                            appendPos = j;
                            imageElement.charIndex = buffer.Length;
                        }
                    }

                    if (highSurrogate)
                    {
                        buffer.Append(source, appendPos, j - appendPos);
                        appendPos = j + 2;
                        j++;
                        buffer.Append(' ');
                    }
                }
                j++;
            }
            if (appendPos < textLength)
                buffer.Append(source, appendPos, j - appendPos);

            return elementIndex;
        }

        public void OnPopulateMesh(VertexBuffer vb)
        {
            if (_font == null)
                return;

            if ((_textWidth == 0f && _lines.Count == 1) || _typingEffectPos == 0)
            {
                if (_charPositions != null)
                {
                    _charPositions.Clear();
                    _charPositions.Add(new CharPosition());
                }

                _richTextField?.RefreshObjects();

                if (_typingEffectPos >= 0 && _textWidth == 0f && _lines.Count == 1)
                    _typingEffectPos = -1;

                return;
            }

            float letterSpacing = _textFormat.letterSpacing * _fontSizeScale;
            TextFormat format = _textFormat;
            ComputeEffectiveRenderContext(out float effScale, out float originX, out float originY, out bool forceSdf);
            _renderScale = effScale;
            _renderWorldOriginX = originX;
            _renderWorldOriginY = originY;
            _renderForceSdf = forceSdf;
            if (_font is DynamicFont df)
                df.SetRenderContext(effScale, originX, originY, forceSdf);
            _font.SetFormat(format, _fontSizeScale);
            _font.StartDraw(graphics!);

            float rectWidth = _contentRect.width > 0f ? (_contentRect.width - GUTTER_X * 2) : 0f;
            float rectHeight = _contentRect.height > 0f ? Mathf.Max(_contentRect.height, _font.GetLineHeight(format.size)) : 0f;

            _charPositions?.Clear();

            HtmlLink? currentLink = null;
            float linkStartX = 0f;
            int linkStartLine = 0;

            float posx = 0f;
            float indent_x;
            bool clipping = !_input && (_autoSize == AutoSizeType.None || _autoSize == AutoSizeType.Ellipsis);
            bool lineClipped;
            AlignType lineAlign;
            float glyphWidth, glyphHeight, baseline;
            int charCount = 0;
            float underlineStart;
            float strikethroughStart;
            int minFontSize;
            int maxFontSize;
            string? rtlLine = null;

            int elementIndex = 0;
            int elementCount = _elements.Count;
            HtmlElement? element = elementCount > 0 ? _elements[0] : null;

            int lineCount = _lines.Count;
            for (int i = 0; i < lineCount; ++i)
            {
                LineInfo line = _lines[i];
                if (line.charCount == 0)
                    continue;

                lineClipped = clipping && i != 0 && rectHeight > 0f && line.y + line.height > rectHeight;
                lineAlign = (element != null && element.charIndex == line.charIndex) ? element.format.align : format.align;

                if (_textDirection == RTLSupport.DirectionType.RTL)
                {
                    if (lineAlign == AlignType.Center)
                        indent_x = (int)((rectWidth + line.width) / 2f);
                    else if (lineAlign == AlignType.Right)
                        indent_x = rectWidth;
                    else
                        indent_x = line.width + GUTTER_X * 2;

                    if (indent_x > rectWidth && rectWidth > 0f)
                        indent_x = rectWidth;

                    posx = indent_x - GUTTER_X;
                }
                else
                {
                    if (lineAlign == AlignType.Center)
                        indent_x = (int)((rectWidth - line.width) / 2f);
                    else if (lineAlign == AlignType.Right)
                        indent_x = rectWidth - line.width;
                    else
                        indent_x = 0f;

                    if (indent_x < 0f)
                        indent_x = 0f;

                    posx = GUTTER_X + indent_x;
                }

                int lineCharCount = line.charCount;
                underlineStart = posx;
                strikethroughStart = posx;
                minFontSize = maxFontSize = format.size;

                if (_textDirection != RTLSupport.DirectionType.UNKNOW)
                {
                    rtlLine = _parsedText.Substring(line.charIndex, lineCharCount);
                    rtlLine = _textDirection == RTLSupport.DirectionType.RTL
                        ? RTLSupport.ConvertLineR(rtlLine)
                        : RTLSupport.ConvertLineL(rtlLine);
                    lineCharCount = rtlLine.Length;
                }
                else
                {
                    rtlLine = null;
                }

                for (int j = 0; j < lineCharCount; j++)
                {
                    int charIndex = line.charIndex + j;
                    char ch = rtlLine != null ? rtlLine[j] : _parsedText[charIndex];
                    bool isEllipsis = charIndex == _ellipsisCharIndex;

                    while (element != null && charIndex == element.charIndex)
                    {
                        if (element.type == HtmlElementType.Text)
                        {
                            if (format.underline != element.format.underline)
                            {
                                if (format.underline)
                                {
                                    if (!lineClipped)
                                    {
                                        float lineWidth = _textDirection == RTLSupport.DirectionType.UNKNOW
                                            ? (clipping ? Mathf.Clamp(posx, GUTTER_X, GUTTER_X + rectWidth) : posx) - underlineStart
                                            : underlineStart - (clipping ? Mathf.Clamp(posx, GUTTER_X, GUTTER_X + rectWidth) : posx);
                                        if (lineWidth > 0f)
                                            _font.DrawLine(vb, underlineStart < posx ? underlineStart : posx, -(line.y + line.baseline), lineWidth, maxFontSize, 0);
                                    }
                                    maxFontSize = 0;
                                }
                                else
                                {
                                    underlineStart = posx;
                                }
                            }

                            if (format.strikethrough != element.format.strikethrough)
                            {
                                if (format.strikethrough)
                                {
                                    if (!lineClipped)
                                    {
                                        float lineWidth = _textDirection == RTLSupport.DirectionType.UNKNOW
                                            ? (clipping ? Mathf.Clamp(posx, GUTTER_X, GUTTER_X + rectWidth) : posx) - strikethroughStart
                                            : strikethroughStart - (clipping ? Mathf.Clamp(posx, GUTTER_X, GUTTER_X + rectWidth) : posx);
                                        if (lineWidth > 0f)
                                            _font.DrawLine(vb, strikethroughStart < posx ? strikethroughStart : posx, -(line.y + line.baseline), lineWidth, minFontSize, 1);
                                    }
                                    minFontSize = int.MaxValue;
                                }
                                else
                                {
                                    strikethroughStart = posx;
                                }
                            }

                            format = element.format;
                            minFontSize = Math.Min(minFontSize, format.size);
                            maxFontSize = Math.Max(maxFontSize, format.size);
                            _font.SetFormat(format, _fontSizeScale);
                        }
                        else if (element.type == HtmlElementType.Link)
                        {
                            currentLink = element.htmlObject as HtmlLink;
                            if (currentLink != null)
                            {
                                element.position = Vector2.zero;
                                currentLink.SetPosition(0f, 0f);
                                linkStartX = posx;
                                linkStartLine = i;
                            }
                        }
                        else if (element.type == HtmlElementType.LinkEnd)
                        {
                            if (currentLink != null)
                            {
                                currentLink.SetArea(linkStartLine, linkStartX, i, posx);
                                currentLink = null;
                            }
                        }
                        else
                        {
                            IHtmlObject? htmlObj = element.htmlObject;
                            if (htmlObj != null)
                            {
                                if (_textDirection == RTLSupport.DirectionType.RTL)
                                    posx -= htmlObj.width - 2f;

                                if (_typingEffectPos > 0 && charCount == _typingEffectPos)
                                    goto out_loop;

                                if (_charPositions != null)
                                {
                                    _charPositions.Add(new CharPosition
                                    {
                                        lineIndex = (short)i,
                                        charIndex = charCount,
                                        offsetX = posx,
                                        width = (short)htmlObj.width
                                    });
                                }
                                charCount++;

                                if (isEllipsis || lineClipped || (clipping && (posx < GUTTER_X || (posx > GUTTER_X && posx + htmlObj.width > _contentRect.width - GUTTER_X))))
                                    element.status |= 1;
                                else
                                    element.status &= 254;
                                element.status &= 253;

                                element.position = new Vector2(posx + 1f, line.y + line.baseline - htmlObj.height * IMAGE_BASELINE);
                                htmlObj.SetPosition(element.position.x, element.position.y);

                                if (_textDirection == RTLSupport.DirectionType.RTL)
                                    posx -= letterSpacing;
                                else
                                    posx += htmlObj.width + letterSpacing + 2f;
                            }
                        }

                        if (element.isEntity)
                            ch = '\0';

                        elementIndex++;
                        element = elementIndex < elementCount ? _elements[elementIndex] : null;
                    }

                    if (isEllipsis)
                        ch = '…';
                    else if (ch == '\0')
                        continue;

                    if (_font.GetGlyph(ch == '\t' ? ' ' : ch, out glyphWidth, out glyphHeight, out baseline))
                    {
                        if (ch == '\t')
                            glyphWidth *= 4f;

                        if (!isEllipsis)
                        {
                            if (_textDirection == RTLSupport.DirectionType.RTL)
                            {
                                if (lineClipped || (clipping && rectWidth > 0f && (rectWidth < 7f || posx != (indent_x - GUTTER_X)) && posx < GUTTER_X - 0.5f))
                                {
                                    posx -= (letterSpacing + glyphWidth);
                                    continue;
                                }

                                posx -= glyphWidth;
                            }
                            else
                            {
                                if (lineClipped || (clipping && rectWidth > 0f && (rectWidth < 7f || posx != (GUTTER_X + indent_x)) && posx + glyphWidth > _contentRect.width - GUTTER_X + 0.5f))
                                {
                                    posx += letterSpacing + glyphWidth;
                                    continue;
                                }
                            }
                        }

                        if (_typingEffectPos > 0 && charCount == _typingEffectPos)
                        {
                            if (char.IsWhiteSpace(ch))
                                _typingEffectPos++;
                            else
                                goto out_loop;
                        }

                        if (_charPositions != null)
                        {
                            _charPositions.Add(new CharPosition
                            {
                                lineIndex = (short)i,
                                charIndex = charCount,
                                offsetX = posx,
                                width = (short)glyphWidth
                            });
                        }
                        charCount++;

                        _font.DrawGlyph(vb, posx, -(line.y + line.baseline));

                        if (_textDirection == RTLSupport.DirectionType.RTL)
                            posx -= letterSpacing;
                        else
                            posx += letterSpacing + glyphWidth;
                    }
                    else
                    {
                        if (_typingEffectPos > 0 && charCount == _typingEffectPos)
                            _typingEffectPos++;

                        if (_charPositions != null)
                        {
                            _charPositions.Add(new CharPosition
                            {
                                lineIndex = (short)i,
                                charIndex = charCount,
                                offsetX = posx
                            });
                        }
                        charCount++;

                        if (_textDirection == RTLSupport.DirectionType.RTL)
                            posx -= letterSpacing;
                        else
                            posx += letterSpacing;
                    }

                    if (isEllipsis)
                        lineClipped = true;
                }

                if (!lineClipped)
                {
                    if (format.underline)
                    {
                        float lineWidth = _textDirection == RTLSupport.DirectionType.UNKNOW
                            ? (clipping && rectWidth > 0f ? Mathf.Clamp(posx, GUTTER_X, GUTTER_X + rectWidth) : posx) - underlineStart
                            : underlineStart - (clipping && rectWidth > 0f ? Mathf.Clamp(posx, GUTTER_X, GUTTER_X + rectWidth) : posx);
                        if (lineWidth > 0f)
                            _font.DrawLine(vb, underlineStart < posx ? underlineStart : posx, -(line.y + line.baseline), lineWidth, maxFontSize, 0);
                    }

                    if (format.strikethrough)
                    {
                        float lineWidth = _textDirection == RTLSupport.DirectionType.UNKNOW
                            ? (clipping && rectWidth > 0f ? Mathf.Clamp(posx, GUTTER_X, GUTTER_X + rectWidth) : posx) - strikethroughStart
                            : strikethroughStart - (clipping && rectWidth > 0f ? Mathf.Clamp(posx, GUTTER_X, GUTTER_X + rectWidth) : posx);
                        if (lineWidth > 0f)
                            _font.DrawLine(vb, strikethroughStart < posx ? strikethroughStart : posx, -(line.y + line.baseline), lineWidth, minFontSize, 1);
                    }
                }
            }

            if (element != null && element.type == HtmlElementType.LinkEnd && currentLink != null)
                currentLink.SetArea(linkStartLine, linkStartX, lineCount - 1, posx);

            if (_charPositions != null)
            {
                _charPositions.Add(new CharPosition
                {
                    lineIndex = (short)(lineCount - 1),
                    charIndex = charCount,
                    offsetX = posx
                });
            }
            charCount++;

        out_loop:

            if (_typingEffectPos > 0)
            {
                if (charCount == _typingEffectPos)
                    _typingEffectPos++;
                else
                    _typingEffectPos = -1;
            }

            vb.CheckMeshLimit();

            if (_font.customOutline)
            {
                if (_textFormat.outline != 0f)
                    vb.GenerateOutline(FairyRuntimeSettings.enhancedTextOutlineEffect ? 8 : 4, _textFormat.outline, _textFormat.outlineColor);
                if (_textFormat.shadowOffset.x != 0f || _textFormat.shadowOffset.y != 0f)
                    vb.GenerateShadow(_textFormat.shadowOffset, _textFormat.shadowColor);
            }

            vb.AddTriangles();
            _richTextField?.RefreshObjects();
        }

        private void Cleanup()
        {
            _richTextField?.CleanupObjects();

            HtmlElement.ReturnElements(_elements);
            LineInfo.Return(_lines);
            _textWidth = 0f;
            _textHeight = 0f;
            _parsedText = string.Empty;
            _textDirection = RTLSupport.DirectionType.UNKNOW;
            _charPositions?.Clear();
        }

        private void ApplyVertAlign()
        {
            float oldOffset = _yOffset;
            if (_autoSize == AutoSizeType.Both || _autoSize == AutoSizeType.Height
                || _verticalAlign == VertAlignType.Top)
            {
                _yOffset = 0f;
            }
            else
            {
                float dh = (_textHeight == 0f && _lines.Count > 0)
                    ? (_contentRect.height - _lines[0].height)
                    : (_contentRect.height - _textHeight);
                if (dh < 0f)
                    dh = 0f;
                _yOffset = _verticalAlign == VertAlignType.Middle ? (int)(dh / 2f) : dh;
            }

            if (oldOffset != _yOffset)
            {
                int cnt = _lines.Count;
                for (int i = 0; i < cnt; i++)
                    _lines[i].y = _lines[i].y2 + _yOffset;

                graphics!.SetMeshDirty();
            }
        }

        public class LineInfo
        {
            public float width;
            public float height;
            public float baseline;
            public int charIndex;
            public short charCount;
            public float y;
            internal float y2;

            private static readonly Stack<LineInfo> pool = new();

            public static LineInfo Borrow()
            {
                if (pool.Count > 0)
                {
                    LineInfo ret = pool.Pop();
                    ret.width = ret.height = ret.baseline = 0f;
                    ret.y = ret.y2 = 0f;
                    ret.charIndex = ret.charCount = 0;
                    return ret;
                }
                return new LineInfo();
            }

            public static void Return(LineInfo value)
            {
                pool.Push(value);
            }

            public static void Return(List<LineInfo> values)
            {
                int cnt = values.Count;
                for (int i = 0; i < cnt; i++)
                    pool.Push(values[i]);
                values.Clear();
            }
        }

        public struct LineCharInfo
        {
            public float width;
            public float height;
            public float baseline;
        }

        public struct CharPosition
        {
            public int charIndex;
            public short lineIndex;
            public float offsetX;
            public short width;
        }
    }
}
