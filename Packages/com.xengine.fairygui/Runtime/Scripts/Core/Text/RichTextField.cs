// This file is part of the FairyGUI package for the XEngine Game Engine.
// Licensed under the MIT License. See the LICENSE file in the project root for details.
// Ported from FairyGUI-unity (MIT License).

using System;
using System.Collections.Generic;

using FairyGUI.Utils;

namespace FairyGUI
{
    public class RichTextField : Container
    {
        public IHtmlPageContext htmlPageContext { get; set; }
        public HtmlParseOptions htmlParseOptions { get; private set; }
        public Dictionary<uint, Emoji>? emojies { get; set; }
        public TextField textField { get; private set; }

        public RichTextField()
        {
            gameObject.Name = "RichTextField";
            opaque = true;

            htmlPageContext = HtmlPageContext.inst;
            htmlParseOptions = new HtmlParseOptions();

            textField = new TextField();
            textField.EnableRichSupport(this);
            AddChild(textField);
        }

        public virtual string text
        {
            get => textField.text;
            set => textField.text = value;
        }

        public virtual string htmlText
        {
            get => textField.htmlText;
            set => textField.htmlText = value;
        }

        public virtual TextFormat textFormat
        {
            get => textField.textFormat;
            set => textField.textFormat = value;
        }

        public HtmlElement? GetHtmlElement(string name)
        {
            List<HtmlElement> elements = textField.htmlElements;
            int count = elements.Count;
            for (int i = 0; i < count; i++)
            {
                HtmlElement element = elements[i];
                if (name.Equals(element.name, StringComparison.OrdinalIgnoreCase))
                    return element;
            }
            return null;
        }

        public HtmlElement GetHtmlElementAt(int index)
        {
            return textField.htmlElements[index];
        }

        public int htmlElementCount => textField.htmlElements.Count;

        public void ShowHtmlObject(int index, bool show)
        {
            HtmlElement element = textField.htmlElements[index];
            if (element.htmlObject != null && element.type != HtmlElementType.Link)
            {
                if (show)
                    element.status &= 253;
                else
                    element.status |= 2;

                if ((element.status & 3) == 0)
                {
                    if ((element.status & 4) == 0)
                    {
                        element.status |= 4;
                        element.htmlObject.Add();
                    }
                }
                else
                {
                    if ((element.status & 4) != 0)
                    {
                        element.status &= 251;
                        element.htmlObject.Remove();
                    }
                }
            }
        }

        public override void EnsureSizeCorrect()
        {
            textField.EnsureSizeCorrect();
        }

        protected override void OnSizeChanged()
        {
            textField.size = _contentRect.size;
            base.OnSizeChanged();
        }

        public override void Update(UpdateContext context)
        {
            textField.Redraw();
            base.Update(context);
        }

        public override void Dispose()
        {
            if ((_flags & Flags.Disposed) != 0)
                return;

            CleanupObjects();
            base.Dispose();
        }

        internal void CleanupObjects()
        {
            List<HtmlElement> elements = textField.htmlElements;
            int count = elements.Count;
            for (int i = 0; i < count; i++)
            {
                HtmlElement element = elements[i];
                if (element.htmlObject != null)
                {
                    element.htmlObject.Remove();
                    htmlPageContext.FreeObject(element.htmlObject);
                    element.htmlObject = null;
                }
            }
        }

        internal virtual void RefreshObjects()
        {
            List<HtmlElement> elements = textField.htmlElements;
            int count = elements.Count;
            for (int i = 0; i < count; i++)
            {
                HtmlElement element = elements[i];
                if (element.htmlObject != null)
                {
                    if ((element.status & 3) == 0)
                    {
                        if ((element.status & 4) == 0)
                        {
                            element.status |= 4;
                            element.htmlObject.Add();
                        }
                    }
                    else
                    {
                        if ((element.status & 4) != 0)
                        {
                            element.status &= 251;
                            element.htmlObject.Remove();
                        }
                    }
                }
            }
        }
    }
}
