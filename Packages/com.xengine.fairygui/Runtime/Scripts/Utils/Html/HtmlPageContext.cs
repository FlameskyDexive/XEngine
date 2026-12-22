// This file is part of the FairyGUI package for the XEngine Game Engine.
// Licensed under the MIT License. See the LICENSE file in the project root for details.
// Ported from FairyGUI-unity (MIT License).

using System;
using System.Collections.Generic;

using XEngine.Runtime;
using XEngine.Vector;

namespace FairyGUI.Utils
{
    public partial class HtmlPageContext : IHtmlPageContext
    {
        private readonly Stack<IHtmlObject> _imagePool;
        private readonly Stack<IHtmlObject> _inputPool;
        private readonly Stack<IHtmlObject> _buttonPool;
        private readonly Stack<IHtmlObject> _selectPool;
        private readonly Stack<IHtmlObject> _linkPool;

        private static HtmlPageContext? _inst;
        private static Transform? _poolManager;

        // Factory hooks registered by Node 6 HTML UI objects (HtmlImage, HtmlInput, HtmlButton, HtmlSelect).
        internal static Func<IHtmlObject?>? CreateImageObject;
        internal static Func<IHtmlObject?>? CreateInputObject;
        internal static Func<IHtmlObject?>? CreateButtonObject;
        internal static Func<IHtmlObject?>? CreateSelectObject;
        internal static Func<IHtmlObject, int>? ClassifyPoolBucket;

        public static HtmlPageContext inst
        {
            get
            {
                if (_inst == null)
                    _inst = new HtmlPageContext();
                return _inst;
            }
        }

        [OnAssemblyUnload]
        internal static void ResetStatics()
        {
            _inst = null;
            _poolManager = null;
        }

        static HtmlPageContext()
        {
            CreateImageObject = () => new HtmlImage();
            CreateInputObject = () => new HtmlInput();
            CreateButtonObject = () =>
            {
                if (HtmlButton.resource != null)
                    return new HtmlButton();
                Debug.LogWarning("FairyGUI: Set HtmlButton.resource first");
                return null;
            };
            CreateSelectObject = () =>
            {
                if (HtmlSelect.resource != null)
                    return new HtmlSelect();
                Debug.LogWarning("FairyGUI: Set HtmlSelect.resource first");
                return null;
            };
            ClassifyPoolBucket = obj => obj switch
            {
                HtmlImage => 1,
                HtmlInput => 2,
                HtmlButton => 3,
                HtmlSelect => 4,
                _ => 0,
            };
        }

        public HtmlPageContext()
        {
            _imagePool = new Stack<IHtmlObject>();
            _inputPool = new Stack<IHtmlObject>();
            _buttonPool = new Stack<IHtmlObject>();
            _selectPool = new Stack<IHtmlObject>();
            _linkPool = new Stack<IHtmlObject>();

            if (_poolManager == null)
                _poolManager = Stage.inst.CreatePoolManager("HtmlObjectPool");
        }

        public virtual IHtmlObject? CreateObject(RichTextField owner, HtmlElement element)
        {
            IHtmlObject? ret = null;
            bool fromPool = false;

            if (element.type == HtmlElementType.Image)
            {
                if (_imagePool.Count > 0 && _poolManager != null)
                {
                    ret = _imagePool.Pop();
                    fromPool = true;
                }
                else
                {
                    ret = CreateImageObject?.Invoke();
                }
            }
            else if (element.type == HtmlElementType.Link)
            {
                if (_linkPool.Count > 0 && _poolManager != null)
                {
                    ret = _linkPool.Pop();
                    fromPool = true;
                }
                else
                {
                    ret = new HtmlLink();
                }
            }
            else if (element.type == HtmlElementType.Input)
            {
                string? type = element.GetString("type");
                if (type != null)
                    type = type.ToLowerInvariant();
                if (type == "button" || type == "submit")
                {
                    if (_buttonPool.Count > 0 && _poolManager != null)
                    {
                        ret = _buttonPool.Pop();
                        fromPool = true;
                    }
                    else
                    {
                        ret = CreateButtonObject?.Invoke();
                    }
                }
                else
                {
                    if (_inputPool.Count > 0 && _poolManager != null)
                    {
                        ret = _inputPool.Pop();
                        fromPool = true;
                    }
                    else
                    {
                        ret = CreateInputObject?.Invoke();
                    }
                }
            }
            else if (element.type == HtmlElementType.Select)
            {
                if (_selectPool.Count > 0 && _poolManager != null)
                {
                    ret = _selectPool.Pop();
                    fromPool = true;
                }
                else
                {
                    ret = CreateSelectObject?.Invoke();
                }
            }

            if (ret != null)
            {
                if (fromPool && ret.displayObject != null && ret.displayObject.isDisposed)
                {
                    ret.Dispose();
                    return CreateObject(owner, element);
                }

                ret.Create(owner, element);
                if (ret.displayObject != null)
                    ret.displayObject.home = owner.cachedTransform;
            }

            return ret;
        }

        public virtual void FreeObject(IHtmlObject obj)
        {
            if (_poolManager == null || _poolManager.GameObject.IsDisposed)
            {
                obj.Dispose();
                return;
            }

            if (obj.displayObject != null && obj.displayObject.isDisposed)
            {
                obj.Dispose();
                return;
            }

            obj.Release();

            if (obj is HtmlLink)
            {
                _linkPool.Push(obj);
            }
            else if (ClassifyPoolBucket != null)
            {
                switch (ClassifyPoolBucket(obj))
                {
                    case 1: _imagePool.Push(obj); break;
                    case 2: _inputPool.Push(obj); break;
                    case 3: _buttonPool.Push(obj); break;
                    case 4: _selectPool.Push(obj); break;
                    default:
                        obj.Dispose();
                        return;
                }
            }
            else
            {
                obj.Dispose();
                return;
            }

            if (obj.displayObject != null)
                FairyTransformHelpers.SetParent(obj.displayObject.cachedTransform, _poolManager);
        }

        public virtual NTexture? GetImageTexture(IHtmlObject image)
        {
            return null;
        }

        public virtual void FreeImageTexture(IHtmlObject image, NTexture? texture)
        {
        }
    }
}
