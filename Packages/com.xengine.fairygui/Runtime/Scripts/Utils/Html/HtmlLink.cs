// This file is part of the FairyGUI package for the XEngine Game Engine.
// Licensed under the MIT License. See the LICENSE file in the project root for details.
// Ported from FairyGUI-unity (MIT License).

namespace FairyGUI.Utils
{
    public class HtmlLink : IHtmlObject
    {
        private RichTextField? _owner;
        private HtmlElement? _element;
        private SelectionShape? _shape;

        private readonly EventCallback1 _clickHandler;
        private readonly EventCallback1 _rolloverHandler;
        private readonly EventCallback0 _rolloutHandler;

        public HtmlLink()
        {
            _shape = new SelectionShape();
            _shape.gameObject.Name = "HtmlLink";
            _shape.cursor = "text-link";

            _clickHandler = (EventContext context) =>
            {
                _owner?.BubbleEvent("onClickLink", _element?.GetString("href"));
            };
            _rolloverHandler = (EventContext context) =>
            {
                if (_owner != null && _shape != null && _owner.htmlParseOptions.linkHoverBgColor.a > 0)
                    _shape.color = _owner.htmlParseOptions.linkHoverBgColor;
            };
            _rolloutHandler = () =>
            {
                if (_owner != null && _shape != null && _owner.htmlParseOptions.linkHoverBgColor.a > 0)
                    _shape.color = _owner.htmlParseOptions.linkBgColor;
            };
        }

        public DisplayObject displayObject => _shape!;
        public HtmlElement element => _element!;
        public float width => 0f;
        public float height => 0f;

        public void Create(RichTextField owner, HtmlElement element)
        {
            _owner = owner;
            _element = element;
            if (_shape != null)
            {
                _shape.onClick.Add(_clickHandler);
                _shape.onRollOver.Add(_rolloverHandler);
                _shape.onRollOut.Add(_rolloutHandler);
                _shape.color = _owner.htmlParseOptions.linkBgColor;
            }
        }

        public void SetArea(int startLine, float startCharX, int endLine, float endCharX)
        {
            if (_owner == null || _shape == null)
                return;

            if (startLine == endLine && startCharX > endCharX)
            {
                float tmp = startCharX;
                startCharX = endCharX;
                endCharX = tmp;
            }
            _shape.rects.Clear();
            _owner.textField.GetLinesShape(startLine, startCharX, endLine, endCharX, true, _shape.rects);
            _shape.Refresh();
        }

        public void SetPosition(float x, float y)
        {
            _shape?.SetXY(x, y);
        }

        public void Add()
        {
            if (_owner != null && _shape != null)
                _owner.AddChildAt(_shape, 0);
        }

        public void Remove()
        {
            if (_owner != null && _shape != null && _shape.parent != null)
                _owner.RemoveChild(_shape);
        }

        public void Release()
        {
            _shape?.RemoveEventListeners();
            _owner = null;
            _element = null;
        }

        public void Dispose()
        {
            _shape?.Dispose();
            _shape = null;
        }
    }
}
