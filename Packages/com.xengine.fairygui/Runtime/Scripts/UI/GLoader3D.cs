// This file is part of the FairyGUI package for the XEngine Game Engine.
// Licensed under the MIT License. See the LICENSE file in the project root for details.
// Ported from FairyGUI-unity (MIT License).

using System;

using FairyGUI.Utils;

using XEngine.Runtime;
using XEngine.Runtime.Resources;

namespace FairyGUI
{
    /// <summary>
    /// 3D / skeletal animation loader (<see cref="GoWrapper"/>-backed) supporting wrapped
    /// <see cref="GameObject"/>s and Spine skeletons (when compiled with <c>FAIRYGUI_SPINE</c>).
    /// </summary>
    public partial class GLoader3D : GObject, IAnimationGear, ISkeletonAnimationGear, IColorGear
    {
        private string _url;
        private AlignType _align;
        private VertAlignType _verticalAlign;
        private bool _autoSize;
        private FillType _fill;
        private bool _shrinkOnly;
        private string? _animationName;
        private string? _skinName;
        private bool _playing;
        private int _frame;
        private bool _loop;
        private bool _updatingLayout;
        private Color _color;

        protected PackageItem? _contentItem;
        protected GoWrapper _content = null!;

        public GLoader3D()
        {
            _url = string.Empty;
            _align = AlignType.Left;
            _verticalAlign = VertAlignType.Top;
            _playing = true;
            _color = Color.white;
        }

        protected override void CreateDisplayObject()
        {
            displayObject = new Container("GLoader3D");
            displayObject.gOwner = this;

            _content = new GoWrapper();
            _content.onUpdate += OnUpdateContent;
            ((Container)displayObject).AddChild(_content);
            ((Container)displayObject).opaque = true;
        }

        public override void Dispose()
        {
            _content.Dispose();
            base.Dispose();
        }

        public string url
        {
            get => _url;
            set
            {
                if (_url == value)
                    return;

                ClearContent();
                _url = value ?? string.Empty;
                LoadContent();
                UpdateGear(7);
            }
        }

        public override string? icon
        {
            get => _url;
            set => url = value ?? string.Empty;
        }

        public AlignType align
        {
            get => _align;
            set
            {
                if (_align != value)
                {
                    _align = value;
                    UpdateLayout();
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
                    UpdateLayout();
                }
            }
        }

        public FillType fill
        {
            get => _fill;
            set
            {
                if (_fill != value)
                {
                    _fill = value;
                    UpdateLayout();
                }
            }
        }

        public bool shrinkOnly
        {
            get => _shrinkOnly;
            set
            {
                if (_shrinkOnly != value)
                {
                    _shrinkOnly = value;
                    UpdateLayout();
                }
            }
        }

        public bool autoSize
        {
            get => _autoSize;
            set
            {
                if (_autoSize != value)
                {
                    _autoSize = value;
                    UpdateLayout();
                }
            }
        }

        public bool playing
        {
            get => _playing;
            set
            {
                if (_playing != value)
                {
                    _playing = value;
                    OnChange("playing");
                    UpdateGear(5);
                }
            }
        }

        public int frame
        {
            get => _frame;
            set
            {
                if (_frame != value)
                {
                    _frame = value;
                    OnChange("frame");
                    UpdateGear(5);
                }
            }
        }

        public float timeScale { get; set; } = 1f;

        public bool ignoreEngineTimeScale { get; set; }

        public void Advance(float time)
        {
        }

        public bool loop
        {
            get => _loop;
            set
            {
                if (_loop != value)
                {
                    _loop = value;
                    OnChange("loop");
                }
            }
        }

        public string? animationName
        {
            get => _animationName;
            set
            {
                _animationName = value;
                OnChange("animationName");
                UpdateGear(5);
            }
        }

        public string? skinName
        {
            get => _skinName;
            set
            {
                _skinName = value;
                OnChange("skinName");
                UpdateGear(5);
            }
        }

        public Material? material
        {
            get => _content.material;
            set => _content.material = value;
        }

        public string? shader
        {
            get => _content.shader;
            set => _content.shader = value;
        }

        public Color color
        {
            get => _color;
            set
            {
                if (_color != value)
                {
                    _color = value;
                    UpdateGear(4);
                    OnChange("color");
                }
            }
        }

        public GameObject? wrapTarget => _content.wrapTarget;

        public void SetWrapTarget(GameObject? gameObject, bool cloneMaterial, int width, int height)
        {
            _content.SetWrapTarget(gameObject, cloneMaterial);
            _content.SetSize(width, height);
            sourceWidth = width;
            sourceHeight = height;
            UpdateLayout();
        }

        public override IFilter? filter
        {
            get => _content.filter;
            set => _content.filter = value;
        }

        public override BlendMode blendMode
        {
            get => _content.blendMode;
            set => _content.blendMode = value;
        }

        protected void LoadContent()
        {
            ClearContent();

            if (string.IsNullOrEmpty(_url))
                return;

            _contentItem = UIPackage.GetItemByURL(_url);
            if (_contentItem != null)
            {
                _contentItem = _contentItem.getBranch();
                _contentItem = _contentItem.getHighResolution();
                _contentItem.Load();

                if (_contentItem.type == PackageItemType.Spine)
                {
#if FAIRYGUI_SPINE
                    LoadSpine();
#endif
                }
            }
            else
            {
                LoadExternal();
            }
        }

        protected virtual void OnChange(string? propertyName)
        {
            if (_contentItem == null)
                return;

            if (_contentItem.type == PackageItemType.Spine)
            {
#if FAIRYGUI_SPINE
                OnChangeSpine(propertyName);
#endif
            }
        }

        protected virtual void LoadExternal()
        {
        }

        protected virtual void FreeExternal()
        {
            if (_content.wrapTarget != null && !_content.wrapTarget.IsDisposed)
                _content.wrapTarget.Dispose();
        }

        protected void UpdateLayout()
        {
            if (sourceWidth == 0 || sourceHeight == 0)
                return;

            float contentWidth = sourceWidth;
            float contentHeight = sourceHeight;

            if (_autoSize)
            {
                _updatingLayout = true;
                if (contentWidth == 0f)
                    contentWidth = 50f;
                if (contentHeight == 0f)
                    contentHeight = 30f;
                SetSize(contentWidth, contentHeight);
                _updatingLayout = false;

                if (_width == contentWidth && _height == contentHeight)
                {
                    _content.SetXY(0f, 0f);
                    _content.SetScale(1f, 1f);
                    InvalidateBatchingState();
                    return;
                }
            }

            float sx = 1f;
            float sy = 1f;
            if (_fill != FillType.None)
            {
                sx = width / sourceWidth;
                sy = height / sourceHeight;

                if (sx != 1f || sy != 1f)
                {
                    if (_fill == FillType.ScaleMatchHeight)
                        sx = sy;
                    else if (_fill == FillType.ScaleMatchWidth)
                        sy = sx;
                    else if (_fill == FillType.Scale)
                    {
                        if (sx > sy)
                            sx = sy;
                        else
                            sy = sx;
                    }
                    else if (_fill == FillType.ScaleNoBorder)
                    {
                        if (sx > sy)
                            sy = sx;
                        else
                            sx = sy;
                    }

                    if (_shrinkOnly)
                    {
                        if (sx > 1f)
                            sx = 1f;
                        if (sy > 1f)
                            sy = 1f;
                    }

                    contentWidth = sourceWidth * sx;
                    contentHeight = sourceHeight * sy;
                }
            }

            _content.SetScale(sx, sy);

            float nx = _align == AlignType.Center
                ? (width - contentWidth) * 0.5f
                : _align == AlignType.Right ? width - contentWidth : 0f;
            float ny = _verticalAlign == VertAlignType.Middle
                ? (height - contentHeight) * 0.5f
                : _verticalAlign == VertAlignType.Bottom ? height - contentHeight : 0f;
            _content.SetXY(nx, ny);

            InvalidateBatchingState();
        }

        protected void ClearContent()
        {
            if (_content.wrapTarget != null)
            {
                if (_contentItem != null)
                {
                    if (_contentItem.type == PackageItemType.Spine)
                    {
#if FAIRYGUI_SPINE
                        FreeSpine();
#endif
                    }
                }
                else
                {
                    FreeExternal();
                }
            }

            _content.wrapTarget = null;
            _contentItem = null;
        }

        protected void OnUpdateContent(UpdateContext context)
        {
            if (_contentItem == null)
                return;

            if (_contentItem.type == PackageItemType.Spine)
            {
#if FAIRYGUI_SPINE
                OnUpdateSpine(context);
#endif
            }
        }

        protected override void HandleSizeChanged()
        {
            base.HandleSizeChanged();
            if (!_updatingLayout)
                UpdateLayout();
        }

        public override void Setup_BeforeAdd(ByteBuffer buffer, int beginPos)
        {
            base.Setup_BeforeAdd(buffer, beginPos);

            buffer.Seek(beginPos, 5);

            _url = buffer.ReadS() ?? string.Empty;
            _align = (AlignType)buffer.ReadByte();
            _verticalAlign = (VertAlignType)buffer.ReadByte();
            _fill = (FillType)buffer.ReadByte();
            _shrinkOnly = buffer.ReadBool();
            _autoSize = buffer.ReadBool();
            _animationName = buffer.ReadS();
            _skinName = buffer.ReadS();
            _playing = buffer.ReadBool();
            _frame = buffer.ReadInt();
            _loop = buffer.ReadBool();

            if (buffer.ReadBool())
                color = buffer.ReadColor();

            if (!string.IsNullOrEmpty(_url))
                LoadContent();
        }
    }
}
