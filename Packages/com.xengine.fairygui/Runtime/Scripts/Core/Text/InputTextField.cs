// This file is part of the FairyGUI package for the XEngine Game Engine.
// Licensed under the MIT License. See the LICENSE file in the project root for details.
// Ported from FairyGUI-unity (MIT License).

using System;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;

using FairyGUI.Utils;

using XEngine.Runtime;

namespace FairyGUI
{
    /// <summary>
    /// Editable text input display object with caret, selection, clipboard, undo/redo history,
    /// and IME/soft-keyboard integration over XEngine <see cref="Input"/>.
    /// </summary>
    public class InputTextField : RichTextField
    {
        public int maxLength { get; set; }
        public bool keyboardInput { get; set; }
        public int keyboardType { get; set; }
        public bool hideInput { get; set; }
        public bool disableIME { get; set; }
        public bool mouseWheelEnabled { get; set; }

        public static Action<InputTextField, string>? onCopy;
        public static Action<InputTextField>? onPaste;
        internal static Action<InputTextField>? onRightClickMenu;

        private string _text;
        private string? _restrict;
        private Regex? _restrictPattern;
        private bool _displayAsPassword;
        private string? _promptText;
        private string? _decodedPromptText;
        private int _border;
        private int _corner;
        private Color _borderColor;
        private Color _backgroundColor;
        private bool _editable;

        private bool _editing;
        private int _caretPosition;
        private int _selectionStart;
        private int _composing;
        private char _highSurrogateChar;
        private string _textBeforeEdit = string.Empty;

        private EventListener? _onChanged;
        private EventListener? _onSubmit;

        private Shape? _caret;
        private SelectionShape? _selectionShape;
        private float _nextBlink;

        private const int GUTTER_X = 2;
        private const int GUTTER_Y = 2;

        public InputTextField()
        {
            gameObject.Name = "InputTextField";

            _text = string.Empty;
            maxLength = 0;
            _editable = true;
            _composing = 0;
            keyboardInput = Stage.keyboardInput;
            _borderColor = Color.black;
            _backgroundColor = Color.clear;
            mouseWheelEnabled = true;
            tabStop = true;
            cursor = "text-ibeam";

            hitArea = new RectHitTest();
            touchChildren = false;

            onFocusIn.Add(__focusIn);
            onFocusOut.AddCapture(__focusOut);
            onKeyDown.Add(__keydown);
            onTouchBegin.AddCapture(__touchBegin);
            onTouchMove.AddCapture(__touchMove);
            onMouseWheel.Add(__mouseWheel);
            onClick.Add(__click);
            onRightClick.Add(__rightClick);
        }

        public EventListener onChanged => _onChanged ??= new EventListener(this, "onChanged");
        public EventListener onSubmit => _onSubmit ??= new EventListener(this, "onSubmit");

        public override string text
        {
            get => _text;
            set
            {
                _text = value ?? string.Empty;
                ClearSelection();
                UpdateText();
            }
        }

        public override TextFormat textFormat
        {
            get => base.textFormat;
            set
            {
                base.textFormat = value;
                if (_editing && _caret != null)
                {
                    _caret.height = textField.textFormat.size;
                    _caret.DrawRect(0, Color.clear, textField.textFormat.color);
                }
            }
        }

        public string? restrict
        {
            get => _restrict;
            set
            {
                _restrict = value;
                _restrictPattern = string.IsNullOrEmpty(_restrict) ? null : new Regex(_restrict);
            }
        }

        public int caretPosition
        {
            get
            {
                textField.Redraw();
                return _caretPosition;
            }
            set => SetSelection(value, 0);
        }

        public int selectionBeginIndex => _selectionStart < _caretPosition ? _selectionStart : _caretPosition;
        public int selectionEndIndex => _selectionStart < _caretPosition ? _caretPosition : _selectionStart;

        public string? promptText
        {
            get => _promptText;
            set
            {
                _promptText = value;
                _decodedPromptText = !string.IsNullOrEmpty(_promptText)
                    ? UBBParser.inst.Parse(XMLUtils.EncodeString(_promptText))
                    : null;
                UpdateText();
            }
        }

        public bool displayAsPassword
        {
            get => _displayAsPassword;
            set
            {
                if (_displayAsPassword != value)
                {
                    _displayAsPassword = value;
                    UpdateText();
                }
            }
        }

        public bool editable
        {
            get => _editable;
            set
            {
                _editable = value;
                if (_caret != null)
                    _caret.visible = _editable;
            }
        }

        public int border
        {
            get => _border;
            set
            {
                _border = value;
                UpdateShape();
            }
        }

        public int corner
        {
            get => _corner;
            set
            {
                _corner = value;
                UpdateShape();
            }
        }

        public Color borderColor
        {
            get => _borderColor;
            set
            {
                _borderColor = value;
                UpdateShape();
            }
        }

        public Color backgroundColor
        {
            get => _backgroundColor;
            set
            {
                _backgroundColor = value;
                UpdateShape();
            }
        }

        private void UpdateShape()
        {
            if (_border > 0 || _backgroundColor.a > 0f)
            {
                CreateGraphics();
                graphics!.enabled = true;
                RoundedRectMesh mesh = graphics.GetMeshFactory<RoundedRectMesh>();
                mesh.lineWidth = _border;
                mesh.lineColor = _borderColor;
                mesh.fillColor = _backgroundColor;
                mesh.topLeftRadius = mesh.topRightRadius = mesh.bottomLeftRadius = mesh.bottomRightRadius = corner;
                graphics.SetMeshDirty();
            }
            else if (graphics != null)
            {
                graphics.enabled = false;
            }
        }

        public void SetSelection(int start, int length)
        {
            if (!_editing)
                Stage.inst.focus = this;

            _selectionStart = Math.Max(0, start);
            _caretPosition = length < 0 ? int.MaxValue : (_selectionStart + length);
            if (!textField.Redraw())
            {
                int cnt = textField.charPositions.Count;
                if (cnt > 0)
                {
                    if (_caretPosition >= cnt)
                        _caretPosition = cnt - 1;
                    if (_selectionStart >= cnt)
                        _selectionStart = cnt - 1;
                    UpdateCaret();
                }
            }
        }

        public void ReplaceSelection(string? value)
        {
            if (keyboardInput && Stage.keyboardInput && Stage.keyboard != null && !Stage.keyboard.supportsCaret)
            {
                text = _text + (value ?? string.Empty);
                OnChanged();
                return;
            }

            if (!_editing)
                Stage.inst.focus = this;

            textField.Redraw();

            int t0, t1;
            if (_selectionStart != _caretPosition)
            {
                if (_selectionStart < _caretPosition)
                {
                    t0 = _selectionStart;
                    t1 = _caretPosition;
                    _caretPosition = _selectionStart;
                }
                else
                {
                    t0 = _caretPosition;
                    t1 = _selectionStart;
                    _selectionStart = _caretPosition;
                }
            }
            else
            {
                if (string.IsNullOrEmpty(value))
                    return;
                t0 = t1 = _caretPosition;
            }

            StringBuilder buffer = new StringBuilder();
            GetPartialText(0, t0, buffer);
            if (!string.IsNullOrEmpty(value))
            {
                value = ValidateInput(value);
                buffer.Append(value);
                _caretPosition += GetTextLength(value);
            }
            GetPartialText(t1 + _composing, -1, buffer);

            string newText = buffer.ToString();
            if (maxLength > 0)
            {
                string newText2 = TruncateText(newText, maxLength);
                if (newText2.Length != newText.Length)
                    _caretPosition += (newText2.Length - newText.Length);
                newText = newText2;
            }

            text = newText;
            OnChanged();
        }

        public void ReplaceText(string? value)
        {
            value ??= string.Empty;
            if (value == _text)
                return;

            value = ValidateInput(value);
            if (maxLength > 0)
                value = TruncateText(value, maxLength);

            _caretPosition = value.Length;
            text = value;
            OnChanged();
        }

        private void GetPartialText(int startIndex, int endIndex, StringBuilder buffer)
        {
            List<HtmlElement> elements = textField.htmlElements;
            int elementCount = elements.Count;
            string tt = _displayAsPassword ? _text : textField.parsedText;
            startIndex = Math.Clamp(startIndex, 0, tt.Length);
            if (endIndex < 0 || endIndex > tt.Length)
                endIndex = tt.Length;
            if (endIndex <= startIndex)
                return;

            int lastIndex = startIndex;
            for (int i = 0; i < elementCount; i++)
            {
                HtmlElement element = elements[i];
                if (element.htmlObject != null && element.text != null)
                {
                    if (element.charIndex >= startIndex && element.charIndex < endIndex)
                    {
                        buffer.Append(tt, lastIndex, element.charIndex - lastIndex);
                        buffer.Append(element.text);
                        lastIndex = element.charIndex + 1;
                    }
                }
            }
            if (lastIndex < endIndex)
                buffer.Append(tt, lastIndex, endIndex - lastIndex);
        }

        private static int GetTextLength(string value)
        {
            int textLen = value.Length;
            int ret = textLen;
            for (int i = 0; i < textLen; i++)
            {
                if (char.IsHighSurrogate(value[i]))
                    ret--;
            }
            return ret;
        }

        private static string TruncateText(string value, int length)
        {
            int textLen = value.Length;
            int len = 0;
            int i = 0;
            while (i < textLen)
            {
                if (len == length)
                    return value.Substring(0, i);

                if (char.IsHighSurrogate(value[i]))
                    i++;
                i++;
                len++;
            }
            return value;
        }

        private string ValidateInput(string source)
        {
            if (_restrictPattern == null)
                return source;

            StringBuilder sb = new StringBuilder();
            Match mc = _restrictPattern.Match(source);
            int lastPos = 0;
            while (mc.Success)
            {
                if (mc.Index != lastPos)
                {
                    for (int i = lastPos; i < mc.Index; i++)
                    {
                        if (source[i] == '\n' || source[i] == '\t')
                            sb.Append(source[i]);
                    }
                }

                string s = mc.Value;
                lastPos = mc.Index + s.Length;
                sb.Append(s);
                mc = mc.NextMatch();
            }
            for (int i = lastPos; i < source.Length; i++)
            {
                if (source[i] == '\n' || source[i] == '\t')
                    sb.Append(source[i]);
            }

            return sb.ToString();
        }

        private void UpdateText()
        {
            if (!_editing && _text.Length == 0 && !string.IsNullOrEmpty(_decodedPromptText))
            {
                textField.htmlText = _decodedPromptText;
                return;
            }

            textField.text = _displayAsPassword ? EncodePasswordText(_text) : _text;

            string comp = compositionString;
            _composing = comp.Length;
            if (_composing > 0)
            {
                StringBuilder buffer = new StringBuilder();
                GetPartialText(0, _caretPosition, buffer);
                buffer.Append(comp);
                GetPartialText(_caretPosition, -1, buffer);
                textField.text = buffer.ToString();
            }
        }

        private static string EncodePasswordText(string value)
        {
            int textLen = value.Length;
            StringBuilder tmp = new StringBuilder(textLen);
            int i = 0;
            while (i < textLen)
            {
                char c = value[i];
                if (c == '\n')
                    tmp.Append(c);
                else
                {
                    if (char.IsHighSurrogate(c))
                        i++;
                    tmp.Append('*');
                }
                i++;
            }
            return tmp.ToString();
        }

        private void ClearSelection()
        {
            if (_selectionStart != _caretPosition)
            {
                _selectionShape?.Clear();
                _selectionStart = _caretPosition;
            }
        }

        public string GetSelection()
        {
            if (_selectionStart == _caretPosition)
                return string.Empty;

            StringBuilder buffer = new StringBuilder();
            if (_selectionStart < _caretPosition)
                GetPartialText(_selectionStart, _caretPosition, buffer);
            else
                GetPartialText(_caretPosition, _selectionStart, buffer);
            return buffer.ToString();
        }

        private void Scroll(int hScroll, int vScroll)
        {
            if (textField.lines.Count == 0)
                return;

            vScroll = Mathf.Clamp(vScroll, 0, textField.lines.Count - 1);
            TextField.LineInfo line = textField.lines[vScroll];
            hScroll = Mathf.Clamp(hScroll, 0, Math.Max(0, line.charCount - 1));

            TextField.CharPosition cp = GetCharPosition(line.charIndex + hScroll);
            Vector2 pt = GetCharLocation(cp);
            MoveContent(new Vector2(GUTTER_X - pt.x, GUTTER_Y - pt.y), false);
        }

        private void AdjustCaret(TextField.CharPosition cp, bool moveSelectionHeader = false)
        {
            _caretPosition = cp.charIndex;
            if (moveSelectionHeader)
                _selectionStart = _caretPosition;
            UpdateCaret();
        }

        private void UpdateCaret(bool forceUpdate = false)
        {
            if (textField.charPositions.Count == 0 || textField.lines.Count == 0)
                return;

            TextField.CharPosition cp = _editing
                ? GetCharPosition(_caretPosition + compositionString.Length)
                : GetCharPosition(_caretPosition);

            Vector2 pos = GetCharLocation(cp);
            TextField.LineInfo line = textField.lines[Math.Clamp(cp.lineIndex, 0, textField.lines.Count - 1)];
            Vector2 offset = pos + textField.xy;

            if (offset.x < textField.textFormat.size)
                offset.x += Mathf.Min(50f, _contentRect.width * 0.5f);
            else if (offset.x > _contentRect.width - GUTTER_X - textField.textFormat.size)
                offset.x -= Mathf.Min(50f, _contentRect.width * 0.5f);

            if (offset.x < GUTTER_X)
                offset.x = GUTTER_X;
            else if (offset.x > _contentRect.width - GUTTER_X)
                offset.x = Mathf.Max(GUTTER_X, _contentRect.width - GUTTER_X);

            if (offset.y < GUTTER_Y)
                offset.y = GUTTER_Y;
            else if (offset.y + line.height >= _contentRect.height - GUTTER_Y)
                offset.y = Mathf.Max(GUTTER_Y, _contentRect.height - line.height - GUTTER_Y);

            MoveContent(offset - pos, forceUpdate);

            if (_editing && _caret != null)
            {
                _caret.position = textField.xy + pos;
                _caret.height = line.height > 0f ? line.height : textField.textFormat.size;

                if (_editable && Input.HasTextInputSupport)
                {
                    int selStart = selectionBeginIndex;
                    int selLen = selectionEndIndex - selStart;
                    Input.SetTextInputState(_text, selStart, selLen);
                }

                _nextBlink = FairyTime.time + 0.5f;
                if (_caret.graphics != null)
                    _caret.graphics.enabled = true;

                UpdateSelection(cp);
            }
        }

        private void MoveContent(Vector2 pos, bool forceUpdate)
        {
            float ox = textField.x;
            float oy = textField.y;
            float nx = pos.x;
            float ny = pos.y;
            float rectWidth = _contentRect.width - 1f;
            if (rectWidth - nx > textField.textWidth)
                nx = rectWidth - textField.textWidth;
            if (_contentRect.height - ny > textField.textHeight)
                ny = _contentRect.height - textField.textHeight;
            if (nx > 0f)
                nx = 0f;
            if (ny > 0f)
                ny = 0f;
            nx = (int)nx;
            ny = (int)ny;

            if (nx != ox || ny != oy || forceUpdate)
            {
                if (_caret != null && _selectionShape != null)
                {
                    _caret.SetXY(nx + _caret.x - ox, ny + _caret.y - oy);
                    _selectionShape.SetXY(nx, ny);
                }
                textField.SetXY(nx, ny);

                List<HtmlElement> elements = textField.htmlElements;
                int count = elements.Count;
                for (int i = 0; i < count; i++)
                {
                    HtmlElement element = elements[i];
                    element.htmlObject?.SetPosition(element.position.x + nx, element.position.y + ny);
                }
            }
        }

        private void UpdateSelection(TextField.CharPosition cp)
        {
            if (_selectionShape == null)
                return;

            if (_selectionStart == _caretPosition)
            {
                _selectionShape.Clear();
                return;
            }

            TextField.CharPosition start;
            if (_editing && compositionString.Length > 0)
            {
                if (_selectionStart < _caretPosition)
                {
                    cp = GetCharPosition(_caretPosition);
                    start = GetCharPosition(_selectionStart);
                }
                else
                {
                    start = GetCharPosition(_selectionStart + compositionString.Length);
                }
            }
            else
            {
                start = GetCharPosition(_selectionStart);
            }

            if (start.charIndex > cp.charIndex)
            {
                TextField.CharPosition tmp = start;
                start = cp;
                cp = tmp;
            }

            Vector2 v1 = GetCharLocation(start);
            Vector2 v2 = GetCharLocation(cp);

            _selectionShape.rects.Clear();
            textField.GetLinesShape(start.lineIndex, v1.x, cp.lineIndex, v2.x, false, _selectionShape.rects);
            _selectionShape.Refresh();
        }

        private TextField.CharPosition GetCharPosition(int caretIndex)
        {
            List<TextField.CharPosition> positions = textField.charPositions;
            if (positions.Count == 0)
                return new TextField.CharPosition();
            if (caretIndex < 0)
                caretIndex = 0;
            else if (caretIndex >= positions.Count)
                caretIndex = positions.Count - 1;
            return positions[caretIndex];
        }

        private TextField.CharPosition GetCharPosition(Vector2 location)
        {
            List<TextField.CharPosition> positions = textField.charPositions;
            if (positions.Count <= 1)
                return positions.Count > 0 ? positions[0] : new TextField.CharPosition();

            location.x -= textField.x;
            location.y -= textField.y;

            List<TextField.LineInfo> lines = textField.lines;
            int len = lines.Count;
            int i;
            for (i = 0; i < len; i++)
            {
                if (lines[i].y + lines[i].height > location.y)
                    break;
            }
            if (i == len)
                i = len - 1;

            int lineIndex = i;
            len = positions.Count;
            int firstInLine = -1;
            for (i = 0; i < len; i++)
            {
                TextField.CharPosition v = positions[i];
                if (v.lineIndex == lineIndex)
                {
                    if (firstInLine == -1)
                        firstInLine = i;
                    if (v.offsetX + v.width * 0.5f > location.x)
                        return v;
                }
                else if (firstInLine != -1)
                {
                    if (i > 0 && i - 1 < textField.parsedText.Length && textField.parsedText[i - 1] == '\n')
                        return positions[i - 1];
                    return v;
                }
            }

            return positions[i - 1];
        }

        private Vector2 GetCharLocation(TextField.CharPosition cp)
        {
            List<TextField.LineInfo> lines = textField.lines;
            TextField.LineInfo line = lines[Math.Clamp(cp.lineIndex, 0, lines.Count - 1)];
            Vector2 pos;
            if (line.charCount == 0 || textField.charPositions.Count == 0)
            {
                pos.x = textField.align == AlignType.Center ? (int)(_contentRect.width / 2f) : GUTTER_X;
            }
            else
            {
                TextField.CharPosition v = textField.charPositions[Math.Min(cp.charIndex, textField.charPositions.Count - 1)];
                pos.x = v.offsetX;
            }
            pos.y = line.y;
            return pos;
        }

        internal override void RefreshObjects()
        {
            base.RefreshObjects();

            if (_editing && _caret != null && _selectionShape != null)
            {
                SetChildIndex(_selectionShape, 0);
                SetChildIndex(_caret, numChildren - 1);
            }

            int cnt = textField.charPositions.Count;
            if (cnt > 0)
            {
                if (_caretPosition >= cnt)
                    _caretPosition = cnt - 1;
                if (_selectionStart >= cnt)
                    _selectionStart = cnt - 1;
            }

            UpdateCaret(true);
        }

        protected void OnChanged()
        {
            DispatchEvent("onChanged", null);
            TextInputHistory.inst.MarkChanged(this);
        }

        protected override void OnSizeChanged()
        {
            base.OnSizeChanged();

            Rect rect = _contentRect;
            rect.x += GUTTER_X;
            rect.y += GUTTER_Y;
            rect.width -= GUTTER_X * 2;
            rect.height -= GUTTER_Y * 2;
            clipRect = rect;
            if (hitArea is RectHitTest rht)
                rht.rect = _contentRect;
        }

        public override void Update(UpdateContext context)
        {
            base.Update(context);

            if (_editing && _caret != null)
            {
                if (_nextBlink < FairyTime.time)
                {
                    _nextBlink = FairyTime.time + 0.5f;
                    if (_caret.graphics != null)
                        _caret.graphics.enabled = !_caret.graphics.enabled;
                }

                CheckComposition();
            }
        }

        public override void Dispose()
        {
            if ((_flags & Flags.Disposed) != 0)
                return;

            _editing = false;
            if (_caret != null)
            {
                _caret.Dispose();
                _caret = null;
            }
            if (_selectionShape != null)
            {
                _selectionShape.Dispose();
                _selectionShape = null;
            }

            base.Dispose();
        }

        private void DoCopy(string value)
        {
            if (onCopy != null)
            {
                onCopy(this, value);
                return;
            }

            Input.Clipboard = value;
        }

        private void DoPaste()
        {
            if (onPaste != null)
            {
                onPaste(this);
                return;
            }

            string value = Input.Clipboard;
            if (!string.IsNullOrEmpty(value))
                ReplaceSelection(value);
        }

        private void CreateCaret()
        {
            _caret = new Shape();
            _caret.gameObject.Name = "Caret";
            _caret.touchable = false;
            _caret._flags |= Flags.SkipBatching;
            _caret.xy = textField.xy;

            _selectionShape = new SelectionShape();
            _selectionShape.gameObject.Name = "Selection";
            _selectionShape.color = FairyRuntimeSettings.inputHighlightColor;
            _selectionShape._flags |= Flags.SkipBatching;
            _selectionShape.touchable = false;
            _selectionShape.xy = textField.xy;
        }

        private void __touchBegin(EventContext context)
        {
            if (!_editing || textField.charPositions.Count <= 1
                || (keyboardInput && Stage.keyboardInput && Stage.keyboard != null && !Stage.keyboard.supportsCaret)
                || context.inputEvent.button != 0)
                return;

            ClearSelection();

            Vector2 v = GlobalToLocal(Stage.inst.touchPosition);
            TextField.CharPosition cp = GetCharPosition(v);
            AdjustCaret(cp, true);
            context.CaptureTouch();
        }

        private void __touchMove(EventContext context)
        {
            if (!_editing)
                return;

            Vector2 v = GlobalToLocal(Stage.inst.touchPosition);
            if (float.IsNaN(v.x))
                return;

            TextField.CharPosition cp = GetCharPosition(v);
            if (cp.charIndex != _caretPosition)
                AdjustCaret(cp);
        }

        private void __mouseWheel(EventContext context)
        {
            if (_editing && mouseWheelEnabled)
            {
                context.StopPropagation();

                TextField.CharPosition cp = GetCharPosition(new Vector2(GUTTER_X, GUTTER_Y));
                int vScroll = cp.lineIndex;
                int hScroll = cp.charIndex - textField.lines[cp.lineIndex].charIndex;
                if (context.inputEvent.mouseWheelDelta < 0f)
                    vScroll--;
                else
                    vScroll++;
                Scroll(hScroll, vScroll);
            }
        }

        private void __focusIn(EventContext context)
        {
            _editing = true;
            _textBeforeEdit = _text;

            if (_caret == null)
                CreateCaret();

            if (!string.IsNullOrEmpty(_promptText))
                UpdateText();

            float scaleFactor = MathF.Max(0.01f, FairyRuntimeSettings.contentScaleFactor);
            float caretSize = (FairyRuntimeSettings.inputCaretSize == 1 && scaleFactor < 1f)
                ? FairyRuntimeSettings.inputCaretSize / scaleFactor
                : FairyRuntimeSettings.inputCaretSize;

            _caret!.SetSize(caretSize, textField.textFormat.size);
            _caret.DrawRect(0, Color.clear, textField.textFormat.color);
            _caret.visible = _editable;
            AddChild(_caret);

            _selectionShape!.Clear();
            AddChildAt(_selectionShape, 0);

            if (!textField.Redraw())
            {
                TextField.CharPosition cp = GetCharPosition(_caretPosition);
                AdjustCaret(cp);
            }

            if (Stage.keyboardInput)
            {
                if (keyboardInput)
                {
                    if (_editable)
                    {
                        Stage.inst.OpenKeyboard(_text, false, !_displayAsPassword && !textField.singleLine,
                            _displayAsPassword, false, null, keyboardType, hideInput);
                    }
                    SetSelection(0, -1);
                }
            }
            else
            {
                if (!disableIME && !_displayAsPassword)
                {
                    Input.SetTextInputOptions((XEngine.Runtime.UI.TouchScreenKeyboardType)keyboardType, _displayAsPassword);
                    Input.SetTextInputState(_text, selectionBeginIndex, selectionEndIndex - selectionBeginIndex);
                    Input.SetTextInputEnabled(true);
                }
                else
                {
                    Input.SetTextInputEnabled(false);
                }

                _composing = 0;

                if (context.data as string == "key")
                    SetSelection(0, -1);

                TextInputHistory.inst.StartRecord(this);
            }
        }

        private void __focusOut(EventContext context)
        {
            if (!_editing)
                return;

            _editing = false;
            if (Stage.keyboardInput)
            {
                if (keyboardInput)
                    Stage.inst.CloseKeyboard();
            }
            else
            {
                Input.SetTextInputEnabled(false);
                TextInputHistory.inst.StopRecord(this);
            }

            if (!string.IsNullOrEmpty(_promptText))
                UpdateText();

            _caret?.RemoveFromParent();
            _selectionShape?.RemoveFromParent();
        }

        private void __keydown(EventContext context)
        {
            if (!_editing)
                return;

            if (HandleKey(context.inputEvent))
                context.StopPropagation();
        }

        internal bool HandleKey(InputEvent evt)
        {
            bool keyCodeHandled = true;
            switch (evt.keyCode)
            {
                case KeyCode.Backspace:
                    if (evt.command)
                    {
                        if (_selectionStart == _caretPosition && _caretPosition < textField.charPositions.Count - 1)
                            _selectionStart = _caretPosition + 1;
                    }
                    else
                    {
                        if (_selectionStart == _caretPosition && _caretPosition > 0)
                            _selectionStart = _caretPosition - 1;
                    }
                    if (_editable)
                        ReplaceSelection(null);
                    break;

                case KeyCode.Delete:
                    if (_selectionStart == _caretPosition && _caretPosition < textField.charPositions.Count - 1)
                        _selectionStart = _caretPosition + 1;
                    if (_editable)
                        ReplaceSelection(null);
                    break;

                case KeyCode.Left:
                    if (!evt.shift)
                        ClearSelection();
                    if (_caretPosition > 0)
                    {
                        if (evt.command)
                        {
                            TextField.CharPosition cp = GetCharPosition(_caretPosition);
                            TextField.LineInfo line = textField.lines[cp.lineIndex];
                            cp = GetCharPosition(new Vector2(int.MinValue, line.y + textField.y));
                            AdjustCaret(cp, !evt.shift);
                        }
                        else
                        {
                            AdjustCaret(GetCharPosition(_caretPosition - 1), !evt.shift);
                        }
                    }
                    break;

                case KeyCode.Right:
                    if (!evt.shift)
                        ClearSelection();
                    if (_caretPosition < textField.charPositions.Count - 1)
                    {
                        if (evt.command)
                        {
                            TextField.CharPosition cp = GetCharPosition(_caretPosition);
                            TextField.LineInfo line = textField.lines[cp.lineIndex];
                            cp = GetCharPosition(new Vector2(int.MaxValue, line.y + textField.y));
                            AdjustCaret(cp, !evt.shift);
                        }
                        else
                        {
                            AdjustCaret(GetCharPosition(_caretPosition + 1), !evt.shift);
                        }
                    }
                    break;

                case KeyCode.Up:
                    if (!evt.shift)
                        ClearSelection();
                    {
                        TextField.CharPosition cp = GetCharPosition(_caretPosition);
                        if (cp.lineIndex > 0)
                        {
                            TextField.LineInfo line = textField.lines[cp.lineIndex - 1];
                            cp = GetCharPosition(new Vector2(_caret?.x ?? 0f, line.y + textField.y));
                            AdjustCaret(cp, !evt.shift);
                        }
                    }
                    break;

                case KeyCode.Down:
                    if (!evt.shift)
                        ClearSelection();
                    {
                        TextField.CharPosition cp = GetCharPosition(_caretPosition);
                        if (cp.lineIndex == textField.lines.Count - 1)
                            cp.charIndex = textField.charPositions.Count - 1;
                        else
                        {
                            TextField.LineInfo line = textField.lines[cp.lineIndex + 1];
                            cp = GetCharPosition(new Vector2(_caret?.x ?? 0f, line.y + textField.y));
                        }
                        AdjustCaret(cp, !evt.shift);
                    }
                    break;

                case KeyCode.PageUp:
                case KeyCode.PageDown:
                    ClearSelection();
                    break;

                case KeyCode.Home:
                    if (!evt.shift)
                        ClearSelection();
                    {
                        TextField.CharPosition cp = GetCharPosition(_caretPosition);
                        TextField.LineInfo line = textField.lines[cp.lineIndex];
                        cp = GetCharPosition(new Vector2(int.MinValue, line.y + textField.y));
                        AdjustCaret(cp, !evt.shift);
                    }
                    break;

                case KeyCode.End:
                    if (!evt.shift)
                        ClearSelection();
                    {
                        TextField.CharPosition cp = GetCharPosition(_caretPosition);
                        TextField.LineInfo line = textField.lines[cp.lineIndex];
                        cp = GetCharPosition(new Vector2(int.MaxValue, line.y + textField.y));
                        AdjustCaret(cp, !evt.shift);
                    }
                    break;

                case KeyCode.A:
                    if (evt.ctrlOrCmd)
                    {
                        _selectionStart = 0;
                        AdjustCaret(GetCharPosition(int.MaxValue));
                    }
                    break;

                case KeyCode.C:
                    if (evt.ctrlOrCmd && !_displayAsPassword)
                    {
                        string s = GetSelection();
                        if (!string.IsNullOrEmpty(s))
                            DoCopy(s);
                    }
                    break;

                case KeyCode.V:
                    if (evt.ctrlOrCmd && _editable)
                        DoPaste();
                    break;

                case KeyCode.X:
                    if (evt.ctrlOrCmd && !_displayAsPassword)
                    {
                        string s = GetSelection();
                        if (!string.IsNullOrEmpty(s))
                        {
                            DoCopy(s);
                            if (_editable)
                                ReplaceSelection(null);
                        }
                    }
                    break;

                case KeyCode.Z:
                    if (evt.ctrlOrCmd && _editable)
                    {
                        if (evt.shift)
                            TextInputHistory.inst.Redo(this);
                        else
                            TextInputHistory.inst.Undo(this);
                    }
                    break;

                case KeyCode.Y:
                    if (evt.ctrlOrCmd && _editable)
                        TextInputHistory.inst.Redo(this);
                    break;

                case KeyCode.Enter:
                case KeyCode.KeypadEnter:
                    if (textField.singleLine)
                    {
                        Stage.inst.focus = parent;
                        DispatchEvent("onSubmit", null);
                        DispatchEvent("onKeyDown", null);
                    }
                    break;

                case KeyCode.Tab:
                    if (textField.singleLine)
                    {
                        Stage.inst.DoKeyNavigate(evt.shift);
                        keyCodeHandled = false;
                    }
                    break;

                case KeyCode.Escape:
                    text = _textBeforeEdit;
                    Stage.inst.focus = parent;
                    break;

                default:
                    keyCodeHandled = !evt.ctrlOrCmd && evt.keyCode != KeyCode.Unknown;
                    break;
            }

            char c = evt.character;
            if (c != '\0')
            {
                if (!evt.ctrlOrCmd)
                    HandleTextInput(c);
                return true;
            }
            return keyCodeHandled;
        }

        internal void HandleTextInput(char c)
        {
            if (c == '\r' || c == 3)
                c = '\n';
            if (c == 25) // Shift+Tab
                c = '\t';
            if (c == 27 || (textField.singleLine && (c == '\n' || c == '\t')))
                return;

            if (_editable)
            {
                if (char.IsHighSurrogate(c))
                {
                    _highSurrogateChar = c;
                    return;
                }

                if (char.IsLowSurrogate(c))
                {
                    ReplaceSelection(char.ConvertFromUtf32(((int)c & 0x03FF) + ((((int)_highSurrogateChar & 0x03FF) + 0x40) << 10)));
                }
                else
                {
                    ReplaceSelection(c.ToString());
                }
            }
        }

        internal void CheckComposition()
        {
            if (!_editable || keyboardInput)
                return;

            string comp = compositionString;
            if (comp.Length == 0)
            {
                if (_composing > 0)
                    UpdateText();
            }
            else if (comp.Length != _composing)
            {
                int composing = _composing;
                _composing = comp.Length;

                StringBuilder buffer = new StringBuilder();
                GetPartialText(0, _caretPosition, buffer);
                buffer.Append(comp);
                GetPartialText(_caretPosition + composing, -1, buffer);
                textField.text = buffer.ToString();
            }
        }

        private void __click(EventContext context)
        {
            if (_editing && context.inputEvent.isDoubleClick)
            {
                context.StopPropagation();
                _selectionStart = 0;
                AdjustCaret(GetCharPosition(int.MaxValue));
            }
        }

        private void __rightClick(EventContext context)
        {
            if (onRightClickMenu != null)
            {
                context.StopPropagation();
                onRightClickMenu(this);
            }
        }

        public static string compositionString
        {
            get
            {
                if (Stage.keyboardInput || !Input.HasTextInputSupport)
                    return string.Empty;

                return Input.TextInputState.Composition ?? string.Empty;
            }
        }
    }

    internal sealed class TextInputHistory
    {
        private static TextInputHistory? _inst;
        public static TextInputHistory inst => _inst ??= new TextInputHistory();

        private readonly List<string> _undoBuffer = new();
        private readonly List<string> _redoBuffer = new();
        private string? _currentText;
        private InputTextField? _textField;
        private bool _lock;
        private int _changedFrame;

        public const int maxHistoryLength = 5;

        public void StartRecord(InputTextField textField)
        {
            _undoBuffer.Clear();
            _redoBuffer.Clear();
            _textField = textField;
            _lock = false;
            _currentText = textField.text;
            _changedFrame = 0;
        }

        public void MarkChanged(InputTextField textField)
        {
            if (_textField != textField || _lock)
                return;

            string newText = _textField.text;
            if (_currentText == newText)
                return;

            int frame = FairyTime.frameCount;
            if (_changedFrame != frame)
            {
                _changedFrame = frame;
                _undoBuffer.Add(_currentText ?? string.Empty);
                if (_undoBuffer.Count > maxHistoryLength)
                    _undoBuffer.RemoveAt(0);
            }
            else
            {
                int cnt = _undoBuffer.Count;
                if (cnt > 0 && newText == _undoBuffer[cnt - 1])
                    _undoBuffer.RemoveAt(cnt - 1);
            }
            _currentText = newText;
        }

        public void StopRecord(InputTextField textField)
        {
            if (_textField != textField)
                return;

            _undoBuffer.Clear();
            _redoBuffer.Clear();
            _textField = null;
            _currentText = null;
        }

        public void Undo(InputTextField textField)
        {
            if (_textField != textField || _undoBuffer.Count == 0)
                return;

            string text = _undoBuffer[_undoBuffer.Count - 1];
            _undoBuffer.RemoveAt(_undoBuffer.Count - 1);
            _redoBuffer.Add(_currentText ?? string.Empty);
            _lock = true;
            int caretPos = _textField.caretPosition;
            _textField.text = text;
            int dlen = text.Length - (_currentText?.Length ?? 0);
            if (dlen < 0)
                _textField.caretPosition = Math.Max(0, caretPos + dlen);
            _currentText = text;
            _lock = false;
        }

        public void Redo(InputTextField textField)
        {
            if (_textField != textField || _redoBuffer.Count == 0)
                return;

            string text = _redoBuffer[_redoBuffer.Count - 1];
            _redoBuffer.RemoveAt(_redoBuffer.Count - 1);
            _undoBuffer.Add(_currentText ?? string.Empty);
            _lock = true;
            int caretPos = _textField.caretPosition;
            _textField.text = text;
            int dlen = text.Length - (_currentText?.Length ?? 0);
            if (dlen > 0)
                _textField.caretPosition = caretPos + dlen;
            _currentText = text;
            _lock = false;
        }
    }
}
